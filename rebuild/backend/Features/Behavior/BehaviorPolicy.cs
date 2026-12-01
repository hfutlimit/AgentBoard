using System.Text.Json.Nodes;

namespace AgentBoard.Rebuild.Behavior;

internal static class BehaviorPolicy
{
    private static readonly JsonObject Catalog = Load();
    private static JsonObject Load()
    {
        using var file = typeof(BehaviorPolicy).Assembly.GetManifestResourceStream("AgentBoard.Behavior.Presets.json")
            ?? throw new InvalidOperationException("Behavior preset catalog is missing.");
        return JsonNode.Parse(file)!.AsObject();
    }
    private static string Profile(string? type) => type switch
    {
        "proposal_clarify" or "clarify" => "proposal_clarify",
        "proposal_convert" or "convert" => "proposal_convert",
        "implementation" or "task_implement" or "dev" or "task" => "implementation",
        "qa" or "test" => "qa",
        "design_review" or "qa_review" or "implementation_review" or "task_review" or "review" => "review",
        "design" => "design",
        _ => "unknown"
    };

    public static bool IsKnown(string type) => Catalog["work_types"]!.AsArray().Any(t => t!.GetValue<string>() == type);

    public static JsonObject Defaults(string? type)
    {
        var value = Catalog["default"]!.DeepClone().AsObject();
        Merge(value, Catalog["profiles"]![Profile(type)]!["overrides"]!.AsObject());
        value["preset"] = "agentboard-default";
        value["preset_version"] = 1;
        value["sources"] = new JsonObject { ["system"] = true, ["project"] = false, ["project_agent"] = false,
            ["project_agent_work_type"] = false, ["legacy_agent_work_type"] = false };
        return value;
    }

    public static string? Validate(JsonObject values)
    {
        foreach (var (name, value) in values)
        {
            if (value is null) continue;
            if (name is "preparation" or "learning" or "collaboration")
            {
                if (value is not JsonObject flags || flags.Any(f => f.Value is not null &&
                    (!Catalog["default"]![name]!.AsObject().ContainsKey(f.Key) || f.Value is not JsonValue v || !v.TryGetValue<bool>(out _))))
                    return $"Invalid {name} behavior flags";
            }
            else if (name == "document_sources")
            {
                if (value is not JsonArray sources || sources.Any(s => s is not JsonObject src ||
                    src["type"]?.ToString() is not ("project_documents" or "linked_documents" or "mcp") ||
                    src.Any(f => f.Value is not null && (f.Value is not JsonValue v || !v.TryGetValue<string>(out _)))))
                    return "Invalid document_sources";
            }
            else if (name != "additional_instructions" || value is not JsonValue text || !text.TryGetValue<string>(out _))
                return $"Invalid behavior field: {name}";
        }
        return null;
    }

    public static void Merge(JsonObject target, JsonObject layer)
    {
        foreach (var (name, value) in layer)
        {
            if (value is null) continue;
            if (value is JsonObject group && target[name] is JsonObject original)
                Merge(original, group);
            else target[name] = value.DeepClone();
        }
    }

    public static string Preview(string type, JsonObject config, string? instructions)
    {
        List<string> sections = [Catalog["profiles"]![Profile(type)]!["duty"]!.ToString()];
        List<string> blocks = [];
        foreach (var (key, text) in Catalog["blocks"]!.AsObject())
        {
            var flag = key.Replace("learn_from_", "");
            if (new[] {"preparation", "collaboration", "learning"}.Any(group => config[group]?[flag]?.GetValue<bool>() == true))
                blocks.Add(text!.ToString());
        }
        if (blocks.Count > 0) sections.Add("【执行行为指引】\n" + string.Join("\n\n", blocks));
        List<string> sources = [];
        foreach (var source in config["document_sources"]!.AsArray())
        {
            var kind = source!["type"]!.ToString();
            var scope = source["scope"]?.ToString();
            sources.Add(kind switch {
                "project_documents" => "- 项目核心文档库（Project Documents）：包含全局架构、规范与约定。",
                "linked_documents" => "- 工作项关联文档（Linked Documents）：本工单绑定的需求与设计文档。",
                _ => $"- 外部 MCP 数据源 [{source["name"] ?? source["source_id"]}]{(string.IsNullOrEmpty(scope) ? "" : $" (检索范围: {scope})")}：如需外部上下文可通过 MCP 工具主动查询。"
            });
        }
        if (sources.Count > 0) sections.Add("【数据源与参考资料】\n" + string.Join("\n", sources));
        if (!string.IsNullOrWhiteSpace(instructions)) sections.Add("【项目级指引】\n" + instructions.Trim());
        var extra = config["additional_instructions"]?.ToString();
        if (!string.IsNullOrWhiteSpace(extra)) sections.Add("【补充指令】\n" + extra.Trim());
        return string.Join("\n\n---\n\n", sections);
    }
}
