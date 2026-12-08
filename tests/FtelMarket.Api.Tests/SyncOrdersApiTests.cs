using System.Net;
using System.Net.Http.Json;
using FtelMarket.Api.Infrastructure;
using FtelMarket.Api.Infrastructure.Entities;
using FtelMarket.Api.Synchronization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FtelMarket.Api.Tests;

/// <summary>
/// Chaque test décrit un « flaky-api » complet (clients, produits, commandes),
/// synchronise clients et produits, puis teste la synchronisation des commandes.
/// </summary>
[Collection(ApiCollection.Name)]
public class SyncOrdersApiTests(FtelMarketApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateClient();

    private readonly Guid _customerId = Guid.NewGuid();
    private readonly Guid _mouseId = Guid.NewGuid();
    private readonly Guid _keyboardId = Guid.NewGuid();

    private List<object> _customers = [];
    private List<object> _products = [];
    private List<object> _orders = [];

    private static object Line(Guid? productId, int quantity = 1, decimal unitPrice = 10m, string reference = "PRD-00001") =>
        new { productId, productReference = reference, quantity, unitPrice };

    private object Order(Guid id, string status = "EnAttente", Guid? customerId = null, params object[] lines) => new
    {
        id,
        orderNumber = "CMD-000001",
        customerId = customerId ?? _customerId,
        createdAt = "2024-10-26T07:26:00+00:00",
        status,
        lines,
        total = 30m,
    };

    /// <summary>Décrit l'état de flaky-api et synchronise clients puis produits.</summary>
    private async Task GivenFlakyApiAsync(params object[] orders)
    {
        _customers = [new { id = _customerId, firstName = "Jean", lastName = "Dupont", email = "jean.dupont@example.com", city = "Rouen" }];
        _products =
        [
            new { id = _mouseId, reference = "PRD-00001", name = "Souris", category = "Informatique", price = 10m, stock = 5 },
            new { id = _keyboardId, reference = "PRD-00002", name = "Clavier", category = "Informatique", price = 20m, stock = 5 },
        ];
        _orders = [.. orders];

        factory.FlakyHandler.Respond(request =>
        {
            var items = request.RequestUri!.AbsolutePath switch
            {
                "/api/customers" => _customers,
                "/api/products" => _products,
                "/api/orders" => _orders,
                var path => throw new InvalidOperationException($"Route inattendue : {path}"),
            };
            return FakeFlakyHandler.Json(new { page = 1, pageSize = 500, total = items.Count, items });
        });

        await SynchronizeAsync("customers");
        await SynchronizeAsync("products");
    }

    private async Task<SyncReport> SynchronizeAsync(string resource = "orders")
    {
        var response = await _client.PostAsync($"/api/sync/{resource}", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<SyncReport>())!;
    }

    private async Task<Order?> LocalOrderAsync(Guid externalId)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<FtelMarketDbContext>().Orders
            .AsNoTracking()
            .Include(order => order.Customer)
            .Include(order => order.Lines.OrderBy(line => line.Id)).ThenInclude(line => line.Product)
            .SingleOrDefaultAsync(order => order.ExternalId == externalId);
    }

    [Fact]
    public async Task Sync_imports_orders_linked_to_their_customer_and_products()
    {
        var id = Guid.NewGuid();
        // Deux lignes pour le même produit : cas réel rencontré chez flaky-api.
        await GivenFlakyApiAsync(Order(id, "Livree", lines: [Line(_mouseId, 2), Line(_mouseId, 1)]));

        var report = await SynchronizeAsync();

        Assert.Equal((1, 1, 0), (report.Received, report.Created, report.Skipped));
        var order = (await LocalOrderAsync(id))!;
        Assert.Equal(("CMD-000001", OrderStatus.Livree, 30m, "jean.dupont@example.com"),
            (order.OrderNumber, order.Status, order.Total, order.Customer.Email));
        Assert.Equal(new DateTime(2024, 10, 26, 7, 26, 0, DateTimeKind.Utc), order.CreatedAt);
        Assert.Equal([(2, "Souris"), (1, "Souris")], order.Lines.Select(line => (line.Quantity, line.Product!.Name)));
    }

    [Fact]
    public async Task Sync_twice_with_same_data_changes_nothing()
    {
        await GivenFlakyApiAsync(Order(Guid.NewGuid(), lines: [Line(_mouseId), Line(_keyboardId, unitPrice: 20m)]));
        await SynchronizeAsync();

        var report = await SynchronizeAsync();

        Assert.Equal((0, 0, 0), (report.Created, report.Updated, report.Deleted));
    }

    [Fact]
    public async Task Sync_updates_status_and_replaces_changed_lines()
    {
        var id = Guid.NewGuid();
        await GivenFlakyApiAsync(Order(id, "EnAttente", lines: [Line(_mouseId)]));
        await SynchronizeAsync();

        _orders = [Order(id, "Expediee", lines: [Line(_keyboardId, 3, 20m, "PRD-00002")])];
        var report = await SynchronizeAsync();

        Assert.Equal((0, 1, 0), (report.Created, report.Updated, report.Deleted));
        var order = (await LocalOrderAsync(id))!;
        Assert.Equal(OrderStatus.Expediee, order.Status);
        var line = Assert.Single(order.Lines);
        Assert.Equal(("Clavier", 3, 20m), (line.Product!.Name, line.Quantity, line.UnitPrice));
    }

    [Fact]
    public async Task Sync_updates_only_the_header_when_lines_are_unchanged()
    {
        var id = Guid.NewGuid();
        await GivenFlakyApiAsync(Order(id, "Validee", lines: [Line(_mouseId), Line(_keyboardId, unitPrice: 20m)]));
        await SynchronizeAsync();
        var lineIdsBefore = (await LocalOrderAsync(id))!.Lines.Select(line => line.Id).ToList();

        _orders = [Order(id, "Livree", lines: [Line(_mouseId), Line(_keyboardId, unitPrice: 20m)])];
        var report = await SynchronizeAsync();

        Assert.Equal(1, report.Updated);
        var order = (await LocalOrderAsync(id))!;
        Assert.Equal(OrderStatus.Livree, order.Status);
        // Lignes identiques : elles n'ont été ni supprimées ni réinsérées.
        Assert.Equal(lineIdsBefore, order.Lines.Select(line => line.Id));
    }

    [Fact]
    public async Task Sync_twice_with_a_line_without_product_changes_nothing()
    {
        await GivenFlakyApiAsync(Order(Guid.NewGuid(), lines: [Line(Guid.NewGuid(), reference: "PRD-99999")]));
        await SynchronizeAsync();

        var report = await SynchronizeAsync();

        Assert.Equal((0, 0, 0), (report.Created, report.Updated, report.Deleted));
    }

    [Fact]
    public async Task Sync_deletes_orders_missing_from_flaky_api()
    {
        Guid kept = Guid.NewGuid(), removed = Guid.NewGuid();
        await GivenFlakyApiAsync(Order(kept, lines: [Line(_mouseId)]), Order(removed, lines: [Line(_mouseId)]));
        await SynchronizeAsync();

        _orders = [Order(kept, lines: [Line(_mouseId)])];
        var report = await SynchronizeAsync();

        Assert.Equal(1, report.Deleted);
        Assert.NotNull(await LocalOrderAsync(kept));
        Assert.Null(await LocalOrderAsync(removed));
    }

    [Fact]
    public async Task Sync_skips_orders_of_unknown_customers_or_with_invalid_status()
    {
        await GivenFlakyApiAsync(
            Order(Guid.NewGuid(), customerId: Guid.NewGuid(), lines: [Line(_mouseId)]),
            Order(Guid.NewGuid(), status: "Perdue", lines: [Line(_mouseId)]),
            Order(Guid.NewGuid(), status: "3", lines: [Line(_mouseId)]),
            Order(Guid.NewGuid(), lines: []));

        var report = await SynchronizeAsync();

        Assert.Equal((4, 0), (report.Skipped, report.Created));
    }

    [Fact]
    public async Task Line_keeps_its_reference_and_price_when_the_product_disappears()
    {
        var id = Guid.NewGuid();
        await GivenFlakyApiAsync(Order(id, lines: [Line(_keyboardId, 1, 18.50m, "PRD-00002")]));
        await SynchronizeAsync();

        // Le clavier disparaît du catalogue de flaky-api.
        _products.RemoveAt(1);
        await SynchronizeAsync("products");

        var line = Assert.Single((await LocalOrderAsync(id))!.Lines);
        Assert.Equal(((int?)null, "PRD-00002", 18.50m), (line.ProductId, line.ProductReference, line.UnitPrice));
    }

    [Fact]
    public async Task Line_with_an_unknown_product_is_kept_without_link()
    {
        var id = Guid.NewGuid();
        await GivenFlakyApiAsync(Order(id, lines: [Line(Guid.NewGuid(), reference: "PRD-99999")]));

        await SynchronizeAsync();

        var line = Assert.Single((await LocalOrderAsync(id))!.Lines);
        Assert.Equal(((int?)null, "PRD-99999"), (line.ProductId, line.ProductReference));
    }

    [Fact]
    public async Task Sync_failing_returns_502_and_changes_nothing()
    {
        var id = Guid.NewGuid();
        await GivenFlakyApiAsync(Order(id, "EnAttente", lines: [Line(_mouseId)]));
        await SynchronizeAsync();

        // Les commandes changeraient, mais flaky-api tombe sur la route des commandes.
        _orders = [];
        factory.FlakyHandler.Respond(_ => FakeFlakyHandler.Failure());
        var response = await _client.PostAsync("/api/sync/orders", null);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.NotNull(await LocalOrderAsync(id));
    }

    [Fact]
    public async Task Dates_with_an_offset_are_stored_in_utc()
    {
        var id = Guid.NewGuid();
        var order = new
        {
            id,
            orderNumber = "CMD-000002",
            customerId = _customerId,
            createdAt = "2024-10-26T09:26:00+02:00",
            status = "livree",
            lines = new[] { Line(_mouseId) },
            total = 10m,
        };
        await GivenFlakyApiAsync(order);

        await SynchronizeAsync();

        var local = (await LocalOrderAsync(id))!;
        // 09:26 à Paris (UTC+2) = 07:26 UTC. Statut accepté quelle que soit la casse.
        Assert.Equal(new DateTime(2024, 10, 26, 7, 26, 0, DateTimeKind.Utc), local.CreatedAt);
        Assert.Equal(OrderStatus.Livree, local.Status);
    }

    [Theory]
    [InlineData(-1, 1, 10, "2024-10-26T07:26:00+00:00")]
    [InlineData(10.001, 1, 10, "2024-10-26T07:26:00+00:00")]
    [InlineData(10, 0, 10, "2024-10-26T07:26:00+00:00")]
    [InlineData(10, 1, -1, "2024-10-26T07:26:00+00:00")]
    [InlineData(10, 1, 10.001, "2024-10-26T07:26:00+00:00")]
    [InlineData(10, 1, 10, null)]
    public async Task Sync_skips_orders_with_invalid_amounts_quantities_or_dates(
        decimal total, int quantity, decimal unitPrice, string? createdAt)
    {
        await GivenFlakyApiAsync(new
        {
            id = Guid.NewGuid(),
            orderNumber = "CMD-000003",
            customerId = _customerId,
            createdAt,
            status = "Validee",
            lines = new[] { Line(_mouseId, quantity, unitPrice) },
            total,
        });

        var report = await SynchronizeAsync();

        Assert.Equal((1, 0), (report.Skipped, report.Created));
    }

    [Fact]
    public async Task Deleting_an_imported_product_from_the_marketplace_keeps_the_order_line()
    {
        var id = Guid.NewGuid();
        await GivenFlakyApiAsync(Order(id, lines: [Line(_mouseId, 1, 10m, "PRD-00001")]));
        await SynchronizeAsync();
        var productId = (await LocalOrderAsync(id))!.Lines.Single().ProductId!.Value;

        var response = await _client.DeleteAsync($"/api/products/{productId}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var line = Assert.Single((await LocalOrderAsync(id))!.Lines);
        Assert.Equal(((int?)null, "PRD-00001", 10m), (line.ProductId, line.ProductReference, line.UnitPrice));
    }

    [Fact]
    public async Task Customer_removed_from_flaky_api_takes_its_orders_with_it()
    {
        var id = Guid.NewGuid();
        await GivenFlakyApiAsync(Order(id, lines: [Line(_mouseId)]));
        await SynchronizeAsync();

        _customers.Clear();
        await SynchronizeAsync("customers");

        Assert.Null(await LocalOrderAsync(id));
    }
}
