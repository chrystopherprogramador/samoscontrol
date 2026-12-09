using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;
using SamosControl.Domain;
using SamosControl.Web.Infrastructure;

namespace SamosControl.Web.Controllers;

[EnableRateLimiting("public")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ProjectsChatController(ProjectsChatAuth auth) : AppController
{
    [AllowAnonymous, HttpGet("/.well-known/oauth-protected-resource/mcp/projects")]
    public IActionResult ResourceMetadata() => auth.Issuer is null ? NotFound() : Json(new
    {
        resource = auth.Resource,
        authorization_servers = new[] { auth.Issuer },
        scopes_supported = new[] { ProjectsChatAuth.Scope },
        bearer_methods_supported = new[] { "header" }
    });

    [AllowAnonymous, HttpGet("/.well-known/oauth-authorization-server")]
    public IActionResult AuthorizationMetadata() => auth.Issuer is null ? NotFound() : Json(new
    {
        issuer = auth.Issuer,
        authorization_endpoint = auth.Issuer + "/projects-chat/authorize",
        token_endpoint = auth.Issuer + "/projects-chat/token",
        authorization_response_iss_parameter_supported = true,
        client_id_metadata_document_supported = true,
        token_endpoint_auth_methods_supported = new[] { "none" },
        code_challenge_methods_supported = new[] { "S256" },
        grant_types_supported = new[] { "authorization_code" },
        response_types_supported = new[] { "code" },
        scopes_supported = new[] { ProjectsChatAuth.Scope }
    });

    public sealed record Consent(string ClientId, string RedirectUri, string ResponseType, string CodeChallenge,
        string CodeChallengeMethod, string Resource, string? Scope, string State);

    [HttpGet("/projects-chat/authorize"), RequirePermission(Perm.ProjectsView)]
    public IActionResult AuthorizeClient(string client_id, string redirect_uri, string response_type,
        string code_challenge, string code_challenge_method, string resource, string? scope, string state)
    {
        var request = new Consent(client_id, redirect_uri, response_type, code_challenge, code_challenge_method, resource, scope, state);
        return Valid(request) ? View("Consent", request) : BadRequest("Solicitação de conexão inválida.");
    }

    [HttpPost("/projects-chat/authorize"), RequirePermission(Perm.ProjectsView)]
    public IActionResult Confirm(Consent request, bool approve)
    {
        if (!Valid(request)) return BadRequest("Solicitação de conexão inválida.");
        var query = new Dictionary<string, string?>
        {
            ["iss"] = auth.Issuer,
            ["state"] = request.State,
            [approve ? "code" : "error"] = approve ? auth.IssueCode(UserId, request.CodeChallenge) : "access_denied"
        };
        return Redirect(QueryHelpers.AddQueryString(ProjectsChatAuth.Redirect, query));
    }

    [AllowAnonymous, IgnoreAntiforgeryToken, HttpPost("/projects-chat/token")]
    [Consumes("application/x-www-form-urlencoded"), RequestSizeLimit(8192)]
    public IActionResult Exchange([FromForm] string? grant_type, [FromForm] string? client_id,
        [FromForm] string? redirect_uri, [FromForm] string? resource, [FromForm] string? code, [FromForm] string? code_verifier)
    {
        if (auth.Issuer is null) return NotFound();
        if (grant_type != "authorization_code") return BadRequest(new { error = "unsupported_grant_type" });
        if (client_id != ProjectsChatAuth.Client || redirect_uri != ProjectsChatAuth.Redirect || resource != auth.Resource ||
            !ProjectsChatAuth.ValidVerifier(code, 43, 43) || !ProjectsChatAuth.ValidVerifier(code_verifier, 43, 128))
            return BadRequest(new { error = "invalid_request" });

        var userId = auth.Redeem(code!, code_verifier!);
        return userId is null ? BadRequest(new { error = "invalid_grant" }) : Json(new
        {
            access_token = auth.IssueToken(userId.Value), token_type = "Bearer", expires_in = ProjectsChatAuth.TokenSeconds,
            scope = ProjectsChatAuth.Scope
        });
    }

    private bool Valid(Consent r) => ModelState.IsValid && auth.Issuer is not null &&
        r.ClientId == ProjectsChatAuth.Client && r.RedirectUri == ProjectsChatAuth.Redirect &&
        r.ResponseType == "code" && r.CodeChallengeMethod == "S256" && r.Resource == auth.Resource &&
        (string.IsNullOrEmpty(r.Scope) || r.Scope == ProjectsChatAuth.Scope) &&
        ProjectsChatAuth.ValidVerifier(r.CodeChallenge, 43, 43) && r.State is { Length: > 0 and <= 1024 };
}
