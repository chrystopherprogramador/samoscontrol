using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using SamosControl.Web.Infrastructure;
using Xunit;

namespace SamosControl.Tests;

public class ProjectsChatTests : IClassFixture<WorkWebFactory>
{
    private readonly WorkWebFactory _factory;
    public ProjectsChatTests(WorkWebFactory factory) => _factory = factory;

    [Fact]
    public async Task OAuth_code_requires_pkce_and_can_only_be_exchanged_once()
    {
        using var factory = Enabled();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var auth = factory.Services.GetRequiredService<ProjectsChatAuth>();
        var verifier = new string('v', 43);
        var challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var consent = new Dictionary<string, string?>
        {
            ["client_id"] = ProjectsChatAuth.Client,
            ["redirect_uri"] = ProjectsChatAuth.Redirect,
            ["response_type"] = "code",
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
            ["resource"] = auth.Resource,
            ["state"] = "test-state"
        };
        using var page = await client.GetAsync(QueryHelpers.AddQueryString("/projects-chat/authorize", consent));
        page.EnsureSuccessStatusCode();
        var html = await page.Content.ReadAsStringAsync();
        var antiForgery = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]+value=\"([^\"]+)\"");
        Assert.True(antiForgery.Success);
        using var confirmation = await client.PostAsync("/projects-chat/authorize", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["ClientId"] = ProjectsChatAuth.Client,
                ["RedirectUri"] = ProjectsChatAuth.Redirect,
                ["ResponseType"] = "code",
                ["CodeChallenge"] = challenge,
                ["CodeChallengeMethod"] = "S256",
                ["Resource"] = auth.Resource,
                ["State"] = "test-state",
                ["approve"] = "true",
                ["__RequestVerificationToken"] = WebUtility.HtmlDecode(antiForgery.Groups[1].Value)
            }));
        Assert.Equal(HttpStatusCode.Found, confirmation.StatusCode);
        var redirect = confirmation.Headers.Location!;
        Assert.Equal(ProjectsChatAuth.Redirect, redirect.GetLeftPart(UriPartial.Path));
        var callback = QueryHelpers.ParseQuery(redirect.Query);
        Assert.Equal("test-state", callback["state"].ToString());
        Assert.Equal(auth.Issuer, callback["iss"].ToString());
        var code = callback["code"].ToString();
        Task<HttpResponseMessage> Exchange(string key) => client.PostAsync("/projects-chat/token", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = ProjectsChatAuth.Client,
                ["resource"] = auth.Resource,
                ["redirect_uri"] = ProjectsChatAuth.Redirect,
                ["code"] = code,
                ["code_verifier"] = key
            }));

        using var invalid = await Exchange(new string('x', 43));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var valid = await Exchange(verifier);
        valid.EnsureSuccessStatusCode();
        var payload = await valid.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, auth.ReadToken(payload.GetProperty("access_token").GetString()!));
        using var replay = await Exchange(verifier);
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
    }

    [Fact]
    public async Task Mcp_requires_bearer_and_exposes_project_tools_for_an_authorized_user()
    {
        using var factory = Enabled();
        using var client = factory.CreateClient();
        var auth = factory.Services.GetRequiredService<ProjectsChatAuth>();
        using var unauthorized = await client.PostAsJsonAsync("/mcp/projects", new { });
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        Assert.Contains(auth.Metadata, unauthorized.Headers.WwwAuthenticate.ToString());
        using var metadata = await client.GetAsync("/.well-known/oauth-protected-resource/mcp/projects");
        metadata.EnsureSuccessStatusCode();
        Assert.Contains(auth.Resource, await metadata.Content.ReadAsStringAsync());

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.IssueToken(1));
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/event-stream");
        client.DefaultRequestHeaders.Add("MCP-Protocol-Version", "2025-11-25");
        using var response = await client.PostAsJsonAsync("/mcp/projects", new
        {
            jsonrpc = "2.0", id = 1, method = "tools/list", @params = new { }
        });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        Assert.Contains("acompanhar_projeto", body);
        Assert.Contains("alterar_status_tarefa", body);

        using var created = await client.PostAsJsonAsync("/mcp/projects", new
        {
            jsonrpc = "2.0", id = 2, method = "tools/call",
            @params = new { name = "criar_projeto", arguments = new { nome = "Projeto criado pelo MCP" } }
        });
        var result = await created.Content.ReadAsStringAsync();
        Assert.True(created.IsSuccessStatusCode, result);
        Assert.Contains("Projeto criado pelo MCP", result);
        Assert.DoesNotContain("isError", result);
    }

    private WebApplicationFactory<Program> Enabled() => _factory.WithWebHostBuilder(builder =>
    {
        builder.UseSetting("APP_URL", "https://samos.test");
        builder.UseSetting("PROJECTS_CHAT_ENABLED", "true");
    });
}
