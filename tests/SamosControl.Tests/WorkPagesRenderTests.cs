using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SamosControl.Application;
using SamosControl.Domain;
using SamosControl.Infrastructure;
using Xunit;

namespace SamosControl.Tests;

public class TestAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public TestAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> o, ILoggerFactory l, UrlEncoder e) : base(o, l, e) { }
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var id = new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "1"), new Claim(ClaimTypes.Email, "admin@samos.local") }, "Test");
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(id), "Test")));
    }
}

public class WorkWebFactory : WebApplicationFactory<Program>
{
    private readonly string _db = Guid.NewGuid().ToString();
    public WorkWebFactory()
    {
        Environment.SetEnvironmentVariable("DATABASE_CONNECTION_STRING", "Host=unused;Database=unused;Username=u;Password=p");
        Environment.SetEnvironmentVariable("RUN_WORKERS", "false");
        Environment.SetEnvironmentVariable("ADMIN_PASSWORD", "Teste@12345");
    }
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureTestServices(s =>
        {
            s.RemoveAll<DbContextOptions<AppDbContext>>();
            s.RemoveAll<AppDbContext>();
            s.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(_db));
            s.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("Test", _ => { });
            s.PostConfigure<AuthenticationOptions>(o => { o.DefaultScheme = "Test"; o.DefaultAuthenticateScheme = "Test"; o.DefaultChallengeScheme = "Test"; });
        });
    }
}

public class WorkPagesRenderTests : IClassFixture<WorkWebFactory>
{
    private readonly WorkWebFactory _f;
    public WorkPagesRenderTests(WorkWebFactory f) { _f = f; }

    [Fact]
    public async Task Projects_And_Onboarding_pages_render()
    {
        int projId, taskId, implId, tplId; string wikiSlug, portalToken;
        using (var scope = _f.Services.CreateScope())
        {
            var work = scope.ServiceProvider.GetRequiredService<WorkService>();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var p = await work.CreateProjectAsync("Projeto de teste", ownerId: 1);
            var t = await work.AddTaskAsync(p.Id, "Atividade A", assigneeId: 1, due: DateTime.UtcNow.AddDays(-1), estimatedHours: 2);
            await work.AddTaskAsync(p.Id, "Atividade B");
            projId = p.Id; taskId = t.Id;
            db.WorkRisks.Add(new WorkRisk { ProjectId = p.Id, Description = "Risco X", Category = "Prazo" });
            var ip = await work.CreateProjectAsync("Implantação de teste", WorkKind.Implantacao);
            var st = new WorkStage { ProjectId = ip.Id, Name = "Etapa 1", Position = 1 }; db.WorkStages.Add(st); await db.SaveChangesAsync();
            await work.AddTaskAsync(ip.Id, "Tarefa impl", stageId: st.Id);
            var impl = new Implementation { ProjectId = ip.Id, Status = ImplementationStatus.EmAndamento, PlannedGoLive = DateTime.UtcNow.AddDays(10) };
            db.Implementations.Add(impl); await db.SaveChangesAsync();
            implId = impl.Id;
            tplId = (await db.ImplementationTemplates.FirstAsync()).Id;
            var wp = await scope.ServiceProvider.GetRequiredService<WikiService>().SaveAsync(null, "Pagina Teste", "Manual", "# Titulo", "Interno", null, 1, null, 1);
            wikiSlug = wp.Slug;
            portalToken = await scope.ServiceProvider.GetRequiredService<PortalService>().IssueAsync(impl.Id, 5, 1);
        }
        var c = _f.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var urls = new[] { "/Projects", $"/Projects/Details/{projId}", $"/Projects/Details/{projId}?view=list", $"/Projects/Task/{taskId}", "/Projects/Agenda", "/Projects/Calendar", "/Projects/Workspaces",
            "/Implementations", $"/Implementations/Details/{implId}", "/Implementations/Templates", $"/Implementations/TemplateEdit/{tplId}",
            "/Wiki", $"/Wiki/Page?slug={wikiSlug}", $"/Wiki/Edit?slug={wikiSlug}", "/Wiki/Edit", "/Meetings", $"/Meetings?implementationId={implId}", $"/Documents?implementationId={implId}",
            $"/ProjectTools/Config/{projId}", $"/ProjectTools/Gantt/{projId}", $"/portal/{portalToken}" };
        var panel = await c.GetAsync($"/Projects/Task/{taskId}?panel=true");
        panel.EnsureSuccessStatusCode();
        var panelHtml = await panel.Content.ReadAsStringAsync();
        Assert.Contains("data-sp-fragment", panelHtml);
        Assert.Contains("Atividade A", panelHtml);
        Assert.DoesNotContain("<html", panelHtml);
        var projectCalendar = await c.GetAsync($"/Projects/Calendar?projectId={projId}");
        projectCalendar.EnsureSuccessStatusCode();
        Assert.Contains("Voltar ao quadro", await projectCalendar.Content.ReadAsStringAsync());

        using var board = await c.GetAsync("/Implementations?busca=Implanta");
        board.EnsureSuccessStatusCode();
        var boardHtml = await board.Content.ReadAsStringAsync();
        Assert.Contains("control-impl-card", boardHtml);
        using var implList = await c.GetAsync("/Implementations?visualizacao=lista");
        implList.EnsureSuccessStatusCode();
        Assert.Contains("Go-live previsto", await implList.Content.ReadAsStringAsync());

        foreach (var u in urls)
        {
            var r = await c.GetAsync(u);
            var body = await r.Content.ReadAsStringAsync();
            Assert.True(r.IsSuccessStatusCode, $"{u} -> {(int)r.StatusCode}: {body[..Math.Min(1500, body.Length)]}");
            Assert.Contains("Samos", body, StringComparison.OrdinalIgnoreCase);
            if (u.StartsWith("/Projects/Details/") && !u.Contains("list")) { Assert.Contains("Atividade A", body); Assert.Contains("Risco X", body); Assert.Contains("kanban-col", body); }
            if (u.StartsWith("/Implementations/Details")) Assert.Contains("Etapa 1", body);
        }
    }
}
