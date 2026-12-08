using System.Net;
using System.Net.Http.Json;
using FtelMarket.Api.Infrastructure;
using FtelMarket.Api.Infrastructure.Entities;
using FtelMarket.Api.Models;
using FtelMarket.Api.Synchronization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FtelMarket.Api.Tests;

/// <summary>
/// La synchronisation est une réconciliation complète : chaque test commence
/// par synchroniser son propre jeu de clients, quel que soit l'état laissé avant.
/// </summary>
[Collection(ApiCollection.Name)]
public class SyncCustomersApiTests(FtelMarketApiFactory factory)
{
    private const string Route = "/api/sync/customers";

    private readonly HttpClient _client = factory.CreateClient();

    private static object Customer(Guid id, string city = "Rouen", string email = "jean.dupont@example.com") =>
        new { id, firstName = "Jean", lastName = "Dupont", email, city };

    /// <summary>Sert les clients donnés, découpés en pages de la taille indiquée.</summary>
    private void ServeCustomers(IReadOnlyList<object> customers, int pageSize = 500) =>
        factory.FlakyHandler.Respond(request =>
        {
            var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query);
            var page = int.Parse(query["page"]!);
            var items = customers.Skip((page - 1) * pageSize).Take(pageSize).ToList();
            return FakeFlakyHandler.Json(new { page, pageSize, total = customers.Count, items });
        });

    private async Task<SyncReport> SynchronizeAsync()
    {
        var response = await _client.PostAsync(Route, null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<SyncReport>())!;
    }

    private async Task<List<Customer>> LocalCustomersAsync()
    {
        using var scope = factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FtelMarketDbContext>();
        return await dbContext.Customers.AsNoTracking().OrderBy(customer => customer.Email).ToListAsync();
    }

    [Fact]
    public async Task Sync_creates_updates_and_deletes_customers()
    {
        Guid kept = Guid.NewGuid(), removed = Guid.NewGuid(), added = Guid.NewGuid();

        ServeCustomers([Customer(kept, email: "a@example.com"), Customer(removed, email: "b@example.com")]);
        await SynchronizeAsync();

        ServeCustomers([Customer(kept, city: "Le Havre", email: "a@example.com"), Customer(added, email: "c@example.com")]);
        var report = await SynchronizeAsync();

        Assert.Equal((2, 1, 1, 1, 0), (report.Received, report.Created, report.Updated, report.Deleted, report.Skipped));
        var customers = await LocalCustomersAsync();
        Assert.Equal([kept, added], customers.Select(customer => customer.ExternalId));
        Assert.Equal("Le Havre", customers[0].City);
    }

    [Fact]
    public async Task Sync_twice_with_same_data_changes_nothing()
    {
        ServeCustomers([Customer(Guid.NewGuid())]);
        await SynchronizeAsync();

        var report = await SynchronizeAsync();

        Assert.Equal((1, 0, 0, 0), (report.Received, report.Created, report.Updated, report.Deleted));
    }

    [Fact]
    public async Task Sync_reads_every_page()
    {
        var customers = Enumerable.Range(0, 5)
            .Select(index => Customer(Guid.NewGuid(), email: $"client{index}@example.com"))
            .ToList();
        ServeCustomers(customers, pageSize: 2);

        var report = await SynchronizeAsync();

        Assert.Equal(3, factory.FlakyHandler.Requests.Count);
        Assert.Equal(5, report.Received);
        Assert.Equal(5, (await LocalCustomersAsync()).Count);
    }

    [Fact]
    public async Task Sync_skips_invalid_customers_without_deleting_them()
    {
        var id = Guid.NewGuid();
        ServeCustomers([Customer(id)]);
        await SynchronizeAsync();

        // Même client, devenu invalide chez flaky-api : il est ignoré, mais conservé.
        ServeCustomers([Customer(id, email: "pas-un-email")]);
        var report = await SynchronizeAsync();

        Assert.Equal((1, 0, 0), (report.Skipped, report.Updated, report.Deleted));
        var customer = Assert.Single(await LocalCustomersAsync());
        Assert.Equal("jean.dupont@example.com", customer.Email);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task Sync_retries_transient_failures_then_succeeds(HttpStatusCode failure)
    {
        var id = Guid.NewGuid();
        var calls = 0;
        // Les deux premiers appels échouent comme flaky-api, le troisième répond.
        factory.FlakyHandler.Respond(_ => ++calls <= 2
            ? FakeFlakyHandler.Failure(failure)
            : FakeFlakyHandler.Json(new { page = 1, pageSize = 500, total = 1, items = new[] { Customer(id) } }));

        var report = await SynchronizeAsync();

        Assert.Equal(3, factory.FlakyHandler.Requests.Count);
        Assert.Equal(1, report.Received);
        Assert.Equal([id], (await LocalCustomersAsync()).Select(customer => customer.ExternalId));
    }

    [Fact]
    public async Task Sync_failing_on_a_page_returns_502_and_changes_nothing()
    {
        var id = Guid.NewGuid();
        ServeCustomers([Customer(id)]);
        await SynchronizeAsync();

        // Page 1 correcte (et annonçant 3 clients), page 2 en panne.
        factory.FlakyHandler.Respond(request => request.RequestUri!.Query.Contains("page=1&")
            ? FakeFlakyHandler.Json(new { page = 1, pageSize = 1, total = 3, items = new[] { Customer(Guid.NewGuid()) } })
            : FakeFlakyHandler.Failure());

        var response = await _client.PostAsync(Route, null);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        // Page 1, puis page 2 : 1 appel initial + 5 nouvelles tentatives.
        Assert.Equal(1 + 6, factory.FlakyHandler.Requests.Count);
        var error = await response.Content.ReadFromJsonAsync<ErrorResponse>();
        Assert.Contains("aucune donnée modifiée", error!.Message);
        Assert.Equal([id], (await LocalCustomersAsync()).Select(customer => customer.ExternalId));
    }

    [Fact]
    public async Task Sync_retries_network_failures_then_succeeds()
    {
        var id = Guid.NewGuid();
        var calls = 0;
        factory.FlakyHandler.Respond(_ => ++calls <= 2
            ? FakeFlakyHandler.NetworkFailure()
            : FakeFlakyHandler.Json(new { page = 1, pageSize = 500, total = 1, items = new[] { Customer(id) } }));

        await SynchronizeAsync();

        Assert.Equal(3, factory.FlakyHandler.Requests.Count);
    }

    [Fact]
    public async Task Sync_retries_429_too_many_requests()
    {
        var calls = 0;
        factory.FlakyHandler.Respond(_ => ++calls == 1
            ? FakeFlakyHandler.Failure(HttpStatusCode.TooManyRequests)
            : FakeFlakyHandler.Json(new { page = 1, pageSize = 500, total = 1, items = new[] { Customer(Guid.NewGuid()) } }));

        await SynchronizeAsync();

        Assert.Equal(2, factory.FlakyHandler.Requests.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task Sync_does_not_retry_client_errors(HttpStatusCode error)
    {
        // Une 4xx (hors 408/429) ne s'arrangera pas en réessayant : un seul appel.
        factory.FlakyHandler.Respond(_ => FakeFlakyHandler.Failure(error));

        var response = await _client.PostAsync(Route, null);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Single(factory.FlakyHandler.Requests);
    }

    [Fact]
    public async Task Sync_ignores_duplicate_ids_and_trims_values()
    {
        var id = Guid.NewGuid();
        ServeCustomers(
        [
            new { id, firstName = "  Jean ", lastName = " Dupont ", email = " jean.dupont@example.com ", city = " Rouen " },
            new { id, firstName = "Autre", lastName = "Client", email = "autre@example.com", city = "Caen" },
        ]);

        var report = await SynchronizeAsync();

        Assert.Equal((2, 1, 1), (report.Received, report.Created, report.Skipped));
        var customer = Assert.Single(await LocalCustomersAsync());
        Assert.Equal(("Jean", "Dupont", "jean.dupont@example.com", "Rouen"),
            (customer.FirstName, customer.LastName, customer.Email, customer.City));
    }

    [Fact]
    public async Task Two_simultaneous_syncs_never_fail_with_a_server_error()
    {
        var customers = Enumerable.Range(0, 50)
            .Select(index => Customer(Guid.NewGuid(), email: $"simultane{index}@example.com"))
            .ToList();
        ServeCustomers(customers);
        // flaky-api lente : la seconde synchronisation démarre pendant la première.
        factory.FlakyHandler.Delay = TimeSpan.FromMilliseconds(500);

        var responses = await Task.WhenAll(_client.PostAsync(Route, null), _client.PostAsync(Route, null));

        // L'une s'exécute, l'autre est refusée proprement (409) au lieu de
        // provoquer une violation d'index unique (500).
        Assert.Equal(
            [HttpStatusCode.OK, HttpStatusCode.Conflict],
            responses.Select(response => response.StatusCode).Order());
        var conflict = responses.Single(response => response.StatusCode == HttpStatusCode.Conflict);
        Assert.Contains("déjà en cours", (await conflict.Content.ReadFromJsonAsync<ErrorResponse>())!.Message);
        Assert.Equal(50, (await LocalCustomersAsync()).Count);
    }
}
