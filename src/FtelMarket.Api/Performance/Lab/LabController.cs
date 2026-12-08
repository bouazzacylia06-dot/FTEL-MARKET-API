using System.Linq.Expressions;
using EFCore.BulkExtensions;
using FtelMarket.Api.Infrastructure;
using FtelMarket.Api.Infrastructure.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FtelMarket.Api.Performance.Lab;

/// <summary>
/// Laboratoire du TP 3 : chaque route rejoue une expérience du sujet et renvoie
/// ses mesures (<see cref="LabRun"/>) : temps, requêtes SQL, colonnes, mémoire.
/// </summary>
/// <remarks>
/// <para>
/// Chaque comparaison commence par <see cref="LabBench.WarmupAsync"/> : sans
/// cela, la première mesure paierait seule la compilation du modèle et
/// l'ouverture de la connexion.
/// </para>
/// <para>
/// Les requêtes sont annotées avec <c>TagWith</c> : le commentaire apparaît en
/// tête du SQL, dans la console et dans <see cref="LabRun.SqlStatements"/>.
/// </para>
/// <para>
/// Les listes de produits sont triées par Id : sans tri, <c>Take</c> ne garantit
/// pas quelles lignes sont renvoyées, et les stratégies comparées ne
/// porteraient pas sur les mêmes produits.
/// </para>
/// </remarks>
[ApiController]
[Route("api/lab")]
[DevelopmentOnly]
public class LabController(FtelMarketDbContext context, LabBench bench, LabDataSeeder seeder) : ControllerBase
{
    // ───────────────────────────── 4. Jeu de données ─────────────────────────────

    /// <summary>Génère le jeu de données (≈ 860 000 lignes), en remplaçant TOUTES les données.</summary>
    [HttpPost("seed")]
    public async Task<object> Seed([FromQuery] bool reset = true, CancellationToken cancellationToken = default)
    {
        var run = await bench.RunAsync(() => seeder.SeedAsync(reset, cancellationToken: cancellationToken));

        return new { run.ElapsedMs, Counts = await CountRowsAsync(cancellationToken) };
    }

    /// <summary>Nombre de lignes de chaque table.</summary>
    [HttpGet("counts")]
    public Task<Dictionary<string, int>> Counts(CancellationToken cancellationToken) => CountRowsAsync(cancellationToken);

    private async Task<Dictionary<string, int>> CountRowsAsync(CancellationToken cancellationToken) => new()
    {
        ["categories"] = await context.Categories.CountAsync(cancellationToken),
        ["sellers"] = await context.Sellers.CountAsync(cancellationToken),
        ["products"] = await context.Products.CountAsync(cancellationToken),
        ["reviews"] = await context.Reviews.CountAsync(cancellationToken),
        ["customers"] = await context.Customers.CountAsync(cancellationToken),
        ["orders"] = await context.Orders.CountAsync(cancellationToken),
        ["orderLines"] = await context.OrderLines.CountAsync(cancellationToken),
    };

    // ───────────────────────────── 5. Insertions ─────────────────────────────

    /// <summary>
    /// Compare quatre stratégies d'insertion. La table est vidée avant chaque
    /// stratégie, hors chronométrage.
    /// </summary>
    /// <param name="count">Lignes insérées par les stratégies (b), (b') et (c).</param>
    /// <param name="loopCount">Lignes insérées par la stratégie (a), très lente.</param>
    [HttpPost("insertions")]
    public async Task<object> CompareInsertions(
        [FromQuery] int count = 20_000,
        [FromQuery] int loopCount = 1_000,
        CancellationToken cancellationToken = default)
    {
        await bench.WarmupAsync(cancellationToken);

        // (a) Un SaveChanges par ligne : un aller-retour réseau et une transaction par INSERT.
        await ClearInsertTableAsync(cancellationToken);
        var items = NewItems(loopCount);
        var saveInLoop = await bench.RunAsync(async () =>
        {
            foreach (var item in items)
            {
                await context.LabInsertItems.AddAsync(item, cancellationToken);
                await context.SaveChangesAsync(cancellationToken);
            }
        });
        var saveInLoopRows = await context.LabInsertItems.CountAsync(cancellationToken);

        // (b) AddAsync en boucle, un seul SaveChanges : EF regroupe les INSERT en lots.
        await ClearInsertTableAsync(cancellationToken);
        items = NewItems(count);
        var addInLoop = await bench.RunAsync(async () =>
        {
            foreach (var item in items)
            {
                await context.LabInsertItems.AddAsync(item, cancellationToken);
            }

            await context.SaveChangesAsync(cancellationToken);
        });
        var addInLoopRows = await context.LabInsertItems.CountAsync(cancellationToken);

        // (b') AddRangeAsync, un seul SaveChanges.
        await ClearInsertTableAsync(cancellationToken);
        items = NewItems(count);
        var addRange = await bench.RunAsync(async () =>
        {
            await context.LabInsertItems.AddRangeAsync(items, cancellationToken);
            await context.SaveChangesAsync(cancellationToken);
        });
        var addRangeRows = await context.LabInsertItems.CountAsync(cancellationToken);

        // (c) BulkInsertAsync : COPY binaire PostgreSQL. Le SaveChanges demandé par
        // le sujet n'a rien à faire : BulkInsert contourne le change tracker.
        await ClearInsertTableAsync(cancellationToken);
        items = NewItems(count);
        var savedAfterBulk = 0;
        var bulkInsert = await bench.RunAsync(async () =>
        {
            await context.BulkInsertAsync(items, cancellationToken: cancellationToken);
            savedAfterBulk = await context.SaveChangesAsync(cancellationToken);
        });
        var bulkInsertRows = await context.LabInsertItems.CountAsync(cancellationToken);

        await ClearInsertTableAsync(cancellationToken);

        return new
        {
            SaveChangesInLoop = new
            {
                Rows = saveInLoopRows,
                Run = saveInLoop,
                // Projection linéaire : (a) n'est pas exécutée sur 20 000 lignes.
                EstimatedMsFor = new { Rows = count, Ms = saveInLoop.ElapsedMs * count / Math.Max(loopCount, 1) },
            },
            AddInLoopThenSaveChanges = new { Rows = addInLoopRows, Run = addInLoop },
            AddRangeThenSaveChanges = new { Rows = addRangeRows, Run = addRange },
            BulkInsert = new { Rows = bulkInsertRows, SaveChangesAfterBulkInsert = savedAfterBulk, Run = bulkInsert },
        };
    }

    private Task ClearInsertTableAsync(CancellationToken cancellationToken)
    {
        bench.Isolate();
        return context.Database.ExecuteSqlRawAsync("TRUNCATE TABLE lab_insert_items RESTART IDENTITY;", cancellationToken);
    }

    private static List<LabInsertItem> NewItems(int count)
    {
        var createdAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

        return Enumerable.Range(1, count)
            .Select(index => new LabInsertItem { Label = $"Article {index}", Value = index % 1000 + 0.99m, CreatedAt = createdAt })
            .ToList();
    }

    // ───────────────────── 6. IEnumerable vs IQueryable ─────────────────────

    /// <summary>6.1 — Filtre en mémoire (après ToList) contre filtre traduit en SQL.</summary>
    [HttpGet("filtering/list-vs-queryable")]
    public async Task<object> ListVersusQueryable(CancellationToken cancellationToken)
    {
        await bench.WarmupAsync(cancellationToken);

        var inMemory = await bench.RunAsync(async () =>
        {
            IEnumerable<Product> productsA = await context.Products
                .TagWith("Lab 6.1 A : tous les produits, filtre en memoire")
                .ToListAsync(cancellationToken);
            var expensiveA = productsA.Where(p => p.Price > 1500).ToList();

            return expensiveA.Count;
        });

        var inDatabase = await bench.RunAsync(async () =>
        {
            IQueryable<Product> productsB = context.Products
                .TagWith("Lab 6.1 B : filtre traduit en SQL");
            var expensiveB = await productsB.Where(p => p.Price > 1500).ToListAsync(cancellationToken);

            return expensiveB.Count;
        });

        return new { InMemory = inMemory, InDatabase = inDatabase };
    }

    /// <summary>6.2 — AsEnumerable au milieu de la requête, puis les deux filtres en SQL.</summary>
    [HttpGet("filtering/as-enumerable")]
    public async Task<object> AsEnumerableCount(CancellationToken cancellationToken)
    {
        await bench.WarmupAsync(cancellationToken);

        // Le Where est traduit en SQL ; AsEnumerable coupe la traduction : le
        // Count(stock > 0) s'exécute en C# sur les lignes rapatriées.
        var mixed = await bench.RunAsync(() => Task.FromResult(context.Products
            .TagWith("Lab 6.2 A : Where en SQL, Count en memoire")
            .Where(p => p.Price > 1500)
            .AsEnumerable()
            .Count(p => p.Stock > 0)));

        // Réécriture : les deux filtres et le comptage sont faits par PostgreSQL,
        // qui ne renvoie qu'un entier.
        var database = await bench.RunAsync(() => context.Products
            .TagWith("Lab 6.2 B : Where et Count en SQL")
            .Where(p => p.Price > 1500)
            .CountAsync(p => p.Stock > 0, cancellationToken));

        return new { WhereInSqlCountInMemory = mixed, AllInSql = database };
    }

    /// <summary>
    /// Le type déclaré est IEnumerable, mais l'objet renvoyé est toujours une
    /// requête EF : rien n'est exécuté tant qu'on ne l'énumère pas.
    /// </summary>
    private IEnumerable<Product> GetAllWithStock()
    {
        return context.Products
            .TagWith("Lab 6.3 : GetAllWithStock")
            .Where(p => p.Stock > 0);
    }

    /// <summary>6.3 — Exécution différée, ToList, AsEnumerable.</summary>
    [HttpGet("filtering/deferred-execution")]
    public async Task<object> DeferredExecution(CancellationToken cancellationToken)
    {
        await bench.WarmupAsync(cancellationToken);

        // test1 : aucune requête, on ne fait que décrire la requête.
        var runtimeType = "";
        var test1 = await bench.RunAsync(() =>
        {
            var query = GetAllWithStock();
            runtimeType = query.GetType().Name;
            return Task.CompletedTask;
        });

        // test2 : ToList énumère => une requête, avec le WHERE déjà composé.
        var test2 = await bench.RunAsync(() => Task.FromResult(GetAllWithStock().ToList().Count));

        // Variante : un Where ajouté APRÈS le passage en IEnumerable est fait en mémoire.
        var test2WithExtraFilter = await bench.RunAsync(() =>
            Task.FromResult(GetAllWithStock().Where(p => p.Price > 1500).ToList().Count));

        // test3 : AsEnumerable => SELECT sans WHERE, filtre appliqué ligne à ligne
        // pendant la lecture (pas de liste intermédiaire).
        var test3 = await bench.RunAsync(() => Task.FromResult(context.Products
            .TagWith("Lab 6.3 test3 : AsEnumerable")
            .AsEnumerable()
            .Where(p => p.Stock > 0)
            .ToList().Count));

        // test4 : ToList => SELECT sans WHERE, les 100 000 produits sont d'abord
        // copiés dans une liste, puis filtrés dans une seconde liste.
        var test4 = await bench.RunAsync(() => Task.FromResult(context.Products
            .TagWith("Lab 6.3 test4 : ToList puis Where")
            .ToList()
            .Where(p => p.Stock > 0)
            .ToList().Count));

        return new { Test1RuntimeType = runtimeType, Test1 = test1, Test2 = test2, Test2WithExtraFilter = test2WithExtraFilter, Test3 = test3, Test4 = test4 };
    }

    /// <summary>Méthode C# ordinaire : EF Core ne peut pas lire son code pour le traduire.</summary>
    private static bool EstEnPromo(Product p) => p.Stock < 10;

    /// <summary>La même règle écrite comme un arbre d'expression : EF Core sait la traduire.</summary>
    private static readonly Expression<Func<Product, bool>> EstEnPromoExpression = p => p.Stock < 10;

    /// <summary>6.4 — Méthode C#, propriété calculée, puis expression traduisible.</summary>
    [HttpGet("filtering/untranslatable")]
    public async Task<object> Untranslatable(CancellationToken cancellationToken)
    {
        await bench.WarmupAsync(cancellationToken);

        var method = await TryQueryAsync(() => context.Products
            .TagWith("Lab 6.4 A : methode C#")
            .Where(p => EstEnPromo(p))
            .ToListAsync(cancellationToken));

        var property = await TryQueryAsync(() => context.Products
            .TagWith("Lab 6.4 B : propriete calculee")
            .Where(p => p.EstEnPromo)
            .ToListAsync(cancellationToken));

        var expression = await TryQueryAsync(() => context.Products
            .TagWith("Lab 6.4 C : Expression<Func<Product, bool>>")
            .Where(EstEnPromoExpression)
            .ToListAsync(cancellationToken));

        return new { Method = method, ComputedProperty = property, Expression = expression };
    }

    private async Task<object> TryQueryAsync(Func<Task<List<Product>>> query)
    {
        try
        {
            var run = await bench.RunAsync(async () => (await query()).Count);
            return new { Succeeded = true, Rows = run.Result, run.Measure };
        }
        catch (InvalidOperationException exception)
        {
            bench.Isolate();
            return new { Succeeded = false, Error = exception.Message };
        }
    }

    // ──────────────── 7. Lazy, eager, explicit loading et projection ────────────────

    private const int LoadingSampleSize = 200;

    /// <summary>7.1 — Lazy loading : 1 requête pour les produits, puis une par navigation lue.</summary>
    [HttpGet("loading/lazy")]
    public async Task<LabRun<int>> LazyLoading(CancellationToken cancellationToken)
    {
        await bench.WarmupAsync(cancellationToken);
        return await RunLazyLoadingAsync(cancellationToken);
    }

    private async Task<LabRun<int>> RunLazyLoadingAsync(CancellationToken cancellationToken)
    {
        context.ChangeTracker.LazyLoadingEnabled = true;
        try
        {
            return await bench.RunAsync(async () =>
            {
                var products = await context.Products
                    .TagWith("Lab 7.1 : lazy loading")
                    .OrderBy(p => p.Id)
                    .Take(LoadingSampleSize)
                    .ToListAsync(cancellationToken);
                foreach (var p in products)
                {
                    Console.WriteLine($"{p.Name} - {p.Category?.Name} - {p.Seller?.CompanyName} - {p.Reviews.Count} avis");
                }

                return products.Count;
            });
        }
        finally
        {
            context.ChangeTracker.LazyLoadingEnabled = false;
        }
    }

    /// <summary>7.2 — Eager loading : une seule requête avec jointures.</summary>
    [HttpGet("loading/eager")]
    public async Task<LabRun<int>> EagerLoading(CancellationToken cancellationToken)
    {
        await bench.WarmupAsync(cancellationToken);
        return await RunEagerLoadingAsync(cancellationToken);
    }

    private Task<LabRun<int>> RunEagerLoadingAsync(CancellationToken cancellationToken) =>
        bench.RunAsync(async () =>
        {
            var products = await context.Products
                .TagWith("Lab 7.2 : Include")
                .Include(p => p.Category)
                .Include(p => p.Seller)
                .Include(p => p.Reviews)
                .OrderBy(p => p.Id)
                .Take(LoadingSampleSize)
                .ToListAsync(cancellationToken);

            foreach (var p in products)
            {
                Console.WriteLine($"{p.Name} - {p.Category?.Name} - {p.Seller?.CompanyName} - {p.Reviews.Count} avis");
            }

            return products.Count;
        });

    /// <summary>
    /// 7.3 — Explicit loading, sur un produit (exemple du sujet) et sur
    /// 200 produits (pour comparer avec les autres stratégies).
    /// </summary>
    [HttpGet("loading/explicit")]
    public async Task<object> ExplicitLoading(CancellationToken cancellationToken)
    {
        await bench.WarmupAsync(cancellationToken);

        var oneProduct = await bench.RunAsync(async () =>
        {
            var product = await context.Products.TagWith("Lab 7.3 : explicit loading").OrderBy(p => p.Id).FirstAsync(cancellationToken);
            await context.Entry(product).Reference(p => p.Category).LoadAsync(cancellationToken);
            await context.Entry(product).Reference(p => p.Seller).LoadAsync(cancellationToken);
            await context.Entry(product).Collection(p => p.Reviews).LoadAsync(cancellationToken);

            return $"{product.Name} - {product.Category.Name} - {product.Seller?.CompanyName} - {product.Reviews.Count} avis";
        });

        return new { OneProduct = oneProduct, SampleProducts = await RunExplicitLoadingAsync(cancellationToken) };
    }

    private Task<LabRun<int>> RunExplicitLoadingAsync(CancellationToken cancellationToken) =>
        bench.RunAsync(async () =>
        {
            var products = await context.Products
                .TagWith("Lab 7.3 : explicit loading")
                .OrderBy(p => p.Id)
                .Take(LoadingSampleSize)
                .ToListAsync(cancellationToken);

            foreach (var p in products)
            {
                await context.Entry(p).Reference(x => x.Category).LoadAsync(cancellationToken);
                await context.Entry(p).Reference(x => x.Seller).LoadAsync(cancellationToken);
                await context.Entry(p).Collection(x => x.Reviews).LoadAsync(cancellationToken);
                Console.WriteLine($"{p.Name} - {p.Category.Name} - {p.Seller?.CompanyName} - {p.Reviews.Count} avis");
            }

            return products.Count;
        });

    /// <summary>7.4 — Projection : seules les colonnes affichées, agrégats calculés en SQL.</summary>
    [HttpGet("loading/projection")]
    public async Task<LabRun<int>> Projection(CancellationToken cancellationToken)
    {
        await bench.WarmupAsync(cancellationToken);
        return await RunProjectionAsync(cancellationToken);
    }

    private Task<LabRun<int>> RunProjectionAsync(CancellationToken cancellationToken) =>
        bench.RunAsync(async () =>
        {
            var dtos = await context.Products
                .TagWith("Lab 7.4 : projection")
                .OrderBy(p => p.Id)
                .Select(p => new
                {
                    Id = p.Id,
                    Name = p.Name,
                    SellerName = p.Seller!.CompanyName,
                    CategoryName = p.Category.Name,
                    ReviewCount = p.Reviews.Count,
                    AverageRating = p.Reviews.Average(r => (double?)r.Rating),
                })
                .Take(LoadingSampleSize)
                .ToListAsync(cancellationToken);

            foreach (var p in dtos)
            {
                Console.WriteLine($"{p.Name} - {p.CategoryName} - {p.SellerName} - {p.ReviewCount} avis - {p.AverageRating}");
            }

            return dtos.Count;
        });

    /// <summary>7.5 — Les quatre stratégies, mesurées dans les mêmes conditions.</summary>
    [HttpGet("loading/summary")]
    public async Task<object> LoadingSummary(CancellationToken cancellationToken)
    {
        await bench.WarmupAsync(cancellationToken);

        var lazy = await RunLazyLoadingAsync(cancellationToken);
        var eager = await RunEagerLoadingAsync(cancellationToken);
        var explicitLoading = await RunExplicitLoadingAsync(cancellationToken);
        var projection = await RunProjectionAsync(cancellationToken);

        return new[] { ("Lazy loading", lazy), ("Eager Include", eager), ("Explicit loading", explicitLoading), ("Projection Select", projection) }
            .Select(row => new
            {
                Strategy = row.Item1,
                row.Item2.Measure.SqlQueryCount,
                row.Item2.Measure.ElapsedMs,
                ColumnsOfFirstQuery = row.Item2.Measure.ColumnsFetched,
                row.Item2.Measure.AllocatedMo,
            });
    }

    // ──────────────── 8. Explosion cartésienne et AsSplitQuery ────────────────

    /// <summary>Single query (une requête, jointures) contre split query (une requête par collection).</summary>
    [HttpGet("cartesian")]
    public async Task<object> CartesianExplosion([FromQuery] int orders = 10_000, CancellationToken cancellationToken = default)
    {
        await bench.WarmupAsync(cancellationToken);

        var single = await bench.RunAsync(async () =>
        {
            var loaded = await context.Orders
                .TagWith("Lab 8.1 : single query")
                .OrderBy(o => o.Id)
                .Take(orders)
                .Include(o => o.Lines)
                    .ThenInclude(l => l.Product)
                        .ThenInclude(p => p!.Reviews)
                .ToListAsync(cancellationToken);

            return RowCounts(loaded);
        });

        var split = await bench.RunAsync(async () =>
        {
            var loaded = await context.Orders
                .TagWith("Lab 8.2 : split query")
                .OrderBy(o => o.Id)
                .Take(orders)
                .Include(o => o.Lines)
                    .ThenInclude(l => l.Product)
                        .ThenInclude(p => p!.Reviews)
                .AsSplitQuery()
                .ToListAsync(cancellationToken);

            return RowCounts(loaded);
        });

        return new
        {
            SingleQuery = new { RowsTransferred = single.Result.Single, single.Measure },
            SplitQuery = new { RowsTransferred = split.Result.Split, split.Measure },
            Entities = new { single.Result.Orders, single.Result.Lines, single.Result.Reviews },
        };
    }

    /// <summary>
    /// Lignes renvoyées par PostgreSQL, déduites du graphe chargé.
    /// Single query : une ligne par combinaison (commande, ligne, avis), et au
    /// moins une ligne pour chaque parent sans enfant (LEFT JOIN).
    /// Split query : commandes + lignes (produit joint) + avis.
    /// </summary>
    private static (long Single, long Split, int Orders, int Lines, long Reviews) RowCounts(List<Order> orders)
    {
        long single = 0, reviews = 0;
        var lines = 0;

        foreach (var order in orders)
        {
            if (order.Lines.Count == 0)
            {
                single++;
                continue;
            }

            foreach (var line in order.Lines)
            {
                lines++;
                var reviewCount = line.Product?.Reviews.Count ?? 0;
                reviews += reviewCount;
                single += Math.Max(reviewCount, 1);
            }
        }

        return (single, orders.Count + lines + reviews, orders.Count, lines, reviews);
    }

    // ───────────────────────────── 9. AsNoTracking ─────────────────────────────

    /// <summary>Q18 — Coût du change tracker sur 50 000 entités.</summary>
    [HttpGet("tracking")]
    public async Task<object> Tracking([FromQuery] int count = 50_000, CancellationToken cancellationToken = default)
    {
        await bench.WarmupAsync(cancellationToken);

        var trackedEntries = 0;
        var tracked = await bench.RunAsync(async () =>
        {
            var products = await context.Products.TagWith("Lab 9 : suivi").Take(count).ToListAsync(cancellationToken);
            trackedEntries = context.ChangeTracker.Entries().Count();
            return products.Count;
        });

        var untrackedEntries = 0;
        var noTracking = await bench.RunAsync(async () =>
        {
            var products = await context.Products.TagWith("Lab 9 : sans suivi").AsNoTracking().Take(count).ToListAsync(cancellationToken);
            untrackedEntries = context.ChangeTracker.Entries().Count();
            return products.Count;
        });

        return new
        {
            Tracked = new { TrackedEntities = trackedEntries, tracked.Measure },
            NoTracking = new { TrackedEntities = untrackedEntries, noTracking.Measure },
        };
    }

    /// <summary>
    /// Q19 — Modifier une entité lue avec AsNoTracking puis appeler SaveChanges.
    /// Tout se passe dans une transaction annulée : la base n'est pas modifiée.
    /// </summary>
    [HttpGet("tracking/save-untracked")]
    public async Task<object> SaveUntracked(CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        var product = await context.Products.AsNoTracking().OrderBy(p => p.Id).FirstAsync(cancellationToken);
        var originalPrice = product.Price;
        product.Price += 1;

        // Le contexte ne connaît pas l'entité : rien à enregistrer, aucune erreur.
        var savedWithoutTracking = await context.SaveChangesAsync(cancellationToken);
        var priceAfterSave = await context.Products.Where(p => p.Id == product.Id).Select(p => p.Price).SingleAsync(cancellationToken);

        // Update() attache l'entité en état Modified : UPDATE de TOUTES les colonnes,
        // y compris celles qu'on n'a pas touchées (risque d'écraser une modification concurrente).
        context.Products.Update(product);
        var savedAfterUpdate = await context.SaveChangesAsync(cancellationToken);
        var priceAfterUpdate = await context.Products.Where(p => p.Id == product.Id).Select(p => p.Price).SingleAsync(cancellationToken);

        await transaction.RollbackAsync(cancellationToken);
        bench.Isolate();

        return new { product.Id, originalPrice, ModifiedPrice = product.Price, savedWithoutTracking, priceAfterSave, savedAfterUpdate, priceAfterUpdate };
    }

    /// <summary>Q20 — Lazy loading sur des entités suivies, puis non suivies.</summary>
    [HttpGet("tracking/lazy-untracked")]
    public async Task<object> LazyUntracked([FromQuery] int count = 20, CancellationToken cancellationToken = default)
    {
        await bench.WarmupAsync(cancellationToken);
        context.ChangeTracker.LazyLoadingEnabled = true;

        try
        {
            var tracked = await RunLazyCategoriesAsync(context.Products.TagWith("Lab 9 : lazy, suivi"), count, cancellationToken);
            var untracked = await RunLazyCategoriesAsync(context.Products.TagWith("Lab 9 : lazy, AsNoTracking").AsNoTracking(), count, cancellationToken);

            return new { Tracked = tracked, NoTracking = untracked };
        }
        finally
        {
            context.ChangeTracker.LazyLoadingEnabled = false;
        }
    }

    private async Task<object> RunLazyCategoriesAsync(IQueryable<Product> source, int count, CancellationToken cancellationToken)
    {
        try
        {
            var run = await bench.RunAsync(async () =>
            {
                var products = await source.OrderBy(p => p.Id).Take(count).ToListAsync(cancellationToken);
                var categories = products.Select(p => p.Category).ToList();

                return new
                {
                    Products = products.Count,
                    DistinctCategoryIds = categories.Select(c => c.Id).Distinct().Count(),
                    // Identity resolution : une même catégorie est-elle un seul objet ?
                    DistinctCategoryInstances = categories.Distinct(ReferenceEqualityComparer.Instance).Count(),
                };
            });

            return new { Succeeded = true, run.Result, run.Measure };
        }
        catch (InvalidOperationException exception)
        {
            bench.Isolate();
            return new { Succeeded = false, Error = exception.Message };
        }
    }

    // ───────────────────────────── 10. Pagination ─────────────────────────────

    /// <summary>Q21 — Pagination en mémoire contre LIMIT/OFFSET en base.</summary>
    [HttpGet("pagination")]
    public async Task<object> Pagination([FromQuery] int page = 0, CancellationToken cancellationToken = default)
    {
        await bench.WarmupAsync(cancellationToken);

        var bad = await bench.RunAsync(async () =>
        {
            var pageBad = (await context.Products.TagWith("Lab 10 : pagination en memoire").ToListAsync(cancellationToken))
                .Skip(20 * page).Take(20).ToList();
            return pageBad.Select(p => p.Id).ToList();
        });

        var good = await bench.RunAsync(async () =>
        {
            var pageGood = await context.Products
                .TagWith("Lab 10 : pagination en base")
                .OrderBy(p => p.Id)
                .Skip(20 * page).Take(20)
                .ToListAsync(cancellationToken);
            return pageGood.Select(p => p.Id).ToList();
        });

        return new { InMemory = bad, InDatabase = good, SameIds = bad.Result.SequenceEqual(good.Result) };
    }

    // ───────────────────────────── 12. Bonus ─────────────────────────────

    /// <summary>
    /// Bonus index — filtre prix + catégorie, avec le plan d'exécution PostgreSQL
    /// (à comparer avant et après la migration qui ajoute les index).
    /// </summary>
    [HttpGet("indexes")]
    public async Task<object> IndexedFilter(
        [FromQuery] decimal minPrice = 1990,
        [FromQuery] int categoryId = 3,
        CancellationToken cancellationToken = default)
    {
        await bench.WarmupAsync(cancellationToken);

        var byPrice = await bench.RunAsync(() => context.Products.AsNoTracking()
            .TagWith("Lab 12 : filtre prix")
            .Where(p => p.Price > minPrice)
            .Select(p => p.Id)
            .ToListAsync(cancellationToken));

        var byCategoryAndPrice = await bench.RunAsync(() => context.Products.AsNoTracking()
            .TagWith("Lab 12 : filtre categorie et prix")
            .Where(p => p.CategoryId == categoryId && p.Price > minPrice)
            .Select(p => p.Id)
            .ToListAsync(cancellationToken));

        return new
        {
            ByPrice = new { Rows = byPrice.Result.Count, byPrice.Measure, Plan = await ExplainAsync("SELECT id FROM products WHERE price > {0}", minPrice) },
            ByCategoryAndPrice = new
            {
                Rows = byCategoryAndPrice.Result.Count,
                byCategoryAndPrice.Measure,
                Plan = await ExplainAsync("SELECT id FROM products WHERE category_id = {0} AND price > {1}", categoryId, minPrice),
            },
        };
    }

    /// <summary>
    /// EXPLAIN ANALYZE exécute la requête et renvoie le plan réellement suivi.
    /// Les {0}, {1}… deviennent des paramètres SQL ($1, $2…), jamais du texte.
    /// </summary>
    private async Task<List<string>> ExplainAsync(string sql, params object[] parameters)
    {
        var connection = context.Database.GetDbConnection();
        await context.Database.OpenConnectionAsync();
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "EXPLAIN (ANALYZE, COSTS OFF) "
                + string.Format(sql, parameters.Select((_, index) => (object)$"${index + 1}").ToArray());
            foreach (var value in parameters)
            {
                var parameter = command.CreateParameter();
                parameter.Value = value;
                command.Parameters.Add(parameter);
            }

            var plan = new List<string>();
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                plan.Add(reader.GetString(0));
            }

            return plan;
        }
        finally
        {
            await context.Database.CloseConnectionAsync();
        }
    }

    /// <summary>
    /// Bonus ExecuteUpdate — remise de 10 % sur une catégorie : charger, modifier,
    /// SaveChanges, contre un seul UPDATE SQL. Chaque variante s'exécute dans une
    /// transaction annulée : les prix ne changent pas réellement.
    /// </summary>
    [HttpGet("bulk-update")]
    public async Task<object> BulkUpdate([FromQuery] int categoryId = 3, CancellationToken cancellationToken = default)
    {
        await bench.WarmupAsync(cancellationToken);

        LabRun<int> loadModifySave;
        await using (var transaction = await context.Database.BeginTransactionAsync(cancellationToken))
        {
            loadModifySave = await bench.RunAsync(async () =>
            {
                var products = await context.Products
                    .TagWith("Lab 12 : remise, charger puis modifier")
                    .Where(p => p.CategoryId == categoryId)
                    .ToListAsync(cancellationToken);
                foreach (var product in products)
                {
                    product.Price = decimal.Round(product.Price * 0.9m, 2);
                }

                return await context.SaveChangesAsync(cancellationToken);
            });
            await transaction.RollbackAsync(cancellationToken);
        }

        LabRun<int> executeUpdate;
        await using (var transaction = await context.Database.BeginTransactionAsync(cancellationToken))
        {
            executeUpdate = await bench.RunAsync(() => context.Products
                .TagWith("Lab 12 : remise, ExecuteUpdate")
                .Where(p => p.CategoryId == categoryId)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Price, p => p.Price * 0.9m), cancellationToken));
            await transaction.RollbackAsync(cancellationToken);
        }

        return new { LoadModifySaveChanges = loadModifySave, ExecuteUpdate = executeUpdate };
    }
}
