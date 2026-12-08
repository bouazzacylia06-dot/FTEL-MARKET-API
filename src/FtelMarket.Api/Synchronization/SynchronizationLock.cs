namespace FtelMarket.Api.Synchronization;

/// <summary>
/// Garantit qu'une seule synchronisation s'exécute à la fois.
/// </summary>
/// <remarks>
/// <para>
/// Un seul verrou pour toutes les ressources, et non un par ressource : les
/// commandes dépendent des clients et des produits (une synchronisation des
/// clients peut supprimer des commandes en cascade). Les exécuter en même temps
/// donnerait des résultats incohérents ou des violations d'index unique.
/// </para>
/// <para>
/// Verrou en mémoire : il protège une instance de l'API. Avec plusieurs
/// instances, il faudrait un verrou partagé (ex. <c>pg_advisory_lock</c>).
/// </para>
/// </remarks>
public sealed class SynchronizationLock : IDisposable
{
    private readonly SemaphoreSlim _semaphore = new(1, 1);

    /// <summary>
    /// Prend le verrou sans attendre. Renvoie un jeton à libérer (<c>using</c>),
    /// ou <c>null</c> si une synchronisation est déjà en cours.
    /// </summary>
    public IDisposable? TryAcquire() => _semaphore.Wait(0) ? new Releaser(_semaphore) : null;

    public void Dispose() => _semaphore.Dispose();

    private sealed class Releaser(SemaphoreSlim semaphore) : IDisposable
    {
        private int _released;

        // Idempotent : un double Dispose ne libère pas le verrou deux fois.
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                semaphore.Release();
            }
        }
    }
}
