using System.Net;
using FtelMarket.Api.Infrastructure.Flaky;
using Microsoft.Extensions.Logging.Abstractions;

namespace FtelMarket.Api.Tests;

/// <summary>
/// Tests unitaires de <see cref="FlakyService"/> seul : sans base de données et
/// sans couche de résilience, pour isoler la lecture HTTP/JSON et la pagination.
/// </summary>
public class FlakyServiceTests
{
    private readonly FakeFlakyHandler _handler = new();

    private FlakyService CreateService() =>
        new(new HttpClient(_handler) { BaseAddress = new Uri("http://flaky.test/") }, NullLogger<FlakyService>.Instance);

    private static object Customer(int index) =>
        new { id = Guid.NewGuid(), firstName = "Jean", lastName = "Dupont", email = $"c{index}@example.com", city = "Rouen" };

    [Fact]
    public async Task Requests_the_maximum_page_size_on_a_path_relative_to_the_base_address()
    {
        _handler.Respond(_ => FakeFlakyHandler.Json(new { page = 1, pageSize = 500, total = 0, items = Array.Empty<object>() }));

        await CreateService().GetAllCustomersAsync(CancellationToken.None);

        Assert.Equal("http://flaky.test/api/customers?page=1&pageSize=500", Assert.Single(_handler.Requests).ToString());
    }

    [Fact]
    public async Task Paginates_with_the_page_size_returned_by_the_api_not_the_one_requested()
    {
        // flaky-api ramène silencieusement une taille hors bornes à 50 : il faut
        // continuer à paginer avec la taille réellement appliquée.
        var all = Enumerable.Range(0, 120).Select(Customer).ToList();
        _handler.Respond(request =>
        {
            var page = int.Parse(System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query)["page"]!);
            return FakeFlakyHandler.Json(new { page, pageSize = 50, total = all.Count, items = all.Skip((page - 1) * 50).Take(50) });
        });

        var customers = await CreateService().GetAllCustomersAsync(CancellationToken.None);

        Assert.Equal(120, customers.Count);
        Assert.Equal(3, _handler.Requests.Count);
    }

    [Fact]
    public async Task Stops_on_an_empty_page_even_if_total_is_inconsistent()
    {
        // total annonce 1 000 éléments mais la page 2 est vide : pas de boucle infinie.
        _handler.Respond(request => FakeFlakyHandler.Json(request.RequestUri!.Query.Contains("page=1&")
            ? new { page = 1, pageSize = 500, total = 1000, items = new[] { Customer(0) } }
            : new { page = 2, pageSize = 500, total = 1000, items = Array.Empty<object>() }));

        var customers = await CreateService().GetAllCustomersAsync(CancellationToken.None);

        Assert.Single(customers);
        Assert.Equal(2, _handler.Requests.Count);
    }

    [Fact]
    public async Task Http_error_becomes_a_FlakyApiException_with_status_and_body()
    {
        _handler.Respond(_ => FakeFlakyHandler.Failure(HttpStatusCode.GatewayTimeout));

        var exception = await Assert.ThrowsAsync<FlakyApiException>(
            () => CreateService().GetAllCustomersAsync(CancellationToken.None));

        Assert.Equal(HttpStatusCode.GatewayTimeout, exception.StatusCode);
        Assert.Contains("504", exception.Message);
        Assert.Contains("temporairement indisponible", exception.Message);
    }

    [Fact]
    public async Task Network_failure_becomes_a_FlakyApiException_without_status()
    {
        _handler.Respond(_ => FakeFlakyHandler.NetworkFailure());

        var exception = await Assert.ThrowsAsync<FlakyApiException>(
            () => CreateService().GetAllCustomersAsync(CancellationToken.None));

        Assert.Null(exception.StatusCode);
        Assert.IsType<HttpRequestException>(exception.InnerException);
    }

    [Theory]
    [InlineData("{ pas du json")]
    [InlineData("{\"page\":1,\"pageSize\":500,\"total\":1,\"items\":[{\"id\":\"pas-un-guid\"}]}")]
    public async Task Unreadable_json_becomes_a_FlakyApiException(string body)
    {
        _handler.Respond(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        });

        var exception = await Assert.ThrowsAsync<FlakyApiException>(
            () => CreateService().GetAllCustomersAsync(CancellationToken.None));

        Assert.Contains("JSON illisible", exception.Message);
    }

    [Fact]
    public async Task Null_body_becomes_a_FlakyApiException()
    {
        _handler.Respond(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("null", System.Text.Encoding.UTF8, "application/json"),
        });

        var exception = await Assert.ThrowsAsync<FlakyApiException>(
            () => CreateService().GetAllCustomersAsync(CancellationToken.None));

        Assert.Contains("corps vide", exception.Message);
    }

    [Fact]
    public async Task Reads_prices_as_exact_decimals()
    {
        _handler.Respond(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """{"page":1,"pageSize":500,"total":1,"items":[{"id":"646f7270-6375-2d44-b000-000000000000","reference":"PRD-00001","name":"Tapis","category":"Jardin","price":0.1,"stock":1}]}""",
                System.Text.Encoding.UTF8,
                "application/json"),
        });

        var product = Assert.Single(await CreateService().GetAllProductsAsync(CancellationToken.None));

        // 0.1 n'est pas représentable exactement en double : lu en decimal, il l'est.
        Assert.Equal(0.1m, product.Price);
    }

    [Fact]
    public async Task Health_probe_reports_availability()
    {
        _handler.Respond(_ => FakeFlakyHandler.Json(new { status = "ok" }));
        Assert.True(await CreateService().IsAvailableAsync(CancellationToken.None));

        _handler.Respond(_ => FakeFlakyHandler.Failure());
        Assert.False(await CreateService().IsAvailableAsync(CancellationToken.None));
    }
}
