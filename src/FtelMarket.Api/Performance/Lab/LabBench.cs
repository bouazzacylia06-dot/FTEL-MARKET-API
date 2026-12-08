using System.Diagnostics;
using FtelMarket.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace FtelMarket.Api.Performance.Lab;

/// <summary>
/// Banc de mesure des expériences du TP 3 : temps, nombre de requêtes SQL,
/// colonnes lues et mémoire allouée pendant une action.
/// </summary>
/// <remarks>
/// Classe fournie avec le TP, avec un ajout : la surcharge générique
/// <see cref="RunAsync{T}(Func{Task{T}})"/>. L'exemple du sujet renvoie une valeur
/// depuis la lambda (<c>return productsIds.Count();</c>), ce qui ne compile pas
/// avec un <see cref="Func{Task}"/> (erreur CS8031).
/// </remarks>
public sealed class LabBench(FtelMarketDbContext context, SqlQueryCounter counter)
{
    /// <summary>
    /// Premiere requete « a vide ». Elle absorbe la compilation du modele EF,
    /// l'ouverture de la connexion et le premier plan d'execution. Sans elle,
    /// la premiere mesure d'une comparaison est systematiquement penalisee et
    /// le verdict devient faux.
    /// </summary>
    public async Task WarmupAsync(CancellationToken cancellationToken = default)
    {
        await context
            .Products.AsNoTracking()
            .Select(p => p.Id)
            .FirstOrDefaultAsync(cancellationToken);
        Isolate();
    }

    /// <summary>
    /// Vide le change tracker entre deux mesures : sans cela, les entites deja
    /// suivies servent de cache a la mesure suivante, qui parait magiquement
    /// plus rapide.
    /// </summary>
    public void Isolate() => context.ChangeTracker.Clear();

    public Task<LabRun> RunAsync(Func<Task> action) => MeasureAsync(action);

    /// <summary>Mesure une action qui renvoie un résultat (nombre de lignes, aperçu…).</summary>
    public async Task<LabRun<T>> RunAsync<T>(Func<Task<T>> action)
    {
        T result = default!;
        var run = await MeasureAsync(async () => result = await action());

        return new LabRun<T>(run, result);
    }

    private async Task<LabRun> MeasureAsync(Func<Task> action)
    {
        counter.Reset();

        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var stopwatch = Stopwatch.StartNew();

        await action();

        stopwatch.Stop();

        var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
        double allocatedMo = allocated / (1024.0 * 1024.0);
        var statements = counter.Statements;
        Isolate();

        return new LabRun(
            stopwatch.ElapsedMilliseconds,
            counter.Count,
            statements.Count == 0 ? null : EstimateSelectedColumns(statements[0]),
            Math.Round(allocatedMo, 2),
            statements
        );
    }

    /// <summary>
    /// Compte de façon approximative les colonnes du SELECT principal.
    /// </summary>
    private static int? EstimateSelectedColumns(string sql)
    {
        var selectIndex = sql.IndexOf("SELECT", StringComparison.OrdinalIgnoreCase);

        if (selectIndex < 0)
        {
            return null;
        }

        var start = selectIndex + "SELECT".Length;
        var depth = 0;
        var columns = 1;

        for (var index = start; index < sql.Length; index++)
        {
            var character = sql[index];

            if (character == '(')
            {
                depth++;
            }
            else if (character == ')')
            {
                depth--;
            }
            else if (character == ',' && depth == 0)
            {
                columns++;
            }
            else if (
                depth == 0
                && char.IsWhiteSpace(character)
                && sql.AsSpan(index)
                    .TrimStart()
                    .StartsWith("FROM", StringComparison.OrdinalIgnoreCase)
            )
            {
                return columns;
            }
        }

        return null;
    }
}

public sealed record LabRun(
    long ElapsedMs,
    int SqlQueryCount,
    int? ColumnsFetched,
    double AllocatedMo,
    IReadOnlyList<string> SqlStatements
);

/// <summary>Mesure accompagnée du résultat de l'action mesurée.</summary>
public sealed record LabRun<T>(LabRun Measure, T Result);
