using System.Net.Http.Json;
using System.Text.Json;
using FtelMarket.Api.Infrastructure.Flaky.Contracts;
using Polly;

namespace FtelMarket.Api.Infrastructure.Flaky;

/// <summary>
/// Client de l'API tierce « flaky-api ».
/// </summary>
/// <remarks>
/// Client HTTP « typé » : le <see cref="HttpClient"/> reçu est fourni par
/// <c>IHttpClientFactory</c>, déjà configuré avec l'adresse de base
/// (voir <c>AddHttpClient&lt;FlakyService&gt;</c> dans Program.cs).
/// Les nouvelles tentatives sont faites en amont par la couche de résilience :
/// une erreur qui arrive jusqu'ici est donc une erreur définitive.
/// </remarks>
public class FlakyService(HttpClient client, ILogger<FlakyService> logger)
{
    /// <summary>Taille de page maximale acceptée par flaky-api : moins d'appels, donc moins d'échecs possibles.</summary>
    public const int MaxPageSize = 500;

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

    /// <summary>Récupère la totalité des clients, toutes pages confondues.</summary>
    /// <exception cref="FlakyApiException">Une des pages n'a pas pu être lue.</exception>
    public Task<IReadOnlyList<FlakyCustomer>> GetAllCustomersAsync(CancellationToken cancellationToken) =>
        GetAllPagesAsync<FlakyCustomer>("api/customers", cancellationToken);

    /// <summary>Récupère la totalité des produits, toutes pages confondues.</summary>
    /// <exception cref="FlakyApiException">Une des pages n'a pas pu être lue.</exception>
    public Task<IReadOnlyList<FlakyProduct>> GetAllProductsAsync(CancellationToken cancellationToken) =>
        GetAllPagesAsync<FlakyProduct>("api/products", cancellationToken);

    /// <summary>Récupère la totalité des commandes, toutes pages confondues.</summary>
    /// <exception cref="FlakyApiException">Une des pages n'a pas pu être lue.</exception>
    public Task<IReadOnlyList<FlakyOrder>> GetAllOrdersAsync(CancellationToken cancellationToken) =>
        GetAllPagesAsync<FlakyOrder>("api/orders", cancellationToken);

    /// <summary>
    /// Parcourt toutes les pages d'une ressource. Tout ou rien : si une seule page
    /// échoue, une exception est levée et aucune donnée partielle n'est renvoyée.
    /// </summary>
    private async Task<IReadOnlyList<T>> GetAllPagesAsync<T>(string path, CancellationToken cancellationToken)
    {
        var items = new List<T>();

        for (var page = 1; ; page++)
        {
            var result = await GetPageAsync<T>($"{path}?page={page}&pageSize={MaxPageSize}", cancellationToken);
            items.AddRange(result.Items);

            logger.LogDebug(
                "flaky-api {Path} : page {Page} lue ({Count} éléments, {Loaded}/{Total})",
                path, page, result.Items.Count, items.Count, result.Total);

            // On s'appuie sur la taille de page renvoyée (et non demandée) ; la page
            // vide protège d'une boucle infinie si « total » était incohérent.
            if (result.Items.Count == 0 || page * result.PageSize >= result.Total)
            {
                return items;
            }
        }
    }

    private async Task<FlakyPage<T>> GetPageAsync<T>(string requestUri, CancellationToken cancellationToken)
    {
        try
        {
            // ResponseHeadersRead : le corps est désérialisé au fil du flux réseau,
            // sans être d'abord copié en entier dans une chaîne en mémoire.
            using var response = await client.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                logger.LogWarning(
                    "flaky-api a répondu {StatusCode} sur {RequestUri} : {ResponseBody}",
                    (int)response.StatusCode, requestUri, body);

                throw new FlakyApiException(
                    $"flaky-api a répondu {(int)response.StatusCode} sur « {requestUri} » : {body}",
                    response.StatusCode);
            }

            return await response.Content.ReadFromJsonAsync<FlakyPage<T>>(cancellationToken)
                ?? throw new FlakyApiException($"flaky-api a renvoyé un corps vide sur « {requestUri} ».");
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(exception, "flaky-api injoignable sur {RequestUri}", requestUri);
            throw new FlakyApiException(
                $"flaky-api est injoignable sur « {requestUri} » : {exception.Message}", exception.StatusCode, exception);
        }
        catch (ExecutionRejectedException exception)
        {
            // Levée par la couche de résilience : disjoncteur ouvert ou délai dépassé.
            logger.LogWarning(exception, "Appel à flaky-api refusé par la résilience sur {RequestUri}", requestUri);
            throw new FlakyApiException(
                $"Appel à flaky-api abandonné sur « {requestUri} » ({exception.GetType().Name}) : {exception.Message}", null, exception);
        }
        catch (JsonException exception)
        {
            logger.LogWarning(exception, "flaky-api a renvoyé un JSON illisible sur {RequestUri}", requestUri);
            throw new FlakyApiException(
                $"flaky-api a renvoyé un JSON illisible sur « {requestUri} » : {exception.Message}", null, exception);
        }
    }
}
