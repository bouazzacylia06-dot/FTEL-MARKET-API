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

    /// <summary>Requêtes reçues, dans l'ordre, pour vérifier la pagination.</summary>
    public List<Uri> Requests { get; } = [];

    public void Respond(Func<HttpRequestMessage, HttpResponseMessage> responder)
    {
        Requests.Clear();
        _responder = responder;
    }

    public static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = JsonContent.Create(body) };

    /// <summary>Corps d'erreur identique à celui de flaky-api en cas de panne simulée.</summary>
    public static HttpResponseMessage Failure(HttpStatusCode status = HttpStatusCode.ServiceUnavailable) =>
        Json(new { error = "Le service distant est temporairement indisponible.", code = (int)status, flaky = true }, status);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request.RequestUri!);
        return Task.FromResult(_responder(request));
    }
}
