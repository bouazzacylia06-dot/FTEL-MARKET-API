using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace FtelMarket.Api.Tests;

/// <summary>
/// Démarrage avec la configuration réelle de développement, sans les réglages
/// propres aux tests (en particulier sans section "FlakySettings:Resilience").
/// </summary>
[Collection(ApiCollection.Name)]
public class StartupTests
{
    [Fact]
    public async Task App_starts_without_the_optional_resilience_section()
    {
        await using var application = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:FtelMarket", FtelMarketApiFactory.ConnectionString);
            builder.UseSetting("Logs:Directory", Path.Combine(Path.GetTempPath(), "ftelmarket-tests-logs"));
        });

        var response = await application.CreateClient().GetAsync("/api/categories");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
