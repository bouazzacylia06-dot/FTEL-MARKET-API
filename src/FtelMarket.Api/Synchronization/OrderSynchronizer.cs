using FtelMarket.Api.Infrastructure;
using FtelMarket.Api.Infrastructure.Configurations;
using FtelMarket.Api.Infrastructure.Entities;
using FtelMarket.Api.Infrastructure.Flaky;
using FtelMarket.Api.Infrastructure.Flaky.Contracts;
using Microsoft.EntityFrameworkCore;

namespace FtelMarket.Api.Synchronization;

/// <summary>
/// Aligne les commandes (et leurs lignes) sur celles de flaky-api, qui fait foi.
/// </summary>
/// <remarks>
/// À lancer après les clients et les produits : une commande dont le client
/// est inconnu est ignorée ; une ligne dont le produit est inconnu est gardée,
/// sans lien vers le catalogue.
/// </remarks>
public class OrderSynchronizer(
    FtelMarketDbContext dbContext,
    FlakyService flakyService,
    TimeProvider timeProvider,
    ILogger<OrderSynchronizer> logger)
{
    /// <exception cref="FlakyApiException">
    /// flaky-api a échoué : la synchronisation est abandonnée et la base n'est pas modifiée.
    /// </exception>
    public async Task<SyncReport> SynchronizeAsync(CancellationToken cancellationToken)
    {
        var fetchStart = timeProvider.GetTimestamp();
        var remoteOrders = await flakyService.GetAllOrdersAsync(cancellationToken);
        var fetchDuration = timeProvider.GetElapsedTime(fetchStart);

        var persistStart = timeProvider.GetTimestamp();

        // Version directe : entités complètes et suivies par EF Core.
        var customers = await dbContext.Customers.ToDictionaryAsync(customer => customer.ExternalId, cancellationToken);
        var products = await dbContext.Products
            .Where(product => product.ExternalId != null)
            .ToDictionaryAsync(product => product.ExternalId!.Value, cancellationToken);

        var remoteIds = remoteOrders.Select(order => order.Id).ToHashSet();
        var validOrders = new Dictionary<Guid, FlakyOrder>(remoteOrders.Count);
        var skipped = 0;
        foreach (var remote in remoteOrders)
        {
            var error = Validate(remote, customers.ContainsKey)
                ?? (validOrders.TryAdd(remote.Id, remote) ? null : "identifiant en double");
            if (error is not null)
            {
                skipped++;
                logger.LogWarning("Commande flaky {ExternalId} ignorée : {Reason}", remote.Id, error);
            }
        }

        var localOrders = await dbContext.Orders
            .Include(order => order.Lines)
            .ToDictionaryAsync(order => order.ExternalId, cancellationToken);

        var created = 0;
        var ordersWithNewLines = new HashSet<Order>();
        foreach (var (externalId, remote) in validOrders)
        {
            var lines = remote.Lines!
                .Select(line => new OrderLine
                {
                    Product = line.ProductId is { } productId && products.TryGetValue(productId, out var product) ? product : null,
                    ProductReference = line.ProductReference!.Trim(),
                    Quantity = line.Quantity!.Value,
                    UnitPrice = line.UnitPrice!.Value,
                })
                .ToList();

            if (localOrders.TryGetValue(externalId, out var local))
            {
                ApplyHeader(remote, local, customers[remote.CustomerId!.Value]);
                if (!SameLines(local.Lines, lines))
                {
                    // Lignes remplacées en bloc : EF supprime les anciennes (orphelines).
                    local.Lines.Clear();
                    lines.ForEach(local.Lines.Add);
                    ordersWithNewLines.Add(local);
                }
            }
            else
            {
                var order = new Order { ExternalId = externalId, OrderNumber = remote.OrderNumber!.Trim(), Lines = lines };
                ApplyHeader(remote, order, customers[remote.CustomerId!.Value]);
                dbContext.Orders.Add(order);
                created++;
            }
        }

        var removed = localOrders.Values.Where(local => !remoteIds.Contains(local.ExternalId)).ToList();
        dbContext.Orders.RemoveRange(removed);

        dbContext.ChangeTracker.DetectChanges();
        // Commande modifiée = en-tête modifié et/ou lignes remplacées.
        var updated = dbContext.ChangeTracker.Entries<Order>()
            .Where(entry => entry.State == EntityState.Modified)
            .Select(entry => entry.Entity)
            .Union(ordersWithNewLines)
            .Count();

        await dbContext.SaveChangesAsync(cancellationToken);

        return Report(remoteOrders.Count, created, updated, removed.Count, skipped, fetchDuration, persistStart);
    }

    private SyncReport Report(
        int received, int created, int updated, int deleted, int skipped, TimeSpan fetchDuration, long persistStart)
    {
        var report = new SyncReport(
            "orders",
            received,
            created,
            updated,
            deleted,
            skipped,
            (long)fetchDuration.TotalMilliseconds,
            (long)timeProvider.GetElapsedTime(persistStart).TotalMilliseconds);

        logger.LogInformation(
            "Synchronisation des commandes terminée : {Received} reçues, {Created} créées, {Updated} modifiées, {Deleted} supprimées, {Skipped} ignorées (API {FetchMilliseconds} ms, base {PersistMilliseconds} ms)",
            report.Received, report.Created, report.Updated, report.Deleted, report.Skipped,
            report.FetchMilliseconds, report.PersistMilliseconds);

        return report;
    }

    /// <summary>Renvoie la raison du rejet, ou <c>null</c> si la commande est exploitable.</summary>
    private static string? Validate(FlakyOrder remote, Func<Guid, bool> customerExists)
    {
        if (remote.Id == Guid.Empty) return "identifiant vide";
        if (!IsValidText(remote.OrderNumber, OrderConfiguration.OrderNumberMaxLength)) return "numéro manquant ou trop long";
        if (remote.CustomerId is not { } customerId) return "client manquant";
        if (!customerExists(customerId)) return $"client {customerId} inconnu (synchroniser les clients d'abord)";
        if (remote.CreatedAt is null) return "date manquante";
        if (!TryParseStatus(remote.Status, out _)) return $"statut « {remote.Status} » inconnu";
        if (remote.Total is not { } total || total < 0 || total > OrderConfiguration.TotalMaxValue || !HasCents(total)) return "total manquant ou invalide";
        if (remote.Lines is not { Count: > 0 } lines) return "aucune ligne";

        foreach (var line in lines)
        {
            if (!IsValidText(line.ProductReference, ProductConfiguration.ReferenceMaxLength)) return "ligne sans référence produit";
            if (line.Quantity is not > 0) return $"quantité invalide sur {line.ProductReference}";
            if (line.UnitPrice is not { } unitPrice || unitPrice < 0 || unitPrice > ProductConfiguration.PriceMaxValue || !HasCents(unitPrice))
            {
                return $"prix unitaire invalide sur {line.ProductReference}";
            }
        }

        return null;
    }

    private static bool IsValidText(string? value, int maxLength) =>
        !string.IsNullOrWhiteSpace(value) && value.Trim().Length <= maxLength;

    private static bool HasCents(decimal amount) => decimal.Round(amount, 2) == amount;

    /// <summary>
    /// Enum.TryParse seul accepterait « 3 » ou « 42 » : on exige un nom défini.
    /// </summary>
    private static bool TryParseStatus(string? value, out OrderStatus status) =>
        Enum.TryParse(value, ignoreCase: true, out status)
        && Enum.IsDefined(status)
        && !int.TryParse(value, out _);

    private static void ApplyHeader(FlakyOrder remote, Order local, Customer customer)
    {
        TryParseStatus(remote.Status, out var status);

        local.OrderNumber = remote.OrderNumber!.Trim();
        local.Customer = customer;
        local.CreatedAt = remote.CreatedAt!.Value.UtcDateTime;
        local.Status = status;
        local.Total = remote.Total!.Value;
    }

    private static bool SameLines(ICollection<OrderLine> current, IReadOnlyList<OrderLine> wanted) =>
        current.Count == wanted.Count
        && current.OrderBy(line => line.Id).Zip(wanted).All(pair =>
            pair.First.ProductId == pair.Second.Product?.Id
            && pair.First.ProductReference == pair.Second.ProductReference
            && pair.First.Quantity == pair.Second.Quantity
            && pair.First.UnitPrice == pair.Second.UnitPrice);
}
