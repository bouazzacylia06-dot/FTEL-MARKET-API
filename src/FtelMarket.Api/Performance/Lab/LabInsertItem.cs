using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FtelMarket.Api.Performance.Lab;

/// <summary>
/// Entité simple, dédiée à la comparaison des stratégies d'insertion (partie 5
/// du TP 3) : sa table peut être vidée sans toucher aux données métier.
/// </summary>
public class LabInsertItem
{
    public int Id { get; set; }

    public required string Label { get; set; }

    public decimal Value { get; set; }

    public DateTime CreatedAt { get; set; }
}

public class LabInsertItemConfiguration : IEntityTypeConfiguration<LabInsertItem>
{
    public void Configure(EntityTypeBuilder<LabInsertItem> builder)
    {
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Label).IsRequired().HasMaxLength(100);
        builder.Property(item => item.Value).HasPrecision(10, 2);
        builder.Property(item => item.CreatedAt).HasColumnType("timestamp with time zone");
    }
}
