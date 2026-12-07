namespace FtelMarket.Api.Infrastructure.Flaky.Contracts;

/// <summary>
/// Client tel que renvoyé par <c>GET /api/customers</c> de flaky-api.
/// </summary>
/// <remarks>
/// Les champs texte sont nullables même si le contrat les annonce obligatoires :
/// on ne fait pas confiance à une API tierce. Un client incomplet est écarté
/// (et journalisé) par la synchronisation, au lieu de faire échouer toute la page.
/// </remarks>
public sealed record FlakyCustomer(Guid Id, string? FirstName, string? LastName, string? Email, string? City);
