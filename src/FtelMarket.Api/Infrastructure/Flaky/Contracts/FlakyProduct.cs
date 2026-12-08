namespace FtelMarket.Api.Infrastructure.Flaky.Contracts;

/// <summary>
/// Produit tel que renvoyé par <c>GET /api/products</c> de flaky-api.
/// </summary>
/// <remarks>
/// Tout est nullable : un produit incomplet est écarté par la synchronisation
/// au lieu de faire échouer toute la page. Le prix est lu directement en
/// <see cref="decimal"/> depuis le texte JSON, sans passer par un double.
/// </remarks>
public sealed record FlakyProduct(Guid Id, string? Reference, string? Name, string? Category, decimal? Price, int? Stock);
