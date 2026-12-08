namespace FtelMarket.Api.Infrastructure.Entities;

/// <summary>Avis laissé par un client sur un produit.</summary>
public class Review
{
    public int Id { get; set; }

    /// <summary>Note de 1 à 5 (contrainte CHECK en base).</summary>
    public int Rating { get; set; }

    public required string Comment { get; set; }

    /// <summary>Instant de l'avis, en UTC.</summary>
    public DateTime CreatedAt { get; set; }

    public int ProductId { get; set; }

    public virtual Product Product { get; set; } = null!;
}
