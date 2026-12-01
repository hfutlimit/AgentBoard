using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using AgentBoard.Application.Identity;
using AgentBoard.Domain.Entities;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AgentBoard.Rebuild;

internal sealed class LocalAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger, UrlEncoder encoder, AppDbContext db, ITokenService tokens)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    internal static bool Grants(ClaimsPrincipal user, string required)
    {
        var permissions = user.FindAll("api_key_permission").Select(c => c.Value);
        return permissions.Contains(required, StringComparer.Ordinal) || permissions.Contains(required.Split(':')[0] + ":*", StringComparer.Ordinal);
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var auth = Request.Headers.Authorization.ToString();
        string? raw = auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? auth[7..].Trim() : null;
        if (raw is null && Request.Path.StartsWithSegments("/hubs")) raw = Request.Query["access_token"];
        if (raw is null && Request.Path == "/ws/agents") raw = Request.Query["token"];
        if (string.IsNullOrEmpty(raw)) return AuthenticateResult.NoResult();
        var ct = Context.RequestAborted;
        ApiKey? key = null;
        int? id;
        if (raw.StartsWith("abk_", StringComparison.Ordinal))
        {
            var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
            key = await db.ApiKeys.SingleOrDefaultAsync(k => k.Enabled && k.KeyHash == digest, ct);
            id = key?.UserId;
        }
        else id = tokens.ValidateToken(raw);
        if (id is null) return AuthenticateResult.Fail("Invalid credential");
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id, ct);
        if (user is null) return AuthenticateResult.Fail("Invalid credential");
        var claims = new List<Claim> { new("uid", user.Id.ToString()), new("username", user.Username),
            new("is_admin", user.IsAdmin.ToString()), new("auth_scheme", key is null ? "bearer" : "api_key") };
        if (key is not null)
        {
            if (key.LastUsedAt is null || key.LastUsedAt < DateTime.UtcNow.AddMinutes(-1))
                await db.ApiKeys.Where(k => k.Id == key.Id && k.Enabled).ExecuteUpdateAsync(p => p.SetProperty(k => k.LastUsedAt, DateTime.UtcNow), ct);
            claims.Add(new("api_key_id", key.Id.ToString()));
            claims.Add(new("api_key_prefix", key.KeyPrefix));
            if (key.AgentRegistryId is int agentId)
            {
                var agent = await db.Agents.Where(a => a.Id == agentId && a.UserId == key.UserId && a.Enabled).Select(a => a.AgentId).SingleOrDefaultAsync(ct);
                if (agent is null) return AuthenticateResult.Fail("Bound agent is unavailable");
                claims.Add(new("agent_registry_id", agentId.ToString()));
                claims.Add(new("agent_ref", agent));
            }
            foreach (var permission in JsonSerializer.Deserialize<string[]>(key.Scopes) ?? [])
                claims.Add(new("api_key_permission", permission));
        }
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name));
    }
}
