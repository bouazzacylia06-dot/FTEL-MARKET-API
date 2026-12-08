using System.ComponentModel.DataAnnotations;
using FtelMarket.Api.Infrastructure;
using FtelMarket.Api.Infrastructure.Configurations;
using FtelMarket.Api.Infrastructure.Entities;
using FtelMarket.Api.Infrastructure.Flaky;
using FtelMarket.Api.Infrastructure.Flaky.Contracts;
using Microsoft.EntityFrameworkCore;

namespace FtelMarket.Api.Synchronization;

/// <summary>
/// Aligne la table <c>customers</c> sur les clients de flaky-api, qui fait foi :
/// création des nouveaux, mise à jour des modifiés, suppression des disparus.
/// </summary>
public class CustomerSynchronizer(
    FtelMarketDbContext dbContext,
    FlakyService flakyService,
    TimeProvider timeProvider,
    ILogger<CustomerSynchronizer> logger)
{
    private static readonly EmailAddressAttribute EmailValidator = new();

    /// <exception cref="FlakyApiException">
    /// flaky-api a échoué : la synchronisation est abandonnée et la base n'est pas modifiée.
    /// </exception>
    public async Task<SyncReport> SynchronizeAsync(CancellationToken cancellationToken)
    {
        // 1. Lecture complète AVANT toute écriture. Si une page échoue, l'exception
        //    remonte ici : on ne travaille jamais sur une liste partielle, qui
        //    ferait supprimer à tort tous les clients des pages manquantes.
        var fetchStart = timeProvider.GetTimestamp();
        var remoteCustomers = await flakyService.GetAllCustomersAsync(cancellationToken);
        var fetchDuration = timeProvider.GetElapsedTime(fetchStart);

        var persistStart = timeProvider.GetTimestamp();

        // 2. Tous les identifiants reçus, valides ou non : un client présent chez
        //    flaky-api mais momentanément invalide ne doit pas être supprimé chez nous.
        var remoteIds = remoteCustomers.Select(customer => customer.Id).ToHashSet();

        var validCustomers = new Dictionary<Guid, FlakyCustomer>(remoteCustomers.Count);
        var skipped = 0;
        foreach (var remote in remoteCustomers)
        {
            var error = Validate(remote) ?? (validCustomers.TryAdd(remote.Id, remote) ? null : "identifiant en double");
            if (error is not null)
            {
                skipped++;
                logger.LogWarning("Client flaky {ExternalId} ignoré : {Reason}", remote.Id, error);
            }
        }

        // 3. Clients locaux indexés par identifiant externe : recherche en O(1)
        //    au lieu d'une requête SQL par client reçu.
        var localCustomers = await dbContext.Customers.ToDictionaryAsync(customer => customer.ExternalId, cancellationToken);

        var created = 0;
        foreach (var (externalId, remote) in validCustomers)
        {
            if (localCustomers.TryGetValue(externalId, out var local))
            {
                Apply(remote, local);
            }
            else
            {
                dbContext.Customers.Add(new Customer
                {
                    ExternalId = externalId,
                    FirstName = remote.FirstName!.Trim(),
                    LastName = remote.LastName!.Trim(),
                    Email = remote.Email!.Trim(),
                    City = remote.City!.Trim(),
                });
                created++;
            }
        }

        var removed = localCustomers.Values.Where(local => !remoteIds.Contains(local.ExternalId)).ToList();
        dbContext.Customers.RemoveRange(removed);

        // EF Core compare chaque entité à son instantané d'origine : réaffecter la
        // même valeur ne compte pas comme une modification, et l'UPDATE ne porte
        // que sur les colonnes qui ont changé.
        dbContext.ChangeTracker.DetectChanges();
        var updated = dbContext.ChangeTracker.Entries<Customer>().Count(entry => entry.State == EntityState.Modified);

        // Un seul SaveChanges = une seule transaction : tout est appliqué, ou rien.
        await dbContext.SaveChangesAsync(cancellationToken);

        var report = new SyncReport(
            "customers",
            remoteCustomers.Count,
            created,
            updated,
            removed.Count,
            skipped,
            (long)fetchDuration.TotalMilliseconds,
            (long)timeProvider.GetElapsedTime(persistStart).TotalMilliseconds);

        logger.LogInformation(
            "Synchronisation des clients terminée : {Received} reçus, {Created} créés, {Updated} modifiés, {Deleted} supprimés, {Skipped} ignorés (API {FetchMilliseconds} ms, base {PersistMilliseconds} ms)",
            report.Received, report.Created, report.Updated, report.Deleted, report.Skipped,
            report.FetchMilliseconds, report.PersistMilliseconds);

        return report;
    }

    /// <summary>Renvoie la raison du rejet, ou <c>null</c> si le client est exploitable.</summary>
    private static string? Validate(FlakyCustomer remote) => remote switch
    {
        { Id: var id } when id == Guid.Empty => "identifiant vide",
        { FirstName: var value } when !IsValidText(value, CustomerConfiguration.NameMaxLength) => "prénom manquant ou trop long",
        { LastName: var value } when !IsValidText(value, CustomerConfiguration.NameMaxLength) => "nom manquant ou trop long",
        { Email: var value } when !IsValidText(value, CustomerConfiguration.EmailMaxLength) || !EmailValidator.IsValid(value!.Trim()) => "e-mail manquant, invalide ou trop long",
        { City: var value } when !IsValidText(value, CustomerConfiguration.CityMaxLength) => "ville manquante ou trop longue",
        _ => null,
    };

    private static bool IsValidText(string? value, int maxLength) =>
        !string.IsNullOrWhiteSpace(value) && value.Trim().Length <= maxLength;

    private static void Apply(FlakyCustomer remote, Customer local)
    {
        local.FirstName = remote.FirstName!.Trim();
        local.LastName = remote.LastName!.Trim();
        local.Email = remote.Email!.Trim();
        local.City = remote.City!.Trim();
    }
}
