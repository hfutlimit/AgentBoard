using AgentBoard.Application.Abstractions;
using AgentBoard.Domain.Common;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild;

internal sealed class WorkspaceAuthorization(ICurrentUser actor, IProjectAccessService access, AppDbContext db) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var action = (ControllerActionDescriptor)context.ActionDescriptor;
        if (action.ControllerName is "Health" or "Meta" or "RealtimeNotifications" ||
            (action.ControllerName == "Identity" && action.ActionName is "Register" or "Login"))
        {
            await next();
            return;
        }
        if (actor.UserId is null)
        {
            context.Result = new UnauthorizedObjectResult(new { detail = "unauthorized" });
            return;
        }
        if (action.ControllerTypeInfo.Assembly == typeof(AgentBoard.Api.Features.Health.HealthController).Assembly)
        {
            var ct = context.HttpContext.RequestAborted;
            object? Arg(string key) => context.ActionArguments.TryGetValue(key, out var value) ? value : null;
            if (action.ControllerName == "Sprints")
            {
                var pid = Arg("projectId") as int?;
                if (Arg("id") is int sprint)
                    pid = await db.Sprints.Where(s => s.Id == sprint).Select(s => (int?)s.ProjectId).SingleOrDefaultAsync(ct)
                        ?? throw new NotFoundException("sprint not found");
                if (pid is int project)
                {
                    if (HttpMethods.IsGet(context.HttpContext.Request.Method)) await access.RequireProjectReadAsync(project, ct);
                    else await access.RequireProjectWriteAsync(project, ct);
                }
            }
        }
        await next();
    }
}
