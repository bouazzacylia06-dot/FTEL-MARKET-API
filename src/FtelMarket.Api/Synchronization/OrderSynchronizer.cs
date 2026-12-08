using FtelMarket.Api.Infrastructure;
using FtelMarket.Api.Infrastructure.Configurations;
using FtelMarket.Api.Infrastructure.Entities;
using FtelMarket.Api.Infrastructure.Flaky;
using FtelMarket.Api.Infrastructure.Flaky.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;
using NpgsqlTypes;

namespace FtelMarket.Api.Synchronization;

/// <summary>
/// Aligne les commandes (et leurs lignes) sur celles de flaky-api, qui fait foi.
/// </summary>
/// <remarks>
/// <para>
/// À lancer après les clients et les produits : une commande dont le client
/// est inconnu est ignorée ; une ligne dont le produit est inconnu est gardée,
/// sans lien vers le catalogue.
/// </para>
/// <para>
/// Version optimisée (5 000 commandes, 15 000 lignes) : aucune entité n'est
/// suivie par EF Core. On compare des valeurs simples en mémoire, puis on
/// n'écrit que les différences, les insertions passant par un COPY PostgreSQL.
/// </para>
/// </remarks>
public class OrderSynchronizer(
    FtelMarketDbContext dbContext,
    FlakyService flakyService,
    TimeProvider timeProvider,
    ILogger<OrderSynchronizer> logger)
{
    /// <summary>En-tête d'une commande, comparé par valeur (record).</summary>
    private sealed record OrderHeader(string OrderNumber, int CustomerId, DateTime CreatedAt, OrderStatus Status, decimal Total);

    /// <summary>Ligne d'une commande, comparée par valeur (record).</summary>
    private sealed record LineData(int? ProductId, string ProductReference, int Quantity, decimal UnitPrice);

    /// <summary>Commande attendue (venant de flaky-api) ou existante (venant de la base).</summary>
    private sealed record OrderData(OrderHeader Header, IReadOnlyList<LineData> Lines);

    /// <exception cref="FlakyApiException">
    /// flaky-api a échoué : la synchronisation est abandonnée et la base n'est pas modifiée.
    /// </exception>
    public async Task<SyncReport> SynchronizeAsync(CancellationToken cancellationToken)
    {
        // 1. Lecture complète AVANT toute écriture (tout ou rien).
        var fetchStart = timeProvider.GetTimestamp();
        var remoteOrders = await flakyService.GetAllOrdersAsync(cancellationToken);
        var fetchDuration = timeProvider.GetElapsedTime(fetchStart);

        var persistStart = timeProvider.GetTimestamp();

        // 2. Identifiant externe -> clé interne. On ne charge que deux colonnes,
        //    sans suivi : la ligne de commande n'a besoin que de la clé étrangère,
        //    pas de l'entité Customer ou Product complète.
        var customerIds = await dbContext.Customers
            .AsNoTracking()
            .ToDictionaryAsync(customer => customer.ExternalId, customer => customer.Id, cancellationToken);
        var productIds = await dbContext.Products
            .AsNoTracking()
            .Where(product => product.ExternalId != null)
            .ToDictionaryAsync(product => product.ExternalId!.Value, product => product.Id, cancellationToken);
        LogPhase("clés clients et produits chargées", persistStart);

        // 3. Commandes attendues, validées et traduites en valeurs locales.
        var remoteIds = remoteOrders.Select(order => order.Id).ToHashSet();
        var wanted = new Dictionary<Guid, OrderData>(remoteOrders.Count);
        var skipped = 0;
        foreach (var remote in remoteOrders)
        {
            var error = Validate(remote, customerIds.ContainsKey)
                ?? (wanted.TryAdd(remote.Id, ToOrderData(remote, customerIds, productIds)) ? null : "identifiant en double");
            if (error is not null)
            {
                skipped++;
                logger.LogWarning("Commande flaky {ExternalId} ignorée : {Reason}", remote.Id, error);
            }
        }

        // 4. Commandes existantes, en lecture seule. AsSplitQuery : une requête pour
        //    les commandes, une pour les lignes, au lieu d'une jointure qui
        //    répéterait l'en-tête de la commande sur chacune de ses lignes.
        var existing = await dbContext.Orders
            .AsNoTracking()
            .AsSplitQuery()
            .Select(order => new
            {
                order.Id,
                order.ExternalId,
                Header = new OrderHeader(order.OrderNumber, order.CustomerId, order.CreatedAt, order.Status, order.Total),
                Lines = order.Lines
                    .OrderBy(line => line.Id)
                    .Select(line => new LineData(line.ProductId, line.ProductReference, line.Quantity, line.UnitPrice))
                    .ToList(),
            })
            .ToDictionaryAsync(order => order.ExternalId, cancellationToken);
        LogPhase("commandes reçues validées, commandes existantes chargées", persistStart);

        // 5. Différences, calculées entièrement en mémoire.
        var toInsert = new List<(Guid ExternalId, OrderData Data)>();
        var headersToUpdate = new List<(int Id, OrderHeader Header)>();
        var linesToReplace = new List<(int OrderId, IReadOnlyList<LineData> Lines)>();
        foreach (var (externalId, data) in wanted)
        {
            if (!existing.TryGetValue(externalId, out var current))
            {
                toInsert.Add((externalId, data));
                continue;
            }

            if (current.Header != data.Header)
            {
                headersToUpdate.Add((current.Id, data.Header));
            }

            if (!current.Lines.SequenceEqual(data.Lines))
            {
                linesToReplace.Add((current.Id, data.Lines));
            }
        }

        var idsToDelete = existing.Values
            .Where(order => !remoteIds.Contains(order.ExternalId))
            .Select(order => order.Id)
            .ToList();
        var updated = headersToUpdate.Select(order => order.Id).Union(linesToReplace.Select(order => order.OrderId)).Count();
        LogPhase("différences calculées", persistStart);

        // 6. Écriture des seules différences, dans une transaction : tout ou rien.
        if (toInsert.Count + updated + idsToDelete.Count > 0)
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

            // Un seul DELETE ; les lignes partent avec (ON DELETE CASCADE).
            if (idsToDelete.Count > 0)
            {
                await dbContext.Orders.Where(order => idsToDelete.Contains(order.Id)).ExecuteDeleteAsync(cancellationToken);
            }

            // Rares en pratique : un UPDATE ciblé par commande modifiée.
            foreach (var (id, header) in headersToUpdate)
            {
                await dbContext.Orders
                    .Where(order => order.Id == id)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(order => order.OrderNumber, header.OrderNumber)
                        .SetProperty(order => order.CustomerId, header.CustomerId)
                        .SetProperty(order => order.CreatedAt, header.CreatedAt)
                        .SetProperty(order => order.Status, header.Status)
                        .SetProperty(order => order.Total, header.Total),
                        cancellationToken);
            }

            // Lignes modifiées : supprimées puis réinsérées avec les nouvelles.
            var linesToInsert = new List<(int OrderId, LineData Line)>();
            if (linesToReplace.Count > 0)
            {
                var orderIds = linesToReplace.Select(order => order.OrderId).ToList();
                await dbContext.OrderLines.Where(line => orderIds.Contains(line.OrderId)).ExecuteDeleteAsync(cancellationToken);
                linesToInsert.AddRange(linesToReplace.SelectMany(order => order.Lines.Select(line => (order.OrderId, line))));
            }

            // Nouvelles commandes : COPY, puis récupération des clés générées
            // (en une requête) pour rattacher leurs lignes.
            if (toInsert.Count > 0)
            {
                await CopyOrdersAsync(toInsert, cancellationToken);
                LogPhase("COPY des commandes", persistStart);

                var insertedExternalIds = toInsert.Select(order => order.ExternalId).ToList();
                var insertedIds = await dbContext.Orders
                    .AsNoTracking()
                    .Where(order => insertedExternalIds.Contains(order.ExternalId))
                    .ToDictionaryAsync(order => order.ExternalId, order => order.Id, cancellationToken);

                linesToInsert.AddRange(toInsert.SelectMany(order =>
                    order.Data.Lines.Select(line => (insertedIds[order.ExternalId], line))));
                LogPhase("clés des nouvelles commandes relues", persistStart);
            }

            await CopyOrderLinesAsync(linesToInsert, cancellationToken);
            LogPhase("COPY des lignes", persistStart);
            await transaction.CommitAsync(cancellationToken);
            LogPhase("transaction validée", persistStart);
        }

        var report = new SyncReport(
            "orders",
            remoteOrders.Count,
            toInsert.Count,
            updated,
            idsToDelete.Count,
            skipped,
            (long)fetchDuration.TotalMilliseconds,
            (long)timeProvider.GetElapsedTime(persistStart).TotalMilliseconds);

        logger.LogInformation(
            "Synchronisation des commandes terminée : {Received} reçues, {Created} créées, {Updated} modifiées, {Deleted} supprimées, {Skipped} ignorées (API {FetchMilliseconds} ms, base {PersistMilliseconds} ms)",
            report.Received, report.Created, report.Updated, report.Deleted, report.Skipped,
            report.FetchMilliseconds, report.PersistMilliseconds);

        return report;
    }

    /// <summary>Temps écoulé depuis le début du traitement, par phase (niveau Debug).</summary>
    private void LogPhase(string phase, long persistStart) =>
        logger.LogDebug(
            "Commandes : {Phase} à {ElapsedMilliseconds} ms",
            phase, (long)timeProvider.GetElapsedTime(persistStart).TotalMilliseconds);

    /// <summary>
    /// Insertion en masse par <c>COPY … FROM STDIN (FORMAT BINARY)</c> : un seul
    /// flux de données au lieu d'un INSERT par commande, sans change tracker.
    /// </summary>
    private async Task CopyOrdersAsync(List<(Guid ExternalId, OrderData Data)> orders, CancellationToken cancellationToken)
    {
        var copyCommand = CopyCommand<Order>(
            nameof(Order.ExternalId), nameof(Order.OrderNumber), nameof(Order.CustomerId),
            nameof(Order.CreatedAt), nameof(Order.Status), nameof(Order.Total));

        await using var writer = await Connection.BeginBinaryImportAsync(copyCommand, cancellationToken);
        foreach (var (externalId, (header, _)) in orders)
        {
            await writer.StartRowAsync(cancellationToken);
            await writer.WriteAsync(externalId, NpgsqlDbType.Uuid, cancellationToken);
            await writer.WriteAsync(header.OrderNumber, NpgsqlDbType.Varchar, cancellationToken);
            await writer.WriteAsync(header.CustomerId, NpgsqlDbType.Integer, cancellationToken);
            await writer.WriteAsync(header.CreatedAt, NpgsqlDbType.TimestampTz, cancellationToken);
            // Même représentation que la conversion EF Core (HasConversion<string>).
            await writer.WriteAsync(header.Status.ToString(), NpgsqlDbType.Varchar, cancellationToken);
            await writer.WriteAsync(header.Total, NpgsqlDbType.Numeric, cancellationToken);
        }

        await writer.CompleteAsync(cancellationToken);
    }

    private async Task CopyOrderLinesAsync(List<(int OrderId, LineData Line)> lines, CancellationToken cancellationToken)
    {
        if (lines.Count == 0)
        {
            return;
        }

        var copyCommand = CopyCommand<OrderLine>(
            nameof(OrderLine.OrderId), nameof(OrderLine.ProductId), nameof(OrderLine.ProductReference),
            nameof(OrderLine.Quantity), nameof(OrderLine.UnitPrice));

        await using var writer = await Connection.BeginBinaryImportAsync(copyCommand, cancellationToken);
        foreach (var (orderId, line) in lines)
        {
            await writer.StartRowAsync(cancellationToken);
            await writer.WriteAsync(orderId, NpgsqlDbType.Integer, cancellationToken);
            if (line.ProductId is { } productId)
            {
                await writer.WriteAsync(productId, NpgsqlDbType.Integer, cancellationToken);
            }
            else
            {
                await writer.WriteNullAsync(cancellationToken);
            }

            await writer.WriteAsync(line.ProductReference, NpgsqlDbType.Varchar, cancellationToken);
            await writer.WriteAsync(line.Quantity, NpgsqlDbType.Integer, cancellationToken);
            await writer.WriteAsync(line.UnitPrice, NpgsqlDbType.Numeric, cancellationToken);
        }

        await writer.CompleteAsync(cancellationToken);
    }

    /// <summary>
    /// Connexion de la transaction EF Core en cours : le COPY en fait partie et
    /// sera annulé avec elle en cas d'erreur.
    /// </summary>
    private NpgsqlConnection Connection => (NpgsqlConnection)dbContext.Database.GetDbConnection();

    /// <summary>
    /// Construit la commande COPY à partir du modèle EF Core : noms de table et de
    /// colonnes (snake_case) jamais écrits en dur, donc toujours alignés sur les migrations.
    /// </summary>
    private string CopyCommand<TEntity>(params string[] propertyNames)
    {
        var entityType = dbContext.Model.FindEntityType(typeof(TEntity))!;
        var table = StoreObjectIdentifier.Table(entityType.GetTableName()!, entityType.GetSchema());
        var columns = propertyNames.Select(name => Quote(entityType.FindProperty(name)!.GetColumnName(table)!));

        return $"COPY {Quote(table.Name)} ({string.Join(", ", columns)}) FROM STDIN (FORMAT BINARY)";

        static string Quote(string identifier) => $"\"{identifier.Replace("\"", "\"\"")}\"";
    }

    private static OrderData ToOrderData(
        FlakyOrder remote, Dictionary<Guid, int> customerIds, Dictionary<Guid, int> productIds)
    {
        TryParseStatus(remote.Status, out var status);

        var header = new OrderHeader(
            remote.OrderNumber!.Trim(),
            customerIds[remote.CustomerId!.Value],
            remote.CreatedAt!.Value.UtcDateTime,
            status,
            remote.Total!.Value);

        var lines = remote.Lines!
            .Select(line => new LineData(
                line.ProductId is { } productId && productIds.TryGetValue(productId, out var id) ? id : null,
                line.ProductReference!.Trim(),
                line.Quantity!.Value,
                line.UnitPrice!.Value))
            .ToList();

        return new OrderData(header, lines);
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
}
