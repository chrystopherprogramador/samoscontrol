using System.ComponentModel.DataAnnotations;

namespace SamosControl.Domain;

public class WorkMeeting : BaseEntity
{
    public int? ProjectId { get; set; }
    public int? ImplementationId { get; set; }
    [Required, MaxLength(200)] public string Title { get; set; } = "";
    public DateTime Date { get; set; } = DateTime.UtcNow;
    [MaxLength(1000)] public string? Participants { get; set; }
    [MaxLength(4000)] public string? Agenda { get; set; }
    [MaxLength(8000)] public string? Summary { get; set; }
    [MaxLength(4000)] public string? Decisions { get; set; }
    [MaxLength(4000)] public string? Pending { get; set; }
    [MaxLength(4000)] public string? NextSteps { get; set; }
    public int? CreatedById { get; set; }
}

public class WorkTaskFollower
{
    public int TaskId { get; set; }
    public int UserId { get; set; }
}

public class WorkMeetingTask
{
    public int MeetingId { get; set; }
    public int TaskId { get; set; }
}

public enum DocumentStatus { Solicitado, Enviado, Aprovado, Rejeitado }

public class WorkDocument : BaseEntity
{
    public int? ImplementationId { get; set; }
    public int? ProjectId { get; set; }
    public int? CustomerId { get; set; }
    [Required, MaxLength(200)] public string Title { get; set; } = "";
    [MaxLength(40)] public string Category { get; set; } = "Outros";
    public DocumentStatus Status { get; set; } = DocumentStatus.Enviado;
    public bool IsSensitive { get; set; }
    public int CurrentVersion { get; set; }
    public bool ClientVisible { get; set; }
    public int? RequestedFromId { get; set; }
    public int? ReviewedById { get; set; }
    public DateTime? ReviewedAt { get; set; }
    [MaxLength(500)] public string? ReviewNote { get; set; }
}

public class WorkDocumentVersion
{
    public int Id { get; set; }
    public int DocumentId { get; set; }
    public int Version { get; set; }
    [MaxLength(260)] public string FileName { get; set; } = "";
    [MaxLength(300)] public string StoragePath { get; set; } = "";
    [MaxLength(120)] public string? ContentType { get; set; }
    public long Size { get; set; }
    [MaxLength(64)] public string Sha256 { get; set; } = "";
    public bool Encrypted { get; set; }
    public int? UploadedById { get; set; }
    [MaxLength(80)] public string? UploadedBy { get; set; }
    public DateTime UploadedAt { get; set; } = DateTime.UtcNow;
}

public class WorkDocumentComment : BaseEntity
{
    public int DocumentId { get; set; }
    public int? UserId { get; set; }
    [MaxLength(80)] public string? Author { get; set; }
    [Required, MaxLength(2000)] public string Text { get; set; } = "";
}

public class WikiPage : BaseEntity
{
    [Required, MaxLength(200)] public string Title { get; set; } = "";
    [Required, MaxLength(220)] public string Slug { get; set; } = "";
    [MaxLength(60)] public string Category { get; set; } = "Procedimentos";
    public string Body { get; set; } = "";
    public int? OwnerId { get; set; }
    /// <summary>Todos = any user with Projects/Impl view; Restrito = ProjectsManage/ImplManage only.</summary>
    [MaxLength(20)] public string Visibility { get; set; } = "Todos";
    [MaxLength(300)] public string? Tags { get; set; }
    public bool IsArchived { get; set; }
    [ConcurrencyCheck] public int Version { get; set; } = 1;
    public int? ProductId { get; set; }
}

public class WikiPageVersion
{
    public int Id { get; set; }
    public int PageId { get; set; }
    public int Version { get; set; }
    [MaxLength(200)] public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public int? EditedById { get; set; }
    public DateTime EditedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Relates a wiki article to a task, product, implementation or ticket.</summary>
public class WikiLink
{
    public int Id { get; set; }
    public int PageId { get; set; }
    [MaxLength(20)] public string TargetType { get; set; } = "";
    public int TargetId { get; set; }
}

public enum CustomFieldType { Texto, TextoLongo, Numero, Moeda, Percentual, Data, DataHora, SelecaoUnica, SelecaoMultipla, Checkbox, Usuario, Cliente, Produto, Url, Email, Telefone, Arquivo, Relacionamento }
public enum CustomFieldScope { Projeto, Atividade }

public class CustomFieldDef : BaseEntity
{
    public CustomFieldScope Scope { get; set; }
    /// <summary>Null = applies to every project.</summary>
    public int? ProjectId { get; set; }
    [Required, MaxLength(80)] public string Name { get; set; } = "";
    public CustomFieldType Type { get; set; }
    [MaxLength(2000)] public string? OptionsJson { get; set; }
    public bool Required { get; set; }
    [MaxLength(200)] public string? DefaultValue { get; set; }
    public int Position { get; set; }
    public bool IsActive { get; set; } = true;
}

public class CustomFieldValue
{
    public int Id { get; set; }
    public int DefId { get; set; }
    public int EntityId { get; set; }
    [MaxLength(2000)] public string? Value { get; set; }
}

public class WorkSavedView : BaseEntity
{
    [Required, MaxLength(80)] public string Name { get; set; } = "";
    public int OwnerId { get; set; }
    public int? ProjectId { get; set; }
    public bool Shared { get; set; }
    /// <summary>Query string (view, filters, group, sort) applied to the project page.</summary>
    [MaxLength(1000)] public string Query { get; set; } = "";
}

public class GitHubLink : BaseEntity
{
    public int TaskId { get; set; }
    [MaxLength(20)] public string Kind { get; set; } = "pr";
    [MaxLength(200)] public string Repo { get; set; } = "";
    public int? Number { get; set; }
    [MaxLength(200)] public string? Ref { get; set; }
    [MaxLength(300)] public string? Title { get; set; }
    [MaxLength(30)] public string? State { get; set; }
    [MaxLength(400)] public string? Url { get; set; }
}

public class ImplementationPortalToken : BaseEntity
{
    public int ImplementationId { get; set; }
    [MaxLength(64)] public string TokenHash { get; set; } = "";
    public DateTime ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public DateTime? LastAccessAt { get; set; }
    public int? CreatedById { get; set; }
}
