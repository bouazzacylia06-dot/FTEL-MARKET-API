using FtelMarket.Api.Infrastructure.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FtelMarket.Api.Infrastructure.Configurations;

public class ReviewConfiguration : IEntityTypeConfiguration<Review>
{
    public const int CommentMaxLength = 2000;

    public void Configure(EntityTypeBuilder<Review> builder)
    {
        builder.HasKey(review => review.Id);

        builder.Property(review => review.Comment)
            .IsRequired()
            .HasMaxLength(CommentMaxLength);

        builder.Property(review => review.CreatedAt)
            .HasColumnType("timestamp with time zone");

        // Product (1) ──< (N) Review. Un avis n'a pas de sens sans son produit.
        builder.HasOne(review => review.Product)
            .WithMany(product => product.Reviews)
            .HasForeignKey(review => review.ProductId)
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);

        // Remplace l'index créé par convention sur la clé étrangère : la note est
        // incluse dans l'index (index couvrant), donc la note moyenne et le
        // nombre d'avis se calculent sans lire la table (« index-only scan »).
        builder.HasIndex(review => review.ProductId)
            .IncludeProperties(review => review.Rating);

        builder.ToTable(table => table.HasCheckConstraint("ck_reviews_rating_range", "rating BETWEEN 1 AND 5"));
    }
}
