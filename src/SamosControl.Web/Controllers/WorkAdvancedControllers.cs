using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using SamosControl.Application;
using SamosControl.Domain;
using SamosControl.Infrastructure;
using SamosControl.Integrations;
using SamosControl.Web.Infrastructure;

namespace SamosControl.Web.Controllers;

[RequirePermission(Perm.ProjectsView, Perm.ImplView)]
public class WikiController : AppController
{
    private readonly AppDbContext _db; private readonly WikiService _wiki; private readonly RequestPermissions _perms;
    public WikiController(AppDbContext db, WikiService wiki, RequestPermissions perms) { _db = db; _wiki = wiki; _perms = perms; }
    private bool CanManage => _perms.Has(Perm.ProjectsManage) || _perms.Has(Perm.ImplManage);

    public async Task<IActionResult> Index(string? q, string? category)
    {
        ViewBag.Q = q; ViewBag.Category = category; ViewBag.CanManage = CanManage;
        return View(await _wiki.SearchAsync(q, category, CanManage));
    }

    public async Task<IActionResult> Page(string slug)
    {
        var p = await _wiki.Visible(CanManage).FirstOrDefaultAsync(x => x.Slug == slug);
        if (p == null) return NotFound();
        ViewBag.Html = WikiService.Render(p.Body); ViewBag.CanManage = CanManage;
        ViewBag.Links = await _db.WikiLinks.Where(l => l.PageId == p.Id).ToListAsync();
        return View(p);
    }

    [RequirePermission(Perm.ProjectsManage, Perm.ImplManage)]
    public async Task<IActionResult> Edit(int? id)
    {
        if (id.HasValue) { var p = await _db.WikiPages.FindAsync(id.Value); return p == null ? NotFound() : View(p); }
        return View(new WikiPage());
    }

    [HttpPost, RequirePermission(Perm.ProjectsManage, Perm.ImplManage)]
    public async Task<IActionResult> Save(int? id, string title, string? category, string? body, string? visibility, string? tags, int? version)
    {
        try
        {
            var p = await _wiki.SaveAsync(id is > 0 ? id : null, title, category ?? "", body ?? "", visibility ?? "Todos", tags, UserId, version, UserId);
            Flash("Artigo salvo."); return RedirectToAction(nameof(Page), new { slug = p.Slug });
        }
        catch (WorkException ex)
        {
            FlashFail(ex.Message);
            return View("Edit", new WikiPage { Id = id ?? 0, Title = title ?? "", Category = category ?? "Procedimentos", Body = body ?? "", Visibility = visibility ?? "Todos", Tags = tags, Version = version ?? 1 });
        }
    }

    /// <summary>Live preview for the editor: same Markdig pipeline as the saved article.</summary>
    [HttpPost, RequirePermission(Perm.ProjectsManage, Perm.ImplManage)]
    public IActionResult Preview([FromForm] string? body) => Content(WikiService.Render(body ?? ""), "text/html");

    public async Task<IActionResult> History(int id)
    {
        var p = await _db.WikiPages.FindAsync(id); if (p == null || (p.Visibility == "Restrito" && !CanManage)) return NotFound();
        ViewBag.Page = p; ViewBag.CanManage = CanManage;
        return View(await _db.WikiPageVersions.Where(v => v.PageId == id).OrderByDescending(v => v.Version).ToListAsync());
    }

    [HttpPost, RequirePermission(Perm.ProjectsManage, Perm.ImplManage)]
    public async Task<IActionResult> Restore(int id, int version)
    {
        try { await _wiki.RestoreAsync(id, version, UserId); Flash($"Versão {version} restaurada como nova versão."); }
        catch (WorkException ex) { FlashFail(ex.Message); }
        return RedirectToAction(nameof(History), new { id });
    }

    [HttpPost, RequirePermission(Perm.ProjectsManage, Perm.ImplManage)]
    public async Task<IActionResult> Link(int id, string targetType, int targetId, string slug)
    {
        try { await _wiki.LinkAsync(id, targetType, targetId); Flash("Vínculo criado."); }
        catch (WorkException ex) { FlashFail(ex.Message); }
        return RedirectToAction(nameof(Page), new { slug });
    }

    [HttpPost, RequirePermission(Perm.ProjectsManage, Perm.ImplManage)]
    public async Task<IActionResult> Archive(int id)
    {
        var p = await _db.WikiPages.FindAsync(id); if (p != null) { p.IsArchived = true; p.Version++; await _db.SaveChangesAsync(); Flash("Artigo arquivado."); }
        return RedirectToAction(nameof(Index));
    }
}

[RequirePermission(Perm.ProjectsView, Perm.ImplView)]
public class MeetingsController : AppController
{
    private readonly AppDbContext _db; private readonly MeetingService _meetings;
    public MeetingsController(AppDbContext db, MeetingService meetings) { _db = db; _meetings = meetings; }

    public async Task<IActionResult> Index(int? projectId, int? implementationId)
    {
        var q = _db.WorkMeetings.AsQueryable();
        if (projectId.HasValue) q = q.Where(m => m.ProjectId == projectId);
        if (implementationId.HasValue) q = q.Where(m => m.ImplementationId == implementationId);
        ViewBag.ProjectId = projectId; ViewBag.ImplementationId = implementationId;
        ViewBag.Projects = await _db.WorkProjects.Where(p => !p.IsArchived).OrderBy(p => p.Name).ToListAsync();
        ViewBag.Users = await _db.Users.Where(u => u.IsActive).OrderBy(u => u.Name).ToListAsync();
        var list = await q.OrderByDescending(m => m.Date).Take(100).ToListAsync();
        var ids = list.Select(m => m.Id).ToList();
        ViewBag.Tasks = await (from mt in _db.WorkMeetingTasks.Where(x => ids.Contains(x.MeetingId)) join t in _db.WorkTasks on mt.TaskId equals t.Id select new { mt.MeetingId, t.Id, t.Title, t.Status }).ToListAsync();
        return View(list);
    }

    [HttpPost, RequirePermission(Perm.ProjectsManage, Perm.ImplManage)]
    public async Task<IActionResult> Save(int? projectId, int? implementationId, string title, DateTime? date, string? participants, string? agenda, string? summary, string? decisions, string? pending, string? nextSteps)
    {
        try
        {
            await _meetings.SaveAsync(new WorkMeeting { ProjectId = projectId, ImplementationId = implementationId, Title = title, Date = UtcDate(date) ?? DateTime.UtcNow, Participants = participants, Agenda = agenda, Summary = summary, Decisions = decisions, Pending = pending, NextSteps = nextSteps }, UserId);
            Flash("Reunião registrada.");
        }
        catch (WorkException ex) { FlashFail(ex.Message); }
        return RedirectToAction(nameof(Index), new { projectId, implementationId });
    }

    [HttpPost, RequirePermission(Perm.ProjectsManage, Perm.ImplManage)]
    public async Task<IActionResult> Convert(int id, int projectId, string title, int? assigneeId, DateTime? due, int? implementationId)
    {
        try { var t = await _meetings.ConvertAsync(id, projectId, title, assigneeId, UtcDate(due), UserId); Flash($"Atividade criada: {t.Title}."); }
        catch (WorkException ex) { FlashFail(ex.Message); }
        return RedirectToAction(nameof(Index), new { projectId = implementationId.HasValue ? (int?)null : projectId, implementationId });
    }
}

[RequirePermission(Perm.ImplView)]
public class DocumentsController : AppController
{
    private readonly AppDbContext _db; private readonly DocumentService _docs; private readonly RequestPermissions _perms;
    public DocumentsController(AppDbContext db, DocumentService docs, RequestPermissions perms) { _db = db; _docs = docs; _perms = perms; }

    public async Task<IActionResult> Index(int implementationId)
    {
        var impl = await _db.Implementations.FindAsync(implementationId); if (impl == null) return NotFound();
        var docs = await _db.WorkDocuments.Where(d => d.ImplementationId == implementationId).OrderByDescending(d => d.UpdatedAt).ToListAsync();
        var ids = docs.Select(d => d.Id).ToList();
        ViewBag.Impl = impl;
        ViewBag.Versions = (await _db.WorkDocumentVersions.Where(v => ids.Contains(v.DocumentId)).OrderByDescending(v => v.Version).ToListAsync()).GroupBy(v => v.DocumentId).ToDictionary(g => g.Key, g => g.ToList());
        ViewBag.Comments = (await _db.WorkDocumentComments.Where(c => ids.Contains(c.DocumentId)).OrderBy(c => c.CreatedAt).ToListAsync()).GroupBy(c => c.DocumentId).ToDictionary(g => g.Key, g => g.ToList());
        ViewBag.CanManage = _perms.Has(Perm.ImplManage); ViewBag.CanApprove = _perms.Has(Perm.ImplApprove);
        return View(docs);
    }

    [HttpPost, RequirePermission(Perm.ImplManage), RequestSizeLimit(DocumentService.MaxBytes + 1_000_000)]
    public async Task<IActionResult> Upload(int implementationId, int? documentId, string? title, string? category, bool sensitive, IFormFile? file)
    {
        try
        {
            if (file == null || file.Length == 0) throw new WorkException("Selecione um arquivo.");
            using var ms = new MemoryStream(); await file.CopyToAsync(ms);
            await _docs.UploadAsync(documentId, implementationId, title ?? "", category ?? "Outros", file.FileName, file.ContentType, ms.ToArray(), UserId, User.FindFirstValue(ClaimTypes.Email), sensitive);
            Flash("Documento enviado.");
        }
        catch (WorkException ex) { FlashFail(ex.Message); }
        return RedirectToAction(nameof(Index), new { implementationId });
    }

    [HttpPost, RequirePermission(Perm.ImplManage)]
    public async Task<IActionResult> RequestDoc(int implementationId, string title, string? category, bool clientVisible)
    {
        try { await _docs.RequestAsync(implementationId, title, category ?? "Outros", clientVisible, UserId); Flash("Documento solicitado."); }
        catch (WorkException ex) { FlashFail(ex.Message); }
        return RedirectToAction(nameof(Index), new { implementationId });
    }

    [HttpPost, RequirePermission(Perm.ImplApprove)]
    public async Task<IActionResult> Review(int id, int implementationId, bool approve, string? note)
    {
        try { await _docs.ReviewAsync(id, approve, note, UserId); Flash(approve ? "Documento aprovado." : "Documento rejeitado."); }
        catch (WorkException ex) { FlashFail(ex.Message); }
        return RedirectToAction(nameof(Index), new { implementationId });
    }

    [HttpPost]
    public async Task<IActionResult> Comment(int id, int implementationId, string text)
    {
        try { await _docs.CommentAsync(id, UserId, User.FindFirstValue(ClaimTypes.Email), text); } catch (WorkException ex) { FlashFail(ex.Message); }
        return RedirectToAction(nameof(Index), new { implementationId });
    }

    public async Task<IActionResult> Download(int id, int? version)
    {
        try
        {
            var (data, v) = await _docs.ReadAsync(id, version, UserId, _perms.Has(Perm.ImplApprove));
            return File(data, "application/octet-stream", v.FileName);
        }
        catch (WorkException ex) { FlashFail(ex.Message); return Redirect(Request.Headers.Referer.ToString() is { Length: > 0 } r ? r : "/Implementations"); }
    }
}

[RequirePermission(Perm.ProjectsView, Perm.ImplView)]
public class ProjectToolsController : AppController
{
    private readonly AppDbContext _db; private readonly WorkService _work; private readonly CustomFieldService _fields;
    private readonly WorkReportService _reports; private readonly GitHubService _github; private readonly RequestPermissions _perms;
    public ProjectToolsController(AppDbContext db, WorkService work, CustomFieldService fields, WorkReportService reports, GitHubService github, RequestPermissions perms)
    { _db = db; _work = work; _fields = fields; _reports = reports; _github = github; _perms = perms; }

    private IActionResult Back(int id) => RedirectToAction(nameof(Config), new { id });

    public async Task<IActionResult> Config(int id)
    {
        var p = await _db.WorkProjects.FindAsync(id); if (p == null) return NotFound();
        ViewBag.Statuses = WorkService.StatusesFor(p);
        ViewBag.Defs = await _db.CustomFieldDefs.Where(d => d.IsActive && (d.ProjectId == null || d.ProjectId == id)).OrderBy(d => d.Position).ToListAsync();
        var projDefs = await _fields.DefsAsync(CustomFieldScope.Projeto, id);
        ViewBag.ProjectDefs = projDefs; ViewBag.Values = await _fields.GetAsync(id, projDefs.Select(d => d.Id));
        ViewBag.Views = await _db.WorkSavedViews.Where(v => v.ProjectId == id && (v.Shared || v.OwnerId == UserId)).OrderBy(v => v.Name).ToListAsync();
        ViewBag.CanManage = _perms.Has(Perm.ProjectsManage);
        return View(p);
    }

    [HttpPost, RequirePermission(Perm.ProjectsManage)]
    public async Task<IActionResult> Statuses(int id, string? statuses)
    {
        try { await _work.SetProjectStatusesAsync(id, (statuses ?? "").Split(new[] { '\n', ',', ';' }, StringSplitOptions.RemoveEmptyEntries), UserId); Flash("Status salvos."); }
        catch (WorkException ex) { FlashFail(ex.Message); }
        return Back(id);
    }

    [HttpPost, RequirePermission(Perm.ProjectsManage)]
    public async Task<IActionResult> DefineField(int id, CustomFieldScope scope, string name, CustomFieldType type, string? options, bool required, bool allProjects)
    {
        try
        {
            await _fields.DefineAsync(scope, allProjects ? null : id, name, type, (options ?? "").Split(new[] { '\n', ',', ';' }, StringSplitOptions.RemoveEmptyEntries), required);
            Flash("Campo criado.");
        }
        catch (WorkException ex) { FlashFail(ex.Message); }
        return Back(id);
    }

    [HttpPost, RequirePermission(Perm.ProjectsManage)]
    public async Task<IActionResult> DisableField(int id, int fieldId)
    {
        var d = await _db.CustomFieldDefs.FindAsync(fieldId); if (d != null) { d.IsActive = false; await _db.SaveChangesAsync(); Flash("Campo desativado (valores preservados)."); }
        return Back(id);
    }

    [HttpPost, RequirePermission(Perm.ProjectsManage)]
    public async Task<IActionResult> SetValues(int id, int entityId, string returnTo, IFormCollection form)
    {
        try
        {
            var vals = new Dictionary<int, string?>();
            foreach (var k in form.Keys.Where(k => k.StartsWith("f_") && int.TryParse(k[2..], out _))) vals[int.Parse(k[2..])] = string.Join(";", form[k].ToArray());
            // unchecked checkboxes are not posted: keep them explicit
            foreach (var d in await _db.CustomFieldDefs.Where(d => d.Type == CustomFieldType.Checkbox).ToListAsync())
                if (form.ContainsKey("c_" + d.Id)) vals[d.Id] = form.ContainsKey("f_" + d.Id) ? "true" : "false";
            await _fields.SetAsync(entityId, vals); Flash("Campos salvos.");
        }
        catch (WorkException ex) { FlashFail(ex.Message); }
        return returnTo == "task" ? RedirectToAction("Task", "Projects", new { id = entityId }) : Back(id);
    }

    [HttpPost]
    public async Task<IActionResult> SaveView(int id, string name, string? query, bool shared)
    {
        if (string.IsNullOrWhiteSpace(name)) { FlashFail("Informe o nome da visão."); return Back(id); }
        if (!(query ?? "").StartsWith("view=") && !(query ?? "").Contains('=')) query = "";
        _db.WorkSavedViews.Add(new WorkSavedView { ProjectId = id, OwnerId = UserId, Name = name.Trim().Truncate(80), Query = (query ?? "").TrimStart('?').Truncate(1000), Shared = shared && _perms.Has(Perm.ProjectsManage) });
        await _db.SaveChangesAsync(); Flash("Visão salva.");
        return Back(id);
    }

    [HttpPost]
    public async Task<IActionResult> DeleteView(int id, int viewId)
    {
        var v = await _db.WorkSavedViews.FindAsync(viewId);
        if (v != null && (v.OwnerId == UserId || _perms.Has(Perm.ProjectsManage))) { _db.WorkSavedViews.Remove(v); await _db.SaveChangesAsync(); }
        return Back(id);
    }

    public async Task<IActionResult> Gantt(int id)
    {
        var p = await _db.WorkProjects.FindAsync(id); if (p == null) return NotFound();
        ViewBag.Users = await _db.Users.ToDictionaryAsync(u => u.Id, u => u.Name);
        return View(p);
    }

    public async Task<IActionResult> GanttData(int id)
    {
        var rows = await _reports.GanttAsync(id);
        return Json(rows.Select(r => new { r.Task.Id, r.Task.Title, r.Task.Status, Start = r.Start.ToString("yyyy-MM-dd"), End = r.End.ToString("yyyy-MM-dd"), r.Critical, r.Conflict, r.DependsOn }));
    }

    public async Task<IActionResult> ExportCsv(int id)
    {
        var p = await _db.WorkProjects.FindAsync(id); if (p == null) return NotFound();
        return File(await _reports.TasksCsvAsync(id), "text/csv; charset=utf-8", $"{p.Code}-atividades.csv");
    }

    [HttpPost, RequirePermission(Perm.ProjectsManage, Perm.ImplManage)]
    public async Task<IActionResult> GitHubLinkAdd(int taskId, string kind, string repo, int? number, string? reference, string? title)
    {
        try { await _github.AddLinkAsync(taskId, kind, repo, number, reference, title); Flash("Vínculo GitHub criado."); }
        catch (WorkException ex) { FlashFail(ex.Message); }
        return RedirectToAction("Task", "Projects", new { id = taskId });
    }

    [HttpPost, RequirePermission(Perm.ProjectsManage, Perm.ImplManage)]
    public async Task<IActionResult> GitHubLinkRemove(int taskId, int linkId)
    {
        var l = await _db.GitHubLinks.FindAsync(linkId); if (l != null && l.TaskId == taskId) { _db.GitHubLinks.Remove(l); await _db.SaveChangesAsync(); }
        return RedirectToAction("Task", "Projects", new { id = taskId });
    }

    [HttpPost]
    public async Task<IActionResult> Follow(int taskId, bool follow = true)
    {
        await _work.FollowAsync(taskId, UserId, follow);
        return RedirectToAction("Task", "Projects", new { id = taskId });
    }
}

[AllowAnonymous, IgnoreAntiforgeryToken, EnableRateLimiting("webhook")]
[Route("api/webhooks/github")]
public class GitHubWebhookController : ControllerBase
{
    private readonly GitHubService _gh; private readonly SettingsService _settings;
    public GitHubWebhookController(GitHubService gh, SettingsService settings) { _gh = gh; _settings = settings; }

    [HttpPost]
    public async Task<IActionResult> Post()
    {
        var secret = _settings.Get(SettingKeys.GitHubWebhookSecret);
        if (string.IsNullOrEmpty(secret)) return StatusCode(503, new { message = "Webhook do GitHub não configurado (GITHUB_WEBHOOK_SECRET)." });
        using var ms = new MemoryStream();
        await Request.Body.CopyToAsync(ms);
        var body = ms.ToArray();
        if (!GitHubService.VerifySignature(secret, body, Request.Headers["X-Hub-Signature-256"].FirstOrDefault())) return Unauthorized();
        var ev = Request.Headers["X-GitHub-Event"].FirstOrDefault() ?? "";
        var delivery = Request.Headers["X-GitHub-Delivery"].FirstOrDefault();
        if (string.IsNullOrEmpty(delivery)) return BadRequest();
        using var doc = JsonDocument.Parse(body);
        var n = await _gh.HandleAsync(ev, delivery, doc.RootElement.Clone());
        return Ok(new { affected = n });
    }
}

/// <summary>Token-based customer portal: read-only progress plus upload of requested documents.</summary>
[AllowAnonymous]
[Route("portal")]
public class PortalController : Controller
{
    private readonly PortalService _portal; private readonly AppDbContext _db; private readonly DocumentService _docs;
    public PortalController(PortalService portal, AppDbContext db, DocumentService docs) { _portal = portal; _db = db; _docs = docs; }

    [HttpGet("{token}")]
    public async Task<IActionResult> Index(string token)
    {
        var impl = await _portal.ResolveAsync(token);
        if (impl == null) return View("Invalid");
        var all = await _db.WorkTasks.Where(t => t.ProjectId == impl.ProjectId && !t.IsDismissed && t.ParentId == null && t.Status != WorkStatus.Cancelled).Select(t => new { t.Weight, t.Status, t.ClientVisible, t.Title, t.DueDate, t.Position }).ToListAsync();
        var tasks = all.Where(t => t.ClientVisible).OrderBy(t => t.Position).ToList();
        ViewBag.Token = token;
        ViewBag.Tasks = tasks.Select(t => (t.Title, t.Status, t.DueDate)).ToList();
        var total = all.Sum(t => t.Weight);
        ViewBag.Progress = total > 0 ? Math.Round(100m * all.Where(t => t.Status == WorkStatus.Done).Sum(t => t.Weight) / total, 0) : 0m;
        ViewBag.Blockers = await _db.ImplementationBlockers.Where(b => b.ImplementationId == impl.Id && b.ResolvedAt == null && b.Category == BlockerCategory.Cliente).ToListAsync();
        ViewBag.Requests = await _db.WorkDocuments.Where(d => d.ImplementationId == impl.Id && d.ClientVisible && (d.Status == DocumentStatus.Solicitado || d.Status == DocumentStatus.Rejeitado)).ToListAsync();
        return View(impl);
    }

    [HttpPost("{token}/upload/{documentId:int}")]
    [RequestSizeLimit(DocumentService.MaxBytes + 1_000_000)]
    public async Task<IActionResult> Upload(string token, int documentId, IFormFile? file)
    {
        var impl = await _portal.ResolveAsync(token);
        if (impl == null) return View("Invalid");
        var doc = await _db.WorkDocuments.FirstOrDefaultAsync(d => d.Id == documentId && d.ImplementationId == impl.Id && d.ClientVisible && (d.Status == DocumentStatus.Solicitado || d.Status == DocumentStatus.Rejeitado));
        if (doc == null || file == null || file.Length == 0) return RedirectToAction(nameof(Index), new { token });
        try
        {
            using var ms = new MemoryStream(); await file.CopyToAsync(ms);
            await _docs.UploadAsync(doc.Id, impl.Id, doc.Title, doc.Category, file.FileName, file.ContentType, ms.ToArray(), null, "Cliente (portal)");
            TempData["PortalMsg"] = "Documento enviado. Obrigado!";
        }
        catch (WorkException ex) { TempData["PortalErr"] = ex.Message; }
        return RedirectToAction(nameof(Index), new { token });
    }
}
