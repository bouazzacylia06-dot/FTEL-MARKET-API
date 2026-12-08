using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;

namespace FtelMarket.Api.Tests;

/// <summary>Le laboratoire répond en développement et n'existe pas ailleurs.</summary>
[Collection(ApiCollection.Name)]
public class LabApiTests(FtelMarketApiFactory factory)
{
    [Fact]
    public async Task Lab_measures_an_experiment_in_development()
    {
        var response = await factory.CreateClient().GetAsync("/api/lab/pagination");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(json.RootElement.GetProperty("sameIds").GetBoolean());
        Assert.Equal(1, json.RootElement.GetProperty("inDatabase").GetProperty("measure").GetProperty("sqlQueryCount").GetInt32());
    }

    [Fact]
    public async Task Untranslatable_queries_are_reported_not_crashing()
    {
        var response = await factory.CreateClient().GetAsync("/api/lab/filtering/untranslatable");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(json.RootElement.GetProperty("method").GetProperty("succeeded").GetBoolean());
        Assert.False(json.RootElement.GetProperty("computedProperty").GetProperty("succeeded").GetBoolean());
        Assert.True(json.RootElement.GetProperty("expression").GetProperty("succeeded").GetBoolean());
    }

    [Fact]
    public async Task Lab_does_not_exist_outside_development()
    {
        await using var production = factory.WithWebHostBuilder(builder => builder
            .UseEnvironment("Production")
            // appsettings.Development.json n'est pas lu en production.
            .UseSetting("FlakySettings:BaseAddress", "http://localhost:8080/"));

        // Route inoffensive : si le filtre échouait, rien ne serait modifié.
        var response = await production.CreateClient().GetAsync("/api/lab/counts");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
