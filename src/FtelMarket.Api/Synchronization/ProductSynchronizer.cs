using FtelMarket.Api.Infrastructure;
using FtelMarket.Api.Infrastructure.Configurations;
using FtelMarket.Api.Infrastructure.Entities;
using FtelMarket.Api.Infrastructure.Flaky;
using FtelMarket.Api.Infrastructure.Flaky.Contracts;
using Microsoft.EntityFrameworkCore;

namespace FtelMarket.Api.Synchronization;

/// <summary>
/// Aligne les produits importés du catalogue sur ceux de flaky-api, qui fait foi.
/// </summary>
/// <remarks>
/// Seuls les produits ayant un <see cref="Product.ExternalId"/> sont concernés :
/// les produits créés dans la marketplace ne sont jamais modifiés ni supprimés.
/// Les produits importés appartiennent au vendeur <see cref="SellerName"/>
/// et leurs catégories sont retrouvées par nom, ou créées si besoin.
/// </remarks>
public class ProductSynchronizer(
    FtelMarketDbContext dbContext,
    FlakyService flakyService,
    TimeProvider timeProvider,
    ILogger<ProductSynchronizer> logger)
{
    /// <summary>Vendeur propriétaire des produits importés de flaky-api.</summary>
    public const string SellerName = "flaky";

    /// <exception cref="FlakyApiException">
    /// flaky-api a échoué : la synchronisation est abandonnée et la base n'est pas modifiée.
    /// </exception>
    public async Task<SyncReport> SynchronizeAsync(CancellationToken cancellationToken)
    {
        // 1. Lecture complète AVANT toute écriture (tout ou rien, voir CustomerSynchronizer).
        var fetchStart = timeProvider.GetTimestamp();
        var remoteProducts = await flakyService.GetAllProductsAsync(cancellationToken);
        var fetchDuration = timeProvider.GetElapsedTime(fetchStart);

        var persistStart = timeProvider.GetTimestamp();
        var now = timeProvider.GetUtcNow().UtcDateTime;

        // 2. Tous les identifiants reçus, valides ou non : un produit momentanément
        //    invalide chez flaky-api n'est pas supprimé chez nous.
        var remoteIds = remoteProducts.Select(product => product.Id).ToHashSet();

        var validProducts = new Dictionary<Guid, FlakyProduct>(remoteProducts.Count);
        var skipped = 0;
        foreach (var remote in remoteProducts)
        {
            var error = Validate(remote) ?? (validProducts.TryAdd(remote.Id, remote) ? null : "identifiant en double");
            if (error is not null)
            {
                skipped++;
                logger.LogWarning("Produit flaky {ExternalId} ignoré : {Reason}", remote.Id, error);
            }
        }

        // 3. Vendeur et catégories : chargés une fois, puis retrouvés en mémoire.
        var seller = await dbContext.Sellers
                .OrderBy(seller => seller.Id)
                .FirstOrDefaultAsync(seller => seller.CompanyName == SellerName, cancellationToken)
            ?? dbContext.Sellers.Add(new Seller { CompanyName = SellerName, Country = DataSeeder.DefaultCountry }).Entity;

        // Insensible à la casse : « jardin » ne doit pas créer une seconde catégorie « Jardin ».
        var categories = await dbContext.Categories
            .ToDictionaryAsync(category => category.Name, StringComparer.OrdinalIgnoreCase, cancellationToken);
        var createdCategories = 0;

        Category ResolveCategory(string name)
        {
            if (!categories.TryGetValue(name, out var category))
            {
                category = dbContext.Categories.Add(new Category { Name = name }).Entity;
                categories.Add(name, category);
                createdCategories++;
            }

            return category;
        }

        var localProducts = await dbContext.Products
            .Where(product => product.ExternalId != null)
            .ToDictionaryAsync(product => product.ExternalId!.Value, cancellationToken);

        var created = 0;
        foreach (var (externalId, remote) in validProducts)
        {
            var category = ResolveCategory(remote.Category!.Trim());

            if (localProducts.TryGetValue(externalId, out var local))
            {
                Apply(remote, local, category);
            }
            else
            {
                var product = new Product
                {
                    ExternalId = externalId,
                    Name = remote.Name!.Trim(),
                    // Date d'entrée dans NOTRE catalogue : flaky-api n'en fournit pas.
                    CreatedAt = now,
                    Seller = seller,
                };
                Apply(remote, product, category);
                dbContext.Products.Add(product);
                created++;
            }
        }

        var removed = localProducts.Values.Where(local => !remoteIds.Contains(local.ExternalId!.Value)).ToList();
        dbContext.Products.RemoveRange(removed);

        dbContext.ChangeTracker.DetectChanges();
        var updated = dbContext.ChangeTracker.Entries<Product>().Count(entry => entry.State == EntityState.Modified);

        // Une seule transaction : vendeur, catégories et produits, tout ou rien.
        await dbContext.SaveChangesAsync(cancellationToken);

        var report = new SyncReport(
            "products",
            remoteProducts.Count,
            created,
            updated,
            removed.Count,
            skipped,
            (long)fetchDuration.TotalMilliseconds,
            (long)timeProvider.GetElapsedTime(persistStart).TotalMilliseconds);

        logger.LogInformation(
            "Synchronisation des produits terminée : {Received} reçus, {Created} créés, {Updated} modifiés, {Deleted} supprimés, {Skipped} ignorés, {CreatedCategories} catégories créées (API {FetchMilliseconds} ms, base {PersistMilliseconds} ms)",
            report.Received, report.Created, report.Updated, report.Deleted, report.Skipped, createdCategories,
            report.FetchMilliseconds, report.PersistMilliseconds);

        return report;
    }

    /// <summary>Renvoie la raison du rejet, ou <c>null</c> si le produit est exploitable.</summary>
    private static string? Validate(FlakyProduct remote) => remote switch
    {
        { Id: var id } when id == Guid.Empty => "identifiant vide",
        { Name: var value } when !IsValidText(value, ProductConfiguration.NameMaxLength) => "nom manquant ou trop long",
        { Reference: var value } when !IsValidText(value, ProductConfiguration.ReferenceMaxLength) => "référence manquante ou trop longue",
        { Category: var value } when !IsValidText(value, CategoryConfiguration.NameMaxLength) => "catégorie manquante ou trop longue",
        // Mêmes règles que la contrainte CHECK et le numeric(10,2) de la colonne price.
        { Price: null or <= 0m } => "prix manquant ou non positif",
        { Price: > ProductConfiguration.PriceMaxValue } => "prix trop élevé",
        { Price: { } price } when decimal.Round(price, 2) != price => "prix à plus de 2 décimales",
        { Stock: null or < 0 } => "stock manquant ou négatif",
        _ => null,
    };

    private static bool IsValidText(string? value, int maxLength) =>
        !string.IsNullOrWhiteSpace(value) && value.Trim().Length <= maxLength;

    /// <summary>
    /// Copie les champs venant de flaky-api. La description n'existe pas chez
    /// flaky-api : celle saisie dans la marketplace est donc conservée.
    /// </summary>
    private static void Apply(FlakyProduct remote, Product local, Category category)
    {
        local.Name = remote.Name!.Trim();
        local.Reference = remote.Reference!.Trim();
        local.Price = remote.Price!.Value;
        local.Stock = remote.Stock!.Value;
        local.Category = category;
    }
}
