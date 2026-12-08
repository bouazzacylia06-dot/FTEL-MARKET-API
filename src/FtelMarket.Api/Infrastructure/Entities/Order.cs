namespace FtelMarket.Api.Infrastructure.Entities;

/// <summary>Commande passée par un <see cref="Customer"/>, importée depuis flaky-api.</summary>
public class Order
{
    public int Id { get; set; }

    /// <summary>Identifiant de la commande dans flaky-api.</summary>
    public Guid ExternalId { get; set; }

    /// <summary>Numéro lisible de la commande (ex. « CMD-000001 »).</summary>
    public required string OrderNumber { get; set; }

    public int CustomerId { get; set; }

    public virtual Customer Customer { get; set; } = null!;

    /// <summary>Instant de la commande, en UTC.</summary>
    public DateTime CreatedAt { get; set; }

    public OrderStatus Status { get; set; }

    /// <summary>Montant total, tel que facturé par flaky-api.</summary>
    public decimal Total { get; set; }

    public virtual ICollection<OrderLine> Lines { get; set; } = [];
}
