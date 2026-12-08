namespace FtelMarket.Api.Infrastructure.Entities;

/// <summary>Vendeur de la place de marché : il publie des produits.</summary>
/// <remarks>
/// Remplace l'entité <c>User</c> des TP 1 et 2, qui jouait déjà ce rôle de
/// propriétaire du catalogue (la migration <c>AddPerformanceModel</c> renomme la
/// table <c>users</c> en <c>sellers</c> sans perdre les données).
/// </remarks>
public class Seller
{
    public int Id { get; set; }

    /// <summary>Raison sociale. Non unique : deux sociétés peuvent porter le même nom.</summary>
    public required string CompanyName { get; set; }

    public required string Country { get; set; }

    /// <summary>
    /// <c>virtual</c> : le proxy de lazy loading la redéfinit pour charger les
    /// produits au premier accès (voir la partie 7 du TP 3).
    /// </summary>
    public virtual ICollection<Product> Products { get; set; } = [];
}
