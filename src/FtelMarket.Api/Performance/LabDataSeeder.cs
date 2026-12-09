using Bogus;
using EFCore.BulkExtensions;
using FtelMarket.Api.Infrastructure;
using FtelMarket.Api.Infrastructure.Entities;
using Microsoft.EntityFrameworkCore;

namespace FtelMarket.Api.Performance;

/// <summary>
/// Peuple la base avec un jeu de données crédible et volumineux (environ
/// 860 000 lignes) pour les expériences de performance du TP 3.
/// </summary>
/// <remarks>
/// <para>
/// C'est le <c>DataSeeder</c> fourni avec le TP, renommé pour ne pas entrer en
/// conflit avec <see cref="DataSeeder"/> (les quelques données de démonstration du
/// TP 1), et adapté au modèle du projet :
/// </para>
/// <list type="bullet">
/// <item>clés <c>int</c> pour les clients et les commandes, l'identifiant Bogus
/// allant dans <c>ExternalId</c> ;</item>
/// <item>statut de commande en enum (<see cref="OrderStatus"/>) ;</item>
/// <item>noms de tables lus dans le modèle EF (snake_case), jamais écrits en dur ;</item>
/// <item>total des commandes calculé à partir de leurs lignes ;</item>
/// <item>date de référence fixe : avec la graine Bogus, le jeu est reproductible.</item>
/// </list>
/// <para>
/// Toutes les clés sont fixées par le seeder (1..N) : les lignes peuvent donc
/// référencer leurs parents sans rien relire en base.
/// </para>
/// </remarks>
public sealed class LabDataSeeder(FtelMarketDbContext context, ILogger<LabDataSeeder> logger)
{
    private const int BatchSize = 20_000;

    private const int BogusSeed = 8675309;

    private static readonly TimeSpan SeedCommandTimeout = TimeSpan.FromMinutes(10);

    /// <summary>« Aujourd'hui » du jeu de données : les dates sont générées avant.</summary>
    private static readonly DateTime ReferenceDate = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// Remplit la base, sauf si le jeu de données est déjà présent.
    /// </summary>
    /// <param name="reset">Vide et régénère la base même si elle est déjà remplie.</param>
    /// <param name="volumes">Volumétrie ; <see cref="SeedVolumes.Full"/> par défaut.</param>
    /// <remarks>
    /// Le test de présence porte sur les avis : seul ce seeder en crée, alors que
    /// des vendeurs existent déjà (« demo », « flaky » des TP 1 et 2).
    /// Attention : le jeu de laboratoire REMPLACE toutes les données de la base.
    /// </remarks>
    public async Task SeedAsync(
        bool reset = false,
        SeedVolumes? volumes = null,
        CancellationToken cancellationToken = default)
    {
        if (!reset && await context.Reviews.AnyAsync(cancellationToken))
        {
            return;
        }

        volumes ??= SeedVolumes.Full;
        logger.LogInformation("Génération du jeu de données du laboratoire : {Volumes}", volumes);

        // Opération longue et ponctuelle : délai propre au seeding, au lieu des
        // 30 s par défaut d'une commande Npgsql (dépassées sur un disque lent).
        var previousTimeout = context.Database.GetCommandTimeout();
        context.Database.SetCommandTimeout(SeedCommandTimeout);
        try
        {
            await TruncateAllAsync(cancellationToken);

            Randomizer.Seed = new Random(BogusSeed);

            await SeedCategoriesAsync(volumes.Categories, cancellationToken);
            await SeedSellersAsync(volumes.Sellers, cancellationToken);
            await SeedProductsAsync(volumes.Products, volumes.Categories, volumes.Sellers, cancellationToken);
            await SeedReviewsAsync(volumes.Reviews, volumes.Products, cancellationToken);
            await SeedCustomersAsync(volumes.Customers, cancellationToken);
            await SeedOrdersAsync(volumes.Orders, volumes.Customers, cancellationToken);
            await SeedOrderLinesAsync(volumes.OrderLines, volumes.Orders, volumes.Products, cancellationToken);
            await ComputeOrderTotalsAsync(cancellationToken);
            await RealignIdentitiesAsync(cancellationToken);
            await RefreshStatisticsAsync(cancellationToken);
        }
        finally
        {
            context.Database.SetCommandTimeout(previousTimeout);
        }

        logger.LogInformation("Jeu de données du laboratoire généré.");
    }

    private string Table<T>() => context.Model.FindEntityType(typeof(T))!.GetTableName()!;

    private Task TruncateAllAsync(CancellationToken cancellationToken)
    {
        string[] tables =
        [
            Table<OrderLine>(), Table<Order>(), Table<Review>(), Table<Product>(),
            Table<Customer>(), Table<Seller>(), Table<Category>(),
        ];

        // Noms issus du modèle EF, pas d'une saisie : aucun risque d'injection SQL.
#pragma warning disable EF1002
        return context.Database.ExecuteSqlRawAsync(
            $"TRUNCATE TABLE {string.Join(", ", tables)} RESTART IDENTITY CASCADE;",
            cancellationToken);
#pragma warning restore EF1002
    }

    /// <summary>
    /// Les clés ont été insérées explicitement : les séquences d'identité n'ont
    /// pas avancé. Sans ce recalage, le prochain INSERT de l'API (ex. POST
    /// /api/products) recevrait l'Id 1, déjà pris, et échouerait.
    /// </summary>
    private Task RealignIdentitiesAsync(CancellationToken cancellationToken)
    {
        var statements = new[] { Table<Category>(), Table<Seller>(), Table<Product>(), Table<Customer>(), Table<Order>() }
            .Select(table =>
                $"SELECT setval(pg_get_serial_sequence('{table}', 'id'), COALESCE((SELECT MAX(id) FROM {table}), 1), (SELECT MAX(id) FROM {table}) IS NOT NULL);");

#pragma warning disable EF1002
        return context.Database.ExecuteSqlRawAsync(string.Join(Environment.NewLine, statements), cancellationToken);
#pragma warning restore EF1002
    }

    /// <summary>
    /// Après un chargement massif : ANALYZE met à jour les statistiques dont se
    /// sert le planificateur pour choisir ses plans, et VACUUM marque les pages
    /// « toutes visibles », condition des index-only scans (index couvrants).
    /// Sans cela, il faut attendre le passage de l'autovacuum.
    /// </summary>
    private Task RefreshStatisticsAsync(CancellationToken cancellationToken)
    {
        string[] tables =
        [
            Table<Category>(), Table<Seller>(), Table<Product>(), Table<Review>(),
            Table<Customer>(), Table<Order>(), Table<OrderLine>(),
        ];

        // VACUUM ne peut pas s'exécuter dans une transaction : commande autonome.
#pragma warning disable EF1002
        return context.Database.ExecuteSqlRawAsync($"VACUUM (ANALYZE) {string.Join(", ", tables)};", cancellationToken);
#pragma warning restore EF1002
    }

    /// <summary>
    /// Total de chaque commande = somme de ses lignes, en une seule requête
    /// ensembliste exécutée par PostgreSQL (aucune donnée ne remonte dans .NET).
    /// </summary>
    private Task ComputeOrderTotalsAsync(CancellationToken cancellationToken)
    {
#pragma warning disable EF1002
        return context.Database.ExecuteSqlRawAsync(
            $"""
            UPDATE {Table<Order>()} AS o
            SET total = l.total
            FROM (
                SELECT order_id, SUM(quantity * unit_price) AS total
                FROM {Table<OrderLine>()}
                GROUP BY order_id
            ) AS l
            WHERE l.order_id = o.id;
            """,
            cancellationToken);
#pragma warning restore EF1002
    }

    private Task SeedCategoriesAsync(int count, CancellationToken cancellationToken)
    {
        var categories = BuildUniqueCategoryNames(count)
            .Select((name, index) => new Category { Id = index + 1, Name = name })
            .ToList();

        return BulkInsertInBatchesAsync(categories, KeepIdentity(), cancellationToken);
    }

    private Task SeedSellersAsync(int count, CancellationToken cancellationToken)
    {
        var faker = new Faker<Seller>("fr")
            .RuleFor(s => s.Id, f => f.IndexFaker + 1)
            .RuleFor(s => s.CompanyName, f => f.Company.CompanyName())
            .RuleFor(s => s.Country, f => f.Address.Country());

        return BulkInsertInBatchesAsync(faker.GenerateLazy(count), KeepIdentity(), cancellationToken);
    }

    private Task SeedProductsAsync(
        int count,
        int categoryCount,
        int sellerCount,
        CancellationToken cancellationToken
    )
    {
        var faker = new Faker<Product>("fr")
            .RuleFor(p => p.Id, f => f.IndexFaker + 1)
            .RuleFor(p => p.Reference, (_, p) => ProductReference(p.Id))
            .RuleFor(p => p.Name, f => f.Commerce.ProductName())
            .RuleFor(p => p.Description, f => f.Commerce.ProductDescription())
            .RuleFor(p => p.Price, f => f.Finance.Amount(1, 2000))
            .RuleFor(p => p.Stock, f => f.Random.Int(0, 500))
            .RuleFor(p => p.CreatedAt, f => f.Date.Past(3, ReferenceDate))
            .RuleFor(p => p.CategoryId, f => f.Random.Int(1, categoryCount))
            .RuleFor(p => p.SellerId, f => f.Random.Int(1, sellerCount));

        return BulkInsertInBatchesAsync(faker.GenerateLazy(count), KeepIdentity(), cancellationToken);
    }

    private Task SeedReviewsAsync(int count, int productCount, CancellationToken cancellationToken)
    {
        var faker = new Faker<Review>("fr")
            .RuleFor(r => r.Rating, f => f.Random.Int(1, 5))
            .RuleFor(r => r.Comment, f => f.Rant.Review())
            .RuleFor(r => r.CreatedAt, f => f.Date.Past(2, ReferenceDate))
            .RuleFor(r => r.ProductId, f => f.Random.Int(1, productCount));

        return BulkInsertInBatchesAsync(faker.GenerateLazy(count), cancellationToken: cancellationToken);
    }

    private Task SeedCustomersAsync(int count, CancellationToken cancellationToken)
    {
        var faker = new Faker<Customer>("fr")
            .RuleFor(c => c.Id, f => f.IndexFaker + 1)
            .RuleFor(c => c.ExternalId, f => f.Random.Guid())
            .RuleFor(c => c.FirstName, f => f.Name.FirstName())
            .RuleFor(c => c.LastName, f => f.Name.LastName())
            .RuleFor(c => c.Email, (f, c) => f.Internet.Email(c.FirstName, c.LastName))
            .RuleFor(c => c.City, f => f.Address.City());

        // FullName est une colonne générée par PostgreSQL : on ne l'écrit jamais.
        var config = KeepIdentity();
        config.PropertiesToExclude = [nameof(Customer.FullName)];

        return BulkInsertInBatchesAsync(faker.GenerateLazy(count), config, cancellationToken);
    }

    private Task SeedOrdersAsync(int count, int customerCount, CancellationToken cancellationToken)
    {
        var faker = new Faker<Order>("fr")
            .RuleFor(o => o.Id, f => f.IndexFaker + 1)
            .RuleFor(o => o.ExternalId, f => f.Random.Guid())
            .RuleFor(o => o.OrderNumber, f => $"SEED-{f.IndexFaker + 1:D7}")
            .RuleFor(o => o.CustomerId, f => f.Random.Int(1, customerCount))
            .RuleFor(o => o.CreatedAt, f => f.Date.Past(2, ReferenceDate))
            .RuleFor(o => o.Status, f => f.PickRandom<OrderStatus>());

        return BulkInsertInBatchesAsync(faker.GenerateLazy(count), KeepIdentity(), cancellationToken);
    }

    private Task SeedOrderLinesAsync(
        int count,
        int orderCount,
        int productCount,
        CancellationToken cancellationToken
    )
    {
        var faker = new Faker<OrderLine>("fr")
            .RuleFor(l => l.OrderId, f => f.Random.Int(1, orderCount))
            .RuleFor(l => l.ProductId, f => f.Random.Int(1, productCount))
            .RuleFor(l => l.ProductReference, (_, l) => ProductReference(l.ProductId!.Value))
            .RuleFor(l => l.Quantity, f => f.Random.Int(1, 5))
            .RuleFor(l => l.UnitPrice, f => f.Finance.Amount(1, 2000));

        return BulkInsertInBatchesAsync(faker.GenerateLazy(count), cancellationToken: cancellationToken);
    }

    private static string ProductReference(int productId) => $"SEED-{productId:D6}";

    /// <summary>Insère les Id fournis au lieu de laisser la base les générer.</summary>
    private static BulkConfig KeepIdentity() => new() { SqlBulkCopyOptions = SqlBulkCopyOptions.KeepIdentity };

    /// <summary>
    /// Insère par lots de <see cref="BatchSize"/> : la mémoire reste bornée,
    /// même pour 500 000 avis générés à la volée (<c>GenerateLazy</c>).
    /// </summary>
    private async Task BulkInsertInBatchesAsync<T>(
        IEnumerable<T> items,
        BulkConfig? config = null,
        CancellationToken cancellationToken = default
    )
        where T : class
    {
        config ??= new BulkConfig();
        // Le COPY a son propre délai : sans lui, il garderait les 30 s par défaut.
        config.BulkCopyTimeout ??= (int)SeedCommandTimeout.TotalSeconds;

        var buffer = new List<T>(BatchSize);

        foreach (var item in items)
        {
            buffer.Add(item);

            if (buffer.Count == BatchSize)
            {
                await context.BulkInsertAsync(buffer, config, cancellationToken: cancellationToken);
                buffer.Clear();
            }
        }

        if (buffer.Count > 0)
        {
            await context.BulkInsertAsync(buffer, config, cancellationToken: cancellationToken);
        }
    }

    private static List<string> BuildUniqueCategoryNames(int count)
    {
        var faker = new Faker("fr");
        var names = new List<string>(count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var attempt = 0; attempt < count * 50 && names.Count < count; attempt++)
        {
            var candidate = faker.Commerce.Categories(1)[0];

            if (seen.Add(candidate))
            {
                names.Add(candidate);
            }
        }

        var suffix = 1;

        while (names.Count < count)
        {
            var candidate = $"{faker.Commerce.Department()} {suffix++}";

            if (seen.Add(candidate))
            {
                names.Add(candidate);
            }
        }

        return names;
    }
}

public sealed record SeedVolumes(
    int Categories,
    int Sellers,
    int Products,
    int Reviews,
    int Customers,
    int Orders,
    int OrderLines
)
{
    /// <summary>Volumetrie du TP : environ 860 000 lignes.</summary>
    public static SeedVolumes Full { get; } =
        new(20, 500, 100_000, 500_000, 10_000, 50_000, 200_000);
}
