using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using SamosControl.Application;
using SamosControl.Domain;

namespace SamosControl.Web.Infrastructure;

public sealed class ProjectsChatAuth(IConfiguration config, IDataProtectionProvider protection, IMemoryCache cache)
{
    public const string Scheme = "ProjectsChat";
    public const string Client = "https://chatgpt.com/oauth/client.json";
    public const string Redirect = "https://chatgpt.com/connector_platform_oauth_redirect";
    public const string Scope = "projects";
    public const int TokenSeconds = 3600;
    private readonly object _codeLock = new();

    public string? Issuer { get; } = config.GetValue<bool>("PROJECTS_CHAT_ENABLED") &&
        Uri.TryCreate(config["APP_URL"], UriKind.Absolute, out var root) && root.Scheme == "https" &&
        root.AbsolutePath == "/" && string.IsNullOrEmpty(root.Query + root.Fragment + root.UserInfo)
        ? root.GetLeftPart(UriPartial.Authority) : null;

    public string Resource => Issuer + "/mcp/projects";
    public string Metadata => Issuer + "/.well-known/oauth-protected-resource/mcp/projects";

    public sealed record Grant(int UserId, string Challenge);

    public string IssueCode(int userId, string challenge)
    {
        var code = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        cache.Set(CacheKey(code), new Grant(userId, challenge), TimeSpan.FromMinutes(3));
        return code;
    }

    public int? Redeem(string code, string verifier)
    {
        var hash = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var key = CacheKey(code);
        lock (_codeLock)
        {
            if (!cache.TryGetValue<Grant>(key, out var grant) || grant is null ||
                !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(grant.Challenge)))
                return null;
            cache.Remove(key);
            return grant.UserId;
        }
    }

    private static string CacheKey(string code) => "projects-chat-code:" + code;
    private ITimeLimitedDataProtector Tokens => protection.CreateProtector("SamosProjects.ChatGPT.v1", Resource,
        config["PROJECTS_CHAT_TOKEN_VERSION"] ?? "1").ToTimeLimitedDataProtector();

    public string IssueToken(int userId) => Tokens.Protect(userId.ToString(System.Globalization.CultureInfo.InvariantCulture),
        TimeSpan.FromSeconds(TokenSeconds));

    public int? ReadToken(string token)
    {
        try { return int.TryParse(Tokens.Unprotect(token), out int id) ? id : null; }
        catch (CryptographicException) { return null; }
        catch (FormatException) { return null; }
    }

    public static bool ValidVerifier(string? value, int min, int max) =>
        value is not null && value.Length >= min && value.Length <= max &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '~');
}

public sealed class ProjectsChatHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    ProjectsChatAuth auth, PermissionService permissions) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (auth.Issuer is null || header.Length > 4096 || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return AuthenticateResult.NoResult();
        var userId = auth.ReadToken(header[7..]);
        if (userId is null || !await permissions.HasAsync(userId.Value, Perm.ProjectsView))
            return AuthenticateResult.Fail("Acesso ao Samos Projects inválido.");
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.Value.ToString())], Scheme.Name);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = auth.Issuer is null ? 404 : 401;
        if (auth.Issuer is not null)
            Response.Headers.WWWAuthenticate = $"Bearer resource_metadata=\"{auth.Metadata}\"";
        return Response.WriteAsJsonAsync(new { error = auth.Issuer is null ? "not_found" : "invalid_token" });
    }
}
