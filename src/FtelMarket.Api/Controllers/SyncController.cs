using FtelMarket.Api.Infrastructure.Flaky;
using FtelMarket.Api.Models;
using FtelMarket.Api.Synchronization;
using Microsoft.AspNetCore.Mvc;

namespace FtelMarket.Api.Controllers;

/// <summary>
/// Déclenchement manuel des synchronisations avec flaky-api.
/// </summary>
[ApiController]
[Route("api/sync")]
public class SyncController(ILogger<SyncController> logger) : ControllerBase
{
    /// <summary>Synchronise les clients depuis flaky-api.</summary>
    /// <response code="200">Synchronisation appliquée ; le bilan détaille les changements.</response>
    /// <response code="502">flaky-api a échoué : rien n'a été modifié en base.</response>
    [HttpPost("customers")]
    [ProducesResponseType<SyncReport>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<SyncReport>> SynchronizeCustomers(
        [FromServices] CustomerSynchronizer synchronizer, CancellationToken cancellationToken)
    {
        try
        {
            return await synchronizer.SynchronizeAsync(cancellationToken);
        }
        catch (FlakyApiException exception)
        {
            // Error et non Warning : la synchronisation n'a pas eu lieu, il faut le voir.
            logger.LogError(exception, "Synchronisation des {Resource} annulée : flaky-api a échoué", "customers");

            // 502 Bad Gateway : c'est le service en amont qui est en faute, pas la requête du client.
            return StatusCode(
                StatusCodes.Status502BadGateway,
                new ErrorResponse($"Synchronisation annulée, aucune donnée modifiée. {exception.Message}"));
        }
    }
}
