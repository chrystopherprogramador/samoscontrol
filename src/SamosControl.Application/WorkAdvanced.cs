using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using SamosControl.Domain;
using SamosControl.Infrastructure;

namespace SamosControl.Application;

/// <summary>Meeting minutes; decisions and pending items become real tasks linked back to the meeting.</summary>
public class MeetingService
{
    private readonly AppDbContext _db; private readonly WorkService _work;
    public MeetingService(AppDbContext db, WorkService work) { _db = db; _work = work; }

    public async Task<WorkMeeting> SaveAsync(WorkMeeting m, int? userId)
    {
        if (string.IsNullOrWhiteSpace(m.Title)) throw new WorkException("Informe o título da reunião.");
        if (m.ProjectId == null && m.ImplementationId == null) throw new WorkException("Vincule a reunião a um projeto ou implantação.");
        if (m.Id == 0) { m.CreatedById = userId; _db.WorkMeetings.Add(m); }
        else _db.WorkMeetings.Update(m);
        await _db.SaveChangesAsync();
        return m;
    }

    public async Task<WorkTask> ConvertAsync(int meetingId, int projectId, string title, int? assigneeId, DateTime? due, int? userId)
    {
        var m = await _db.WorkMeetings.FindAsync(meetingId) ?? throw new WorkException("Reunião não encontrada.");
        var t = await _work.AddTaskAsync(projectId, title, assigneeId: assigneeId, due: due, description: $"Originada da reunião \"{m.Title}\" em {m.Date:dd/MM/yyyy}.");
        _db.WorkMeetingTasks.Add(new WorkMeetingTask { MeetingId = meetingId, TaskId = t.Id });
        await _db.SaveChangesAsync();
        return t;
    }
}

/// <summary>Document center: versions, approval flow, requests to the client and encryption of sensitive files.</summary>
public class DocumentService
{
    private static readonly string[] SensitiveExt = { ".pfx", ".p12", ".pem", ".key", ".cer", ".crt" };
    private static readonly string[] BlockedExt = { ".exe", ".bat", ".cmd", ".ps1", ".js", ".vbs", ".msi", ".dll", ".com", ".scr", ".html", ".htm", ".svg" };
    public const long MaxBytes = 25 * 1024 * 1024;

    private readonly AppDbContext _db; private readonly FileStorage _fs; private readonly IDataProtector _dp; private readonly AuditService _audit;
    public DocumentService(AppDbContext db, FileStorage fs, IDataProtectionProvider dp, AuditService audit)
    { _db = db; _fs = fs; _dp = dp.CreateProtector("SamosControl.WorkDocuments.v1"); _audit = audit; }

    public async Task<WorkDocument> RequestAsync(int implementationId, string title, string category, bool clientVisible, int? userId)
    {
        if (string.IsNullOrWhiteSpace(title)) throw new WorkException("Informe o nome do documento solicitado.");
        var impl = await _db.Implementations.FindAsync(implementationId) ?? throw new WorkException("Implantação não encontrada.");
        var d = new WorkDocument { ImplementationId = implementationId, ProjectId = impl.ProjectId, CustomerId = impl.CustomerId, Title = title.Trim(), Category = category, Status = DocumentStatus.Solicitado, ClientVisible = clientVisible, RequestedFromId = userId };
        _db.WorkDocuments.Add(d); await _db.SaveChangesAsync();
        return d;
    }

    public async Task<WorkDocumentVersion> UploadAsync(int? documentId, int? implementationId, string title, string category, string fileName, string? contentType, byte[] data, int? userId, string? userName, bool sensitive = false)
    {
        if (data.Length == 0) throw new WorkException("Arquivo vazio.");
        if (data.Length > MaxBytes) throw new WorkException("Arquivo acima de 25 MB.");
        var safeName = Path.GetFileName(fileName ?? "arquivo");
        var ext = Path.GetExtension(safeName).ToLowerInvariant();
        if (BlockedExt.Contains(ext)) throw new WorkException($"Tipo de arquivo não permitido ({ext}).");
        WorkDocument doc;
        if (documentId.HasValue) doc = await _db.WorkDocuments.FindAsync(documentId.Value) ?? throw new WorkException("Documento não encontrado.");
        else
        {
            if (string.IsNullOrWhiteSpace(title)) throw new WorkException("Informe o título do documento.");
            var impl = implementationId.HasValue ? await _db.Implementations.FindAsync(implementationId.Value) : null;
            doc = new WorkDocument { ImplementationId = implementationId, ProjectId = impl?.ProjectId, CustomerId = impl?.CustomerId, Title = title.Trim(), Category = category };
            _db.WorkDocuments.Add(doc);
        }
        if (SensitiveExt.Contains(ext) || sensitive) doc.IsSensitive = true;
        doc.CurrentVersion++;
        doc.Status = DocumentStatus.Enviado; doc.ReviewedAt = null; doc.ReviewedById = null; doc.ReviewNote = null;
        await _db.SaveChangesAsync();
        var payload = doc.IsSensitive ? _dp.Protect(data) : data;
        var path = $"work-docs/{doc.Id}/v{doc.CurrentVersion}-{Guid.NewGuid():N}.bin";
        await _fs.SaveAsync(path, payload);
        var v = new WorkDocumentVersion
        {
            DocumentId = doc.Id, Version = doc.CurrentVersion, FileName = safeName, StoragePath = path, ContentType = contentType, Size = data.Length,
            Sha256 = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant(), Encrypted = doc.IsSensitive, UploadedById = userId, UploadedBy = userName
        };
        _db.WorkDocumentVersions.Add(v); await _db.SaveChangesAsync();
        await _audit.LogAsync("projects", "document_uploaded", "WorkDocument", doc.Id, newData: $"v{v.Version} {safeName} sensível={doc.IsSensitive}", userId: userId);
        return v;
    }

    public async Task ReviewAsync(int documentId, bool approve, string? note, int? userId)
    {
        var d = await _db.WorkDocuments.FindAsync(documentId) ?? throw new WorkException("Documento não encontrado.");
        if (d.Status != DocumentStatus.Enviado) throw new WorkException("Só é possível revisar documentos enviados.");
        if (!approve && string.IsNullOrWhiteSpace(note)) throw new WorkException("Informe o motivo da rejeição.");
        d.Status = approve ? DocumentStatus.Aprovado : DocumentStatus.Rejeitado; d.ReviewedById = userId; d.ReviewedAt = DateTime.UtcNow; d.ReviewNote = note?.Trim();
        await _db.SaveChangesAsync();
        await _audit.LogAsync("projects", approve ? "document_approved" : "document_rejected", "WorkDocument", d.Id, newData: note, userId: userId);
    }

    public async Task<(byte[] Data, WorkDocumentVersion Version)> ReadAsync(int documentId, int? version, int? userId, bool allowSensitive)
    {
        var d = await _db.WorkDocuments.FindAsync(documentId) ?? throw new WorkException("Documento não encontrado.");
        if (d.IsSensitive && !allowSensitive) throw new WorkException("Documento sensível: requer permissão de aprovação.");
        var n = version ?? d.CurrentVersion;
        var v = await _db.WorkDocumentVersions.FirstOrDefaultAsync(x => x.DocumentId == documentId && x.Version == n) ?? throw new WorkException("Versão não encontrada.");
        var raw = await _fs.ReadAsync(v.StoragePath);
        var data = v.Encrypted ? _dp.Unprotect(raw) : raw;
        if (d.IsSensitive) await _audit.LogAsync("projects", "document_downloaded", "WorkDocument", d.Id, newData: $"v{n}", userId: userId);
        return (data, v);
    }

    public async Task CommentAsync(int documentId, int? userId, string? author, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new WorkException("Digite o comentário.");
        _db.WorkDocumentComments.Add(new WorkDocumentComment { DocumentId = documentId, UserId = userId, Author = author, Text = text.Trim() });
        await _db.SaveChangesAsync();
    }
}

/// <summary>Internal knowledge base. Markdown is parsed by Markdig (raw HTML disabled) and versioned; edits use optimistic concurrency.</summary>
public class WikiService
{
    private readonly AppDbContext _db;
    public WikiService(AppDbContext db) { _db = db; }

    public static string Slugify(string title)
    {
        var n = title.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var c in n) { if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue; sb.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : '-'); }
        var s = Regex.Replace(sb.ToString(), "-+", "-").Trim('-');
        return s.Length == 0 ? "pagina" : s.Truncate(200);
    }

    public static string Render(string body) => ContractMarkdown.ToHtml(body);

    public async Task<WikiPage> SaveAsync(int? id, string title, string category, string body, string visibility, string? tags, int? ownerId, int? expectedVersion, int? userId)
    {
        if (string.IsNullOrWhiteSpace(title)) throw new WorkException("Informe o título do artigo.");
        if (visibility is not ("Todos" or "Restrito")) visibility = "Todos";
        WikiPage p;
        if (id.HasValue)
        {
            p = await _db.WikiPages.FindAsync(id.Value) ?? throw new WorkException("Artigo não encontrado.");
            if (expectedVersion.HasValue && expectedVersion != p.Version)
                throw new WorkException("O artigo foi alterado por outra pessoa desde que você o abriu. Copie suas alterações, recarregue e tente de novo.");
            p.Version++;
        }
        else
        {
            var slug = Slugify(title); var baseSlug = slug; var i = 2;
            while (await _db.WikiPages.AnyAsync(x => x.Slug == slug)) slug = $"{baseSlug}-{i++}";
            p = new WikiPage { Slug = slug, OwnerId = ownerId ?? userId };
            _db.WikiPages.Add(p);
        }
        p.Title = title.Trim(); p.Category = string.IsNullOrWhiteSpace(category) ? "Procedimentos" : category.Trim(); p.Body = body ?? "";
        p.Visibility = visibility; p.Tags = tags?.Trim(); p.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        _db.WikiPageVersions.Add(new WikiPageVersion { PageId = p.Id, Version = p.Version, Title = p.Title, Body = p.Body, EditedById = userId });
        await _db.SaveChangesAsync();
        return p;
    }

    public async Task RestoreAsync(int pageId, int version, int? userId)
    {
        var p = await _db.WikiPages.FindAsync(pageId) ?? throw new WorkException("Artigo não encontrado.");
        var v = await _db.WikiPageVersions.FirstOrDefaultAsync(x => x.PageId == pageId && x.Version == version) ?? throw new WorkException("Versão não encontrada.");
        await SaveAsync(pageId, v.Title, p.Category, v.Body, p.Visibility, p.Tags, p.OwnerId, p.Version, userId);
    }

    public async Task LinkAsync(int pageId, string targetType, int targetId)
    {
        if (targetType is not ("Tarefa" or "Produto" or "Implantacao" or "Projeto")) throw new WorkException("Tipo de vínculo inválido.");
        if (await _db.WikiLinks.AnyAsync(l => l.PageId == pageId && l.TargetType == targetType && l.TargetId == targetId)) return;
        _db.WikiLinks.Add(new WikiLink { PageId = pageId, TargetType = targetType, TargetId = targetId });
        await _db.SaveChangesAsync();
    }

    public IQueryable<WikiPage> Visible(bool canSeeRestricted) =>
        _db.WikiPages.Where(p => !p.IsArchived && (canSeeRestricted || p.Visibility == "Todos"));

    public async Task<List<WikiPage>> SearchAsync(string? q, string? category, bool canSeeRestricted)
    {
        var query = Visible(canSeeRestricted);
        if (!string.IsNullOrWhiteSpace(category)) query = query.Where(p => p.Category == category);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var t = q.Trim().ToLower();
            query = query.Where(p => p.Title.ToLower().Contains(t) || p.Body.ToLower().Contains(t) || (p.Tags != null && p.Tags.ToLower().Contains(t)));
        }
        return await query.OrderBy(p => p.Category).ThenBy(p => p.Title).Take(200).ToListAsync();
    }
}

/// <summary>Per-project/per-task custom fields with validation by type.</summary>
public class CustomFieldService
{
    private readonly AppDbContext _db;
    public CustomFieldService(AppDbContext db) { _db = db; }

    public static string? Validate(CustomFieldDef d, string? raw)
    {
        raw = raw?.Trim();
        if (string.IsNullOrEmpty(raw)) return d.Required ? $"O campo \"{d.Name}\" é obrigatório." : null;
        var inv = CultureInfo.InvariantCulture;
        switch (d.Type)
        {
            case CustomFieldType.Numero: case CustomFieldType.Moeda: case CustomFieldType.Percentual:
                if (!decimal.TryParse(raw.Replace(',', '.'), NumberStyles.Number, inv, out _)) return $"\"{d.Name}\" deve ser numérico."; break;
            case CustomFieldType.Data: case CustomFieldType.DataHora:
                if (!DateTime.TryParse(raw, inv, DateTimeStyles.None, out _)) return $"\"{d.Name}\" deve ser uma data válida."; break;
            case CustomFieldType.Checkbox:
                if (raw is not ("true" or "false")) return $"\"{d.Name}\" deve ser sim/não."; break;
            case CustomFieldType.Email:
                if (!Regex.IsMatch(raw, @"^[^@\s]+@[^@\s]+\.[^@\s]+$")) return $"\"{d.Name}\" deve ser um e-mail válido."; break;
            case CustomFieldType.Url:
                if (!ContractMarkdown.IsSafeUrl(raw)) return $"\"{d.Name}\" deve ser uma URL http(s) válida."; break;
            case CustomFieldType.Telefone:
                if (raw.Count(char.IsDigit) is < 8 or > 13) return $"\"{d.Name}\" deve ser um telefone válido."; break;
            case CustomFieldType.Usuario: case CustomFieldType.Cliente: case CustomFieldType.Produto: case CustomFieldType.Relacionamento:
                if (!int.TryParse(raw, out _)) return $"\"{d.Name}\" deve referenciar um registro válido."; break;
            case CustomFieldType.SelecaoUnica: case CustomFieldType.SelecaoMultipla:
                var opts = Options(d);
                var chosen = raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (d.Type == CustomFieldType.SelecaoUnica && chosen.Length > 1) return $"\"{d.Name}\" aceita apenas uma opção.";
                if (chosen.Any(c => !opts.Contains(c))) return $"\"{d.Name}\": opção inválida."; break;
        }
        return null;
    }

    public static List<string> Options(CustomFieldDef d)
    {
        try { return JsonSerializer.Deserialize<List<string>>(d.OptionsJson ?? "[]") ?? new(); } catch (JsonException) { return new(); }
    }

    public async Task<CustomFieldDef> DefineAsync(CustomFieldScope scope, int? projectId, string name, CustomFieldType type, IEnumerable<string>? options, bool required)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new WorkException("Informe o nome do campo.");
        var opts = options?.Select(o => o.Trim()).Where(o => o.Length > 0).Distinct().ToList() ?? new();
        if (type is CustomFieldType.SelecaoUnica or CustomFieldType.SelecaoMultipla && opts.Count == 0) throw new WorkException("Informe as opções da seleção.");
        if (await _db.CustomFieldDefs.AnyAsync(d => d.Scope == scope && d.ProjectId == projectId && d.Name == name.Trim() && d.IsActive))
            throw new WorkException("Já existe um campo com esse nome.");
        var def = new CustomFieldDef { Scope = scope, ProjectId = projectId, Name = name.Trim(), Type = type, OptionsJson = opts.Count > 0 ? JsonSerializer.Serialize(opts) : null, Required = required, Position = await _db.CustomFieldDefs.CountAsync() };
        _db.CustomFieldDefs.Add(def); await _db.SaveChangesAsync();
        return def;
    }

    public Task<List<CustomFieldDef>> DefsAsync(CustomFieldScope scope, int projectId) =>
        _db.CustomFieldDefs.Where(d => d.IsActive && d.Scope == scope && (d.ProjectId == null || d.ProjectId == projectId)).OrderBy(d => d.Position).ToListAsync();

    public async Task SetAsync(int entityId, IDictionary<int, string?> values)
    {
        var defs = await _db.CustomFieldDefs.Where(d => values.Keys.Contains(d.Id)).ToListAsync();
        var errors = defs.Select(d => Validate(d, values[d.Id])).Where(e => e != null).ToList();
        if (errors.Count > 0) throw new WorkException(string.Join(" ", errors));
        foreach (var d in defs)
        {
            var v = values[d.Id]?.Trim();
            var cur = await _db.CustomFieldValues.FirstOrDefaultAsync(x => x.DefId == d.Id && x.EntityId == entityId);
            if (string.IsNullOrEmpty(v)) { if (cur != null) _db.CustomFieldValues.Remove(cur); }
            else if (cur == null) _db.CustomFieldValues.Add(new CustomFieldValue { DefId = d.Id, EntityId = entityId, Value = v });
            else cur.Value = v;
        }
        await _db.SaveChangesAsync();
    }

    public async Task<Dictionary<int, string?>> GetAsync(int entityId, IEnumerable<int> defIds) =>
        await _db.CustomFieldValues.Where(v => v.EntityId == entityId && defIds.Contains(v.DefId)).ToDictionaryAsync(v => v.DefId, v => v.Value);
}

public record GanttRow(WorkTask Task, DateTime Start, DateTime End, bool Critical, List<int> DependsOn, bool Conflict);

/// <summary>Timeline computation (dependencies, critical path, assignee overlaps) and exports.</summary>
public class WorkReportService
{
    private readonly AppDbContext _db;
    public WorkReportService(AppDbContext db) { _db = db; }

    public async Task<List<GanttRow>> GanttAsync(int projectId)
    {
        var tasks = await _db.WorkTasks.Where(t => t.ProjectId == projectId && !t.IsDismissed && t.Status != WorkStatus.Cancelled).OrderBy(t => t.Position).ToListAsync();
        var ids = tasks.Select(t => t.Id).ToList();
        var deps = await _db.WorkTaskLinks.Where(l => l.Type == WorkLinkType.DependeDe && ids.Contains(l.FromTaskId) && ids.Contains(l.ToTaskId)).ToListAsync();
        var proj = await _db.WorkProjects.FindAsync(projectId);
        var baseStart = (proj?.StartDate ?? tasks.Where(t => t.StartDate != null).Select(t => t.StartDate).DefaultIfEmpty(DateTime.UtcNow).Min() ?? DateTime.UtcNow).Date;
        var dur = (WorkTask t) => (t.DueDate.HasValue && t.StartDate.HasValue) ? Math.Max(1, (int)(t.DueDate.Value.Date - t.StartDate.Value.Date).TotalDays + 1) : Math.Max(1, (int)Math.Ceiling((double)t.EstimatedHours / 8));
        var start = new Dictionary<int, DateTime>(); var end = new Dictionary<int, DateTime>();
        DateTime Resolve(WorkTask t, HashSet<int> stack)
        {
            if (end.TryGetValue(t.Id, out var e)) return e;
            if (!stack.Add(t.Id)) return baseStart;
            var s = t.StartDate?.Date ?? baseStart;
            foreach (var d in deps.Where(d => d.FromTaskId == t.Id))
            {
                var pre = tasks.First(x => x.Id == d.ToTaskId);
                var pe = Resolve(pre, stack).AddDays(1);
                if (pe > s) s = pe;
            }
            stack.Remove(t.Id);
            start[t.Id] = s; end[t.Id] = s.AddDays(dur(t) - 1);
            return end[t.Id];
        }
        foreach (var t in tasks) Resolve(t, new());
        // critical path = chain of dependencies leading to the latest finish
        var critical = new HashSet<int>();
        if (tasks.Count > 0)
        {
            var cur = tasks.OrderByDescending(t => end[t.Id]).First();
            while (cur != null && critical.Add(cur.Id))
            {
                var pre = deps.Where(d => d.FromTaskId == cur.Id).Select(d => tasks.First(x => x.Id == d.ToTaskId)).OrderByDescending(x => end[x.Id]).FirstOrDefault();
                cur = pre!;
            }
        }
        var rows = tasks.Select(t => new GanttRow(t, start[t.Id], end[t.Id], critical.Contains(t.Id) && deps.Any(d => d.FromTaskId == t.Id || d.ToTaskId == t.Id),
            deps.Where(d => d.FromTaskId == t.Id).Select(d => d.ToTaskId).ToList(), false)).ToList();
        // conflict: same assignee, overlapping open tasks
        return rows.Select(r => r with { Conflict = r.Task.AssigneeId.HasValue && r.Task.Status != WorkStatus.Done && rows.Any(o => o.Task.Id != r.Task.Id && o.Task.AssigneeId == r.Task.AssigneeId && o.Task.Status != WorkStatus.Done && o.Start <= r.End && r.Start <= o.End) }).ToList();
    }

    /// <summary>Cells starting with = + - @ are prefixed with an apostrophe so spreadsheets never execute them.</summary>
    public static string CsvCell(string? v)
    {
        v ??= "";
        if (v.Length > 0 && "=+-@\t\r".Contains(v[0])) v = "'" + v;
        return "\"" + v.Replace("\"", "\"\"") + "\"";
    }

    public async Task<byte[]> TasksCsvAsync(int projectId)
    {
        var tasks = await _db.WorkTasks.Where(t => t.ProjectId == projectId).OrderBy(t => t.Position).ToListAsync();
        var users = await _db.Users.ToDictionaryAsync(u => u.Id, u => u.Name);
        var sb = new StringBuilder("Id;Título;Status;Prioridade;Responsável;Início;Prazo;Horas estimadas;Concluída em\r\n");
        foreach (var t in tasks)
            sb.Append(string.Join(';', new[] { t.Id.ToString(), CsvCell(t.Title), CsvCell(t.Status), t.Priority.ToString(), CsvCell(t.AssigneeId.HasValue && users.TryGetValue(t.AssigneeId.Value, out var n) ? n : ""),
                t.StartDate?.ToString("dd/MM/yyyy") ?? "", t.DueDate?.ToString("dd/MM/yyyy") ?? "", t.EstimatedHours.ToString("0.##", CultureInfo.GetCultureInfo("pt-BR")), t.CompletedAt?.ToString("dd/MM/yyyy") ?? "" })).Append("\r\n");
        return new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
    }
}

/// <summary>GitHub links and signed-webhook handling. Never completes a task: a merged PR only leaves evidence for a human to review.</summary>
public class GitHubService
{
    private readonly AppDbContext _db; private readonly WorkService _work;
    public GitHubService(AppDbContext db, WorkService work) { _db = db; _work = work; }

    public static bool VerifySignature(string secret, byte[] body, string? header)
    {
        if (string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(header) || !header.StartsWith("sha256=")) return false;
        var expected = "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body)).ToLowerInvariant();
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(header.ToLowerInvariant()));
    }

    public async Task<GitHubLink> AddLinkAsync(int taskId, string kind, string repo, int? number, string? reference, string? title)
    {
        if (!Regex.IsMatch(repo ?? "", @"^[\w.\-]+/[\w.\-]+$")) throw new WorkException("Repositório inválido (use dono/repositório).");
        if (kind is not ("pr" or "issue" or "commit" or "branch" or "release")) throw new WorkException("Tipo inválido.");
        if (!await _db.WorkTasks.AnyAsync(t => t.Id == taskId)) throw new WorkException("Atividade não encontrada.");
        var path = kind switch { "pr" => $"pull/{number}", "issue" => $"issues/{number}", "commit" => $"commit/{reference}", "branch" => $"tree/{reference}", _ => $"releases/tag/{reference}" };
        var l = new GitHubLink { TaskId = taskId, Kind = kind, Repo = repo!, Number = number, Ref = reference, Title = title, Url = $"https://github.com/{repo}/{path}" };
        _db.GitHubLinks.Add(l); await _db.SaveChangesAsync();
        return l;
    }

    /// <returns>Number of linked tasks affected.</returns>
    public async Task<int> HandleAsync(string eventName, string deliveryId, JsonElement payload)
    {
        if (await _db.WebhookEvents.AnyAsync(w => w.Provider == "github" && w.ExternalId == deliveryId)) return 0;
        _db.WebhookEvents.Add(new WebhookEvent { Provider = "github", ExternalId = deliveryId, EventType = eventName });
        await _db.SaveChangesAsync();
        var repo = payload.TryGetProperty("repository", out var r) && r.TryGetProperty("full_name", out var fn) ? fn.GetString() : null;
        if (repo == null) return 0;
        var affected = 0;
        if (eventName == "pull_request" && payload.TryGetProperty("pull_request", out var pr) && payload.TryGetProperty("action", out var act))
        {
            var number = pr.GetProperty("number").GetInt32(); var merged = pr.TryGetProperty("merged", out var m) && m.GetBoolean();
            var links = await _db.GitHubLinks.Where(l => l.Repo == repo && l.Number == number && l.Kind == "pr").ToListAsync();
            foreach (var l in links)
            {
                l.State = merged ? "merged" : pr.GetProperty("state").GetString(); l.Title ??= pr.GetProperty("title").GetString();
                var task = await _db.WorkTasks.FindAsync(l.TaskId); if (task == null) continue;
                var a = act.GetString();
                if (a is "opened" or "reopened" or "ready_for_review" && task.Status is WorkStatus.Backlog or WorkStatus.Planned or WorkStatus.InProgress)
                    try { await _work.MoveAsync(task.Id, WorkStatus.Review); } catch (WorkException) { }
                if (a == "closed" && merged) await _work.CommentAsync(task.Id, task.AssigneeId ?? 0, $"GitHub: PR #{number} foi mesclado ({repo}). Valide e conclua a atividade manualmente.", isInternal: true);
                affected++;
            }
            await _db.SaveChangesAsync();
        }
        else if (eventName == "release" && payload.TryGetProperty("release", out var rel) && payload.TryGetProperty("action", out var ra) && ra.GetString() == "published")
        {
            var tag = rel.GetProperty("tag_name").GetString();
            foreach (var l in await _db.GitHubLinks.Where(l => l.Repo == repo && l.Kind == "release" && l.Ref == tag).ToListAsync())
            { await _work.CommentAsync(l.TaskId, 0, $"GitHub: release {tag} publicada ({repo}). Pronta para homologação.", isInternal: true); affected++; }
        }
        return affected;
    }
}

/// <summary>Read-only customer portal for an implementation, opened by an expiring token (only its SHA-256 is stored).</summary>
public class PortalService
{
    private readonly AppDbContext _db;
    public PortalService(AppDbContext db) { _db = db; }
    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    public async Task<string> IssueAsync(int implementationId, int days, int? userId)
    {
        if (!await _db.Implementations.AnyAsync(i => i.Id == implementationId)) throw new WorkException("Implantação não encontrada.");
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        _db.ImplementationPortalTokens.Add(new ImplementationPortalToken { ImplementationId = implementationId, TokenHash = Hash(token), ExpiresAt = DateTime.UtcNow.AddDays(Math.Clamp(days, 1, 90)), CreatedById = userId });
        await _db.SaveChangesAsync();
        return token;
    }

    public async Task<Implementation?> ResolveAsync(string token)
    {
        var h = Hash(token ?? "");
        var t = await _db.ImplementationPortalTokens.FirstOrDefaultAsync(x => x.TokenHash == h && x.RevokedAt == null && x.ExpiresAt > DateTime.UtcNow);
        if (t == null) return null;
        t.LastAccessAt = DateTime.UtcNow; await _db.SaveChangesAsync();
        return await _db.Implementations.FindAsync(t.ImplementationId);
    }

    public async Task RevokeAllAsync(int implementationId)
    {
        foreach (var t in await _db.ImplementationPortalTokens.Where(t => t.ImplementationId == implementationId && t.RevokedAt == null).ToListAsync()) t.RevokedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
    }
}
