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
public class SyncController(SynchronizationLock synchronizationLock, ILogger<SyncController> logger) : ControllerBase
{
    /// <summary>Synchronise les clients depuis flaky-api.</summary>
    /// <response code="200">Synchronisation appliquée ; le bilan détaille les changements.</response>
    /// <response code="409">Une synchronisation est déjà en cours.</response>
    /// <response code="502">flaky-api a échoué : rien n'a été modifié en base.</response>
    [HttpPost("customers")]
    [ProducesResponseType<SyncReport>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status502BadGateway)]
    public Task<ActionResult<SyncReport>> SynchronizeCustomers(
        [FromServices] CustomerSynchronizer synchronizer, CancellationToken cancellationToken) =>
        RunAsync("customers", () => synchronizer.SynchronizeAsync(cancellationToken));

    /// <summary>Synchronise les produits importés depuis flaky-api.</summary>
    /// <response code="200">Synchronisation appliquée ; le bilan détaille les changements.</response>
    /// <response code="409">Une synchronisation est déjà en cours.</response>
    /// <response code="502">flaky-api a échoué : rien n'a été modifié en base.</response>
    [HttpPost("products")]
    [ProducesResponseType<SyncReport>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status502BadGateway)]
    public Task<ActionResult<SyncReport>> SynchronizeProducts(
        [FromServices] ProductSynchronizer synchronizer, CancellationToken cancellationToken) =>
        RunAsync("products", () => synchronizer.SynchronizeAsync(cancellationToken));

    /// <summary>Synchronise les commandes depuis flaky-api (après les clients et les produits).</summary>
    /// <response code="200">Synchronisation appliquée ; le bilan détaille les changements.</response>
    /// <response code="409">Une synchronisation est déjà en cours.</response>
    /// <response code="502">flaky-api a échoué : rien n'a été modifié en base.</response>
    [HttpPost("orders")]
    [ProducesResponseType<SyncReport>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status502BadGateway)]
    public Task<ActionResult<SyncReport>> SynchronizeOrders(
        [FromServices] OrderSynchronizer synchronizer, CancellationToken cancellationToken) =>
        RunAsync("orders", () => synchronizer.SynchronizeAsync(cancellationToken));

    /// <summary>
    /// Exécute une synchronisation, une seule à la fois (sinon 409), et traduit
    /// un échec de flaky-api en 502.
    /// </summary>
    private async Task<ActionResult<SyncReport>> RunAsync(string resource, Func<Task<SyncReport>> synchronize)
    {
        using var acquired = synchronizationLock.TryAcquire();
        if (acquired is null)
        {
            logger.LogWarning("Synchronisation des {Resource} refusée : une autre synchronisation est en cours", resource);
            return Conflict(new ErrorResponse("Une synchronisation est déjà en cours, réessayez dans quelques instants."));
        }

        try
        {
            return await synchronize();
        }
        catch (FlakyApiException exception)
        {
            // Error et non Warning : la synchronisation n'a pas eu lieu, il faut le voir.
            logger.LogError(exception, "Synchronisation des {Resource} annulée : flaky-api a échoué", resource);

            // 502 Bad Gateway : c'est le service en amont qui est en faute, pas la requête du client.
            return StatusCode(
                StatusCodes.Status502BadGateway,
                new ErrorResponse($"Synchronisation annulée, aucune donnée modifiée. {exception.Message}"));
        }
    }
}
