using System.Net;
using System.Net.Http.Json;
using FtelMarket.Api.Models;
using Microsoft.AspNetCore.Hosting;

namespace FtelMarket.Api.Tests;

/// <summary>
/// flaky-api trop lente : chaque tentative dépasse son délai maximal, la couche
/// de résilience abandonne, et la synchronisation répond proprement 502.
/// </summary>
[Collection(ApiCollection.Name)]
public class ResilienceTimeoutTests(FtelMarketApiFactory factory)
{
    [Fact]
    public async Task Sync_gives_up_with_502_when_every_attempt_times_out()
    {
        // Les réglages de résilience sont surchargeables par configuration :
        // délai par tentative réduit à 200 ms pour que le test reste rapide.
        await using var application = factory.WithWebHostBuilder(builder =>
            builder.UseSetting("FlakySettings:Resilience:AttemptTimeout:Timeout", "00:00:00.200"));
        factory.FlakyHandler.Respond(_ =>
            FakeFlakyHandler.Json(new { page = 1, pageSize = 500, total = 0, items = Array.Empty<object>() }));
        factory.FlakyHandler.Delay = TimeSpan.FromSeconds(1);

        var response = await application.CreateClient().PostAsync("/api/sync/customers", null);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        // 1 appel initial + 5 nouvelles tentatives, toutes interrompues.
        Assert.Equal(6, factory.FlakyHandler.Requests.Count);
        var error = await response.Content.ReadFromJsonAsync<ErrorResponse>();
        Assert.Contains("TimeoutRejectedException", error!.Message);
    }
}
