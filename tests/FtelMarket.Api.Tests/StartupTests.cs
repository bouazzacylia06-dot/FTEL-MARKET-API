using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Options;

namespace FtelMarket.Api.Tests;

/// <summary>
/// Démarrage avec la configuration réelle de développement, sans les réglages
/// propres aux tests (en particulier sans section "FlakySettings:Resilience").
/// </summary>
[Collection(ApiCollection.Name)]
public class StartupTests
{
    private static WebApplicationFactory<Program> CreateApplication(params (string Key, string Value)[] settings) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:FtelMarket", FtelMarketApiFactory.ConnectionString);
            builder.UseSetting("Logs:Directory", Path.Combine(Path.GetTempPath(), "ftelmarket-tests-logs"));
            // Le jeu de données du laboratoire (activé en développement) viderait
            // la base de tests : il est coupé ici aussi.
            builder.UseSetting("PerformanceLab:SeedOnStartup", "false");
            builder.UseSetting("PerformanceLab:LogSqlToConsole", "false");
            foreach (var (key, value) in settings)
            {
                builder.UseSetting(key, value);
            }
        });

    [Fact]
    public async Task App_starts_without_the_optional_resilience_section()
    {
        await using var application = CreateApplication();

        var response = await application.CreateClient().GetAsync("/api/categories");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("", "The BaseAddress field is required.")]
    [InlineData("   ", "The BaseAddress field is required.")]
    [InlineData("pas-une-url", "not a valid fully-qualified http, https, or ftp URL")]
    public async Task App_refuses_to_start_with_an_invalid_flaky_base_address(string baseAddress, string expectedError)
    {
        await using var application = CreateApplication(("FlakySettings:BaseAddress", baseAddress));

        var exception = Record.Exception(() => application.CreateClient());

        // ValidateOnStart : l'erreur survient au démarrage, pas au premier appel.
        var validation = FindInnerException<OptionsValidationException>(exception);
        Assert.NotNull(validation);
        Assert.Contains(expectedError, validation.Message);
    }

    private static T? FindInnerException<T>(Exception? exception) where T : Exception
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is T match)
            {
                return match;
            }

            if (current is AggregateException aggregate)
            {
                return aggregate.InnerExceptions.Select(FindInnerException<T>).FirstOrDefault(found => found is not null);
            }
        }

        return null;
    }
}
