using System.ComponentModel;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using SamosControl.Application;
using SamosControl.Domain;
using SamosControl.Infrastructure;

namespace SamosControl.Web.Infrastructure;

[McpServerToolType]
public sealed class ProjectsChatTools(AppDbContext db, WorkService work, PermissionService permissions,
    IHttpContextAccessor context, ProjectsChatAuth auth)
{
    private IQueryable<WorkProject> Projects => db.WorkProjects.Where(p => p.Kind == WorkKind.Projeto && !p.IsArchived);
    private string ProjectUrl(int id) => $"{auth.Issuer}/Projects/Details/{id}";
    private string TaskUrl(int id) => $"{auth.Issuer}/Projects/Task/{id}";

    public record ProjectSummary(int Id, string Code, string Name, string Status, DateTime? DueDate, string Url);
    public record TaskSummary(int Id, string Title, string Status, string Priority, DateTime? DueDate,
        int? AssigneeId, string? Assignee, int Version, string Url);

    [McpMeta("securitySchemes", JsonValue = """[{"type":"oauth2","scopes":["projects"]}]""")]
    [McpServerTool(Name = "listar_projetos", ReadOnly = true, OpenWorld = false)]
    [Description("Lista projetos ativos do Samos Projects. Filtre pelo nome ou código para obter o ID usado nas outras ferramentas.")]
    public async Task<ProjectSummary[]> ListProjects(string? busca = null, CancellationToken ct = default)
    {
        var query = Projects.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(busca))
        {
            if (busca.Length > 200) throw new McpException("A busca deve ter até 200 caracteres.");
            var term = busca.Trim().ToLowerInvariant();
            query = query.Where(p => p.Name.ToLower().Contains(term) || p.Code.ToLower().Contains(term));
        }
        var rows = await query.OrderBy(p => p.Name).ThenBy(p => p.Id).Take(50)
            .Select(p => new { p.Id, p.Code, p.Name, p.Status, p.DueDate }).ToListAsync(ct);
        return rows.Select(p => new ProjectSummary(p.Id, p.Code, p.Name, p.Status, p.DueDate, ProjectUrl(p.Id))).ToArray();
    }

    public record ProjectTasks(ProjectSummary Projeto, IReadOnlyList<string> StatusDisponiveis,
        int Total, int Atrasadas, int Bloqueadas, int Concluidas, TaskSummary[] Tarefas, int? ProximaPagina);

    [McpMeta("securitySchemes", JsonValue = """[{"type":"oauth2","scopes":["projects"]}]""")]
    [McpServerTool(Name = "acompanhar_projeto", ReadOnly = true, OpenWorld = false)]
    [Description("Mostra o andamento de um projeto, seus status válidos e as tarefas. Use somenteAbertas para filtrar e pagina para os próximos resultados.")]
    public async Task<ProjectTasks> TrackProject(int projetoId, bool somenteAbertas = false, int pagina = 1, CancellationToken ct = default)
    {
        if (pagina is < 1 or > 1000) throw new McpException("Informe uma página entre 1 e 1000.");
        var project = await FindProject(projetoId, ct);
        var tasks = db.WorkTasks.AsNoTracking().Where(t => t.ProjectId == projetoId && !t.IsDismissed);
        var open = tasks.Where(t => t.Status != WorkStatus.Done && t.Status != WorkStatus.Cancelled);
        var today = DateTime.SpecifyKind(AppTime.ToLocal(DateTime.UtcNow).Date, DateTimeKind.Utc);
        var stats = await tasks.GroupBy(t => t.ProjectId).Select(g => new
        {
            Total = g.Count(),
            Late = g.Count(t => t.DueDate < today && t.Status != WorkStatus.Done && t.Status != WorkStatus.Cancelled),
            Blocked = g.Count(t => t.Status == WorkStatus.Blocked),
            Done = g.Count(t => t.Status == WorkStatus.Done)
        }).SingleOrDefaultAsync(ct);

        const int pageSize = 30;
        var page = await (somenteAbertas ? open : tasks)
            .OrderBy(t => t.DueDate == null).ThenBy(t => t.DueDate).ThenBy(t => t.Id)
            .Skip((pagina - 1) * pageSize).Take(pageSize + 1)
            .Select(t => new { Task = t, Assignee = db.Users.Where(u => u.Id == t.AssigneeId).Select(u => u.Name).FirstOrDefault() })
            .ToListAsync(ct);

        return new ProjectTasks(new ProjectSummary(project.Id, project.Code, project.Name, project.Status, project.DueDate,
            ProjectUrl(project.Id)), WorkService.StatusesFor(project), stats?.Total ?? 0, stats?.Late ?? 0, stats?.Blocked ?? 0,
            stats?.Done ?? 0, page.Take(pageSize).Select(x => Summarize(x.Task, x.Assignee)).ToArray(),
            page.Count > pageSize && pagina < 1000 ? pagina + 1 : null);
    }

    [McpMeta("securitySchemes", JsonValue = """[{"type":"oauth2","scopes":["projects"]}]""")]
    [McpServerTool(Name = "criar_projeto", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Cria um projeto no Samos Projects após o usuário pedir a criação. O prazo opcional usa YYYY-MM-DD.")]
    public async Task<ProjectSummary> CreateProject(string nome, DateOnly? prazo = null, CancellationToken ct = default)
    {
        var userId = await RequireManage();
        if (string.IsNullOrWhiteSpace(nome) || nome.Length > 200) throw new McpException("Informe um nome com até 200 caracteres.");
        try
        {
            ct.ThrowIfCancellationRequested();
            var project = await work.CreateProjectAsync(nome, ownerId: userId, due: UtcDate(prazo));
            return new ProjectSummary(project.Id, project.Code, project.Name, project.Status, project.DueDate, ProjectUrl(project.Id));
        }
        catch (WorkException ex) { throw new McpException(ex.Message); }
    }

    [McpMeta("securitySchemes", JsonValue = """[{"type":"oauth2","scopes":["projects"]}]""")]
    [McpServerTool(Name = "criar_tarefa", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Cria uma tarefa em um projeto existente. O prazo opcional usa YYYY-MM-DD.")]
    public async Task<TaskSummary> CreateTask(int projetoId, string titulo, DateOnly? prazo = null,
        string? descricao = null, CancellationToken ct = default)
    {
        var userId = await RequireManage();
        if (string.IsNullOrWhiteSpace(titulo) || titulo.Length > 300 || descricao?.Length > 8000)
            throw new McpException("Informe um título com até 300 caracteres e uma descrição com até 8.000 caracteres.");
        var project = await FindProject(projetoId, ct);
        try
        {
            var task = await work.AddTaskAsync(project.Id, titulo, due: UtcDate(prazo), description: descricao,
                status: WorkService.StatusesFor(project).First(), userId: userId);
            return Summarize(task, null);
        }
        catch (WorkException ex) { throw new McpException(ex.Message); }
    }

    [McpMeta("securitySchemes", JsonValue = """[{"type":"oauth2","scopes":["projects"]}]""")]
    [McpServerTool(Name = "alterar_status_tarefa", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Altera o status de uma tarefa. Use o ID, a versão e um dos status retornados por acompanhar_projeto. Bloqueio exige um motivo.")]
    public async Task<TaskSummary> MoveTask(int tarefaId, int versao, string status, string? motivo = null, CancellationToken ct = default)
    {
        var userId = await RequireManage();
        if (string.IsNullOrWhiteSpace(status) || status.Length > 40 || motivo?.Length > 500)
            throw new McpException("Informe um status válido e um motivo com até 500 caracteres.");
        var task = await db.WorkTasks.SingleOrDefaultAsync(t => t.Id == tarefaId && !t.IsDismissed &&
            Projects.Any(p => p.Id == t.ProjectId), ct) ?? throw new McpException("Tarefa não encontrada.");
        try { await work.MoveAsync(task.Id, status, userId, motivo, expectedVersion: versao); }
        catch (WorkException ex) { throw new McpException(ex.Message); }
        catch (DbUpdateConcurrencyException) { throw new McpException("A tarefa mudou. Consulte o projeto antes de tentar novamente."); }
        var assignee = await db.Users.Where(u => u.Id == task.AssigneeId).Select(u => u.Name).FirstOrDefaultAsync(ct);
        return Summarize(task, assignee);
    }

    private async Task<int> RequireManage()
    {
        var user = context.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(user, out var id) || !await permissions.HasAsync(id, Perm.ProjectsManage))
            throw new McpException("Sua conta não tem permissão para editar projetos.");
        return id;
    }

    private async Task<WorkProject> FindProject(int id, CancellationToken ct) =>
        await Projects.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw new McpException("Projeto não encontrado.");

    private TaskSummary Summarize(WorkTask t, string? assignee) => new(t.Id, t.Title, t.Status, t.Priority.ToString(),
        t.DueDate, t.AssigneeId, assignee, t.Version, TaskUrl(t.Id));

    private static DateTime? UtcDate(DateOnly? d) => d?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
}
