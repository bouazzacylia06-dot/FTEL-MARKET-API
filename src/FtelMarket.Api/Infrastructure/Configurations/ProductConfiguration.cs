using FtelMarket.Api.Infrastructure.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FtelMarket.Api.Infrastructure.Configurations;

public class ProductConfiguration : IEntityTypeConfiguration<Product>
{
    public const int NameMaxLength = 200;
    public const int DescriptionMaxLength = 1000;
    public const int ReferenceMaxLength = 50;
    /// <summary>Plus grand prix stockable en <c>numeric(10,2)</c>.</summary>
    public const decimal PriceMaxValue = 99_999_999.99m;

    public void Configure(EntityTypeBuilder<Product> builder)
    {
        builder.HasKey(product => product.Id);

        builder.Property(product => product.Name)
            .IsRequired()
            .HasMaxLength(NameMaxLength);

        builder.Property(product => product.Description)
            .HasMaxLength(DescriptionMaxLength);

        // numeric(10,2) : montant exact, au centime, jusqu'à 99 999 999,99.
        builder.Property(product => product.Price)
            .HasPrecision(10, 2);

        builder.Property(product => product.CreatedAt)
            .HasColumnType("timestamp with time zone");

        builder.Property(product => product.Reference)
            .HasMaxLength(ReferenceMaxLength);

        // Unique : un produit de flaky-api n'est importé qu'une fois. PostgreSQL
        // autorise plusieurs NULL dans un index unique : les produits locaux
        // (sans ExternalId) ne sont donc pas concernés.
        builder.HasIndex(product => product.ExternalId).IsUnique();

        // Filet de sécurité en base : la validation de l'API ne doit pas être
        // la seule barrière contre un prix nul ou un stock négatif.
        builder.ToTable(table =>
        {
            table.HasCheckConstraint("ck_products_price_positive", "price > 0");
            table.HasCheckConstraint("ck_products_stock_not_negative", "stock >= 0");
        });
    }
}
