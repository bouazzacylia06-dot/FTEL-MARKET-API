using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;

namespace FtelMarket.Api.Tests;

/// <summary>
/// Remplace le réseau sous le HttpClient de FlakyService : chaque test décide
/// de ce que « flaky-api » répond, y compris les pannes, de façon déterministe.
/// </summary>
public sealed class FakeFlakyHandler : HttpMessageHandler
{
    private Func<HttpRequestMessage, HttpResponseMessage> _responder =
        _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);

    private readonly ConcurrentQueue<Uri> _requests = new();

    /// <summary>Requêtes reçues, dans l'ordre, pour vérifier la pagination et les nouvelles tentatives.</summary>
    public IReadOnlyList<Uri> Requests => [.. _requests];

    /// <summary>Délai avant chaque réponse, pour simuler une API lente.</summary>
    public TimeSpan Delay { get; set; }

    /// <summary>Définit les réponses de flaky-api et remet à zéro l'historique et le délai.</summary>
    public void Respond(Func<HttpRequestMessage, HttpResponseMessage> responder)
    {
        _requests.Clear();
        Delay = TimeSpan.Zero;
        _responder = responder;
    }

    public static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = JsonContent.Create(body) };

    /// <summary>Corps d'erreur identique à celui de flaky-api en cas de panne simulée.</summary>
    public static HttpResponseMessage Failure(HttpStatusCode status = HttpStatusCode.ServiceUnavailable) =>
        Json(new { error = "Le service distant est temporairement indisponible.", code = (int)status, flaky = true }, status);

    /// <summary>Coupure réseau : aucune réponse HTTP n'est reçue.</summary>
    public static HttpResponseMessage NetworkFailure() =>
        throw new HttpRequestException("Connexion refusée (simulée).");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        _requests.Enqueue(request.RequestUri!);

        if (Delay > TimeSpan.Zero)
        {
            await Task.Delay(Delay, cancellationToken);
        }

        return _responder(request);
    }
}
