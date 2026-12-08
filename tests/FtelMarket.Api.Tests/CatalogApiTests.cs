using System.Net;
using System.Net.Http.Json;
using FtelMarket.Api.Infrastructure;
using FtelMarket.Api.Infrastructure.Entities;
using FtelMarket.Api.Models;
using Microsoft.Extensions.DependencyInjection;

namespace FtelMarket.Api.Tests;

/// <summary>
/// Catalogue haute volumétrie. Chaque test crée sa propre catégorie et filtre
/// dessus : il ne dépend pas des données laissées par les autres tests.
/// </summary>
[Collection(ApiCollection.Name)]
public class CatalogApiTests(FtelMarketApiFactory factory)
{
    private const string Route = "/api/catalog/products";

    private readonly HttpClient _client = factory.CreateClient();

    private sealed record SeedProduct(string Name, decimal Price, int Stock, int[] Ratings, int[] SoldQuantities, string? Description = null);

    /// <summary>Crée une catégorie, un vendeur et les produits demandés (avec avis et ventes).</summary>
    private async Task<(int CategoryId, int SellerId, Dictionary<string, int> Ids)> SeedAsync(params SeedProduct[] seeds)
    {
        using var scope = factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FtelMarketDbContext>();

        var category = new Category { Name = $"Catalogue {Guid.NewGuid():N}" };
        var seller = new Seller { CompanyName = "Vendeur catalogue", Country = "France" };
        var customer = new Customer
        {
            ExternalId = Guid.NewGuid(), FirstName = "Jean", LastName = "Client", Email = "jean@example.com", City = "Lyon",
        };
        var order = new Order
        {
            ExternalId = Guid.NewGuid(), OrderNumber = "CAT-1", Customer = customer, CreatedAt = DateTime.UtcNow,
        };
        var createdAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        var products = seeds.Select((seed, index) => new Product
        {
            Name = seed.Name,
            Description = seed.Description,
            Price = seed.Price,
            Stock = seed.Stock,
            CreatedAt = createdAt.AddDays(index),
            Category = category,
            Seller = seller,
            Reviews = seed.Ratings.Select(rating => new Review { Rating = rating, Comment = "Avis", CreatedAt = createdAt }).ToList(),
        }).ToList();

        foreach (var (seed, product) in seeds.Zip(products))
        {
            foreach (var quantity in seed.SoldQuantities)
            {
                order.Lines.Add(new OrderLine { Product = product, ProductReference = "REF", Quantity = quantity, UnitPrice = seed.Price });
            }
        }

        dbContext.Products.AddRange(products);
        dbContext.Orders.Add(order);
        await dbContext.SaveChangesAsync();

        return (category.Id, seller.Id, products.ToDictionary(p => p.Name, p => p.Id));
    }

    private async Task<CatalogPage> GetPageAsync(string query)
    {
        var response = await _client.GetAsync($"{Route}?{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CatalogPage>())!;
    }

    private static List<string> Names(CatalogPage page) => page.Items.Select(item => item.Name).ToList();

    [Fact]
    public async Task Each_row_carries_category_seller_rating_reviews_and_quantity_sold()
    {
        var (categoryId, sellerId, ids) = await SeedAsync(
            new SeedProduct("Clavier", 49.90m, 3, [5, 4, 3], [2, 1]),
            new SeedProduct("Souris", 19.90m, 0, [], []));

        var page = await GetPageAsync($"categoryId={categoryId}");

        Assert.Equal(["Clavier", "Souris"], Names(page));
        var keyboard = page.Items[0];
        Assert.Equal(ids["Clavier"], keyboard.Id);
        Assert.Equal((sellerId, "Vendeur catalogue"), (keyboard.SellerId, keyboard.SellerName));
        Assert.StartsWith("Catalogue ", keyboard.CategoryName);
        Assert.Equal((4.0, 3, 3), (keyboard.AverageRating, keyboard.ReviewCount, keyboard.QuantitySold));

        var mouse = page.Items[1];
        Assert.Equal((null, 0, 0), (mouse.AverageRating, mouse.ReviewCount, mouse.QuantitySold));
    }

    [Fact]
    public async Task One_sql_query_and_no_tracked_entity_per_page()
    {
        var (categoryId, _, _) = await SeedAsync(new SeedProduct("Écran", 199m, 1, [4], [1]));

        var page = await GetPageAsync($"categoryId={categoryId}");
        var withTotal = await GetPageAsync($"categoryId={categoryId}&includeTotal=true");

        Assert.Equal((1, 0, 1), (page.Metrics.SqlQueryCount, page.Metrics.TrackedEntities, page.Metrics.RowsFetched));
        Assert.Null(page.TotalCount);
        // Le total coûte une seconde requête : il n'est calculé que sur demande.
        Assert.Equal((2, 1), (withTotal.Metrics.SqlQueryCount, withTotal.TotalCount));
    }

    [Fact]
    public async Task Pages_follow_each_other_without_overlap()
    {
        var (categoryId, _, _) = await SeedAsync(
            new SeedProduct("A", 10m, 1, [], []), new SeedProduct("B", 10m, 1, [], []),
            new SeedProduct("C", 10m, 1, [], []), new SeedProduct("D", 10m, 1, [], []),
            new SeedProduct("E", 10m, 1, [], []));

        var first = await GetPageAsync($"categoryId={categoryId}&pageSize=2&page=1&includeTotal=true");
        var last = await GetPageAsync($"categoryId={categoryId}&pageSize=2&page=3");

        Assert.Equal(["A", "B"], Names(first));
        Assert.Equal((true, 5), (first.HasNextPage, first.TotalCount));
        Assert.Equal(["E"], Names(last));
        Assert.False(last.HasNextPage);
        // Lignes lues : pageSize + 1 au plus, pour savoir s'il y a une page suivante.
        Assert.Equal(3, first.Metrics.RowsFetched);
    }

    [Theory]
    [InlineData(500, 100)]
    [InlineData(0, 1)]
    [InlineData(-3, 1)]
    public async Task Page_size_is_bounded(int requested, int expected)
    {
        var page = await GetPageAsync($"pageSize={requested}");

        Assert.Equal(expected, page.PageSize);
        Assert.True(page.Items.Count <= expected);
    }

    [Theory]
    [InlineData("price", false, new[] { "Bon marché", "Moyen", "Cher" })]
    [InlineData("price", true, new[] { "Cher", "Moyen", "Bon marché" })]
    [InlineData("stock", false, new[] { "Cher", "Moyen", "Bon marché" })]
    [InlineData("createdAt", true, new[] { "Cher", "Bon marché", "Moyen" })]
    [InlineData("rating", true, new[] { "Bon marché", "Moyen", "Cher" })]
    [InlineData("reviewCount", true, new[] { "Moyen", "Bon marché", "Cher" })]
    [InlineData("name", true, new[] { "Moyen", "Cher", "Bon marché" })]
    public async Task Products_can_be_sorted(string sortBy, bool descending, string[] expected)
    {
        // Moyen : 3 avis (moy. 3), Bon marché : 1 avis (5), Cher : aucun avis.
        var (categoryId, _, _) = await SeedAsync(
            new SeedProduct("Moyen", 50m, 5, [3, 3, 3], []),
            new SeedProduct("Bon marché", 5m, 9, [5], []),
            new SeedProduct("Cher", 500m, 1, [], []));

        var page = await GetPageAsync($"categoryId={categoryId}&sortBy={sortBy}&sortDescending={descending}");

        Assert.Equal(expected, Names(page));
    }

    [Fact]
    public async Task Equal_sort_keys_are_ordered_by_id()
    {
        var (categoryId, _, ids) = await SeedAsync(
            new SeedProduct("Premier", 10m, 1, [], []), new SeedProduct("Second", 10m, 1, [], []));

        var page = await GetPageAsync($"categoryId={categoryId}&sortBy=price&sortDescending=true");

        Assert.Equal([ids["Premier"], ids["Second"]], page.Items.Select(item => item.Id));
    }

    [Fact]
    public async Task Filters_combine()
    {
        var (categoryId, sellerId, _) = await SeedAsync(
            new SeedProduct("Gardé", 100m, 2, [5, 4], []),
            new SeedProduct("Trop cher", 900m, 2, [5], []),
            new SeedProduct("Épuisé", 100m, 0, [5], []),
            new SeedProduct("Mal noté", 100m, 2, [1, 2], []),
            new SeedProduct("Sans avis", 100m, 2, [], []));

        var page = await GetPageAsync(
            $"categoryId={categoryId}&sellerId={sellerId}&minPrice=50&maxPrice=500&inStockOnly=true&minRating=4");

        Assert.Equal(["Gardé"], Names(page));
    }

    [Fact]
    public async Task Search_is_case_insensitive_on_name_and_description_and_escapes_wildcards()
    {
        var (categoryId, _, _) = await SeedAsync(
            new SeedProduct("Lampe LED", 10m, 1, [], []),
            new SeedProduct("Bureau", 10m, 1, [], [], "Avec éclairage led intégré"),
            new SeedProduct("Coton 100% bio", 10m, 1, [], []),
            new SeedProduct("Coton 1000 fils", 10m, 1, [], []));

        Assert.Equal(["Bureau", "Lampe LED"], Names(await GetPageAsync($"categoryId={categoryId}&search=lEd")));
        // « % » est cherché tel quel, pas comme un joker SQL.
        Assert.Equal(["Coton 100% bio"], Names(await GetPageAsync($"categoryId={categoryId}&search={Uri.EscapeDataString("100%")}")));
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("minRating=6")]
    [InlineData("minPrice=-1")]
    [InlineData("minPrice=20&maxPrice=10")]
    [InlineData("sortBy=couleur")]
    public async Task Invalid_parameters_are_rejected(string query)
    {
        var response = await _client.GetAsync($"{Route}?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
