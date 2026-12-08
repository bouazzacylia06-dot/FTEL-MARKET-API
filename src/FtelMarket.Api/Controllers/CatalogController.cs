using FtelMarket.Api.Infrastructure;
using FtelMarket.Api.Infrastructure.Entities;
using FtelMarket.Api.Models;
using FtelMarket.Api.Performance.Lab;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FtelMarket.Api.Controllers;

/// <summary>
/// Catalogue haute volumétrie (TP 3, partie 11) : une page de produits filtrée,
/// triée et enrichie, en une seule requête SQL.
/// </summary>
/// <remarks>
/// Ce que chaque choix apporte :
/// <list type="bullet">
/// <item><c>AsNoTracking</c> et projection : seules les colonnes affichées sont
/// lues, aucune entité n'est créée ni suivie ;</item>
/// <item>filtres, tri, LIMIT/OFFSET et agrégats (note, avis, ventes) sont tous
/// traduits en SQL : PostgreSQL ne renvoie que les lignes de la page ;</item>
/// <item><c>pageSize + 1</c> lignes sont lues pour savoir s'il existe une page
/// suivante sans COUNT(*) ; le total n'est calculé que sur demande ;</item>
/// <item>un tri secondaire par Id rend l'ordre déterministe : sans lui, deux
/// produits de même prix pourraient changer de page d'un appel à l'autre ;</item>
/// <item>les index (migration <c>AddCatalogIndexes</c>) couvrent les filtres, les
/// tris et la recherche (trigrammes).</item>
/// </list>
/// </remarks>
[ApiController]
[Route("api/catalog")]
public class CatalogController(FtelMarketDbContext dbContext, LabBench bench) : ControllerBase
{
    /// <summary>Une page du catalogue.</summary>
    [HttpGet("products")]
    [ProducesResponseType<CatalogPage>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<CatalogPage>> GetProducts([FromQuery] CatalogQuery query, CancellationToken cancellationToken)
    {
        if (query.MinPrice > query.MaxPrice)
        {
            ModelState.AddModelError(nameof(query.MinPrice), "Le prix minimal dépasse le prix maximal.");
            return ValidationProblem(ModelState);
        }

        var pageSize = query.EffectivePageSize;
        var trackedEntities = 0;
        int? totalCount = null;

        var run = await bench.RunAsync(async () =>
        {
            var products = Filter(dbContext.Products.AsNoTracking().TagWith("Catalogue"), query);

            var rows = await Sort(Project(products), query.SortBy, query.SortDescending)
                .Skip((query.Page - 1) * pageSize)
                .Take(pageSize + 1)
                .ToListAsync(cancellationToken);

            if (query.IncludeTotal)
            {
                totalCount = await products.CountAsync(cancellationToken);
            }

            trackedEntities = dbContext.ChangeTracker.Entries().Count();
            return rows;
        });

        var rows = run.Result;
        var hasNextPage = rows.Count > pageSize;
        var items = hasNextPage ? rows[..pageSize] : rows;

        return new CatalogPage(
            items,
            query.Page,
            pageSize,
            hasNextPage,
            totalCount,
            new CatalogMetrics(run.Measure.ElapsedMs, run.Measure.SqlQueryCount, rows.Count, trackedEntities, run.Measure.AllocatedMo));
    }

    private static IQueryable<Product> Filter(IQueryable<Product> products, CatalogQuery query)
    {
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            // ILIKE : insensible à la casse. Les jokers saisis (%, _) sont échappés
            // pour être cherchés tels quels ; la valeur reste un paramètre SQL.
            var pattern = $"%{EscapeLikePattern(query.Search.Trim())}%";
            products = products.Where(p =>
                EF.Functions.ILike(p.Name, pattern, LikeEscapeCharacter)
                || EF.Functions.ILike(p.Description!, pattern, LikeEscapeCharacter));
        }

        if (query.CategoryId is { } categoryId)
        {
            products = products.Where(p => p.CategoryId == categoryId);
        }

        if (query.SellerId is { } sellerId)
        {
            products = products.Where(p => p.SellerId == sellerId);
        }

        if (query.MinPrice is { } minPrice)
        {
            products = products.Where(p => p.Price >= minPrice);
        }

        if (query.MaxPrice is { } maxPrice)
        {
            products = products.Where(p => p.Price <= maxPrice);
        }

        if (query.InStockOnly)
        {
            products = products.Where(p => p.Stock > 0);
        }

        if (query.MinRating is { } minRating)
        {
            // Un produit sans avis a une moyenne NULL : il est exclu.
            products = products.Where(p => p.Reviews.Average(r => (double?)r.Rating) >= minRating);
        }

        return products;
    }

    private static IQueryable<CatalogProductRow> Project(IQueryable<Product> products) =>
        products.Select(p => new CatalogProductRow
        {
            Id = p.Id,
            Name = p.Name,
            Reference = p.Reference,
            Price = p.Price,
            Stock = p.Stock,
            CreatedAt = p.CreatedAt,
            CategoryId = p.CategoryId,
            CategoryName = p.Category.Name,
            SellerId = p.SellerId,
            SellerName = p.Seller!.CompanyName,
            AverageRating = p.Reviews.Average(r => (double?)r.Rating),
            ReviewCount = p.Reviews.Count,
            QuantitySold = p.OrderLines.Sum(l => (int?)l.Quantity) ?? 0,
        });

    private static IQueryable<CatalogProductRow> Sort(IQueryable<CatalogProductRow> rows, CatalogSort sortBy, bool descending)
    {
        var sorted = sortBy switch
        {
            CatalogSort.Price => OrderBy(rows, row => row.Price, descending),
            CatalogSort.Stock => OrderBy(rows, row => row.Stock, descending),
            CatalogSort.CreatedAt => OrderBy(rows, row => row.CreatedAt, descending),
            // Sans avis = note 0 : en tri décroissant, ces produits passent en dernier.
            CatalogSort.Rating => OrderBy(rows, row => row.AverageRating ?? 0, descending),
            CatalogSort.ReviewCount => OrderBy(rows, row => row.ReviewCount, descending),
            _ => OrderBy(rows, row => row.Name, descending),
        };

        // Départage par Id : un ordre total, donc une pagination stable.
        return sorted.ThenBy(row => row.Id);
    }

    private static IOrderedQueryable<CatalogProductRow> OrderBy<TKey>(
        IQueryable<CatalogProductRow> rows,
        System.Linq.Expressions.Expression<Func<CatalogProductRow, TKey>> key,
        bool descending) =>
        descending ? rows.OrderByDescending(key) : rows.OrderBy(key);

    private const string LikeEscapeCharacter = "\\";

    private static string EscapeLikePattern(string text) =>
        text.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
}
