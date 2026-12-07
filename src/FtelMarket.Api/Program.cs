using FtelMarket.Api.Infrastructure;
using FtelMarket.Api.Infrastructure.Flaky;
using FtelMarket.Api.Synchronization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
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

builder.Services.AddDbContext<FtelMarketDbContext>(options => options
    .UseNpgsql(connectionString)
    // Tables et colonnes en snake_case, la convention PostgreSQL (pas de guillemets en SQL).
    .UseSnakeCaseNamingConvention()
    // Données initiales, appliquées par `dotnet ef database update`.
    .UseSeeding((context, _) => DataSeeder.Seed(context))
    .UseAsyncSeeding((context, _, cancellationToken) => DataSeeder.SeedAsync(context, cancellationToken)));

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
builder.Services.AddHttpClient<FlakyService>((serviceProvider, client) =>
{
    var settings = serviceProvider.GetRequiredService<IOptions<FlakySettings>>().Value;
    client.BaseAddress = new Uri(settings.BaseAddress);
});

// Scoped, comme le DbContext qu'il utilise : une instance par requête HTTP.
builder.Services.AddScoped<CustomerSynchronizer>();

var app = builder.Build();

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
