using Microsoft.EntityFrameworkCore;
using SamosControl.Domain;
using SamosControl.Infrastructure;

namespace SamosControl.Application;

public class WorkException : InvalidOperationException { public WorkException(string m) : base(m) { } }

/// <summary>Shared work engine (projects, tasks, links, checklists, comments, time) used by Samos Projects and Samos Onboarding.</summary>
public class WorkService
{
    private readonly AppDbContext _db;
    private readonly AuditService _audit;
    private readonly NotificationService? _notify;
    public WorkService(AppDbContext db, AuditService audit, NotificationService? notify = null) { _db = db; _audit = audit; _notify = notify; }

    /// <summary>Statuses available in a project: its own list (when configured) or the defaults. Blocked, Done and Cancelled always exist.</summary>
    public static IReadOnlyList<string> StatusesFor(WorkProject? p)
    {
        if (p?.StatusesJson is { Length: > 0 } j)
        {
            try
            {
                var l = System.Text.Json.JsonSerializer.Deserialize<List<string>>(j)?.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).Distinct().ToList();
                if (l is { Count: > 0 })
                {
                    foreach (var must in new[] { WorkStatus.Blocked, WorkStatus.Done, WorkStatus.Cancelled }) l.Remove(must);
                    l.AddRange(new[] { WorkStatus.Blocked, WorkStatus.Done, WorkStatus.Cancelled });
                    return l;
                }
            }
            catch (System.Text.Json.JsonException) { }
        }
        return WorkStatus.Default;
    }

    public async Task SetProjectStatusesAsync(int projectId, IEnumerable<string> statuses, int? userId)
    {
        var p = await _db.WorkProjects.FindAsync(projectId) ?? throw new WorkException("Projeto não encontrado.");
        var list = statuses.Select(s => s.Trim()).Where(s => s.Length > 0).Distinct().ToList();
        if (list.Count == 0) { p.StatusesJson = null; await _db.SaveChangesAsync(); return; }
        if (list.Any(s => s.Length > 40)) throw new WorkException("Cada status deve ter até 40 caracteres.");
        var next = new WorkProject { StatusesJson = System.Text.Json.JsonSerializer.Serialize(list) };
        var allowed = StatusesFor(next);
        var orphan = await _db.WorkTasks.Where(t => t.ProjectId == projectId).Select(t => t.Status).Distinct().ToListAsync();
        var lost = orphan.Where(s => !allowed.Contains(s)).ToList();
        if (lost.Count > 0) throw new WorkException("Há atividades nos status: " + string.Join(", ", lost) + ". Mova-as antes de removê-los.");
        p.StatusesJson = next.StatusesJson;
        await _db.SaveChangesAsync();
        await _audit.LogAsync("projects", "statuses_changed", "WorkProject", p.Id, newData: p.StatusesJson, userId: userId);
    }

    private async Task NotifyUsersAsync(IEnumerable<int?> userIds, string title, string message, string link, int? except)
    {
        if (_notify == null) return;
        foreach (var uid in userIds.Where(u => u.HasValue && u != except).Select(u => u!.Value).Distinct())
            await _notify.CreateAsync(NotificationType.Info, NotificationSource.Work, title, message, link, uid);
    }

    public async Task FollowAsync(int taskId, int userId, bool follow = true)
    {
        var f = await _db.WorkTaskFollowers.FindAsync(taskId, userId);
        if (follow && f == null) _db.WorkTaskFollowers.Add(new WorkTaskFollower { TaskId = taskId, UserId = userId });
        else if (!follow && f != null) _db.WorkTaskFollowers.Remove(f);
        await _db.SaveChangesAsync();
    }

    private async Task<List<int?>> AudienceAsync(WorkTask t)
    {
        var l = (await _db.WorkTaskFollowers.Where(f => f.TaskId == t.Id).Select(f => (int?)f.UserId).ToListAsync());
        l.Add(t.AssigneeId);
        return l;
    }

    public async Task<WorkProject> CreateProjectAsync(string name, WorkKind kind = WorkKind.Projeto, int? workspaceId = null,
        int? ownerId = null, int? customerId = null, int? productId = null, DateTime? start = null, DateTime? due = null,
        string? description = null, string? objective = null, WorkPriority priority = WorkPriority.Media)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new WorkException("Informe o nome do projeto.");
        if (start.HasValue && due.HasValue && due < start) throw new WorkException("A data prevista de conclusão não pode ser anterior ao início.");
        var prefix = kind == WorkKind.Implantacao ? "IMP" : "PRJ";
        var n = await _db.WorkProjects.CountAsync(p => p.Kind == kind) + 1;
        string code;
        do code = $"{prefix}-{n++:0000}"; while (await _db.WorkProjects.AnyAsync(p => p.Code == code));
        var p = new WorkProject
        {
            Code = code, Name = name.Trim(), Kind = kind, WorkspaceId = workspaceId, OwnerId = ownerId, CustomerId = customerId,
            ProductId = productId, StartDate = start, DueDate = due, Description = description, Objective = objective, Priority = priority
        };
        _db.WorkProjects.Add(p);
        await _db.SaveChangesAsync();
        await _audit.LogAsync("projects", "project_created", "WorkProject", p.Id, newData: p.Code + " " + p.Name);
        return p;
    }

    public async Task<WorkTask> AddTaskAsync(int projectId, string title, int? parentId = null, int? assigneeId = null,
        DateTime? due = null, WorkPriority priority = WorkPriority.Media, decimal estimatedHours = 0, string? description = null,
        int? stageId = null, decimal weight = 1, bool required = true, string? status = null, int? userId = null)
    {
        if (string.IsNullOrWhiteSpace(title)) throw new WorkException("Informe o título da atividade.");
        var project = await _db.WorkProjects.FindAsync(projectId) ?? throw new WorkException("Projeto não encontrado.");
        if (project.IsArchived) throw new WorkException("Projeto arquivado não aceita novas atividades.");
        if (parentId.HasValue && !await _db.WorkTasks.AnyAsync(t => t.Id == parentId && t.ProjectId == projectId))
            throw new WorkException("A atividade pai pertence a outro projeto.");
        var t = new WorkTask
        {
            ProjectId = projectId, ParentId = parentId, Title = title.Trim(), AssigneeId = assigneeId, DueDate = due, Priority = priority,
            EstimatedHours = estimatedHours, Description = description, StageId = stageId, Weight = weight, IsRequired = required,
            Status = status ?? WorkStatus.Backlog, Position = await _db.WorkTasks.CountAsync(x => x.ProjectId == projectId)
        };
        _db.WorkTasks.Add(t);
        await _db.SaveChangesAsync();
        await RecalculateAsync(projectId);
        return t;
    }

    /// <summary>Moves a task between statuses enforcing blocked-reason, dependencies, subtasks, checklists and stage order.
    /// <paramref name="authorizedOverride"/> skips the completion gates and is always audited.</summary>
    public async Task MoveAsync(int taskId, string status, int? userId = null, string? blockedReason = null, bool authorizedOverride = false,
        int? expectedVersion = null)
    {
        var t = await _db.WorkTasks.FindAsync(taskId) ?? throw new WorkException("Atividade não encontrada.");
        var proj = await _db.WorkProjects.FindAsync(t.ProjectId);
        if (!StatusesFor(proj).Contains(status)) throw new WorkException($"Status inválido: {status}.");
        if (expectedVersion.HasValue && expectedVersion != t.Version)
            throw new WorkException("A atividade foi alterada por outra pessoa. Atualize a página e tente novamente.");
        if (t.Status == status) return;
        if (status == WorkStatus.Blocked && string.IsNullOrWhiteSpace(blockedReason))
            throw new WorkException("Informe o motivo do bloqueio.");
        if (status == WorkStatus.Done)
        {
            var pending = await CompletionBlockersAsync(t);
            if (pending.Count > 0)
            {
                if (!authorizedOverride) throw new WorkException("Não é possível concluir: " + string.Join("; ", pending) + ".");
                await _audit.LogAsync("projects", "completion_override", "WorkTask", t.Id, newData: string.Join("; ", pending), userId: userId);
            }
        }
        var old = t.Status;
        t.Status = status;
        t.BlockedReason = status == WorkStatus.Blocked ? blockedReason!.Trim() : null;
        t.CompletedAt = status == WorkStatus.Done ? DateTime.UtcNow : null;
        t.UpdatedAt = DateTime.UtcNow;
        t.Version++;
        _db.WorkHistory.Add(new WorkHistory { TaskId = t.Id, ProjectId = t.ProjectId, UserId = userId, Field = "Status", OldValue = old, NewValue = status });
        await _db.SaveChangesAsync();
        await RecalculateAsync(t.ProjectId);
        if (status == WorkStatus.Done || status == WorkStatus.Blocked)
        {
            var link = $"/Projects/Task/{t.Id}";
            await NotifyUsersAsync(await AudienceAsync(t), status == WorkStatus.Done ? "Atividade concluída" : "Atividade bloqueada", t.Title, link, userId);
            if (status == WorkStatus.Done)
            {
                // converted/related items: whoever opened the original problem is told when the technical work is done
                var origins = await _db.WorkTaskLinks.Where(l => l.FromTaskId == t.Id && l.Type == WorkLinkType.RelacionadaA).Select(l => l.ToTaskId).ToListAsync();
                foreach (var o in await _db.WorkTasks.Where(x => origins.Contains(x.Id)).ToListAsync())
                {
                    var owner = await _db.WorkProjects.Where(p => p.Id == o.ProjectId).Select(p => p.OwnerId).FirstOrDefaultAsync();
                    var coord = await _db.Implementations.Where(i => i.ProjectId == o.ProjectId).Select(i => i.CoordinatorId).FirstOrDefaultAsync();
                    await NotifyUsersAsync((await AudienceAsync(o)).Append(owner).Append(coord), "Item vinculado concluído", $"\"{t.Title}\" foi concluída; relacionada a \"{o.Title}\".", $"/Projects/Task/{o.Id}", userId);
                }
            }
        }
    }

    public async Task<List<string>> CompletionBlockersAsync(WorkTask t)
    {
        var res = new List<string>();
        var openDeps = await (from l in _db.WorkTaskLinks.Where(l => l.FromTaskId == t.Id && l.Type == WorkLinkType.DependeDe)
                              join d in _db.WorkTasks on l.ToTaskId equals d.Id
                              where !d.IsDismissed && d.Status != WorkStatus.Done && d.Status != WorkStatus.Cancelled
                              select d.Title).ToListAsync();
        res.AddRange(openDeps.Select(x => $"depende de \"{x}\", ainda não concluída"));
        var blockedBy = await (from l in _db.WorkTaskLinks.Where(l => l.ToTaskId == t.Id && l.Type == WorkLinkType.Bloqueia)
                               join d in _db.WorkTasks on l.FromTaskId equals d.Id
                               where !d.IsDismissed && d.Status != WorkStatus.Done && d.Status != WorkStatus.Cancelled
                               select d.Title).ToListAsync();
        res.AddRange(blockedBy.Select(x => $"bloqueada por \"{x}\""));
        var subs = await _db.WorkTasks.CountAsync(s => s.ParentId == t.Id && !s.IsDismissed && s.IsRequired && s.Status != WorkStatus.Done && s.Status != WorkStatus.Cancelled);
        if (subs > 0) res.Add($"{subs} subatividade(s) obrigatória(s) pendente(s)");
        var items = await _db.WorkChecklistItems.CountAsync(i => i.TaskId == t.Id && !i.Done);
        if (items > 0) res.Add($"{items} item(ns) de checklist pendente(s)");
        if (t.StageId.HasValue)
        {
            var stage = await _db.WorkStages.FindAsync(t.StageId.Value);
            if (stage is { RequiresPrevious: true })
            {
                var earlier = await _db.WorkStages.Where(s => s.ProjectId == stage.ProjectId && s.Position < stage.Position).Select(s => s.Id).ToListAsync();
                var open = await _db.WorkTasks.CountAsync(x => x.StageId != null && earlier.Contains(x.StageId.Value) && x.ParentId == null
                    && x.IsRequired && !x.IsDismissed && x.Status != WorkStatus.Done && x.Status != WorkStatus.Cancelled);
                if (open > 0) res.Add($"{open} atividade(s) obrigatória(s) de etapas anteriores pendente(s)");
            }
        }
        return res;
    }

    public async Task DismissAsync(int taskId, string reason, int? userId)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new WorkException("Informe a justificativa para dispensar a atividade.");
        var t = await _db.WorkTasks.FindAsync(taskId) ?? throw new WorkException("Atividade não encontrada.");
        t.IsDismissed = true; t.DismissReason = reason.Trim(); t.Version++; t.UpdatedAt = DateTime.UtcNow;
        _db.WorkHistory.Add(new WorkHistory { TaskId = t.Id, ProjectId = t.ProjectId, UserId = userId, Field = "Dispensa", NewValue = reason.Trim().Truncate(300) });
        await _db.SaveChangesAsync();
        await _audit.LogAsync("projects", "task_dismissed", "WorkTask", t.Id, newData: reason, userId: userId);
        await RecalculateAsync(t.ProjectId);
    }

    public async Task LinkAsync(int fromId, int toId, WorkLinkType type)
    {
        if (fromId == toId) throw new WorkException("Uma atividade não pode se relacionar com ela mesma.");
        var a = await _db.WorkTasks.FindAsync(fromId); var b = await _db.WorkTasks.FindAsync(toId);
        if (a == null || b == null) throw new WorkException("Atividade não encontrada.");
        if (type == WorkLinkType.DependeDe && await ReachesAsync(toId, fromId))
            throw new WorkException("Dependência circular: a outra atividade já depende desta.");
        if (await _db.WorkTaskLinks.AnyAsync(l => l.FromTaskId == fromId && l.ToTaskId == toId && l.Type == type)) return;
        _db.WorkTaskLinks.Add(new WorkTaskLink { FromTaskId = fromId, ToTaskId = toId, Type = type });
        await _db.SaveChangesAsync();
    }

    private async Task<bool> ReachesAsync(int from, int target)
    {
        var seen = new HashSet<int> { from }; var queue = new Queue<int>(); queue.Enqueue(from);
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            foreach (var next in await _db.WorkTaskLinks.Where(l => l.FromTaskId == cur && l.Type == WorkLinkType.DependeDe).Select(l => l.ToTaskId).ToListAsync())
            {
                if (next == target) return true;
                if (seen.Add(next)) queue.Enqueue(next);
            }
        }
        return false;
    }

    public async Task MoveToProjectAsync(int taskId, int projectId, int? userId)
    {
        var t = await _db.WorkTasks.FindAsync(taskId) ?? throw new WorkException("Atividade não encontrada.");
        if (!await _db.WorkProjects.AnyAsync(p => p.Id == projectId && !p.IsArchived)) throw new WorkException("Projeto de destino inválido.");
        var old = t.ProjectId;
        var ids = await _db.WorkTasks.Where(x => x.ParentId == taskId).Select(x => x.Id).ToListAsync(); ids.Add(taskId);
        foreach (var x in await _db.WorkTasks.Where(x => ids.Contains(x.Id)).ToListAsync()) { x.ProjectId = projectId; x.StageId = null; x.Version++; }
        _db.WorkTaskLinks.RemoveRange(_db.WorkTaskLinks.Where(l => ids.Contains(l.FromTaskId) || ids.Contains(l.ToTaskId)));
        _db.WorkHistory.Add(new WorkHistory { TaskId = taskId, ProjectId = projectId, UserId = userId, Field = "Projeto", OldValue = old.ToString(), NewValue = projectId.ToString() });
        await _db.SaveChangesAsync();
        await RecalculateAsync(old); await RecalculateAsync(projectId);
    }

    public async Task<WorkComment> CommentAsync(int taskId, int userId, string text, int? parentId = null, bool isInternal = true)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new WorkException("Digite o comentário.");
        if (!await _db.WorkTasks.AnyAsync(t => t.Id == taskId)) throw new WorkException("Atividade não encontrada.");
        var c = new WorkComment { TaskId = taskId, UserId = userId, Text = text.Trim(), ParentId = parentId, IsInternal = isInternal };
        _db.WorkComments.Add(c);
        await _db.SaveChangesAsync();
        if (_notify != null)
        {
            var task = await _db.WorkTasks.FindAsync(taskId);
            var mentioned = new List<int?>();
            var tokens = System.Text.RegularExpressions.Regex.Matches(text, @"@([\p{L}\p{N}_.\-]+)").Select(m => m.Groups[1].Value.ToLowerInvariant()).Distinct().ToList();
            if (tokens.Count > 0)
            {
                var users = await _db.Users.Where(u => u.IsActive).Select(u => new { u.Id, u.Name, u.Email }).ToListAsync();
                foreach (var tk in tokens)
                    mentioned.AddRange(users.Where(u => u.Email.ToLowerInvariant().Split('@')[0] == tk || u.Name.ToLowerInvariant().Replace(" ", "") == tk
                        || u.Name.ToLowerInvariant().Split(' ')[0] == tk).Select(u => (int?)u.Id));
            }
            var link = $"/Projects/Task/{taskId}";
            await NotifyUsersAsync(mentioned, "Você foi mencionado", $"Em \"{task?.Title}\"", link, userId);
            if (task != null) await NotifyUsersAsync((await AudienceAsync(task)).Where(u => !mentioned.Contains(u)), "Novo comentário", $"Em \"{task.Title}\"", link, userId);
        }
        return c;
    }

    public async Task<WorkTimeEntry> LogTimeAsync(int taskId, int userId, int minutes, string? note = null, DateTime? date = null)
    {
        if (minutes <= 0 || minutes > 24 * 60) throw new WorkException("Informe um tempo entre 1 minuto e 24 horas.");
        var t = await _db.WorkTasks.FindAsync(taskId) ?? throw new WorkException("Atividade não encontrada.");
        var e = new WorkTimeEntry { TaskId = taskId, ProjectId = t.ProjectId, UserId = userId, Minutes = minutes, Note = note, Date = date ?? DateTime.UtcNow };
        _db.WorkTimeEntries.Add(e);
        await _db.SaveChangesAsync();
        return e;
    }

    /// <summary>Weighted progress of top-level applicable tasks (dismissed and cancelled tasks do not count).</summary>
    public async Task<decimal> ProgressAsync(int projectId)
    {
        var tasks = await _db.WorkTasks.Where(t => t.ProjectId == projectId && t.ParentId == null && !t.IsDismissed && t.Status != WorkStatus.Cancelled)
            .Select(t => new { t.Weight, t.Status }).ToListAsync();
        var total = tasks.Sum(t => t.Weight);
        if (total <= 0) return 0;
        return Math.Round(tasks.Where(t => t.Status == WorkStatus.Done).Sum(t => t.Weight) / total * 100m, 1);
    }

    public async Task<ProjectHealth> HealthAsync(int projectId)
    {
        var p = await _db.WorkProjects.FindAsync(projectId) ?? throw new WorkException("Projeto não encontrado.");
        var now = DateTime.UtcNow;
        var open = _db.WorkTasks.Where(t => t.ProjectId == projectId && !t.IsDismissed && t.Status != WorkStatus.Done && t.Status != WorkStatus.Cancelled);
        var overdue = await open.CountAsync(t => t.DueDate != null && t.DueDate < now);
        var blocked = await open.CountAsync(t => t.Status == WorkStatus.Blocked);
        var spent = (await _db.WorkTimeEntries.Where(e => e.ProjectId == projectId).SumAsync(e => (int?)e.Minutes) ?? 0) / 60m;
        var est = await _db.WorkTasks.Where(t => t.ProjectId == projectId && t.ParentId == null).SumAsync(t => (decimal?)t.EstimatedHours) ?? 0;
        var level = (overdue > 0 && blocked > 0) || (p.DueDate < now && p.CompletedAt == null) ? "Crítico" : overdue > 0 || blocked > 0 ? "Atenção" : "Saudável";
        return new ProjectHealth(await ProgressAsync(projectId), overdue, blocked, Math.Round(spent, 2), est, spent * p.HourlyCost, level);
    }

    public async Task RecalculateAsync(int projectId)
    {
        var p = await _db.WorkProjects.FindAsync(projectId);
        if (p == null) return;
        var progress = await ProgressAsync(projectId);
        var active = await _db.WorkTasks.AnyAsync(t => t.ProjectId == projectId && !t.IsDismissed && t.Status != WorkStatus.Cancelled);
        if (active && progress >= 100m && p.CompletedAt == null && p.Kind == WorkKind.Projeto) { p.CompletedAt = DateTime.UtcNow; p.Status = "Concluído"; }
        else if (progress < 100m && p.CompletedAt != null && p.Kind == WorkKind.Projeto) { p.CompletedAt = null; p.Status = "Em andamento"; }
        await _db.SaveChangesAsync();
    }
}

public record ProjectHealth(decimal Progress, int Overdue, int Blocked, decimal HoursSpent, decimal HoursEstimated, decimal Cost, string Level);
