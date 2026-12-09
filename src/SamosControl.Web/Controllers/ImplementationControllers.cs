using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SamosControl.Application;
using SamosControl.Domain;
using SamosControl.Infrastructure;
using SamosControl.Web.Infrastructure;

namespace SamosControl.Web.Controllers;

[RequirePermission(Perm.ImplView)]
public class ImplementationsController : AppController
{
    private readonly AppDbContext _db;
    private readonly ImplementationService _impl;
    private readonly WorkService _work;
    private readonly RequestPermissions _perms;
    public ImplementationsController(AppDbContext db, ImplementationService impl, WorkService work, RequestPermissions perms, PortalService portal)
    { _db = db; _impl = impl; _work = work; _perms = perms; _portal = portal; }
    private readonly PortalService _portal;

    [HttpPost, RequirePermission(Perm.ImplManage)]
    public async Task<IActionResult> IssuePortal(int id, int days = 30)
    {
        try
        {
            var token = await _portal.IssueAsync(id, days, UserId);
            TempData["PortalLink"] = $"{Request.Scheme}://{Request.Host}/portal/{token}";
            Flash("Link do portal gerado. Ele é exibido apenas agora; copie e envie ao cliente.");
        }
        catch (WorkException ex) { FlashFail(ex.Message); }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, RequirePermission(Perm.ImplManage)]
    public async Task<IActionResult> RevokePortal(int id)
    {
        await _portal.RevokeAllAsync(id); Flash("Links do portal revogados.");
        return RedirectToAction(nameof(Details), new { id });
    }

    public async Task<IActionResult> Index(ImplementationStatus? status, string? busca, string? visualizacao)
    {
        var q = _db.Implementations.AsQueryable();
        if (status.HasValue) q = q.Where(i => i.Status == status);
        if (!string.IsNullOrWhiteSpace(busca))
        {
            var term = busca.Trim().ToLowerInvariant();
            q = q.Where(i => _db.Customers.Any(c => c.Id == i.CustomerId && c.Name.ToLower().Contains(term)) ||
                _db.WorkProjects.Any(p => p.Id == i.ProjectId && (p.Name.ToLower().Contains(term) || p.Code.ToLower().Contains(term))));
        }
        var list = await q.OrderByDescending(i => i.CreatedAt).Take(200).ToListAsync();
        var projects = await _db.WorkProjects.Where(p => p.Kind == WorkKind.Implantacao).ToDictionaryAsync(p => p.Id);
        var customers = await _db.Customers.ToDictionaryAsync(c => c.Id, c => c.Name);
        var progress = new Dictionary<int, decimal>();
        foreach (var i in list) progress[i.Id] = await _work.ProgressAsync(i.ProjectId);
        var now = DateTime.UtcNow;
        var all = await _db.Implementations.Select(i => new { i.Status, i.PlannedGoLive, i.ActualGoLive, i.ActualEnd, i.ActualStart, i.CreatedAt }).ToListAsync();
        var finished = all.Where(i => i.ActualEnd != null).ToList();
        ViewBag.Kpi = new
        {
            Active = all.Count(i => i.Status is not (ImplementationStatus.Concluida or ImplementationStatus.Cancelada)),
            Done = all.Count(i => i.Status == ImplementationStatus.Concluida),
            Late = all.Count(i => i.ActualGoLive == null && i.PlannedGoLive < now && i.Status is not (ImplementationStatus.Concluida or ImplementationStatus.Cancelada)),
            WaitingClient = all.Count(i => i.Status == ImplementationStatus.AguardandoCliente),
            WaitingThird = all.Count(i => i.Status == ImplementationStatus.AguardandoTerceiros),
            GoLivesSoon = all.Count(i => i.ActualGoLive == null && i.PlannedGoLive >= now && i.PlannedGoLive <= now.AddDays(30)),
            AvgDays = finished.Count == 0 ? (double?)null : Math.Round(finished.Average(i => (i.ActualEnd!.Value - (i.ActualStart ?? i.CreatedAt)).TotalDays), 1)
        };
        ViewBag.Projects = projects; ViewBag.Customers = customers; ViewBag.Progress = progress; ViewBag.Status = status;
        ViewBag.Busca = busca;
        ViewBag.ListView = visualizacao == "lista";
        var projectIds = list.Select(i => i.ProjectId).Distinct().ToArray();
        ViewBag.Coordinators = await _db.Users.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.Name);
        var upcoming = await _db.WorkTasks.AsNoTracking()
            .Where(t => projectIds.Contains(t.ProjectId) && !t.IsDismissed && t.Status != WorkStatus.Done && t.Status != WorkStatus.Cancelled)
            .GroupBy(t => t.ProjectId)
            .Select(group => group.OrderBy(t => t.DueDate == null).ThenBy(t => t.DueDate).ThenBy(t => t.Position).ThenBy(t => t.Id).First())
            .ToListAsync();
        ViewBag.Upcoming = upcoming.ToDictionary(t => t.ProjectId);
        ViewBag.Templates = await _db.ImplementationTemplates.Where(t => t.IsActive).OrderBy(t => t.Name).ToListAsync();
        ViewBag.Candidates = await _db.Contracts.Where(c => c.Kind == "SERVICO" && c.Status == ContractStatus.Assinado && !_db.Implementations.Any(i => i.ContractId == c.Id))
            .OrderByDescending(c => c.SignedAt).Take(50).ToListAsync();
        return View(list);
    }

    [HttpPost, RequirePermission(Perm.ImplManage)]
    public async Task<IActionResult> Create(int contractId, int? templateId)
    {
        var r = await _impl.CreateFromContractAsync(contractId, UserId, templateId);
        if (r.Implementation != null) { if (r.Created) Flash("Implantação criada."); else FlashWarn(r.Message ?? ""); return RedirectToAction(nameof(Details), new { id = r.Implementation.Id }); }
        FlashFail(r.Message ?? "Não foi possível criar a implantação.");
        return RedirectToAction(nameof(Index));
    }

    public async Task<IActionResult> Details(int id)
    {
        var i = await _db.Implementations.FindAsync(id); if (i == null) return NotFound();
        var p = await _db.WorkProjects.FindAsync(i.ProjectId);
        ViewBag.Project = p;
        ViewBag.Customer = i.CustomerId.HasValue ? await _db.Customers.FindAsync(i.CustomerId.Value) : null;
        var contract = i.ContractId.HasValue ? await _db.Contracts.FindAsync(i.ContractId.Value) : null;
        ViewBag.Contract = contract;
        ViewBag.Fin = contract != null ? _impl.Financials(contract) : null;
        ViewBag.Stages = await _db.WorkStages.Where(s => s.ProjectId == i.ProjectId).OrderBy(s => s.Position).ToListAsync();
        ViewBag.Tasks = await _db.WorkTasks.Where(t => t.ProjectId == i.ProjectId && t.ParentId == null).OrderBy(t => t.Position).ToListAsync();
        ViewBag.Blockers = await _db.ImplementationBlockers.Where(b => b.ImplementationId == id).OrderByDescending(b => b.StartedAt).ToListAsync();
        ViewBag.Timing = await _impl.TimingAsync(id);
        ViewBag.Health = await _work.HealthAsync(i.ProjectId);
        ViewBag.Users = await _db.Users.Where(u => u.IsActive).ToDictionaryAsync(u => u.Id, u => u.Name);
        ViewBag.Template = i.TemplateId.HasValue ? await _db.ImplementationTemplates.FindAsync(i.TemplateId.Value) : null;
        return View(i);
    }

    [HttpPost, RequirePermission(Perm.ImplManage)]
    public async Task<IActionResult> SetStatus(int id, ImplementationStatus status)
    {
        try { await _impl.SetStatusAsync(id, status, UserId); Flash("Status atualizado."); } catch (WorkException ex) { FlashFail(ex.Message); }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, RequirePermission(Perm.ImplManage)]
    public async Task<IActionResult> GoLive(int id, DateTime date, bool authorized = false)
    {
        try { await _impl.GoLiveAsync(id, date, UserId, authorized && _perms.Has(Perm.ImplApprove)); Flash("Go-live registrado. A cobrança segue exclusivamente o contrato assinado."); }
        catch (WorkException ex) { FlashFail(ex.Message); }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, RequirePermission(Perm.ImplManage)]
    public async Task<IActionResult> AddBlocker(int id, BlockerCategory category, string reason, DateTime? expected, string? impact)
    {
        try { await _impl.AddBlockerAsync(id, category, reason, null, UtcDate(expected), impact, UserId); Flash("Bloqueio registrado."); } catch (WorkException ex) { FlashFail(ex.Message); }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, RequirePermission(Perm.ImplManage)]
    public async Task<IActionResult> ResolveBlocker(int id, int implId, string? resolution)
    {
        try { await _impl.ResolveBlockerAsync(id, resolution, UserId); Flash("Bloqueio resolvido."); } catch (WorkException ex) { FlashFail(ex.Message); }
        return RedirectToAction(nameof(Details), new { id = implId });
    }

    public async Task<IActionResult> Templates()
    {
        ViewBag.Products = await _db.ContractProducts.OrderBy(p => p.Name).ToListAsync();
        return View(await _db.ImplementationTemplates.OrderBy(t => t.Name).ThenByDescending(t => t.Version).ToListAsync());
    }

    public async Task<IActionResult> TemplateEdit(int id)
    {
        var t = await _db.ImplementationTemplates.FindAsync(id); if (t == null) return NotFound();
        ViewBag.Products = await _db.ContractProducts.OrderBy(p => p.Name).ToListAsync();
        return View(t);
    }

    /// <summary>Saving always creates a new version; implementations already created keep their own version and tasks.</summary>
    [HttpPost, RequirePermission(Perm.ImplManage)]
    public async Task<IActionResult> TemplateSave(string name, int? productId, string? description, string structureJson, bool activate = true)
    {
        try
        {
            var stages = ImplementationService.ParseStructure(structureJson);
            if (stages.Count == 0 || stages.Any(s => s.Tasks.Count == 0)) throw new WorkException("Cada etapa precisa de ao menos uma atividade.");
            var t = await _impl.SaveTemplateVersionAsync(name, productId, stages, description, UserId);
            if (!activate) { t.IsActive = false; await _db.SaveChangesAsync(); }
            Flash($"Template salvo como versão {t.Version}. Implantações existentes não foram alteradas.");
        }
        catch (System.Text.Json.JsonException) { FlashFail("Estrutura JSON inválida."); }
        catch (WorkException ex) { FlashFail(ex.Message); }
        return RedirectToAction(nameof(Templates));
    }

    [HttpPost, RequirePermission(Perm.ImplManage)]
    public async Task<IActionResult> TemplateToggle(int id)
    {
        var t = await _db.ImplementationTemplates.FindAsync(id); if (t == null) return NotFound();
        if (!t.IsActive && t.ProductId == null) { FlashFail("Vincule o template a um produto antes de ativar (edite e salve uma nova versão)."); return RedirectToAction(nameof(Templates)); }
        t.IsActive = !t.IsActive; await _db.SaveChangesAsync();
        return RedirectToAction(nameof(Templates));
    }
}
