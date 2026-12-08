using FtelMarket.Api.Infrastructure.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FtelMarket.Api.Infrastructure.Configurations;

public class SellerConfiguration : IEntityTypeConfiguration<Seller>
{
    public const int CompanyNameMaxLength = 200;
    public const int CountryMaxLength = 100;

    public void Configure(EntityTypeBuilder<Seller> builder)
    {
        builder.HasKey(seller => seller.Id);

        builder.Property(seller => seller.CompanyName)
            .IsRequired()
            .HasMaxLength(CompanyNameMaxLength);

        builder.Property(seller => seller.Country)
            .IsRequired()
            .HasMaxLength(CountryMaxLength);

        // Seller (1) ──< (N) Product. Le vendeur est facultatif (SellerId int?) :
        // supprimer un vendeur laisse ses produits au catalogue, sans vendeur.
        builder.HasMany(seller => seller.Products)
            .WithOne(product => product.Seller)
            .HasForeignKey(product => product.SellerId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
