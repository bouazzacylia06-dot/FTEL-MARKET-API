namespace FtelMarket.Api.Infrastructure.Entities;

/// <summary>
/// Client importé depuis flaky-api, dont c'est la source de vérité.
/// </summary>
/// <remarks>
/// Distinct de <see cref="User"/> (le vendeur qui possède un catalogue) :
/// un client est un acheteur venant du système e-commerce externe.
/// </remarks>
public class Customer
{
    /// <summary>Clé interne, indépendante de l'API tierce.</summary>
    public int Id { get; set; }

    /// <summary>Identifiant du client dans flaky-api : sert à le retrouver d'une synchronisation à l'autre.</summary>
    public Guid ExternalId { get; set; }

    public required string FirstName { get; set; }

    public required string LastName { get; set; }

    public required string Email { get; set; }

    public required string City { get; set; }
}
