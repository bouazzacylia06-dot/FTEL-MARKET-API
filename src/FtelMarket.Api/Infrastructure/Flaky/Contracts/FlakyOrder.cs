namespace FtelMarket.Api.Infrastructure.Flaky.Contracts;

/// <summary>
/// Commande telle que renvoyée par <c>GET /api/orders</c> de flaky-api.
/// </summary>
/// <remarks>
/// Tout est nullable : une commande incomplète est écartée par la synchronisation
/// au lieu de faire échouer toute la page. <see cref="CreatedAt"/> est un
/// <see cref="DateTimeOffset"/> car flaky-api envoie un décalage (« +00:00 »).
/// </remarks>
public sealed record FlakyOrder(
    Guid Id,
    string? OrderNumber,
    Guid? CustomerId,
    DateTimeOffset? CreatedAt,
    string? Status,
    IReadOnlyList<FlakyOrderLine>? Lines,
    decimal? Total);

/// <summary>Ligne d'une <see cref="FlakyOrder"/>.</summary>
public sealed record FlakyOrderLine(Guid? ProductId, string? ProductReference, int? Quantity, decimal? UnitPrice);
