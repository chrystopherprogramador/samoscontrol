using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SamosControl.Application;
using SamosControl.Domain;
using SamosControl.Infrastructure;

namespace SamosControl.Tests;

public class WorkAndOnboardingTests
{
    private static async Task<(WorkService w, ImplementationService i, AppDbContext db)> Svc(IServiceProvider sp)
        => (sp.GetRequiredService<WorkService>(), sp.GetRequiredService<ImplementationService>(), sp.GetRequiredService<AppDbContext>());

    [Fact]
    public async Task Project_Tasks_Kanban_ProgressIgnoresDismissed()
    {
        using var h = new TestHost(); using var sc = h.Scope(); var (w, _, db) = await Svc(sc.ServiceProvider);
        var p = await w.CreateProjectAsync("Release Axis");
        Assert.StartsWith("PRJ-", p.Code);
        var a = await w.AddTaskAsync(p.Id, "A", weight: 1); var b = await w.AddTaskAsync(p.Id, "B", weight: 1); var c = await w.AddTaskAsync(p.Id, "C", weight: 2);
        await w.MoveAsync(a.Id, WorkStatus.InProgress); await w.MoveAsync(a.Id, WorkStatus.Done);
        Assert.Equal(25m, await w.ProgressAsync(p.Id));
        await w.DismissAsync(c.Id, "fora do escopo", null);
        Assert.Equal(50m, await w.ProgressAsync(p.Id));
        await Assert.ThrowsAsync<WorkException>(() => w.DismissAsync(b.Id, " ", null));
        Assert.Equal(WorkStatus.Done, (await db.WorkTasks.FindAsync(a.Id))!.Status);
        Assert.NotNull((await db.WorkTasks.FindAsync(a.Id))!.CompletedAt);
        Assert.True(await db.WorkHistory.AnyAsync(x => x.TaskId == a.Id && x.NewValue == WorkStatus.Done));
    }

    [Fact]
    public async Task Move_RequiresBlockReason_Dependencies_Checklist_AndRejectsCycles()
    {
        using var h = new TestHost(); using var sc = h.Scope(); var (w, _, db) = await Svc(sc.ServiceProvider);
        var p = await w.CreateProjectAsync("P");
        var a = await w.AddTaskAsync(p.Id, "A"); var b = await w.AddTaskAsync(p.Id, "B");
        await Assert.ThrowsAsync<WorkException>(() => w.MoveAsync(a.Id, WorkStatus.Blocked));
        await w.MoveAsync(a.Id, WorkStatus.Blocked, blockedReason: "aguardando certificado");
        await w.LinkAsync(b.Id, a.Id, WorkLinkType.DependeDe);
        await Assert.ThrowsAsync<WorkException>(() => w.LinkAsync(a.Id, b.Id, WorkLinkType.DependeDe)); // cycle
        var ex = await Assert.ThrowsAsync<WorkException>(() => w.MoveAsync(b.Id, WorkStatus.Done));
        Assert.Contains("depende de", ex.Message);
        await w.MoveAsync(b.Id, WorkStatus.Done, authorizedOverride: true);
        Assert.True(await db.AuditLogs.AnyAsync(l => l.Action == "completion_override"));
        db.WorkChecklistItems.Add(new WorkChecklistItem { TaskId = a.Id, Text = "x" }); await db.SaveChangesAsync();
        await w.MoveAsync(a.Id, WorkStatus.InProgress);
        await Assert.ThrowsAsync<WorkException>(() => w.MoveAsync(a.Id, WorkStatus.Done));
    }

    [Fact]
    public async Task Move_DetectsConcurrentEdit()
    {
        using var h = new TestHost(); using var sc = h.Scope(); var (w, _, _) = await Svc(sc.ServiceProvider);
        var p = await w.CreateProjectAsync("P"); var a = await w.AddTaskAsync(p.Id, "A");
        await w.MoveAsync(a.Id, WorkStatus.Planned, expectedVersion: 0);
        await Assert.ThrowsAsync<WorkException>(() => w.MoveAsync(a.Id, WorkStatus.InProgress, expectedVersion: 0));
    }

    [Fact]
    public async Task Time_IsValidated_AndFeedsHealthAndCost()
    {
        using var h = new TestHost(); using var sc = h.Scope(); var (w, _, db) = await Svc(sc.ServiceProvider);
        var p = await w.CreateProjectAsync("P"); p.HourlyCost = 100; await db.SaveChangesAsync();
        var a = await w.AddTaskAsync(p.Id, "A", estimatedHours: 4);
        await Assert.ThrowsAsync<WorkException>(() => w.LogTimeAsync(a.Id, 1, 0));
        await w.LogTimeAsync(a.Id, 1, 90);
        var hl = await w.HealthAsync(p.Id);
        Assert.Equal(1.5m, hl.HoursSpent); Assert.Equal(150m, hl.Cost); Assert.Equal(4m, hl.HoursEstimated);
    }

    [Fact]
    public async Task Role_Defaults_GrantAndRestrictModules()
    {
        Assert.Contains(Perm.ProjectsManage, Perm.DefaultRoles["ADMIN"]);
        Assert.DoesNotContain(Perm.ImplApprove, Perm.DefaultRoles["GESTOR"]);
        Assert.Contains(Perm.ProjectsView, Perm.DefaultRoles["SUPORTE"]);
        Assert.DoesNotContain(Perm.ProjectsManage, Perm.DefaultRoles["VISUALIZADOR"]);
        await Task.CompletedTask;
    }

    private static async Task<(Contract c, ImplementationTemplate t)> SignedPadilhaAsync(IServiceProvider sp, string scope)
    {
        var db = sp.GetRequiredService<AppDbContext>(); var i = sp.GetRequiredService<ImplementationService>();
        var prod = new ContractProduct { Name = "Axis ERP – Licenciamento SaaS" }; var cust = new Customer { Name = "PADILHA MODA LTDA", Document = "11.222.333/0001-81" };
        db.ContractProducts.Add(prod); db.Customers.Add(cust); await db.SaveChangesAsync();
        var t = await i.SaveTemplateVersionAsync("Axis ERP – Implantação completa", prod.Id, ImplementationTemplates.Axis(), null, null);
        var c = new Contract
        {
            Title = "Contrato 00011", CustomerId = cust.Id, ProductId = prod.Id, Status = ContractStatus.Assinado, SignedAt = new DateTime(2026, 11, 5, 0, 0, 0, DateTimeKind.Utc),
            ImplementationValue = 2000, DiscountValue = 2000, MonthlyValue = 500, MonthlyStart = new DateTime(2027, 2, 5, 0, 0, 0, DateTimeKind.Utc),
            GraceStart = new DateTime(2026, 11, 5, 0, 0, 0, DateTimeKind.Utc), GraceEnd = new DateTime(2027, 2, 4, 0, 0, 0, DateTimeKind.Utc), ServicesDescription = scope
        };
        db.Contracts.Add(c); await db.SaveChangesAsync();
        return (c, t);
    }

    [Fact]
    public async Task Padilha_CreatesImplementationOnce_WithConditionalIntegrations_AndNeverTouchesFinancials()
    {
        using var h = new TestHost(); using var sc = h.Scope(); var (w, i, db) = await Svc(sc.ServiceProvider);
        var (c, t) = await SignedPadilhaAsync(sc.ServiceProvider, "Axis ERP com integração Shopify e NFC-e");
        var r1 = await i.OnContractSignedAsync(c.Id);
        Assert.True(r1.Created);
        var r2 = await i.OnContractSignedAsync(c.Id); // reprocessed event
        Assert.False(r2.Created); Assert.Equal(r1.Implementation!.Id, r2.Implementation!.Id);
        Assert.Equal(1, await db.Implementations.CountAsync());
        Assert.Equal(1, await db.WorkProjects.CountAsync(p => p.Kind == WorkKind.Implantacao));
        var titles = await db.WorkTasks.Select(x => x.Title).ToListAsync();
        Assert.Contains("Integração Shopify", titles);
        Assert.DoesNotContain("Integração Shopee", titles);
        Assert.Equal(11, await db.WorkStages.CountAsync());
        Assert.Equal(t.Version, r1.Implementation.TemplateVersion);
        Assert.NotNull(r1.Implementation.PlannedGoLive);

        var f = i.Financials((await db.Contracts.FindAsync(c.Id))!);
        Assert.Equal(0m, f.Net); Assert.False(f.ChargeImplementation); Assert.Equal(2000m, f.Gross);
        Assert.Equal(new DateTime(2027, 2, 5, 0, 0, 0, DateTimeKind.Utc), f.FirstDue);
        Assert.Equal(new DateTime(2027, 2, 4, 0, 0, 0, DateTimeKind.Utc), f.GraceEnd);
        var after = await db.Contracts.AsNoTracking().FirstAsync(x => x.Id == c.Id);
        Assert.Equal(500m, after.MonthlyValue); Assert.Equal(2000m, after.DiscountValue);
    }

    [Fact]
    public async Task Creation_RequiresSignedContract_AndATemplate_AndHonorsApprovalSetting()
    {
        using var h = new TestHost(); using var sc = h.Scope(); var (_, i, db) = await Svc(sc.ServiceProvider);
        var (c, _) = await SignedPadilhaAsync(sc.ServiceProvider, "x");
        c.Status = ContractStatus.AguardandoAssinatura; await db.SaveChangesAsync();
        Assert.False((await i.CreateFromContractAsync(c.Id, null, requireSigned: true)).Created);
        c.Status = ContractStatus.Assinado; await db.SaveChangesAsync();
        await sc.ServiceProvider.GetRequiredService<SettingsService>().SetAsync(db, ImplementationService.AutoCreateKey, "false");
        var r = await i.OnContractSignedAsync(c.Id);
        Assert.False(r.Created); Assert.Equal(0, await db.Implementations.CountAsync());
        Assert.True((await i.CreateFromContractAsync(c.Id, 1)).Created); // manual approval path

        var other = new Contract { Title = "Sem template", Status = ContractStatus.Assinado, ProductId = 999 }; db.Contracts.Add(other); await db.SaveChangesAsync();
        var r2 = await i.CreateFromContractAsync(other.Id, null);
        Assert.False(r2.Created); Assert.Contains("template", r2.Message!);
    }

    [Fact]
    public async Task TemplateVersions_AreImmutableForExistingImplementations()
    {
        using var h = new TestHost(); using var sc = h.Scope(); var (_, i, db) = await Svc(sc.ServiceProvider);
        var (c, t1) = await SignedPadilhaAsync(sc.ServiceProvider, "x");
        var impl = (await i.CreateFromContractAsync(c.Id, null)).Implementation!;
        var tasksBefore = await db.WorkTasks.CountAsync();
        var t2 = await i.SaveTemplateVersionAsync(t1.Name, t1.ProductId, new() { new TStage("Única", 1, 1, false, false, new() { new TTask("k", "Nova") }) }, null, null);
        Assert.Equal(2, t2.Version);
        Assert.False((await db.ImplementationTemplates.FindAsync(t1.Id))!.IsActive);
        Assert.Equal(tasksBefore, await db.WorkTasks.CountAsync());
        Assert.Equal(1, (await db.Implementations.FindAsync(impl.Id))!.TemplateVersion);
    }

    [Fact]
    public async Task StageOrder_Dismissal_Blockers_GoLive_AndTiming()
    {
        using var h = new TestHost(); using var sc = h.Scope(); var (w, i, db) = await Svc(sc.ServiceProvider);
        var (c, _) = await SignedPadilhaAsync(sc.ServiceProvider, "x");
        var impl = (await i.CreateFromContractAsync(c.Id, null)).Implementation!;
        var stages = await db.WorkStages.OrderBy(s => s.Position).ToListAsync();
        var second = await db.WorkTasks.FirstAsync(t => t.StageId == stages[1].Id);
        var ex = await Assert.ThrowsAsync<WorkException>(() => w.MoveAsync(second.Id, WorkStatus.Done));
        Assert.Contains("etapas anteriores", ex.Message);

        await Assert.ThrowsAsync<WorkException>(() => i.GoLiveAsync(impl.Id, DateTime.UtcNow, null));
        var before = await w.ProgressAsync(impl.ProjectId);
        foreach (var t in await db.WorkTasks.Where(t => t.StageId == stages[0].Id).ToListAsync()) await w.MoveAsync(t.Id, WorkStatus.Done);
        Assert.True(await w.ProgressAsync(impl.ProjectId) > before);

        var b = await i.AddBlockerAsync(impl.Id, BlockerCategory.Cliente, "Aguardando base do sistema anterior", null, null, null, null);
        db.Entry(b).Reload();
        b.StartedAt = DateTime.UtcNow.AddDays(-10); await db.SaveChangesAsync();
        await Assert.ThrowsAsync<WorkException>(() => i.GoLiveAsync(impl.Id, DateTime.UtcNow, null)); // open blocker
        await i.ResolveBlockerAsync(b.Id, "recebido", null);
        var (total, ext, samos) = await i.TimingAsync(impl.Id);
        Assert.True(ext > 0 && samos <= total);
        await i.GoLiveAsync(impl.Id, DateTime.UtcNow, null, authorizedOverride: true);
        var after = await db.Implementations.FindAsync(impl.Id);
        Assert.Equal(ImplementationStatus.EmProducao, after!.Status);
        Assert.True(await db.AuditLogs.AnyAsync(l => l.Action == "golive_override"));
        await Assert.ThrowsAsync<WorkException>(() => i.GoLiveAsync(impl.Id, DateTime.UtcNow, null));
    }

    [Fact]
    public async Task MoveToProject_KeepsData_AndRejectsArchivedTarget()
    {
        using var h = new TestHost(); using var sc = h.Scope(); var (w, _, db) = await Svc(sc.ServiceProvider);
        var p1 = await w.CreateProjectAsync("P1"); var p2 = await w.CreateProjectAsync("P2");
        var t = await w.AddTaskAsync(p1.Id, "T");
        await w.MoveToProjectAsync(t.Id, p2.Id, null);
        Assert.Equal(p2.Id, (await db.WorkTasks.FindAsync(t.Id))!.ProjectId);
        p1.IsArchived = true; await db.SaveChangesAsync();
        await Assert.ThrowsAsync<WorkException>(() => w.MoveToProjectAsync(t.Id, p1.Id, null));
        await Assert.ThrowsAsync<WorkException>(() => w.AddTaskAsync(p1.Id, "novo"));
    }
}
