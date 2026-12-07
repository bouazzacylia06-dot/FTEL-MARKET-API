using System.Net;

namespace FtelMarket.Api.Infrastructure.Flaky;

/// <summary>
/// Échec d'un appel à flaky-api : code d'erreur HTTP, réseau ou réponse illisible.
/// </summary>
/// <remarks>
/// <see cref="FlakyService"/> traduit toutes les erreurs techniques en cette seule
/// exception : l'appelant n'a pas à connaître les détails de HttpClient ou du JSON.
/// </remarks>
public sealed class FlakyApiException(string message, HttpStatusCode? statusCode = null, Exception? innerException = null)
    : Exception(message, innerException)
{
    /// <summary>Code HTTP renvoyé par flaky-api, ou <c>null</c> si aucune réponse n'a été reçue.</summary>
    public HttpStatusCode? StatusCode { get; } = statusCode;
}
