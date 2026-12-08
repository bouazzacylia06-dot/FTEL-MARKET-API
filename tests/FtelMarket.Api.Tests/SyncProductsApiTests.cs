using System.Net;
using System.Net.Http.Json;
using FtelMarket.Api.Infrastructure;
using FtelMarket.Api.Models;
using FtelMarket.Api.Synchronization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FtelMarket.Api.Tests;

/// <summary>
/// La synchronisation est une réconciliation complète : chaque test commence
/// par synchroniser son propre jeu de produits, quel que soit l'état laissé avant.
/// </summary>
[Collection(ApiCollection.Name)]
public class SyncProductsApiTests(FtelMarketApiFactory factory)
{
    private const string Route = "/api/sync/products";

    private readonly HttpClient _client = factory.CreateClient();

    private static object Product(
        Guid id, string name = "Tapis Lite", string category = "Jardin", decimal price = 517.31m, int stock = 84) =>
        new { id, reference = "PRD-00001", name, category, price, stock };

    private void ServeProducts(params object[] products) =>
        factory.FlakyHandler.Respond(_ =>
            FakeFlakyHandler.Json(new { page = 1, pageSize = 500, total = products.Length, items = products }));

    private async Task<SyncReport> SynchronizeAsync()
    {
        var response = await _client.PostAsync(Route, null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<SyncReport>())!;
    }

    private async Task<T> QueryAsync<T>(Func<FtelMarketDbContext, Task<T>> query)
    {
        using var scope = factory.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<FtelMarketDbContext>());
    }

    private Task<int> LocalProductCountAsync() =>
        QueryAsync(dbContext => dbContext.Products.CountAsync(product => product.ExternalId == null));

    [Fact]
    public async Task Sync_imports_products_into_the_catalogue_with_their_category()
    {
        var id = Guid.NewGuid();
        ServeProducts(Product(id, name: "Perceuse Pro", category: "Bricolage", price: 89.90m, stock: 3));

        await SynchronizeAsync();

        var products = await _client.GetFromJsonAsync<List<ProductResponse>>("/api/products");
        var imported = Assert.Single(products!, product => product.Name == "Perceuse Pro");
        Assert.Equal(("Bricolage", 89.90m, 3), (imported.CategoryName, imported.Price, imported.Stock));

        var seller = await QueryAsync(dbContext => dbContext.Products
            .Where(product => product.ExternalId == id)
            .Select(product => product.Seller!.CompanyName)
            .SingleAsync());
        Assert.Equal(ProductSynchronizer.SellerName, seller);
    }

    [Fact]
    public async Task Sync_reuses_an_existing_category_whatever_its_case()
    {
        ServeProducts(Product(Guid.NewGuid(), category: "pc"));
        var categoriesBefore = await QueryAsync(dbContext => dbContext.Categories.CountAsync());

        await SynchronizeAsync();

        Assert.Equal(categoriesBefore, await QueryAsync(dbContext => dbContext.Categories.CountAsync()));
    }

    [Fact]
    public async Task Sync_updates_and_deletes_imported_products_only()
    {
        Guid kept = Guid.NewGuid(), removed = Guid.NewGuid();
        var localCount = await LocalProductCountAsync();

        ServeProducts(Product(kept), Product(removed));
        await SynchronizeAsync();

        ServeProducts(Product(kept, price: 499.99m, stock: 80, category: "Sport"));
        var report = await SynchronizeAsync();

        Assert.Equal((0, 1, 1), (report.Created, report.Updated, report.Deleted));
        var product = await QueryAsync(dbContext => dbContext.Products
            .Include(product => product.Category)
            .SingleAsync(product => product.ExternalId == kept));
        Assert.Equal((499.99m, 80, "Sport"), (product.Price, product.Stock, product.Category.Name));
        Assert.False(await QueryAsync(dbContext => dbContext.Products.AnyAsync(product => product.ExternalId == removed)));
        // Les produits créés dans la marketplace ne sont jamais touchés.
        Assert.Equal(localCount, await LocalProductCountAsync());
    }

    [Fact]
    public async Task Sync_keeps_the_description_entered_in_the_marketplace()
    {
        var id = Guid.NewGuid();
        ServeProducts(Product(id));
        await SynchronizeAsync();
        var productId = await QueryAsync(dbContext => dbContext.Products
            .Where(product => product.ExternalId == id).Select(product => product.Id).SingleAsync());

        await QueryAsync(dbContext => dbContext.Products
            .Where(product => product.Id == productId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(product => product.Description, "Très bon état.")));
        await SynchronizeAsync();

        Assert.Equal("Très bon état.", await QueryAsync(dbContext => dbContext.Products
            .Where(product => product.Id == productId).Select(product => product.Description).SingleAsync()));
    }

    [Fact]
    public async Task Sync_failing_returns_502_and_changes_nothing()
    {
        var id = Guid.NewGuid();
        ServeProducts(Product(id, name: "Avant panne"));
        await SynchronizeAsync();
        var countBefore = await QueryAsync(dbContext => dbContext.Products.CountAsync());

        factory.FlakyHandler.Respond(_ => FakeFlakyHandler.Failure(HttpStatusCode.BadGateway));
        var response = await _client.PostAsync(Route, null);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal(countBefore, await QueryAsync(dbContext => dbContext.Products.CountAsync()));
        Assert.True(await QueryAsync(dbContext => dbContext.Products.AnyAsync(product => product.ExternalId == id)));
    }

    [Fact]
    public async Task Sync_skips_products_with_missing_fields_or_negative_stock()
    {
        ServeProducts(
            new { id = Guid.NewGuid(), reference = "PRD-1", name = "", category = "Jardin", price = 10m, stock = 1 },
            new { id = Guid.NewGuid(), reference = "", name = "Sans référence", category = "Jardin", price = 10m, stock = 1 },
            new { id = Guid.NewGuid(), reference = "PRD-3", name = "Sans catégorie", category = " ", price = 10m, stock = 1 },
            new { id = Guid.NewGuid(), reference = "PRD-4", name = "Stock négatif", category = "Jardin", price = 10m, stock = -1 },
            new { id = Guid.NewGuid(), reference = "PRD-5", name = "Sans prix", category = "Jardin", stock = 1 });

        var report = await SynchronizeAsync();

        Assert.Equal((5, 0), (report.Skipped, report.Created));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(19.999)]
    [InlineData(100_000_000)]
    public async Task Sync_skips_products_with_an_invalid_price(decimal price)
    {
        ServeProducts(Product(Guid.NewGuid(), price: price));

        var report = await SynchronizeAsync();

        Assert.Equal((1, 0), (report.Skipped, report.Created));
    }
}
