using EdgeAI.Application.Audit;
using EdgeAI.Domain.Enums;
using Microsoft.AspNetCore.Mvc.Filters;

namespace EdgeAI.API.Filters;

/// <summary>Marks an endpoint as auditable: action name and the entity type whose id is in the route ("id" by default).</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class AuditAttribute(string action, string? entityType = null, string routeIdName = "id") : Attribute
{
    public string Action { get; } = action;
    public string? EntityType { get; } = entityType;
    public string RouteIdName { get; } = routeIdName;
}

/// <summary>
/// Writes an audit row for every [Audit] endpoint after it completes, with the HTTP outcome. Services that already
/// write a richer audit entry (e.g. auth.login) do not use the attribute, so each action is audited exactly once.
/// </summary>
public sealed class AuditActionFilter(IAuditWriter audit) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var attribute = context.ActionDescriptor.EndpointMetadata.OfType<AuditAttribute>().FirstOrDefault();
        if (attribute is null)
        {
            await next();
            return;
        }

        var executed = await next();
        var status = context.HttpContext.Response.StatusCode;
        Guid? entityId = context.RouteData.Values.TryGetValue(attribute.RouteIdName, out var raw) && Guid.TryParse(raw?.ToString(), out var id) ? id : null;
        var outcome = executed.Exception is not null && !executed.ExceptionHandled ? AuditOutcome.Failed
            : status is 401 or 403 ? AuditOutcome.Denied
            : status >= 400 ? AuditOutcome.Failed
            : AuditOutcome.Success;

        var details = new
        {
            Method = context.HttpContext.Request.Method,
            Path = context.HttpContext.Request.Path.Value,
            Status = status,
            Error = executed.Exception?.GetType().Name,
        };
        await audit.WriteAsync(new AuditEntry(attribute.Action, attribute.EntityType, entityId, outcome, details), context.HttpContext.RequestAborted);
    }
}
