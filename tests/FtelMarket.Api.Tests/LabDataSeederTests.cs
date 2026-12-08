using FtelMarket.Api.Infrastructure;
using FtelMarket.Api.Infrastructure.Entities;
using FtelMarket.Api.Performance;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace FtelMarket.Api.Tests;

/// <summary>
/// Le seeder du laboratoire vide toute la base : il est testé sur sa propre
/// base (<c>ftelmarket_lab_tests</c>), avec une petite volumétrie.
/// </summary>
public sealed class LabDataSeederTests : IAsyncLifetime
{
    private static readonly SeedVolumes Small = new(
        Categories: 5, Sellers: 3, Products: 40, Reviews: 120, Customers: 8, Orders: 25, OrderLines: 90);

    private static readonly string ConnectionString =
        new NpgsqlConnectionStringBuilder(FtelMarketApiFactory.ConnectionString) { Database = "ftelmarket_lab_tests" }.ConnectionString;

    private static FtelMarketDbContext CreateContext() => new(
        new DbContextOptionsBuilder<FtelMarketDbContext>()
            .UseLazyLoadingProxies()
            .UseNpgsql(ConnectionString)
            .UseSnakeCaseNamingConvention()
            .Options);

    private static async Task SeedAsync(bool reset)
    {
        await using var context = CreateContext();
        await new LabDataSeeder(context, NullLogger<LabDataSeeder>.Instance).SeedAsync(reset, Small);
    }

    public async Task InitializeAsync()
    {
        await using var context = CreateContext();
        await context.Database.EnsureDeletedAsync();
        await context.Database.MigrateAsync();
        await new LabDataSeeder(context, NullLogger<LabDataSeeder>.Instance).SeedAsync(volumes: Small);
    }

    public async Task DisposeAsync()
    {
        await using var context = CreateContext();
        await context.Database.EnsureDeletedAsync();
    }

    [Fact]
    public async Task Generates_the_requested_volumes()
    {
        await using var context = CreateContext();

        Assert.Equal(
            (5, 3, 40, 120, 8, 25, 90),
            (await context.Categories.CountAsync(), await context.Sellers.CountAsync(), await context.Products.CountAsync(),
                await context.Reviews.CountAsync(), await context.Customers.CountAsync(), await context.Orders.CountAsync(),
                await context.OrderLines.CountAsync()));
    }

    [Fact]
    public async Task Order_totals_are_the_sum_of_their_lines()
    {
        await using var context = CreateContext();

        var mismatches = await context.Orders
            .Where(o => o.Total != o.Lines.Sum(l => l.Quantity * l.UnitPrice))
            .CountAsync();

        Assert.Equal(0, mismatches);
    }

    [Fact]
    public async Task Customers_get_their_computed_full_name()
    {
        await using var context = CreateContext();

        Assert.True(await context.Customers.AllAsync(c => c.FullName == c.FirstName + " " + c.LastName));
    }

    [Fact]
    public async Task Identity_sequences_are_realigned_after_explicit_keys()
    {
        await using var context = CreateContext();
        var product = new Product
        {
            Name = "Ajouté après le seeding", Price = 1m, CreatedAt = DateTime.UtcNow, CategoryId = 1, SellerId = 1,
        };
        var order = new Order { ExternalId = Guid.NewGuid(), OrderNumber = "NEW", CustomerId = 1, CreatedAt = DateTime.UtcNow };
        context.AddRange(product, order, new Category { Name = "Nouvelle catégorie" });

        // Sans recalage des séquences, ces Id vaudraient 1 et l'INSERT échouerait.
        await context.SaveChangesAsync();

        Assert.Equal((Small.Products + 1, Small.Orders + 1), (product.Id, order.Id));
    }

    [Fact]
    public async Task Seeding_is_skipped_when_data_exists_and_reproducible_on_reset()
    {
        string firstProductName;
        await using (var context = CreateContext())
        {
            firstProductName = await context.Products.Where(p => p.Id == 1).Select(p => p.Name).SingleAsync();
            context.Products.Remove(await context.Products.SingleAsync(p => p.Id == 2));
            await context.SaveChangesAsync();
        }

        await SeedAsync(reset: false);
        await using (var context = CreateContext())
        {
            Assert.Equal(Small.Products - 1, await context.Products.CountAsync());
        }

        await SeedAsync(reset: true);
        await using (var context = CreateContext())
        {
            Assert.Equal(Small.Products, await context.Products.CountAsync());
            Assert.Equal(firstProductName, await context.Products.Where(p => p.Id == 1).Select(p => p.Name).SingleAsync());
        }
    }
}
