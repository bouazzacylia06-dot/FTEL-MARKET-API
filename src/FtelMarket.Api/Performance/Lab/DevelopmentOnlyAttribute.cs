using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace FtelMarket.Api.Performance.Lab;

/// <summary>
/// Réserve un contrôleur à l'environnement de développement : ailleurs, ses
/// routes répondent 404 comme si elles n'existaient pas.
/// </summary>
/// <remarks>
/// Le laboratoire vide des tables et régénère la base : il ne doit jamais être
/// joignable en production.
/// </remarks>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class DevelopmentOnlyAttribute : Attribute, IResourceFilter
{
    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        var environment = context.HttpContext.RequestServices.GetRequiredService<IHostEnvironment>();

        if (!environment.IsDevelopment())
        {
            context.Result = new NotFoundResult();
        }
    }

    public void OnResourceExecuted(ResourceExecutedContext context)
    {
    }
}
