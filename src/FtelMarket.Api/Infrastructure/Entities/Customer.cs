namespace FtelMarket.Api.Infrastructure.Entities;

/// <summary>
/// Client importé depuis flaky-api, dont c'est la source de vérité.
/// </summary>
/// <remarks>
/// Distinct de <see cref="Seller"/> (le vendeur qui publie des produits) :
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

    /// <summary>
    /// « Prénom Nom », calculé par PostgreSQL (colonne générée) : toujours à
    /// jour, filtrable et triable en SQL. En lecture seule côté C#.
    /// </summary>
    public string FullName { get; private set; } = string.Empty;

    public virtual ICollection<Order> Orders { get; set; } = [];
}
