using iucs.meettomanage.application.Common.Exceptions;
using Microsoft.AspNetCore.Mvc.Filters;

namespace iucs.meettomanage.api.Tenancy;

/// <summary>Rejects the request with 403 when the platform operator has switched AI off for the tenant.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class RequiresAiAttribute : Attribute, IAsyncActionFilter
{
    public const string DisabledMessage = "AI features are disabled for this academy.";

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (context.HttpContext.RequestServices.GetService<TenantContext>() is { TenantId: not null, AiEnabled: false })
            throw new ForbiddenException(DisabledMessage);
        await next();
    }
}
