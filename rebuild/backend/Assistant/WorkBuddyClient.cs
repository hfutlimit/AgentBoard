using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace AgentBoard.Rebuild.Assistant;

public sealed record AssistantReply(string Answer, string Model);
internal sealed record Message(string Role, string Content);
internal sealed record Choice(Message? Message);
internal sealed record Completion(string? Model, Choice[]? Choices);

internal sealed class WorkBuddyFailure(int status, string detail) : Exception(detail)
{
    public int Status { get; } = status;
}

internal sealed class WorkBuddyClient(IHttpClientFactory clients, IConfiguration settings)
{
    public string Model => settings["WorkBuddy:Model"] ?? "deepseek-v4.1-flash";
    public bool IsConfigured => !string.IsNullOrWhiteSpace(settings["WorkBuddy:ApiKey"]) || File.Exists(settings["WorkBuddy:CliPath"]);

    public async Task<AssistantReply> AskAsync(string question, object snapshot, CancellationToken ct)
    {
        if (!IsConfigured)
            throw new WorkBuddyFailure(503, "管理员助手尚未配置 WorkBuddy API Key。");
        const string instructions = """
            你是 AgentBoard 管理员的只读助手。用中文简洁回答。根据本次请求的运行快照分析请求量、错误或工作进展。
            引用实际数值，区分观测与推断。P95 取最近最多 256 条请求，平均耗时和计数从启动时累计。
            缺少历史或数据时如实说明。你无法执行命令或修改数据，也没有访问密钥和用户数据的能力。
            """;
        if (string.IsNullOrWhiteSpace(settings["WorkBuddy:ApiKey"]) && settings["WorkBuddy:CliPath"] is { } script)
        {
            return await WorkBuddyCli.AskAsync(settings["WorkBuddy:NodePath"] ?? "node", script,
                Path.Combine(settings["Rebuild:DataDirectory"]!, "assistant"), Model, instructions, question, snapshot, ct);
        }
        var client = clients.CreateClient("WorkBuddy");
        client.Timeout = TimeSpan.FromSeconds(75);
        client.MaxResponseContentBufferSize = 512 * 1024;
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://www.codebuddy.cn/v2/chat/completions");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings["WorkBuddy:ApiKey"]);
        request.Content = JsonContent.Create(new {
            model = Model, stream = false, max_tokens = 1200,
            messages = new[] {
                new Message("system", instructions),
                new Message("user", JsonSerializer.Serialize(new { question, snapshot }))
            }
        });
        try
        {
            using var response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                var status = response.StatusCode == HttpStatusCode.TooManyRequests ? 429 : 502;
                throw new WorkBuddyFailure(status, $"WorkBuddy 返回 HTTP {(int)response.StatusCode}，请检查模型服务、密钥和额度。");
            }
            var result = await response.Content.ReadFromJsonAsync<Completion>(cancellationToken: ct);
            var answer = result?.Choices?.FirstOrDefault()?.Message?.Content?.Trim();
            if (string.IsNullOrEmpty(answer))
                throw new WorkBuddyFailure(502, "WorkBuddy 返回的响应中没有回答。");
            return new(answer, result?.Model ?? Model);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new WorkBuddyFailure(504, "WorkBuddy 响应超时，请重试。"); }
        catch (HttpRequestException) { throw new WorkBuddyFailure(502, "无法连接 WorkBuddy。"); }
        catch (JsonException) { throw new WorkBuddyFailure(502, "WorkBuddy 返回了无法读取的响应。"); }
    }
}
