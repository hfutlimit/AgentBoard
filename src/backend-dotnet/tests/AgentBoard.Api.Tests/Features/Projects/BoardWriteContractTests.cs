using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgentBoard.Api.Tests.Infrastructure;
using AgentBoard.Application.Identity;
using AgentBoard.Domain.Entities;
using AgentBoard.Domain.Identity;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace AgentBoard.Api.Tests.Features.Projects;

public sealed class BoardWriteContractTests(ApiWebApplicationFactory factory) : IClassFixture<ApiWebApplicationFactory>
{
    private (HttpClient Client, int Project, int TaskId) Setup()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var admin = User.Create(Guid.NewGuid().ToString("N"), "test-hash", true, DateTime.UtcNow);
        var project = new Project { Name = Guid.NewGuid().ToString("N"), CreatedAt = DateTime.UtcNow };
        db.AddRange(admin, project);
        db.SaveChanges();
        var task = new TaskItem { Title = "review", ProjectId = project.Id, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
        db.Add(task);
        db.SaveChanges();
        var client = factory.CreateClient();
        var token = scope.ServiceProvider.GetRequiredService<ITokenService>().IssueToken(admin.Id);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return (client, project.Id, task.Id);
    }

    [Fact]
    public async Task Revision_writes_preserve_omitted_fields_and_restore_selected_snapshot()
    {
        var (client, project, _) = Setup();
        var create = await client.PostAsJsonAsync("/api/documents", new { project_id = project, title = "A", content = "one" });
        var doc = await create.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(doc.GetProperty("current_revision_id").GetInt32() > 0);
        var path = "/api/documents/" + doc.GetProperty("id").GetInt32() + "/revisions";
        var edit = new { expected_revision_number = 1, content = "two", change_note = "edit" };
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync(path, edit)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(path, edit)).StatusCode);
        var rename = await client.PostAsJsonAsync(path, new { expected_revision_number = 2, title = "B", change_note = "rename" });
        var renamed = await rename.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("two", renamed.GetProperty("content").GetString());
        Assert.Equal("B", renamed.GetProperty("title").GetString());
        var restore = await client.PostAsJsonAsync(path + "/restore", new { revision_number = 1, change_note = "restore" });
        var restored = await restore.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(4, restored.GetProperty("current_revision_number").GetInt32());
        Assert.Equal("one", restored.GetProperty("content").GetString());
        Assert.Equal("A", restored.GetProperty("title").GetString());
        var snapshot = await client.GetFromJsonAsync<JsonElement>(path + "/4");
        Assert.Equal(snapshot.GetProperty("id").GetInt32(), restored.GetProperty("current_revision_id").GetInt32());
        Assert.Equal(1, snapshot.GetProperty("restored_from_revision").GetInt32());
    }

    [Fact]
    public async Task All_status_writes_require_review_and_a_completion_reason()
    {
        var (client, _, id) = Setup();
        var path = $"/api/tasks/{id}";
        var done = new { status = "done", status_reason = "completed" };
        var batch = new { task_ids = new[] { id }, status = "done", status_reason = "completed" };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(path + "/status", done)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PatchAsJsonAsync(path, done)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PatchAsJsonAsync("/api/tasks/bulk", batch)).StatusCode);
        (await client.PatchAsJsonAsync(path, new { status = "in_progress" })).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync(path + "/status", new { status = "in_review" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PatchAsJsonAsync(path, new { status = "done" })).StatusCode);
        (await client.PatchAsJsonAsync("/api/tasks/bulk", batch)).EnsureSuccessStatusCode();
        (await client.PatchAsJsonAsync(path, new { status = "in_progress" })).EnsureSuccessStatusCode();
        var reopened = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(JsonValueKind.Null, reopened.GetProperty("status_reason").ValueKind);
    }
}
