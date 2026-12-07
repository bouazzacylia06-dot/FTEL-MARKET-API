namespace FtelMarket.Api.Synchronization;

/// <summary>Bilan d'une synchronisation, renvoyé par l'API et écrit dans les logs.</summary>
/// <param name="Resource">Ressource synchronisée (ex. « customers »).</param>
/// <param name="Received">Éléments reçus de flaky-api.</param>
/// <param name="Created">Lignes insérées en base.</param>
/// <param name="Updated">Lignes modifiées (seules celles dont une valeur a réellement changé).</param>
/// <param name="Deleted">Lignes supprimées car absentes de flaky-api.</param>
/// <param name="Skipped">Éléments reçus mais écartés car invalides.</param>
/// <param name="FetchMilliseconds">Durée des appels à flaky-api.</param>
/// <param name="PersistMilliseconds">Durée du traitement et de l'écriture en base (hors appels API).</param>
public sealed record SyncReport(
    string Resource,
    int Received,
    int Created,
    int Updated,
    int Deleted,
    int Skipped,
    long FetchMilliseconds,
    long PersistMilliseconds);
