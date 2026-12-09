using FtelMarket.Api.Infrastructure.Entities;
using FtelMarket.Api.Performance.Lab;
using Microsoft.EntityFrameworkCore;

namespace FtelMarket.Api.Infrastructure;

public class FtelMarketDbContext : DbContext
{
    public FtelMarketDbContext(DbContextOptions<FtelMarketDbContext> options) : base(options)
    {
        // Les proxies de lazy loading sont installés (Program.cs), mais le
        // chargement paresseux reste désactivé par défaut : il déclenche des
        // requêtes invisibles (problème N+1). Le code charge explicitement ce
        // dont il a besoin (Include, projection) ; seules les expériences du
        // laboratoire le réactivent.
        ChangeTracker.LazyLoadingEnabled = false;
    }

    // Déclaration des tables de la BDD
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Seller> Sellers => Set<Seller>();
    public DbSet<Review> Reviews => Set<Review>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderLine> OrderLines => Set<OrderLine>();

    /// <summary>Table du laboratoire de performance (TP 3, partie 5).</summary>
    public DbSet<LabInsertItem> LabInsertItems => Set<LabInsertItem>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Recherche par trigrammes (index GIN du catalogue).
        modelBuilder.HasPostgresExtension("pg_trgm");

        modelBuilder.ApplyConfigurationsFromAssembly(typeof(FtelMarketDbContext).Assembly);
    }
}
