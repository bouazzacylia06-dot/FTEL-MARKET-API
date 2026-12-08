namespace FtelMarket.Api.Infrastructure.Entities;

/// <summary>Produit publié par un vendeur dans le catalogue.</summary>
/// <remarks>
/// Les propriétés de navigation sont <c>virtual</c> : c'est ce qui permet au
/// proxy de lazy loading de les redéfinir (partie 7 du TP 3).
/// </remarks>
public class Product
{
    public int Id { get; set; }

    public required string Name { get; set; }

    /// <summary>Facultative.</summary>
    public string? Description { get; set; }

    /// <summary>
    /// <see cref="decimal"/> et non <see cref="double"/>/<see cref="float"/> :
    /// les flottants binaires ne représentent pas exactement 0,10 ou 19,90,
    /// ce qui produit des erreurs d'arrondi inacceptables sur de l'argent.
    /// </summary>
    public decimal Price { get; set; }

    public int Stock { get; set; }

    /// <summary>
    /// Instant de création, toujours en UTC (<c>timestamp with time zone</c>).
    /// La conversion vers le fuseau de l'utilisateur est faite à l'affichage.
    /// </summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>Un produit est rangé dans une, et une seule, catégorie.</summary>
    public int CategoryId { get; set; }

    public virtual Category Category { get; set; } = null!;

    /// <summary>Vendeur qui publie le produit ; facultatif.</summary>
    public int? SellerId { get; set; }

    public virtual Seller? Seller { get; set; }

    public virtual ICollection<Review> Reviews { get; set; } = [];

    /// <summary>Lignes de commande qui ont vendu ce produit.</summary>
    public virtual ICollection<OrderLine> OrderLines { get; set; } = [];

    /// <summary>
    /// Identifiant du produit dans flaky-api ; <c>null</c> pour un produit créé
    /// dans la marketplace, que la synchronisation ne touche jamais.
    /// </summary>
    public Guid? ExternalId { get; set; }

    /// <summary>Référence commerciale (ex. « PRD-00001 »).</summary>
    public string? Reference { get; set; }

    /// <summary>
    /// Expérience de la partie 6.4 du TP 3 : propriété calculée en C#, sans
    /// setter, donc ignorée par EF Core (aucune colonne). Elle est utilisable
    /// sur un produit déjà chargé, mais pas dans une requête LINQ to Entities :
    /// EF Core ne peut pas la traduire en SQL.
    /// </summary>
    public bool EstEnPromo => Stock < 10;
}
