using FtelMarket.Api.Infrastructure.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FtelMarket.Api.Infrastructure.Configurations;

public class CustomerConfiguration : IEntityTypeConfiguration<Customer>
{
    public const int NameMaxLength = 100;
    /// <summary>Longueur maximale d'une adresse e-mail (RFC 5321).</summary>
    public const int EmailMaxLength = 254;
    public const int CityMaxLength = 100;

    public void Configure(EntityTypeBuilder<Customer> builder)
    {
        builder.HasKey(customer => customer.Id);

        // Un client de flaky-api ne peut exister qu'une fois : c'est aussi la
        // garantie qu'une synchronisation relancée ne crée pas de doublons.
        builder.HasIndex(customer => customer.ExternalId).IsUnique();

        builder.Property(customer => customer.FirstName).IsRequired().HasMaxLength(NameMaxLength);
        builder.Property(customer => customer.LastName).IsRequired().HasMaxLength(NameMaxLength);
        builder.Property(customer => customer.Email).IsRequired().HasMaxLength(EmailMaxLength);
        builder.Property(customer => customer.City).IsRequired().HasMaxLength(CityMaxLength);

        // Colonne générée PostgreSQL (GENERATED ALWAYS AS ... STORED) : la base
        // la recalcule à chaque écriture, EF Core ne l'envoie jamais.
        builder.Property(customer => customer.FullName)
            .HasMaxLength(2 * NameMaxLength + 1)
            .HasComputedColumnSql("first_name || ' ' || last_name", stored: true);

        // Customer (1) ──< (N) Order : un client disparu de flaky-api emporte ses
        // commandes, puisque flaky-api est la source de vérité.
        builder.HasMany(customer => customer.Orders)
            .WithOne(order => order.Customer)
            .HasForeignKey(order => order.CustomerId)
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);
    }
}
