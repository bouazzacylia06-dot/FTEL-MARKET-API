using System.ComponentModel.DataAnnotations;

namespace FtelMarket.Api.Infrastructure.Flaky;

/// <summary>
/// Paramétrage de l'API tierce « flaky-api », lu dans la section
/// <c>FlakySettings</c> de la configuration.
/// </summary>
/// <remarks>
/// Validé au démarrage (<c>ValidateOnStart</c>) : si la section manque, l'application
/// refuse de démarrer au lieu d'échouer plus tard, au premier appel.
/// </remarks>
public sealed class FlakySettings
{
    /// <summary>
    /// Adresse de base de l'API, terminée par un « / » (ex. <c>http://localhost:8080/</c>).
    /// </summary>
    [Required(AllowEmptyStrings = false)]
    [Url]
    public string BaseAddress { get; set; } = string.Empty;
}
