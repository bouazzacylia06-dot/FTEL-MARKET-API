using FtelMarket.Api.Infrastructure.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FtelMarket.Api.Infrastructure.Configurations;

public class OrderLineConfiguration : IEntityTypeConfiguration<OrderLine>
{
    public void Configure(EntityTypeBuilder<OrderLine> builder)
    {
        builder.HasKey(line => line.Id);

        builder.Property(line => line.ProductReference)
            .IsRequired()
            .HasMaxLength(ProductConfiguration.ReferenceMaxLength);

        builder.Property(line => line.UnitPrice).HasPrecision(10, 2);

        // Supprimer un produit du catalogue ne supprime pas l'historique des
        // ventes : la ligne garde sa référence et son prix, et perd juste le lien.
        // Product (1) ──< (N) OrderLine.
        builder.HasOne(line => line.Product)
            .WithMany(product => product.OrderLines)
            .HasForeignKey(line => line.ProductId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.SetNull);

        // Index couvrant : la quantité vendue d'un produit se calcule depuis l'index seul.
        builder.HasIndex(line => line.ProductId)
            .IncludeProperties(line => line.Quantity);

        builder.ToTable(table =>
        {
            table.HasCheckConstraint("ck_order_lines_quantity_positive", "quantity > 0");
            table.HasCheckConstraint("ck_order_lines_unit_price_not_negative", "unit_price >= 0");
        });
    }
}
