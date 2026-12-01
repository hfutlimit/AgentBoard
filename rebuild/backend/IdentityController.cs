using System.Text.Json;
using System.Text.RegularExpressions;
using AgentBoard.Application.Abstractions;
using AgentBoard.Application.Board;
using AgentBoard.Application.Identity;
using AgentBoard.Application.Identity.Dtos;
using AgentBoard.Domain.Common;
using AgentBoard.Domain.Entities;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild;

[ApiController, Route("api")]
public sealed class IdentityController(AppDbContext db, IUserService users, ITokenService tokens,
    IApiKeyProvider keys, ICurrentUser actor, IConfiguration config) : ControllerBase
{
    public sealed record Credentials(string Username, string Password);
    public sealed record KeyInput(string? Name, string[]? Permissions, bool? Enabled, string? AgentRef);

    [HttpPost("auth/register")]
    public async Task<IActionResult> Register(Credentials input, CancellationToken ct)
    {
        var name = input.Username.Trim();
        if (name.Length is 0 or > 64) throw new InvalidValueException("username must be 1-64 characters");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var first = !await db.Users.AnyAsync(ct);
        if (!first && !config.GetValue("AgentBoard:AllowRegistration", true))
            return StatusCode(403, new { detail = "registration is disabled" });
        var user = await users.CreateAsync(new CreateUserRequest(name, input.Password, first), ct);
        await transaction.CommitAsync(ct);
        return StatusCode(201, new { user.Id, user.Username, user.IsAdmin, token = tokens.IssueToken(user.Id) });
    }

    [HttpPost("auth/login")]
    public async Task<IActionResult> Login(Credentials input, CancellationToken ct)
    {
        var user = await users.GetByUsernameAsync(input.Username, ct);
        if (user is null || !await users.VerifyPasswordAsync(user.Id, input.Password, ct))
            return Unauthorized(new { detail = "invalid username or password" });
        return Ok(new { user.Id, user.Username, user.IsAdmin, token = tokens.IssueToken(user.Id) });
    }

    [HttpGet("auth/introspect")]
    public IActionResult Inspect([FromQuery(Name = "required_permission")] string? required)
    {
        if (actor.UserId is null) return Unauthorized(new { detail = "unauthorized" });
        var scheme = User.FindFirst("auth_scheme")?.Value;
        var permissions = scheme == "api_key" ? User.FindAll("api_key_permission").Select(c => c.Value).ToArray() : ["api:read", "api:write"];
        if (required is not null && scheme == "api_key" && !LocalAuthentication.Grants(User, required)) return StatusCode(403, new { detail = "permission denied" });
        return Ok(new
        {
            id = actor.UserId,
            actor.Username,
            actor.IsAdmin,
            auth_scheme = scheme,
            permissions,
            api_key_id = int.TryParse(User.FindFirst("api_key_id")?.Value, out var id) ? (int?)id : null,
            api_key_prefix = User.FindFirst("api_key_prefix")?.Value,
            agent_ref = User.FindFirst("agent_ref")?.Value
        });
    }

    [HttpGet("api-keys")]
    public async Task<IActionResult> Keys(CancellationToken ct)
    {
        var rows = await (from key in OwnedKeys()
                          join agent in db.Agents on key.AgentRegistryId equals (int?)agent.Id into agents
                          from agent in agents.DefaultIfEmpty()
                          orderby key.Id descending
                          select new { Key = key, Reference = agent == null ? null : agent.AgentId }).ToListAsync(ct);
        return Ok(new { items = rows.Select(k => KeyView(k.Key, k.Reference)) });
    }

    [HttpGet("api-keys/{id:int}")]
    public async Task<IActionResult> Key(int id, CancellationToken ct) =>
        Ok(await KeyDetails(await FindKey(id, ct), ct));

    [HttpPost("api-keys")]
    public async Task<IActionResult> CreateKey(KeyInput input, CancellationToken ct)
    {
        var uid = RequireSession();
        if (input.Name?.Trim().Length is null or 0 or > 100) throw new InvalidValueException("name must be 1-100 characters");
        var permissions = Normalize(input.Permissions ?? ["api:read"]);
        var agentId = await AgentId(input.AgentRef, uid, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var (dto, plaintext) = await keys.CreateApiKeyAsync(uid, input.Name, JsonSerializer.Serialize(permissions), ct);
        var key = await FindKey(dto.Id, ct);
        key.AgentRegistryId = agentId;
        db.Entry(key).Property("UpdatedAt").CurrentValue = key.CreatedAt;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        var response = await KeyDetails(key, ct);
        response["key"] = plaintext;
        return StatusCode(201, response);
    }

    [HttpPatch("api-keys/{id:int}")]
    public async Task<IActionResult> UpdateKey(int id, KeyInput input, CancellationToken ct)
    {
        var key = await FindKey(id, ct);
        if (input.Name is not null)
        {
            if (input.Name.Trim().Length is 0 or > 100) throw new InvalidValueException("invalid key name");
            key.Name = input.Name.Trim();
        }
        if (input.Permissions is not null) key.Scopes = JsonSerializer.Serialize(Normalize(input.Permissions));
        if (input.Enabled is bool enabled)
        {
            if (enabled && db.Entry(key).Property<DateTime?>("RevokedAt").CurrentValue.HasValue)
                throw new InvalidValueException("revoked API key cannot be re-enabled");
            key.Enabled = enabled;
        }
        if (input.AgentRef is not null) key.AgentRegistryId = await AgentId(input.AgentRef, key.UserId, ct);
        db.Entry(key).Property("UpdatedAt").CurrentValue = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return Ok(await KeyDetails(key, ct));
    }

    [HttpDelete("api-keys/{id:int}")]
    public async Task<IActionResult> DeleteKey(int id, CancellationToken ct)
    {
        var key = await FindKey(id, ct);
        key.Enabled = false;
        db.Entry(key).Property("RevokedAt").CurrentValue ??= DateTime.UtcNow;
        db.Entry(key).Property("UpdatedAt").CurrentValue = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private int RequireSession()
    {
        if (User.FindFirst("auth_scheme")?.Value == "api_key") throw new ForbiddenException("session login required to manage API keys");
        return actor.UserId ?? throw new UnauthorizedException();
    }
    private IQueryable<ApiKey> OwnedKeys()
    {
        var uid = RequireSession();
        return db.ApiKeys.Where(k => k.UserId == uid);
    }
    private async Task<ApiKey> FindKey(int id, CancellationToken ct) =>
        await OwnedKeys().SingleOrDefaultAsync(k => k.Id == id, ct) ?? throw new NotFoundException("api key not found");
    private async Task<int?> AgentId(string? reference, int uid, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(reference)) return null;
        return await db.Agents.Where(a => a.UserId == uid && a.AgentId == reference).Select(a => (int?)a.Id).SingleOrDefaultAsync(ct)
            ?? throw new InvalidValueException("unknown agent_ref for this account");
    }
    private static string[] Normalize(string[] permissions)
    {
        if (permissions.Length > 100 || permissions.Any(x => x is null || x.Length > 120 ||
            !Regex.IsMatch(x, @"^[a-z][a-z0-9_-]*(?::[a-z0-9_*.-]+)+$", RegexOptions.NonBacktracking)))
            throw new InvalidValueException("permissions must be namespaced strings");
        return permissions.Distinct().Order(StringComparer.Ordinal).ToArray();
    }
    private async Task<Dictionary<string, object?>> KeyDetails(ApiKey key, CancellationToken ct)
    {
        var reference = key.AgentRegistryId is int id ? await db.Agents.Where(a => a.Id == id).Select(a => a.AgentId).SingleOrDefaultAsync(ct) : null;
        return KeyView(key, reference);
    }
    private Dictionary<string, object?> KeyView(ApiKey key, string? reference) => new()
    {
        ["id"] = key.Id,
        ["name"] = key.Name,
        ["prefix"] = key.KeyPrefix,
        ["enabled"] = key.Enabled,
        ["permissions"] = JsonSerializer.Deserialize<string[]>(key.Scopes),
        ["agent_registry_id"] = key.AgentRegistryId,
        ["created_at"] = key.CreatedAt,
        ["last_used_at"] = key.LastUsedAt,
        ["agent_ref"] = reference,
        ["updated_at"] = db.Entry(key).Property<DateTime?>("UpdatedAt").CurrentValue ?? key.CreatedAt,
        ["revoked_at"] = db.Entry(key).Property<DateTime?>("RevokedAt").CurrentValue
    };
}
