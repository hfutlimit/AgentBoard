using Microsoft.AspNetCore.Mvc.ApplicationModels;

namespace AgentBoard.Rebuild;

/// <summary>Keep one owner for each API route while hosting shared and rebuilt features together.</summary>
internal sealed class RebuildActionConvention : IApplicationModelConvention
{
    private static readonly HashSet<string> ReplacedControllers =
    [
        "Documents", "DocumentFolders", "DocumentComments", "ApiKeys", "Search",
        "ReviewStats", "AuditLogs", "Members", "Webhooks"
    ];

    private static readonly Dictionary<string, HashSet<string>> ReplacedActions = new()
    {
        ["Admin"] = ["ListUsers", "SetUserAdmin", "ListProjects"],
        ["Auth"] = ["Register", "Login"],
        ["Epics"] = ["CreateStory", "Create"],
        ["Notifications"] = ["MarkRead", "MarkAllRead"],
        ["Projects"] =
        [
            "Center", "ProjectEpic", "CreateProjectSchedule", "ProjectSchedules", "Stats",
            "Export", "Import", "List", "Archive", "Unarchive", "BulkArchive", "BulkUnarchive"
        ],
        ["Sprints"] = ["Activate", "Complete", "Delete"],
        ["Stories"] = ["ListTasks", "CreateTask", "Create"],
        ["TaskDependencies"] = ["Create", "List"],
        ["TaskSearch"] = ["Search"],
        ["Tasks"] = ["List", "Create", "Get", "Update", "UpdateStatus", "BulkUpdate", "GenerateSubtasks"],
        ["UserProjects"] = ["MyProjects"]
    };

    public void Apply(ApplicationModel model)
    {
        var sharedAssembly = typeof(AgentBoard.Api.Features.Health.HealthController).Assembly;
        foreach (var controller in model.Controllers.Where(c => c.ControllerType.Assembly == sharedAssembly).ToArray())
        {
            if (ReplacedControllers.Contains(controller.ControllerName))
            {
                model.Controllers.Remove(controller);
                continue;
            }
            if (!ReplacedActions.TryGetValue(controller.ControllerName, out var replaced)) continue;
            foreach (var action in controller.Actions.Where(a => replaced.Contains(a.ActionName)).ToArray())
                controller.Actions.Remove(action);
        }
    }
}
