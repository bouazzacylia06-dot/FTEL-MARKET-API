namespace FtelMarket.Api.Infrastructure.Flaky.Contracts;

/// <summary>
/// Réponse paginée de flaky-api (<c>PagedResponseOf…</c> dans son contrat OpenAPI).
/// </summary>
/// <param name="PageSize">
/// Taille réellement appliquée : flaky-api ramène silencieusement une valeur hors
/// bornes (ex. 501) à 50, c'est donc elle qu'on utilise pour paginer.
/// </param>
public sealed record FlakyPage<T>(int Page, int PageSize, int Total, IReadOnlyList<T> Items);
