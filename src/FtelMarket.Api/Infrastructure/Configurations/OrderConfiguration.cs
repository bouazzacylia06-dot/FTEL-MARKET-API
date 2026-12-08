using FtelMarket.Api.Infrastructure.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FtelMarket.Api.Infrastructure.Configurations;

public class OrderConfiguration : IEntityTypeConfiguration<Order>
{
    public const int OrderNumberMaxLength = 30;
    public const int StatusMaxLength = 20;
    /// <summary>Plus grand total stockable en <c>numeric(12,2)</c>.</summary>
    public const decimal TotalMaxValue = 9_999_999_999.99m;

    public void Configure(EntityTypeBuilder<Order> builder)
    {
        builder.HasKey(order => order.Id);

        builder.HasIndex(order => order.ExternalId).IsUnique();

        builder.Property(order => order.OrderNumber).IsRequired().HasMaxLength(OrderNumberMaxLength);
        builder.HasIndex(order => order.OrderNumber);

        builder.Property(order => order.CreatedAt).HasColumnType("timestamp with time zone");

        builder.Property(order => order.Status)
            .HasConversion<string>()
            .HasMaxLength(StatusMaxLength);

        // Total d'une commande : jusqu'à 12 chiffres, au centime.
        builder.Property(order => order.Total).HasPrecision(12, 2);

        // Un client disparu de flaky-api emporte ses commandes : c'est la source de vérité.
        builder.HasOne(order => order.Customer)
            .WithMany()
            .HasForeignKey(order => order.CustomerId)
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(order => order.Lines)
            .WithOne(line => line.Order)
            .HasForeignKey(line => line.OrderId)
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);

        builder.ToTable(table => table.HasCheckConstraint("ck_orders_total_not_negative", "total >= 0"));
    }
}
