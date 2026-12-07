namespace FtelMarket.Api.Infrastructure.Flaky;

/// <summary>
/// Client de l'API tierce « flaky-api ».
/// </summary>
/// <remarks>
/// Client HTTP « typé » : le <see cref="HttpClient"/> reçu est fourni par
/// <c>IHttpClientFactory</c>, déjà configuré avec l'adresse de base
/// (voir <c>AddHttpClient&lt;FlakyService&gt;</c> dans Program.cs).
/// </remarks>
public class FlakyService(HttpClient client)
{
    /// <summary>
    /// Interroge la sonde de vie de l'API tierce (<c>GET /health</c>).
    /// </summary>
    /// <returns><c>true</c> si l'API répond avec un code de succès.</returns>
    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken)
    {
        // Chemin relatif sans « / » initial : il est combiné à BaseAddress.
        using var response = await client.GetAsync("health", cancellationToken);

        return response.IsSuccessStatusCode;
    }
}
