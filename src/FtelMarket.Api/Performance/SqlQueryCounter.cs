namespace FtelMarket.Api.Performance;

/// <summary>
/// Compte les commandes SQL reellement executees pendant une requete HTTP, et
/// retient le texte des premieres d'entre elles.
/// </summary>
public sealed class SqlQueryCounter
{
    private const int MaxCapturedStatements = 12;

    private readonly Lock _gate = new();
    private readonly List<string> _statements = [];
    private int _count;

    public int Count => Volatile.Read(ref _count);

    public IReadOnlyList<string> Statements
    {
        get
        {
            lock (_gate)
            {
                return [.. _statements];
            }
        }
    }

    public void Reset()
    {
        Interlocked.Exchange(ref _count, 0);

        lock (_gate)
        {
            _statements.Clear();
        }
    }

    public void Record(string commandText)
    {
        Interlocked.Increment(ref _count);

        lock (_gate)
        {
            if (_statements.Count < MaxCapturedStatements)
            {
                _statements.Add(commandText);
            }
        }
    }
}
