using FtelMarket.Api.Infrastructure;
using FtelMarket.Api.Infrastructure.Flaky;
using FtelMarket.Api.Performance;
using FtelMarket.Api.Performance.Lab;
using FtelMarket.Api.Synchronization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly;
using Scalar.AspNetCore;
using Serilog;
using Serilog.Formatting.Compact;

const string FrontCorsPolicy = "Front";
const string LogTemplate = "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}";

var builder = WebApplication.CreateBuilder(args);

// Journalisation Serilog. Les sorties sont décrites ici, dans le code ; les niveaux
// viennent de la section "Serilog" de la configuration (appsettings, variables
// d'environnement), donc modifiables en production sans recompiler.
builder.Services.AddSerilog(logger =>
{
    // Dossier des logs : "logs/" à la racine du projet, sauf si "Logs:Directory" est défini.
    var logDirectory = builder.Configuration["Logs:Directory"]
        ?? Path.Combine(builder.Environment.ContentRootPath, "logs");

    logger
        .ReadFrom.Configuration(builder.Configuration)
        .Enrich.FromLogContext()
        .WriteTo.Console(outputTemplate: LogTemplate)
        // Lisible par un humain : un fichier par jour, 31 jours conservés.
        .WriteTo.File(
            Path.Combine(logDirectory, "ftelmarket-.log"),
            rollingInterval: RollingInterval.Day,
            retainedFileCountLimit: 31,
            outputTemplate: LogTemplate)
        // Log structuré (JSON) : chaque propriété ({ExternalId}, {StatusCode}…) est
        // un champ filtrable, exploitable par un outil (Seq, Elastic, Sentry…).
        .WriteTo.File(
            new CompactJsonFormatter(),
            Path.Combine(logDirectory, "ftelmarket-.json"),
            rollingInterval: RollingInterval.Day,
            retainedFileCountLimit: 31);
});

// Add services to the container.

builder.Services.AddControllers();
// Erreurs non gérées et codes d'erreur sans corps => réponses ProblemDetails (RFC 9457).
builder.Services.AddProblemDetails();
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

// Horloge injectable : les dates de création sont testables et toujours en UTC.
builder.Services.AddSingleton(TimeProvider.System);

var connectionString = builder.Configuration.GetConnectionString("FtelMarket")
    ?? throw new InvalidOperationException(
        "La chaîne de connexion 'FtelMarket' est absente (voir appsettings.Development.json).");

// Laboratoire de performance du TP 3 (section "PerformanceLab" de la configuration).
var labSettings = builder.Configuration.GetSection("PerformanceLab");

// Scoped : un compteur par requête HTTP, partagé par le DbContext de cette requête.
builder.Services.AddScoped<SqlQueryCounter>();
builder.Services.AddScoped<QueryCounterInterceptor>();

builder.Services.AddDbContext<FtelMarketDbContext>((serviceProvider, options) =>
{
    options
        // Proxies de lazy loading : les navigations virtual se chargent au premier
        // accès. Désactivé par défaut dans FtelMarketDbContext (risque de N+1) et
        // activé explicitement par les expériences qui l'étudient.
        .UseLazyLoadingProxies()
        .UseNpgsql(connectionString)
        // Tables et colonnes en snake_case, la convention PostgreSQL (pas de guillemets en SQL).
        .UseSnakeCaseNamingConvention()
        // Compte chaque commande SQL réellement exécutée (y compris celles du lazy loading).
        .AddInterceptors(serviceProvider.GetRequiredService<QueryCounterInterceptor>())
        // Données initiales, appliquées par `dotnet ef database update`.
        .UseSeeding((context, _) => DataSeeder.Seed(context))
        .UseAsyncSeeding((context, _, cancellationToken) => DataSeeder.SeedAsync(context, cancellationToken));

    // En développement : chaque commande SQL et sa durée dans la console.
    // Désactivable (PerformanceLab:LogSqlToConsole) : écrire le SQL coûte plus
    // cher que l'exécuter, ce qui fausserait les mesures du laboratoire.
    if (builder.Environment.IsDevelopment() && labSettings.GetValue("LogSqlToConsole", true))
    {
        options
            .LogTo(
                Console.WriteLine,
                [DbLoggerCategory.Database.Command.Name],
                LogLevel.Information)
            // Affiche la valeur des paramètres SQL : indispensable en TP,
            // interdit en production (fuite de données personnelles).
            .EnableSensitiveDataLogging();
    }
});

builder.Services.AddScoped<LabDataSeeder>();
builder.Services.AddScoped<LabBench>();

// Le front (http://localhost:3000) n'a pas la même origine que l'API :
// le navigateur bloque ses appels tant que l'API ne l'autorise pas explicitement.
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(options => options.AddPolicy(FrontCorsPolicy, policy => policy
    .WithOrigins(allowedOrigins)
    .AllowAnyHeader()
    .AllowAnyMethod()));

// API tierce « flaky-api » : paramétrage validé au démarrage de l'application.
builder.Services
    // Permet le build du pattern Options
    .AddOptions<FlakySettings>()
    // Va chercher la section "FlakySettings" dans appsettings.json (ou celui de l'environnement associé à ASPNETCORE_ENVIRONMENT)
    .BindConfiguration(nameof(FlakySettings))
    // Permet de valider le modèle avec les annotations telles que [Required]
    .ValidateDataAnnotations()
    // Valide au lancement de l'application
    .ValidateOnStart();

// Client HTTP typé : le HttpClient n'est injecté que dans FlakyService.
// IHttpClientFactory réutilise les connexions (pas d'épuisement des sockets).
var flakyResilience = builder.Services.AddHttpClient<FlakyService>((serviceProvider, client) =>
{
    var settings = serviceProvider.GetRequiredService<IOptions<FlakySettings>>().Value;
    client.BaseAddress = new Uri(settings.BaseAddress);
})
// Résilience (Polly v8) : flaky-api échoue au hasard (~37 % des appels mesurés),
// on retente donc automatiquement avant d'abandonner. Ordre d'application :
// délai global > nouvelles tentatives > disjoncteur > délai par tentative.
.AddStandardResilienceHandler(options =>
{
    // 5 nouvelles tentatives après l'appel initial, sur 5xx, 408, 429, erreur réseau
    // ou délai dépassé. Avec ~37 % d'échecs, la probabilité d'échouer 6 fois de
    // suite tombe à 0,37^6 ≈ 0,26 %.
    options.Retry.MaxRetryAttempts = 5;
    // Backoff exponentiel (≈ 0,5 s, 1 s, 2 s, 4 s, 8 s) : on laisse au service le
    // temps de se rétablir au lieu de le bombarder.
    options.Retry.BackoffType = DelayBackoffType.Exponential;
    options.Retry.Delay = TimeSpan.FromMilliseconds(500);
    // Jitter : délais légèrement aléatoires, pour que plusieurs instances ne
    // retentent pas toutes au même instant.
    options.Retry.UseJitter = true;
    // On ne retente jamais POST/PUT/PATCH/DELETE : rejouer une écriture
    // pourrait l'appliquer deux fois. Ici seuls des GET sont faits.
    options.Retry.DisableForUnsafeHttpMethods();

    options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(10);
    options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(60);

    // Disjoncteur : si flaky-api est réellement tombée (≥ 80 % d'échecs sur au
    // moins 20 appels en 30 s), on cesse de l'appeler pendant 15 s. Seuil élevé
    // volontairement : ses ~37 % d'échecs habituels ne doivent pas l'ouvrir.
    options.CircuitBreaker.FailureRatio = 0.8;
    options.CircuitBreaker.MinimumThroughput = 20;
    options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(30);
    options.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(15);
});

// Les valeurs ci-dessus sont des défauts : si elle existe, la section
// "FlakySettings:Resilience" de la configuration les ajuste (ex. en production,
// sans redéploiement). Configure() refuse une section absente, d'où le test.
var flakyResilienceSection = builder.Configuration.GetSection("FlakySettings:Resilience");
if (flakyResilienceSection.Exists())
{
    flakyResilience.Configure(flakyResilienceSection);
}

// Scoped, comme le DbContext qu'il utilise : une instance par requête HTTP.
builder.Services.AddScoped<CustomerSynchronizer>();
builder.Services.AddScoped<ProductSynchronizer>();
builder.Services.AddScoped<OrderSynchronizer>();
// Singleton : le même verrou pour toutes les requêtes de l'instance.
builder.Services.AddSingleton<SynchronizationLock>();

var app = builder.Build();

// Au démarrage : migrations, puis (si demandé) jeu de données du laboratoire.
// Le seeding du TP 1 (UseAsyncSeeding) est déclenché par MigrateAsync.
using (var scope = app.Services.CreateScope())
{
    var context = scope.ServiceProvider.GetRequiredService<FtelMarketDbContext>();
    // Une migration peut construire un index sur une grosse table : bien plus
    // long que les 30 s par défaut d'une commande. Ce contexte ne sert qu'ici.
    context.Database.SetCommandTimeout(TimeSpan.FromMinutes(10));
    await context.Database.MigrateAsync();

    if (labSettings.GetValue("SeedOnStartup", false))
    {
        await scope.ServiceProvider.GetRequiredService<LabDataSeeder>().SeedAsync();
    }
}

// Configure the HTTP request pipeline.
app.UseExceptionHandler();
app.UseStatusCodePages();
// Une ligne de log par requête HTTP : méthode, chemin, code de réponse et durée.
app.UseSerilogRequestLogging();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    // Interface de test de l'API : http://localhost:5082/scalar
    app.MapScalarApiReference();
    // La racine n'est pas une route de l'API : on y affiche la documentation plutôt qu'un 404.
    app.MapGet("/", () => Results.Redirect("/scalar")).ExcludeFromDescription();
}
else
{
    // En développement, le front appelle l'API en HTTP (port 5082) : une
    // redirection vers HTTPS casserait les requêtes CORS de pré-vérification.
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.UseCors(FrontCorsPolicy);

app.MapControllers();

app.Run();

// Rend la classe Program accessible au projet de tests (WebApplicationFactory<Program>).
public partial class Program;
