using System.ComponentModel.DataAnnotations;

namespace SamosControl.Domain;

/// <summary>Shared work engine: Samos Projects and Samos Onboarding use the same projects, tasks, comments and time entries.</summary>
public static class WorkStatus
{
    public const string Backlog = "Backlog", Planned = "Planejado", InProgress = "Em andamento", Review = "Em revisão",
        Homologation = "Em homologação", Blocked = "Bloqueado", Done = "Concluído", Cancelled = "Cancelado";
    public static readonly string[] Default = { Backlog, Planned, InProgress, Review, Homologation, Blocked, Done, Cancelled };
    public static bool IsClosed(string s) => s is Done or Cancelled;
}

public enum WorkPriority { Baixa, Media, Alta, Urgente }
public enum WorkKind { Projeto, Implantacao }
public enum WorkLinkType { DependeDe, Bloqueia, RelacionadaA, DuplicadaDe }

public class Workspace : BaseEntity
{
    [Required, MaxLength(120)] public string Name { get; set; } = "";
    /// <summary>Optional parent (department/folder), giving Organization > Workspace > Department > Folder.</summary>
    public int? ParentId { get; set; }
    [MaxLength(60)] public string? Department { get; set; }
    [MaxLength(500)] public string? Description { get; set; }
    public bool IsArchived { get; set; }
    public int Position { get; set; }
}

public class WorkProject : BaseEntity
{
    [Required, MaxLength(20)] public string Code { get; set; } = "";
    [Required, MaxLength(200)] public string Name { get; set; } = "";
    [MaxLength(4000)] public string? Description { get; set; }
    [MaxLength(2000)] public string? Objective { get; set; }
    public WorkKind Kind { get; set; } = WorkKind.Projeto;
    public int? WorkspaceId { get; set; }
    public int? ProductId { get; set; }
    public int? CustomerId { get; set; }
    public int? OwnerId { get; set; }
    public WorkPriority Priority { get; set; } = WorkPriority.Media;
    [MaxLength(40)] public string Status { get; set; } = "Planejado";
    public DateTime? StartDate { get; set; }
    public DateTime? DueDate { get; set; }
    public DateTime? CompletedAt { get; set; }
    public decimal Budget { get; set; }
    public decimal HourlyCost { get; set; }
    public decimal EstimatedHours { get; set; }
    [MaxLength(300)] public string? Tags { get; set; }
    public bool IsArchived { get; set; }
    /// <summary>Optional per-project status list (JSON array of names); null = default statuses. "Concluído" and "Cancelado" are always present.</summary>
    [MaxLength(1000)] public string? StatusesJson { get; set; }
}

public class WorkStage : BaseEntity
{
    public int ProjectId { get; set; }
    [Required, MaxLength(200)] public string Name { get; set; } = "";
    public int Position { get; set; }
    public decimal Weight { get; set; } = 1;
    /// <summary>When true, tasks of this stage cannot be completed while required tasks of earlier stages are pending.</summary>
    public bool RequiresPrevious { get; set; }
}

public class WorkTask : BaseEntity
{
    public int ProjectId { get; set; }
    public int? ParentId { get; set; }
    public int? StageId { get; set; }
    [Required, MaxLength(300)] public string Title { get; set; } = "";
    [MaxLength(8000)] public string? Description { get; set; }
    [MaxLength(40)] public string Status { get; set; } = WorkStatus.Backlog;
    public WorkPriority Priority { get; set; } = WorkPriority.Media;
    public int? AssigneeId { get; set; }
    public DateTime? StartDate { get; set; }
    public DateTime? DueDate { get; set; }
    public DateTime? CompletedAt { get; set; }
    public decimal EstimatedHours { get; set; }
    [MaxLength(500)] public string? BlockedReason { get; set; }
    [MaxLength(2000)] public string? AcceptanceCriteria { get; set; }
    [MaxLength(300)] public string? Tags { get; set; }
    /// <summary>Weight in the progress calculation.</summary>
    public decimal Weight { get; set; } = 1;
    public bool IsRequired { get; set; } = true;
    public bool IsDismissed { get; set; }
    [MaxLength(500)] public string? DismissReason { get; set; }
    public bool ClientVisible { get; set; }
    public int Position { get; set; }
    /// <summary>Optional stable key of the template task (conditions, idempotent re-apply).</summary>
    [MaxLength(80)] public string? TemplateKey { get; set; }
    [ConcurrencyCheck] public int Version { get; set; }
}

public class WorkTaskLink
{
    public int Id { get; set; }
    public int FromTaskId { get; set; }
    public int ToTaskId { get; set; }
    public WorkLinkType Type { get; set; }
}

public class WorkChecklistItem
{
    public int Id { get; set; }
    public int TaskId { get; set; }
    [Required, MaxLength(300)] public string Text { get; set; } = "";
    public bool Done { get; set; }
    public int Position { get; set; }
}

public class WorkComment : BaseEntity
{
    public int TaskId { get; set; }
    public int UserId { get; set; }
    public int? ParentId { get; set; }
    [Required, MaxLength(4000)] public string Text { get; set; } = "";
    public bool IsInternal { get; set; } = true;
}

public class WorkTimeEntry : BaseEntity
{
    public int TaskId { get; set; }
    public int ProjectId { get; set; }
    public int UserId { get; set; }
    public int Minutes { get; set; }
    public DateTime Date { get; set; } = DateTime.UtcNow;
    [MaxLength(300)] public string? Note { get; set; }
}

public class WorkHistory
{
    public long Id { get; set; }
    public int TaskId { get; set; }
    public int ProjectId { get; set; }
    public DateTime At { get; set; } = DateTime.UtcNow;
    public int? UserId { get; set; }
    [MaxLength(40)] public string Field { get; set; } = "";
    [MaxLength(300)] public string? OldValue { get; set; }
    [MaxLength(300)] public string? NewValue { get; set; }
}

/// <summary>Versioned implementation template. A new version is a new row; old versions stay immutable.</summary>
public class ImplementationTemplate : BaseEntity
{
    [Required, MaxLength(200)] public string Name { get; set; } = "";
    public int? ProductId { get; set; }
    public int Version { get; set; } = 1;
    public bool IsActive { get; set; } = true;
    [MaxLength(1000)] public string? Description { get; set; }
    /// <summary>JSON array of <c>TemplateStage</c> (stages, tasks, weights, dependencies, conditions).</summary>
    public string StructureJson { get; set; } = "[]";
}

public enum ImplementationStatus
{
    Planejada, AguardandoInicio, EmAndamento, AguardandoCliente, AguardandoTerceiros, BloqueadaInternamente,
    EmHomologacao, ProntaParaGoLive, EmProducao, OperacaoAssistida, Concluida, Suspensa, Cancelada
}

public class Implementation : BaseEntity
{
    public int ProjectId { get; set; }
    public int? ContractId { get; set; }
    public int? CustomerId { get; set; }
    public int? ProductId { get; set; }
    public int? TemplateId { get; set; }
    public int TemplateVersion { get; set; }
    public ImplementationStatus Status { get; set; } = ImplementationStatus.Planejada;
    public int? CoordinatorId { get; set; }
    public DateTime? PlannedStart { get; set; }
    public DateTime? ActualStart { get; set; }
    public DateTime? PlannedGoLive { get; set; }
    public DateTime? ActualGoLive { get; set; }
    public DateTime? ActualEnd { get; set; }
    /// <summary>Optional JSON with the facts that selected which optional tasks were created (scope).</summary>
    public string? ScopeJson { get; set; }
    /// <summary>True when automatic creation is pending administrative approval.</summary>
    public bool PendingApproval { get; set; }
}

public enum BlockerCategory { Samos, Cliente, Contabilidade, Fornecedor, Tecnica, Comercial, Financeira, Documental }

public class ImplementationBlocker : BaseEntity
{
    public int ImplementationId { get; set; }
    public int? TaskId { get; set; }
    public BlockerCategory Category { get; set; }
    [Required, MaxLength(500)] public string Reason { get; set; } = "";
    public int? OwnerId { get; set; }
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ExpectedAt { get; set; }
    public DateTime? ResolvedAt { get; set; }
    [MaxLength(500)] public string? Impact { get; set; }
    [MaxLength(500)] public string? Resolution { get; set; }
}

public class WorkRisk : BaseEntity
{
    public int ProjectId { get; set; }
    [Required, MaxLength(500)] public string Description { get; set; } = "";
    [MaxLength(60)] public string? Category { get; set; }
    /// <summary>1-5.</summary>
    public int Probability { get; set; } = 3;
    public int Impact { get; set; } = 3;
    public int? OwnerId { get; set; }
    [MaxLength(1000)] public string? Mitigation { get; set; }
    public DateTime? DueDate { get; set; }
    [MaxLength(30)] public string Status { get; set; } = "Aberto";
    public int Severity => Probability * Impact;
}
