using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SamosControl.Application;
using SamosControl.Domain;
using SamosControl.Infrastructure;
using SamosControl.Web.Infrastructure;

namespace SamosControl.Web.Controllers;

public record ProjectQueueItem(int Id, string Title, string Project, DateTime? DueDate);

public record TaskCard(WorkTask Task, string? Assignee, int SubDone, int SubTotal, int CheckDone, int CheckTotal, bool Overdue);

[RequirePermission(Perm.ProjectsView, Perm.ImplView)]
public class ProjectsController : AppController
{
    private readonly AppDbContext _db;
    private readonly WorkService _work;
    private readonly RequestPermissions _perms;
    public ProjectsController(AppDbContext db, WorkService work, RequestPermissions perms) { _db = db; _work = work; _perms = perms; }

    private async Task<IActionResult> Try(Func<Task> act, string ok, object? route = null, string? action = null)
    {
        try { await act(); if (ok.Length > 0) Flash(ok); }
        catch (WorkException ex) { FlashFail(ex.Message); }
        return action != null ? RedirectToAction(action, route) : Redirect(Request.Headers.Referer.ToString() is { Length: > 0 } r ? r : "/Projects");
    }

    public async Task<IActionResult> Index(int? workspaceId, string? q, bool meus = false)
    {
        var projects = _db.WorkProjects.Where(p => p.Kind == WorkKind.Projeto && !p.IsArchived);
        if (meus) projects = projects.Where(p => p.OwnerId == UserId);
        if (workspaceId.HasValue) projects = projects.Where(p => p.WorkspaceId == workspaceId);
        if (!string.IsNullOrWhiteSpace(q)) projects = projects.Where(p => p.Name.ToLower().Contains(q.ToLower()) || p.Code.ToLower().Contains(q.ToLower()));
        var list = await projects.OrderBy(p => p.Name).Take(200).ToListAsync();
        var progress = new Dictionary<int, decimal>();
        foreach (var project in list) progress[project.Id] = await _work.ProgressAsync(project.Id);
        var today = DateTime.SpecifyKind(AppTime.ToLocal(DateTime.UtcNow).Date, DateTimeKind.Utc);
        var mine = await (from t in _db.WorkTasks.AsNoTracking()
                          join p in _db.WorkProjects.AsNoTracking() on t.ProjectId equals p.Id
                          where p.Kind == WorkKind.Projeto && !p.IsArchived && t.AssigneeId == UserId &&
                              !t.IsDismissed && t.Status != WorkStatus.Done && t.Status != WorkStatus.Cancelled
                          orderby t.DueDate == null, t.DueDate, t.Id
                          select new ProjectQueueItem(t.Id, t.Title, p.Name, t.DueDate)).Take(10).ToListAsync();
        ViewBag.MyQueue = mine;
        ViewBag.Today = today;
        ViewBag.Workspaces = await _db.Workspaces.Where(w => !w.IsArchived).OrderBy(w => w.Position).ToListAsync();
        ViewBag.Meus = meus;
        ViewBag.Progress = progress; ViewBag.WorkspaceId = workspaceId; ViewBag.Q = q;
        ViewBag.Users = await _db.Users.Where(u => u.IsActive).OrderBy(u => u.Name).ToListAsync();
        return View(list);
    }

    [HttpPost, RequirePermission(Perm.ProjectsManage)]
    public async Task<IActionResult> Create(string name, int? workspaceId, int? ownerId, DateTime? start, DateTime? due, string? description, string? objective, WorkPriority priority = WorkPriority.Media)
    {
        try
        {
            var p = await _work.CreateProjectAsync(name, WorkKind.Projeto, workspaceId, ownerId ?? UserId, null, null, UtcDate(start), UtcDate(due), description, objective, priority);
            Flash("Projeto criado.");
            return RedirectToAction(nameof(Details), new { id = p.Id });
        }
        catch (WorkException ex) { FlashFail(ex.Message); return RedirectToAction(nameof(Index)); }
    }

    [HttpPost, RequirePermission(Perm.ProjectsManage)]
    public async Task<IActionResult> SaveWorkspace(int id, string name, string? department, int? parentId, string? returnTo)
    {
        var back = returnTo == "workspaces" ? nameof(Workspaces) : nameof(Index);
        if (string.IsNullOrWhiteSpace(name)) { FlashFail("Informe o nome."); return RedirectToAction(back); }
        var w = id == 0 ? new Workspace() : await _db.Workspaces.FindAsync(id);
        if (w == null) return NotFound();
        if (parentId == id && id != 0) { FlashFail("Um workspace não pode ser pai de si mesmo."); return RedirectToAction(back); }
        if (id != 0 && parentId.HasValue)
        {
            var cur = parentId; var guard = 0;
            while (cur.HasValue && guard++ < 50)
            {
                if (cur == id) { FlashFail("A movimentação criaria um ciclo na hierarquia."); return RedirectToAction(back); }
                cur = await _db.Workspaces.Where(x => x.Id == cur).Select(x => x.ParentId).FirstOrDefaultAsync();
            }
        }
        w.Name = name.Trim(); w.Department = department?.Trim();
        if (id != 0 || parentId.HasValue) w.ParentId = parentId;
        if (id == 0) { w.Position = await _db.Workspaces.CountAsync(); _db.Workspaces.Add(w); }
        await _db.SaveChangesAsync(); Flash("Workspace salvo.");
        return RedirectToAction(back);
    }

    public async Task<IActionResult> Workspaces()
    {
        var all = await _db.Workspaces.OrderBy(w => w.Department).ThenBy(w => w.Position).ToListAsync();
        ViewBag.Counts = await _db.WorkProjects.Where(p => p.WorkspaceId != null && !p.IsArchived).GroupBy(p => p.WorkspaceId!.Value).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N);
        return View(all);
    }

    [HttpPost, RequirePermission(Perm.ProjectsManage)]
    public async Task<IActionResult> ArchiveWorkspace(int id)
    {
        var w = await _db.Workspaces.FindAsync(id); if (w == null) return NotFound();
        w.IsArchived = !w.IsArchived; await _db.SaveChangesAsync();
        Flash(w.IsArchived ? "Workspace arquivado. Os projetos continuam acessíveis." : "Workspace restaurado.");
        return RedirectToAction(nameof(Workspaces));
    }

    [HttpPost, RequirePermission(Perm.ProjectsManage)]
    public async Task<IActionResult> MoveProject(int id, int? workspaceId)
    {
        var p = await _db.WorkProjects.FindAsync(id); if (p == null) return NotFound();
        p.WorkspaceId = workspaceId; await _db.SaveChangesAsync(); Flash("Projeto movido.");
        return RedirectToAction(nameof(Details), new { id });
    }

    public async Task<IActionResult> Calendar(int? year, int? month, int? projectId)
    {
        if (year is < 2 or > 9998 || month is < 1 or > 12) return BadRequest();
        ViewBag.SelectedProject = projectId.HasValue ? await _db.WorkProjects.FindAsync(projectId.Value) : null;
        if (projectId.HasValue && ViewBag.SelectedProject is null) return NotFound();
        var first = new DateTime(year ?? DateTime.Today.Year, month ?? DateTime.Today.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var next = first.AddMonths(1);
        var tasks = await _db.WorkTasks.Where(t => (!projectId.HasValue || t.ProjectId == projectId) && !t.IsDismissed && t.DueDate >= first && t.DueDate < next && t.Status != WorkStatus.Cancelled).OrderBy(t => t.DueDate).Take(1000).ToListAsync();
        ViewBag.Projects = await _db.WorkProjects.ToDictionaryAsync(p => p.Id, p => p.Name);
        ViewBag.Month = first;
        return View(tasks);
    }

    /// <summary>Opens a related development/support activity from a task (e.g. an implementation problem) and keeps both linked.</summary>
    [HttpPost, RequirePermission(Perm.ProjectsManage, Perm.ImplManage)]
    public async Task<IActionResult> Convert(int id, int targetProjectId, string kind, string? note)
    {
        var src = await _db.WorkTasks.FindAsync(id); if (src == null) return NotFound();
        if (!_perms.Has(Perm.ProjectsManage)) { FlashFail("Sem permissão para criar atividades em projetos."); return RedirectToAction(nameof(Task), new { id }); }
        try
        {
            var label = kind switch { "bug" => "Bug", "melhoria" => "Melhoria", "chamado" => "Chamado", _ => "Desenvolvimento" };
            var created = await _work.AddTaskAsync(targetProjectId, $"[{label}] {src.Title}", description: string.IsNullOrWhiteSpace(note) ? src.Description : note, priority: src.Priority, userId: UserId);
            await _work.LinkAsync(created.Id, src.Id, WorkLinkType.RelacionadaA);
            await _work.CommentAsync(src.Id, UserId, $"Convertida em {label}: atividade #{created.Id}.", null);
            Flash($"{label} criado (#{created.Id}) e vinculado a esta atividade.");
            return RedirectToAction(nameof(Task), new { id = created.Id });
        }
        catch (WorkException ex) { FlashFail(ex.Message); return RedirectToAction(nameof(Task), new { id }); }
    }

    [HttpPost, RequirePermission(Perm.ProjectsManage)]
    public async Task<IActionResult> UpdateRisk(int id, string status, string? mitigation)
    {
        var r = await _db.WorkRisks.FindAsync(id); if (r == null) return NotFound();
        if (status is "Aberto" or "Mitigando" or "Ocorrido" or "Encerrado") r.Status = status;
        if (mitigation != null) r.Mitigation = mitigation.Trim();
        await _db.SaveChangesAsync();
        return RedirectToAction(nameof(Details), new { id = r.ProjectId });
    }

    [HttpPost, RequirePermission(Perm.ProjectsManage)]
    public async Task<IActionResult> ArchiveProject(int id)
    {
        var p = await _db.WorkProjects.FindAsync(id); if (p == null) return NotFound();
        p.IsArchived = !p.IsArchived; await _db.SaveChangesAsync(); Flash(p.IsArchived ? "Projeto arquivado." : "Projeto restaurado.");
        return RedirectToAction(nameof(Index));
    }

    public async Task<IActionResult> Details(int id, string? assignee, string? priority, string view = "kanban")
    {
        var p = await _db.WorkProjects.FindAsync(id); if (p == null) return NotFound();
        if (p.Kind == WorkKind.Implantacao)
        {
            var impl = await _db.Implementations.FirstOrDefaultAsync(i => i.ProjectId == id);
            if (impl != null) return RedirectToAction("Details", "Implementations", new { id = impl.Id });
        }
        var tq = _db.WorkTasks.Where(t => t.ProjectId == id && t.ParentId == null && !t.IsDismissed);
        if (int.TryParse(assignee, out var aid)) tq = tq.Where(t => t.AssigneeId == aid);
        if (Enum.TryParse<WorkPriority>(priority, out var pr)) tq = tq.Where(t => t.Priority == pr);
        var tasks = await tq.OrderBy(t => t.Position).Take(500).ToListAsync();
        var users = await _db.Users.Where(u => u.IsActive).ToDictionaryAsync(u => u.Id, u => u.Name);
        var tids = tasks.Select(t => t.Id).ToList();
        var subs = await _db.WorkTasks.Where(t => t.ParentId != null && tids.Contains(t.ParentId.Value) && !t.IsDismissed).Select(t => new { t.ParentId, t.Status }).ToListAsync();
        var checks = await _db.WorkChecklistItems.Where(i => tids.Contains(i.TaskId)).Select(i => new { i.TaskId, i.Done }).ToListAsync();
        var now = DateTime.UtcNow;
        ViewBag.Cards = tasks.Select(t => new TaskCard(t, t.AssigneeId.HasValue && users.TryGetValue(t.AssigneeId.Value, out var n) ? n : null,
            subs.Count(s => s.ParentId == t.Id && s.Status == WorkStatus.Done), subs.Count(s => s.ParentId == t.Id),
            checks.Count(c => c.TaskId == t.Id && c.Done), checks.Count(c => c.TaskId == t.Id),
            t.DueDate < now && !WorkStatus.IsClosed(t.Status))).ToList();
        ViewBag.Users = users; ViewBag.Health = await _work.HealthAsync(id); ViewBag.View = view;
        ViewBag.Workspaces = await _db.Workspaces.Where(w => !w.IsArchived).OrderBy(w => w.Name).ToListAsync();
        ViewBag.Assignee = assignee; ViewBag.Priority = priority;
        ViewBag.Risks = await _db.WorkRisks.Where(r => r.ProjectId == id).OrderByDescending(r => r.Probability * r.Impact).ToListAsync();
        ViewBag.Statuses = WorkService.StatusesFor(p);
        ViewBag.SavedViews = await _db.WorkSavedViews.Where(v => v.ProjectId == id && (v.Shared || v.OwnerId == UserId)).OrderBy(v => v.Name).ToListAsync();
        return View(p);
    }

    [HttpPost, RequirePermission(Perm.ProjectsManage, Perm.ImplManage)]
    public async Task<IActionResult> AddTask(int projectId, string title, int? assigneeId, DateTime? due, WorkPriority priority = WorkPriority.Media, decimal estimatedHours = 0, int? parentId = null, string? status = null)
    {
        if (status != null)
        {
            var project = await _db.WorkProjects.FindAsync(projectId);
            if (project == null) return NotFound();
            if (status == WorkStatus.Blocked || WorkStatus.IsClosed(status) || !WorkService.StatusesFor(project).Contains(status))
            {
                FlashFail("Selecione uma coluna que aceite novas tarefas.");
                return RedirectToAction(nameof(Details), new { id = projectId });
            }
        }
        return await Try(() => _work.AddTaskAsync(projectId, title, parentId, assigneeId, UtcDate(due), priority, estimatedHours, status: status), "Atividade criada.");
    }

    [HttpPost, RequirePermission(Perm.ProjectsManage, Perm.ImplManage)]
    public async Task<IActionResult> Move(int id, string status, string? reason, int? version)
    {
        try { await _work.MoveAsync(id, status, UserId, reason, _perms.Has(Perm.ImplApprove) && Request.Form["override"] == "1", version); }
        catch (WorkException ex)
        {
            if (Request.Headers.XRequestedWith == "XMLHttpRequest") return BadRequest(ex.Message);
            FlashFail(ex.Message);
        }
        if (Request.Headers.XRequestedWith == "XMLHttpRequest") return Ok();
        return Redirect(Request.Headers.Referer.ToString() is { Length: > 0 } r ? r : "/Projects");
    }

    public async Task<IActionResult> Task(int id, bool panel = false)
    {
        var t = await _db.WorkTasks.FindAsync(id); if (t == null) return NotFound();
        ViewBag.Project = await _db.WorkProjects.FindAsync(t.ProjectId);
        ViewBag.Users = await _db.Users.Where(u => u.IsActive).ToDictionaryAsync(u => u.Id, u => u.Name);
        ViewBag.Checklist = await _db.WorkChecklistItems.Where(i => i.TaskId == id).OrderBy(i => i.Position).ToListAsync();
        ViewBag.Comments = await _db.WorkComments.Where(c => c.TaskId == id).OrderBy(c => c.CreatedAt).ToListAsync();
        if (panel)
        {
            ViewBag.Statuses = WorkService.StatusesFor((WorkProject?)ViewBag.Project);
            ViewBag.Blockers = await _work.CompletionBlockersAsync(t);
            return PartialView("_TaskPanel", t);
        }
        ViewBag.Time = await _db.WorkTimeEntries.Where(e => e.TaskId == id).OrderByDescending(e => e.Date).ToListAsync();
        ViewBag.History = await _db.WorkHistory.Where(h => h.TaskId == id).OrderByDescending(h => h.At).Take(50).ToListAsync();
        ViewBag.Subs = await _db.WorkTasks.Where(s => s.ParentId == id).ToListAsync();
        ViewBag.Deps = await (from l in _db.WorkTaskLinks.Where(l => l.FromTaskId == id) join d in _db.WorkTasks on l.ToTaskId equals d.Id select new { l.Type, d.Id, d.Title, d.Status }).ToListAsync();
        ViewBag.Blockers = await _work.CompletionBlockersAsync(t);
        ViewBag.Siblings = await _db.WorkTasks.Where(s => s.ProjectId == t.ProjectId && s.Id != id).OrderBy(s => s.Title).Take(300).ToListAsync();
        ViewBag.TargetProjects = await _db.WorkProjects.Where(x => x.Kind == WorkKind.Projeto && !x.IsArchived).OrderBy(x => x.Name).Take(300).ToListAsync();
        ViewBag.Statuses = WorkService.StatusesFor((WorkProject?)ViewBag.Project);
        var fields = HttpContext.RequestServices.GetRequiredService<CustomFieldService>();
        var defs = await fields.DefsAsync(CustomFieldScope.Atividade, t.ProjectId);
        ViewBag.FieldDefs = defs; ViewBag.FieldValues = await fields.GetAsync(id, defs.Select(d => d.Id));
        ViewBag.GitHub = await _db.GitHubLinks.Where(g => g.TaskId == id).ToListAsync();
        ViewBag.Following = await _db.WorkTaskFollowers.AnyAsync(f => f.TaskId == id && f.UserId == UserId);
        return View(t);
    }

    [HttpPost, RequirePermission(Perm.ProjectsManage, Perm.ImplManage)]
    public async Task<IActionResult> UpdateTask(int id, string title, string? description, int? assigneeId, DateTime? due, DateTime? start, WorkPriority priority, decimal estimatedHours, string? acceptance, int version)
    {
        var t = await _db.WorkTasks.FindAsync(id); if (t == null) return NotFound();
        if (version != t.Version) { FlashFail("A atividade foi alterada por outra pessoa. Recarregue e reaplique sua edição."); return RedirectToAction(nameof(Task), new { id }); }
        if (string.IsNullOrWhiteSpace(title)) { FlashFail("Informe o título."); return RedirectToAction(nameof(Task), new { id }); }
        if (start.HasValue && due.HasValue && due < start) { FlashFail("O prazo não pode ser anterior ao início."); return RedirectToAction(nameof(Task), new { id }); }
        if (t.AssigneeId != assigneeId) _db.WorkHistory.Add(new WorkHistory { TaskId = id, ProjectId = t.ProjectId, UserId = UserId, Field = "Responsável", OldValue = t.AssigneeId?.ToString(), NewValue = assigneeId?.ToString() });
        if (t.DueDate != UtcDate(due)) _db.WorkHistory.Add(new WorkHistory { TaskId = id, ProjectId = t.ProjectId, UserId = UserId, Field = "Prazo", OldValue = t.DueDate?.ToString("yyyy-MM-dd"), NewValue = due?.ToString("yyyy-MM-dd") });
        t.Title = title.Trim(); t.Description = description; t.AssigneeId = assigneeId; t.DueDate = UtcDate(due); t.StartDate = UtcDate(start);
        t.Priority = priority; t.EstimatedHours = estimatedHours; t.AcceptanceCriteria = acceptance; t.Version++; t.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(); Flash("Atividade salva.");
        return RedirectToAction(nameof(Task), new { id });
    }

    [HttpPost, RequirePermission(Perm.ProjectsManage, Perm.ImplManage)]
    public async Task<IActionResult> Dismiss(int id, string reason) => await Try(() => _work.DismissAsync(id, reason, UserId), "Atividade dispensada.");

    [HttpPost, RequirePermission(Perm.ProjectsManage, Perm.ImplManage)]
    public async Task<IActionResult> Comment(int id, string text, int? parentId) => await Try(() => _work.CommentAsync(id, UserId, text, parentId), "");

    [HttpPost, RequirePermission(Perm.ProjectsManage, Perm.ImplManage)]
    public async Task<IActionResult> LogTime(int id, decimal hours, string? note) => await Try(() => _work.LogTimeAsync(id, UserId, (int)Math.Round(hours * 60), note), "Horas registradas.");

    [HttpPost, RequirePermission(Perm.ProjectsManage, Perm.ImplManage)]
    public async Task<IActionResult> Link(int id, int toId, WorkLinkType type) => await Try(() => _work.LinkAsync(id, toId, type), "Relação criada.");

    [HttpPost, RequirePermission(Perm.ProjectsManage, Perm.ImplManage)]
    public async Task<IActionResult> AddCheck(int id, string text)
    {
        if (!string.IsNullOrWhiteSpace(text)) { _db.WorkChecklistItems.Add(new WorkChecklistItem { TaskId = id, Text = text.Trim(), Position = await _db.WorkChecklistItems.CountAsync(i => i.TaskId == id) }); await _db.SaveChangesAsync(); }
        return RedirectToAction(nameof(Task), new { id });
    }

    [HttpPost, RequirePermission(Perm.ProjectsManage, Perm.ImplManage)]
    public async Task<IActionResult> ToggleCheck(int itemId)
    {
        var i = await _db.WorkChecklistItems.FindAsync(itemId); if (i == null) return NotFound();
        i.Done = !i.Done; await _db.SaveChangesAsync();
        return RedirectToAction(nameof(Task), new { id = i.TaskId });
    }

    [HttpPost, RequirePermission(Perm.ProjectsManage)]
    public async Task<IActionResult> AddRisk(int projectId, string description, string? category, int probability, int impact, string? mitigation)
    {
        if (!string.IsNullOrWhiteSpace(description))
        {
            _db.WorkRisks.Add(new WorkRisk { ProjectId = projectId, Description = description.Trim(), Category = category, Probability = Math.Clamp(probability, 1, 5), Impact = Math.Clamp(impact, 1, 5), Mitigation = mitigation });
            await _db.SaveChangesAsync();
        }
        return RedirectToAction(nameof(Details), new { id = projectId });
    }

    public async Task<IActionResult> Agenda()
    {
        var now = DateTime.UtcNow;
        var mine = await _db.WorkTasks.Where(t => t.AssigneeId == UserId && !t.IsDismissed && t.Status != WorkStatus.Done && t.Status != WorkStatus.Cancelled)
            .OrderBy(t => t.DueDate == null).ThenBy(t => t.DueDate).Take(300).ToListAsync();
        ViewBag.Projects = await _db.WorkProjects.ToDictionaryAsync(p => p.Id, p => p.Name);
        ViewBag.Now = now;
        return View(mine);
    }
}
