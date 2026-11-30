using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SamosControl.Application;
using SamosControl.Domain;
using SamosControl.Infrastructure;

namespace SamosControl.Tests;

public class WorkAdvancedTests
{
    [Fact]
    public async Task Wiki_Slug_Concurrency_And_RestrictedVisibility()
    {
        using var h = new TestHost(); using var sc = h.Scope(); var sp = sc.ServiceProvider;
        var wiki = sp.GetRequiredService<WikiService>();
        var p = await wiki.SaveAsync(null, "Guia de Instalação", "Manual", "# Olá", "Interno", null, 1, null, 1);
        Assert.Equal("guia-de-instalacao", p.Slug);
        var v0 = p.Version; await wiki.SaveAsync(p.Id, "Guia de Instalação", "Manual", "# Novo", "Interno", null, 1, v0, 1);
        await Assert.ThrowsAnyAsync<Exception>(() => wiki.SaveAsync(p.Id, "Guia de Instalação", "Manual", "# Velho", "Interno", null, 1, v0, 2));
        await wiki.SaveAsync(null, "Segredo", "Manual", "x", "Restrito", null, 1, null, 1);
        Assert.DoesNotContain(await wiki.SearchAsync(null, null, false), x => x.Title == "Segredo");
        Assert.Contains(await wiki.SearchAsync(null, null, true), x => x.Title == "Segredo");
        Assert.DoesNotContain("<script", WikiService.Render("<script>alert(1)</script>"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Documents_Versioning_Encryption_BlockedExtension()
    {
        using var h = new TestHost(); using var sc = h.Scope(); var sp = sc.ServiceProvider; var db = sp.GetRequiredService<AppDbContext>();
        var work = sp.GetRequiredService<WorkService>(); var docs = sp.GetRequiredService<DocumentService>();
        var ip = await work.CreateProjectAsync("Impl", WorkKind.Implantacao);
        var impl = new Implementation { ProjectId = ip.Id }; db.Implementations.Add(impl); await db.SaveChangesAsync();
        var v1 = await docs.UploadAsync(null, impl.Id, "Planilha", "Dados", "a.txt", "text/plain", Encoding.UTF8.GetBytes("v1"), 1, "U");
        var v2 = await docs.UploadAsync(v1.DocumentId, null, "Planilha", "Dados", "a.txt", "text/plain", Encoding.UTF8.GetBytes("v2"), 1, "U");
        Assert.Equal(2, v2.Version);
        await Assert.ThrowsAsync<WorkException>(() => docs.UploadAsync(null, impl.Id, "Mal", "x", "x.exe", null, new byte[] { 1 }, 1, "U"));
        var cert = await docs.UploadAsync(null, impl.Id, "Certificado", "Fiscal", "c.pfx", null, Encoding.UTF8.GetBytes("segredo"), 1, "U");
        await Assert.ThrowsAsync<WorkException>(() => docs.ReadAsync(cert.DocumentId, null, 1, false));
        var (data, _) = await docs.ReadAsync(cert.DocumentId, null, 1, true);
        Assert.Equal("segredo", Encoding.UTF8.GetString(data));
        Assert.True(await db.AuditLogs.AnyAsync());
    }

    [Fact]
    public async Task CustomFields_Validate_And_CsvEscapes()
    {
        var f = new CustomFieldDef { Name = "N", Type = CustomFieldType.Numero };
        Assert.NotNull(CustomFieldService.Validate(f, "abc"));
        Assert.Null(CustomFieldService.Validate(f, "12"));
        Assert.StartsWith("\"'", WorkReportService.CsvCell("=1+1"));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Gantt_CriticalPath_And_CustomStatuses()
    {
        using var h = new TestHost(); using var sc = h.Scope(); var sp = sc.ServiceProvider;
        var work = sp.GetRequiredService<WorkService>(); var rep = sp.GetRequiredService<WorkReportService>();
        var p = await work.CreateProjectAsync("G");
        var a = await work.AddTaskAsync(p.Id, "A", estimatedHours: 8); var b = await work.AddTaskAsync(p.Id, "B", estimatedHours: 8);
        await work.LinkAsync(b.Id, a.Id, WorkLinkType.DependeDe);
        var rows = await rep.GanttAsync(p.Id);
        Assert.Equal(2, rows.Count);
        await work.SetProjectStatusesAsync(p.Id, new[] { "Backlog", "Em andamento", "Homologação", "Concluída" }, 1);
        Assert.Contains("Homologação", WorkService.StatusesFor(await sp.GetRequiredService<AppDbContext>().WorkProjects.FindAsync(p.Id)));
        await work.MoveAsync(a.Id, "Homologação");
        await Assert.ThrowsAsync<WorkException>(() => work.SetProjectStatusesAsync(p.Id, new[] { "Backlog", "Em andamento" }, 1));
    }

    [Fact]
    public async Task GitHub_Signature_Idempotent_NeverAutoCompletes()
    {
        var body = Encoding.UTF8.GetBytes("{}");
        var sig = "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes("s3"), body)).ToLowerInvariant();
        Assert.True(GitHubService.VerifySignature("s3", body, sig));
        Assert.False(GitHubService.VerifySignature("outro", body, sig));
        Assert.False(GitHubService.VerifySignature("s3", body, null));

        using var h = new TestHost(); using var sc = h.Scope(); var sp = sc.ServiceProvider; var db = sp.GetRequiredService<AppDbContext>();
        var work = sp.GetRequiredService<WorkService>(); var gh = sp.GetRequiredService<GitHubService>();
        var p = await work.CreateProjectAsync("GH"); var t = await work.AddTaskAsync(p.Id, "T");
        await Assert.ThrowsAsync<WorkException>(() => gh.AddLinkAsync(t.Id, "pr", "invalido", 1, null, null));
        await gh.AddLinkAsync(t.Id, "pr", "samos/app", 7, null, null);
        var open = JsonDocument.Parse("{\"action\":\"opened\",\"repository\":{\"full_name\":\"samos/app\"},\"pull_request\":{\"number\":7,\"state\":\"open\",\"title\":\"x\"}}").RootElement;
        Assert.Equal(1, await gh.HandleAsync("pull_request", "d1", open));
        Assert.Equal(0, await gh.HandleAsync("pull_request", "d1", open));
        var merged = JsonDocument.Parse("{\"action\":\"closed\",\"repository\":{\"full_name\":\"samos/app\"},\"pull_request\":{\"number\":7,\"state\":\"closed\",\"merged\":true,\"title\":\"x\"}}").RootElement;
        await gh.HandleAsync("pull_request", "d2", merged);
        db.ChangeTracker.Clear();
        Assert.NotEqual(WorkStatus.Done, (await db.WorkTasks.FindAsync(t.Id))!.Status);
    }

    [Fact]
    public async Task Portal_Token_Expiry_And_Revocation()
    {
        using var h = new TestHost(); using var sc = h.Scope(); var sp = sc.ServiceProvider; var db = sp.GetRequiredService<AppDbContext>();
        var work = sp.GetRequiredService<WorkService>(); var portal = sp.GetRequiredService<PortalService>();
        var ip = await work.CreateProjectAsync("Impl", WorkKind.Implantacao);
        var impl = new Implementation { ProjectId = ip.Id }; db.Implementations.Add(impl); await db.SaveChangesAsync();
        var token = await portal.IssueAsync(impl.Id, 5, 1);
        Assert.NotNull(await portal.ResolveAsync(token));
        Assert.Null(await portal.ResolveAsync("invalido"));
        Assert.DoesNotContain(token, string.Join(",", db.ImplementationPortalTokens.Select(x => x.TokenHash)));
        await portal.RevokeAllAsync(impl.Id);
        Assert.Null(await portal.ResolveAsync(token));
        var t2 = await portal.IssueAsync(impl.Id, 5, 1);
        var row = await db.ImplementationPortalTokens.FirstAsync(x => x.RevokedAt == null); row.ExpiresAt = DateTime.UtcNow.AddMinutes(-1); await db.SaveChangesAsync();
        Assert.Null(await portal.ResolveAsync(t2));
    }
}
