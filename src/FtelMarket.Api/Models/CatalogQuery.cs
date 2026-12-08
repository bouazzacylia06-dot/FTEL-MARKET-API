using System.ComponentModel.DataAnnotations;

namespace FtelMarket.Api.Models;

/// <summary>Critères de tri du catalogue.</summary>
public enum CatalogSort
{
    Name,
    Price,
    Stock,
    CreatedAt,
    Rating,
    ReviewCount,
}

/// <summary>Paramètres (query string) de <c>GET /api/catalog/products</c>.</summary>
public sealed class CatalogQuery
{
    public const int MaxPageSize = 100;
    public const int DefaultPageSize = 20;
    public const int SearchMaxLength = 100;

    /// <summary>Numéro de page, à partir de 1.</summary>
    [Range(1, 100_000)]
    public int Page { get; init; } = 1;

    /// <summary>Taille de page, ramenée entre 1 et <see cref="MaxPageSize"/>.</summary>
    public int PageSize { get; init; } = DefaultPageSize;

    /// <summary>Texte cherché dans le nom et la description, sans tenir compte de la casse.</summary>
    [StringLength(SearchMaxLength)]
    public string? Search { get; init; }

    public int? CategoryId { get; init; }

    public int? SellerId { get; init; }

    [Range(0, 99_999_999.99)]
    public decimal? MinPrice { get; init; }

    [Range(0, 99_999_999.99)]
    public decimal? MaxPrice { get; init; }

    /// <summary>Uniquement les produits en stock.</summary>
    public bool InStockOnly { get; init; }

    /// <summary>Note moyenne minimale (1 à 5) ; exclut les produits sans avis.</summary>
    [Range(1.0, 5.0)]
    public double? MinRating { get; init; }

    public CatalogSort SortBy { get; init; } = CatalogSort.Name;

    public bool SortDescending { get; init; }

    /// <summary>
    /// Calcule aussi le nombre total de résultats. Facultatif : c'est une
    /// seconde requête SQL, inutile pour un défilement « page suivante ».
    /// </summary>
    public bool IncludeTotal { get; init; }

    public int EffectivePageSize => Math.Clamp(PageSize, 1, MaxPageSize);
}
