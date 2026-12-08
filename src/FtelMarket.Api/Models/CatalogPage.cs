namespace FtelMarket.Api.Models;

/// <summary>Une ligne du catalogue : le produit et ses indicateurs, calculés en SQL.</summary>
/// <remarks>
/// Propriétés <c>init</c> (et non constructeur positionnel) : EF Core peut alors
/// trier sur une propriété projetée, par exemple <see cref="AverageRating"/>.
/// </remarks>
public sealed class CatalogProductRow
{
    public int Id { get; init; }
    public required string Name { get; init; }
    public string? Reference { get; init; }
    public decimal Price { get; init; }
    public int Stock { get; init; }
    public DateTime CreatedAt { get; init; }
    public int CategoryId { get; init; }
    public required string CategoryName { get; init; }
    public int? SellerId { get; init; }
    public string? SellerName { get; init; }

    /// <summary>Note moyenne sur 5 ; <c>null</c> si le produit n'a aucun avis.</summary>
    public double? AverageRating { get; init; }

    public int ReviewCount { get; init; }

    /// <summary>Somme des quantités de toutes les lignes de commande du produit.</summary>
    public int QuantitySold { get; init; }
}

/// <summary>Mesures de la requête, pour juger de son coût.</summary>
/// <param name="RowsFetched">Lignes produits rapatriées depuis PostgreSQL.</param>
/// <param name="TrackedEntities">Entités suivies par EF Core (0 : lecture seule).</param>
public sealed record CatalogMetrics(
    long ElapsedMs,
    int SqlQueryCount,
    int RowsFetched,
    int TrackedEntities,
    double AllocatedMo);

/// <param name="HasNextPage">Vrai s'il existe au moins un résultat après cette page.</param>
/// <param name="TotalCount">Présent seulement avec <c>includeTotal=true</c>.</param>
public sealed record CatalogPage(
    IReadOnlyList<CatalogProductRow> Items,
    int Page,
    int PageSize,
    bool HasNextPage,
    int? TotalCount,
    CatalogMetrics Metrics);
