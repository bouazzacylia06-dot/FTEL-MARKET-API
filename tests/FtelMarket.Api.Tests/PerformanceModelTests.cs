using FtelMarket.Api.Infrastructure;
using FtelMarket.Api.Infrastructure.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FtelMarket.Api.Tests;

/// <summary>Configuration du modèle du TP 3, vérifiée contre la vraie base PostgreSQL.</summary>
[Collection(ApiCollection.Name)]
public class PerformanceModelTests(FtelMarketApiFactory factory)
{
    private async Task<T> WithContextAsync<T>(Func<FtelMarketDbContext, Task<T>> action)
    {
        using var scope = factory.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<FtelMarketDbContext>());
    }

    private static string Unique(string prefix) => $"{prefix} {Guid.NewGuid():N}"[..40];

    [Fact]
    public async Task Customer_full_name_is_computed_by_the_database()
    {
        var customerId = await WithContextAsync(async dbContext =>
        {
            var customer = new Customer
            {
                ExternalId = Guid.NewGuid(), FirstName = "Ada", LastName = "Lovelace", Email = "ada@example.com", City = "Londres",
            };
            dbContext.Customers.Add(customer);
            await dbContext.SaveChangesAsync();
            return customer.Id;
        });

        var fullName = await WithContextAsync(dbContext =>
            dbContext.Customers.Where(c => c.Id == customerId).Select(c => c.FullName).SingleAsync());

        Assert.Equal("Ada Lovelace", fullName);
    }

    [Fact]
    public async Task Two_categories_cannot_share_a_name()
    {
        var name = Unique("Catégorie");
        await WithContextAsync(dbContext =>
        {
            dbContext.Categories.Add(new Category { Name = name });
            return dbContext.SaveChangesAsync();
        });

        await Assert.ThrowsAsync<DbUpdateException>(() => WithContextAsync(dbContext =>
        {
            dbContext.Categories.Add(new Category { Name = name });
            return dbContext.SaveChangesAsync();
        }));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public async Task A_review_rating_must_be_between_1_and_5(int rating)
    {
        var productId = await WithContextAsync(dbContext => dbContext.Products.Select(p => p.Id).FirstAsync());

        await Assert.ThrowsAsync<DbUpdateException>(() => WithContextAsync(dbContext =>
        {
            dbContext.Reviews.Add(new Review { ProductId = productId, Rating = rating, Comment = "Note invalide", CreatedAt = DateTime.UtcNow });
            return dbContext.SaveChangesAsync();
        }));
    }

    [Fact]
    public async Task Deleting_a_seller_keeps_its_products_without_seller()
    {
        var productId = await WithContextAsync(async dbContext =>
        {
            var product = new Product
            {
                Name = "Produit orphelin",
                Price = 10m,
                CreatedAt = DateTime.UtcNow,
                CategoryId = await dbContext.Categories.Select(c => c.Id).FirstAsync(),
                Seller = new Seller { CompanyName = Unique("Vendeur"), Country = "France" },
            };
            dbContext.Products.Add(product);
            await dbContext.SaveChangesAsync();

            await dbContext.Sellers.Where(s => s.Id == product.SellerId).ExecuteDeleteAsync();
            return product.Id;
        });

        var sellerId = await WithContextAsync(dbContext =>
            dbContext.Products.Where(p => p.Id == productId).Select(p => p.SellerId).SingleAsync());
        Assert.Null(sellerId);
    }

    [Fact]
    public async Task Lazy_loading_is_disabled_by_default()
    {
        var (categoryLoaded, isProxy) = await WithContextAsync(async dbContext =>
        {
            var product = await dbContext.Products.OrderBy(p => p.Id).FirstAsync();
            return (product.Category is not null, product.GetType() != typeof(Product));
        });

        // L'entité est bien un proxy, mais lire la navigation ne lance aucune requête.
        Assert.True(isProxy);
        Assert.False(categoryLoaded);
    }
}
