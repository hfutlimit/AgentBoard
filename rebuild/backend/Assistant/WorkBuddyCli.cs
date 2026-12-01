using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace AgentBoard.Rebuild.Assistant;

internal static class WorkBuddyCli
{
    public static async Task<AssistantReply> AskAsync(string node, string script, string directory,
        string model, string instructions, string question, object snapshot, CancellationToken ct)
    {
        if (!Path.IsPathFullyQualified(script) || !File.Exists(script))
            throw new WorkBuddyFailure(503, "配置的 WorkBuddy CLI 路径不存在。");
        Directory.CreateDirectory(directory);
        var start = new ProcessStartInfo {
            FileName = node, WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in new[] {
            script, "--print", "--output-format", "json", "--model", model, "--max-turns", "1",
            "--tools", "", "--strict-mcp-config", "--mcp-config", "{\"mcpServers\":{}}",
            "--setting-sources", "user", "--no-session-persistence", "--system-prompt", instructions
        }) start.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (System.ComponentModel.Win32Exception) { throw new WorkBuddyFailure(503, "无法启动本地 WorkBuddy CLI。"); }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(90));
        using var registration = deadline.Token.Register(() => {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
        });
        try
        {
            // Drain both pipes concurrently so a verbose provider cannot deadlock the child.
            var output = Capture(process.StandardOutput);
            var errors = Capture(process.StandardError);
            await process.StandardInput.WriteAsync(JsonSerializer.Serialize(new { question, snapshot }));
            process.StandardInput.Close();
            await process.WaitForExitAsync(deadline.Token);
            var diagnostic = await errors;
            var json = await output;
            if (diagnostic?.Contains("Authentication required", StringComparison.OrdinalIgnoreCase) == true ||
                json?.StartsWith("Authentication required", StringComparison.OrdinalIgnoreCase) == true)
                throw new WorkBuddyFailure(503, "WorkBuddy CLI 需要登录。请在运行 AgentBoard 的系统账号中打开该 CLI 并完成 /login。");
            if (process.ExitCode != 0 || json is null)
                throw new WorkBuddyFailure(502, "WorkBuddy CLI 调用失败，请检查本机登录状态和模型可用性。");
            using var result = JsonDocument.Parse(json);
            var root = result.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("is_error", out var error) && error.ValueKind == JsonValueKind.True
                || !root.TryGetProperty("result", out var text) || text.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(text.GetString()))
                throw new WorkBuddyFailure(502, "WorkBuddy CLI 没有返回模型回答。");
            string? usedModel = null;
            if (root.TryGetProperty("modelUsage", out var models) && models.ValueKind == JsonValueKind.Object)
                foreach (var item in models.EnumerateObject()) { usedModel = item.Name; break; }
            return new(text.GetString()!, usedModel ?? model);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new WorkBuddyFailure(504, "WorkBuddy CLI 响应超时。"); }
        catch (JsonException) { throw new WorkBuddyFailure(502, "无法解析 WorkBuddy CLI 的响应。"); }
        catch (IOException) { throw new WorkBuddyFailure(502, "WorkBuddy CLI 提前结束。"); }
    }

    private static async Task<string?> Capture(StreamReader reader)
    {
        const int limit = 256 * 1024;
        var value = new StringBuilder();
        char[] buffer = new char[4096];
        bool overflow = false;
        int length;
        while ((length = await reader.ReadAsync(buffer)) != 0)
        {
            if (value.Length + length > limit) overflow = true;
            if (!overflow) value.Append(buffer, 0, length);
        }
        return overflow ? null : value.ToString();
    }
}
