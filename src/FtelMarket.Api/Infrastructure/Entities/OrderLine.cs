namespace FtelMarket.Api.Infrastructure.Entities;

/// <summary>Ligne d'une <see cref="Order"/> : un produit, une quantité, un prix.</summary>
/// <remarks>
/// La référence et le prix unitaire sont recopiés au moment de la commande :
/// une facture ne doit pas changer si le prix du produit change ensuite, ni
/// disparaître si le produit est retiré du catalogue.
/// </remarks>
public class OrderLine
{
    /// <summary>
    /// Clé technique. Pas de clé (commande, produit) : flaky-api renvoie des
    /// commandes contenant deux lignes pour le même produit.
    /// </summary>
    public int Id { get; set; }

    public int OrderId { get; set; }

    public virtual Order Order { get; set; } = null!;

    /// <summary>Produit du catalogue ; <c>null</c> s'il a été supprimé depuis.</summary>
    public int? ProductId { get; set; }

    public virtual Product? Product { get; set; }

    public required string ProductReference { get; set; }

    public int Quantity { get; set; }

    public decimal UnitPrice { get; set; }
}
