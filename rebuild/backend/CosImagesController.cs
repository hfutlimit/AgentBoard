using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AgentBoard.Application.Abstractions;
using Microsoft.AspNetCore.Mvc;

namespace AgentBoard.Rebuild;

[ApiController, Route("api/projects/{project:int}/cos")]
public sealed class CosImagesController(IConfiguration settings, IProjectAccessService access, IHttpClientFactory clients) : ControllerBase
{
    private const long MaxBytes = 10 * 1024 * 1024;
    private static readonly IReadOnlyDictionary<string, string> Extensions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    { ["image/png"] = ".png", ["image/jpeg"] = ".jpg", ["image/gif"] = ".gif", ["image/webp"] = ".webp" };
    private static readonly string[] Keys = ["COS_SECRET_ID", "COS_SECRET_KEY", "COS_BUCKET", "COS_REGION"];
    private string Setting(string name) => (settings[name] ?? "").Trim();
    private string? ConfigurationError()
    {
        var missing = Keys.Where(k => Setting(k).Length == 0).ToArray();
        if (missing.Length > 0) return "missing env: " + string.Join(", ", missing);
        return Keys.Skip(2).Any(k => !Regex.IsMatch(Setting(k), "^[a-z0-9][a-z0-9-]{0,62}$"))
            ? "invalid COS bucket or region" : null;
    }

    [HttpGet("config")]
    public async Task<IActionResult> Config(int project, CancellationToken ct)
    {
        await access.RequireProjectReadAsync(project, ct);
        var error = ConfigurationError();
        return Ok(new
        {
            configured = error == null,
            bucket = Setting("COS_BUCKET") is { Length: > 0 } bucket ? bucket : null,
            region = Setting("COS_REGION") is { Length: > 0 } region ? region : null,
            error,
            upload_endpoint = $"/api/projects/{project}/cos/upload"
        });
    }

    [HttpPost("upload"), RequestFormLimits(MultipartBodyLengthLimit = MaxBytes + 65536)]
    public async Task<IActionResult> Upload(int project, IFormFile file, CancellationToken ct)
    {
        await access.RequireProjectWriteAsync(project, ct);
        if (ConfigurationError() is string error) return StatusCode(503, new { detail = "COS not configured: " + error });
        if (file.Length > MaxBytes) return UnprocessableEntity(new { detail = "file too large (max 10MB)" });
        if (!Extensions.TryGetValue(file.ContentType, out var ext)) return UnprocessableEntity(new { detail = "supported types: PNG, JPEG, GIF and WebP" });
        if (file.ContentType == "image/jpeg" && Path.GetExtension(file.FileName).Equals(".jpeg", StringComparison.OrdinalIgnoreCase)) ext = ".jpeg";
        var key = $"uploads/{project}/{Guid.NewGuid():N}{ext}";
        var path = "/" + key;
        var host = $"{Setting("COS_BUCKET")}.cos.{Setting("COS_REGION")}.myqcloud.com";
        var destination = $"https://{host}{path}";
        using var request = new HttpRequestMessage(HttpMethod.Put, destination);
        request.Headers.TryAddWithoutValidation("Authorization", Signature("put", host, path, 60, false));
        request.Content = new StreamContent(file.OpenReadStream());
        request.Content.Headers.ContentLength = file.Length;
        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(file.ContentType);
        try
        {
            using var client = clients.CreateClient("ProjectIntegrations");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) return StatusCode(502, new { detail = $"COS upload failed: HTTP {(int)response.StatusCode}" });
        }
        catch (HttpRequestException) { return StatusCode(502, new { detail = "COS upload failed" }); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return StatusCode(502, new { detail = "COS upload timed out" }); }
        return StatusCode(201, new
        {
            key,
            url = destination + "?" + Signature("get", host, path, 86400, true),
            size = file.Length,
            content_type = file.ContentType,
            original_name = Path.GetFileName(file.FileName),
            cos_configured = true
        });
    }

    [HttpGet("images/{filename}")]
    public async Task<IActionResult> Image(int project, string filename, CancellationToken ct)
    {
        await access.RequireProjectReadAsync(project, ct);
        if (!Regex.IsMatch(filename, @"\A[0-9a-f]{32}\.(?:png|jpe?g|gif|webp)\z", RegexOptions.CultureInvariant))
            return NotFound(new { detail = "invalid image reference" });
        if (ConfigurationError() is string error) return StatusCode(503, new { detail = "COS not configured: " + error });
        var host = $"{Setting("COS_BUCKET")}.cos.{Setting("COS_REGION")}.myqcloud.com";
        var path = $"/uploads/{project}/{filename}";
        Response.Headers.CacheControl = "private, no-store";
        return Ok(new { url = $"https://{host}{path}?" + Signature("get", host, path, 86400, true) });
    }

    // Tencent COS V5 signs the request path with its leading slash. q-* fields
    // transport the signature and do not belong to the canonical request query.
    private string Signature(string method, string host, string path, int ttl, bool query)
    {
        static string Hmac(string key, string text) => Convert.ToHexStringLower(HMACSHA1.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(text)));
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var keyTime = $"{now};{now + ttl}";
        var canonical = $"{method}\n{path}\n\nhost={host}\n";
        var digest = Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(canonical)));
        var signature = Hmac(Hmac(Setting("COS_SECRET_KEY"), keyTime), $"sha1\n{keyTime}\n{digest}\n");
        var time = query ? Uri.EscapeDataString(keyTime) : keyTime;
        return $"q-sign-algorithm=sha1&q-ak={Uri.EscapeDataString(Setting("COS_SECRET_ID"))}&q-sign-time={time}&q-key-time={time}&q-header-list=host&q-url-param-list=&q-signature={signature}";
    }
}
