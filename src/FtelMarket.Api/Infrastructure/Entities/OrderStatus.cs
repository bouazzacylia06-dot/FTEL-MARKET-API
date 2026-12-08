namespace FtelMarket.Api.Infrastructure.Entities;

/// <summary>
/// État d'une commande, avec les mêmes noms que flaky-api.
/// </summary>
/// <remarks>
/// Stocké en texte et non en entier : la base reste lisible (« Livree » plutôt
/// que 3), et réordonner l'enum ne corromprait pas les données existantes.
/// </remarks>
public enum OrderStatus
{
    EnAttente,
    Validee,
    Expediee,
    Livree,
    Annulee,
}
