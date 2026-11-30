using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SamosControl.Domain;
using SamosControl.Infrastructure;
using SamosControl.Integrations;

namespace SamosControl.Application;

public record TTask(string Key, string Title, decimal Weight = 1, bool Required = true, string? Condition = null, string? DependsOn = null,
    string[]? Checklist = null, string? Criteria = null);
public record TStage(string Name, decimal Weight, int Days, bool RequiresPrevious, bool GoLive, List<TTask> Tasks);

public record ImplCreateResult(bool Created, Implementation? Implementation, string? Message);
public record ImplFinancials(decimal Gross, decimal Discount, decimal Net, int Installments, decimal Monthly, DateTime? FirstDue,
    DateTime? GraceStart, DateTime? GraceEnd, bool ChargeImplementation, string Source);

/// <summary>Onboarding on top of <see cref="WorkService"/>: versioned templates, idempotent creation from a signed contract, blockers and go-live.
/// Financial conditions are always read from the contract; this service never writes them.</summary>
public class ImplementationService
{
    public const string AutoCreateKey = "IMPLEMENTATION_AUTO_CREATE";
    private readonly AppDbContext _db;
    private readonly WorkService _work;
    private readonly AuditService _audit;
    private readonly NotificationService _notify;
    private readonly SettingsService _settings;
    public ImplementationService(AppDbContext db, WorkService work, AuditService audit, NotificationService notify, SettingsService settings)
    { _db = db; _work = work; _audit = audit; _notify = notify; _settings = settings; }

    public static List<TStage> ParseStructure(string json) =>
        JsonSerializer.Deserialize<List<TStage>>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();

    public static string Serialize(List<TStage> s) => JsonSerializer.Serialize(s);

    public async Task<ImplementationTemplate> SaveTemplateVersionAsync(string name, int? productId, List<TStage> stages, string? description, int? userId)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new WorkException("Informe o nome do template.");
        var last = await _db.ImplementationTemplates.Where(t => t.Name == name).OrderByDescending(t => t.Version).FirstOrDefaultAsync();
        if (last != null) last.IsActive = false;
        var t = new ImplementationTemplate
        {
            Name = name.Trim(), ProductId = productId, Description = description, Version = (last?.Version ?? 0) + 1, StructureJson = Serialize(stages)
        };
        _db.ImplementationTemplates.Add(t);
        await _db.SaveChangesAsync();
        await _audit.LogAsync("implantacoes", "template_version", "ImplementationTemplate", t.Id, newData: $"{t.Name} v{t.Version}", userId: userId);
        return t;
    }

    public ImplFinancials Financials(Contract c)
    {
        var net = Math.Max(0, c.ImplementationValue - c.DiscountValue);
        return new ImplFinancials(c.ImplementationValue, c.DiscountValue, net, c.ImplementationInstallments, c.MonthlyValue, c.MonthlyStart,
            c.GraceStart, c.GraceEnd, net > 0, $"Contrato #{c.Id:00000}");
    }

    /// <summary>Called when a contract is fully signed. Honors the "auto create" setting (default on).</summary>
    public async Task<ImplCreateResult> OnContractSignedAsync(int contractId)
    {
        var auto = _settings.Get(AutoCreateKey);
        if (string.Equals(auto, "false", StringComparison.OrdinalIgnoreCase))
        {
            await _notify.CreateAsync(NotificationType.Info, NotificationSource.Contract, "Contrato assinado: implantação aguardando aprovação",
                $"Contrato {contractId:00000} — crie a implantação em Implantações.", "/Implementations/Index");
            return new(false, null, "Criação automática desativada; aguardando aprovação administrativa.");
        }
        return await CreateFromContractAsync(contractId, null, requireSigned: true);
    }

    public async Task<ImplCreateResult> CreateFromContractAsync(int contractId, int? userId, int? templateId = null, bool requireSigned = false)
    {
        var existing = await _db.Implementations.FirstOrDefaultAsync(i => i.ContractId == contractId);
        if (existing != null) return new(false, existing, "Já existe implantação para este contrato.");
        var c = await _db.Contracts.Include(x => x.Customer).FirstOrDefaultAsync(x => x.Id == contractId);
        if (c == null) return new(false, null, "Contrato não encontrado.");
        if (c.Kind != "SERVICO") return new(false, null, "Somente contratos de serviço geram implantação.");
        if (requireSigned && c.Status != ContractStatus.Assinado) return new(false, null, "O contrato ainda não está assinado.");
        if (c.Status is ContractStatus.Cancelado or ContractStatus.Substituido) return new(false, null, "Contrato cancelado ou substituído.");

        var tpl = templateId.HasValue ? await _db.ImplementationTemplates.FindAsync(templateId.Value) : await PickTemplateAsync(c);
        if (tpl == null)
            return new(false, null, "Nenhum template de implantação ativo para o produto do contrato. Cadastre em Implantações > Templates.");

        var stages = ParseStructure(tpl.StructureJson);
        var scope = $"{c.ServicesDescription} {c.SpecialConditions} {c.Establishments} {c.ServiceName}".ToLowerInvariant();
        var start = (c.SignedAt ?? DateTime.UtcNow).Date;
        var customerName = c.Customer?.Name ?? c.Title;

        var project = await _work.CreateProjectAsync($"Implantação — {customerName}", WorkKind.Implantacao, ownerId: userId,
            customerId: c.CustomerId, productId: c.ProductId, start: start, description: c.ServicesDescription);
        var impl = new Implementation
        {
            ProjectId = project.Id, ContractId = c.Id, CustomerId = c.CustomerId, ProductId = c.ProductId, TemplateId = tpl.Id,
            TemplateVersion = tpl.Version, PlannedStart = start, Status = ImplementationStatus.AguardandoInicio, CoordinatorId = userId,
            ScopeJson = JsonSerializer.Serialize(new { c.Establishments, c.LinkedCnpjs, c.ServicesDescription })
        };
        _db.Implementations.Add(impl);
        try { await _db.SaveChangesAsync(); }
        catch (DbUpdateException)
        {
            _db.ChangeTracker.Clear();
            var again = await _db.Implementations.FirstOrDefaultAsync(i => i.ContractId == contractId);
            if (again != null) return new(false, again, "Já existe implantação para este contrato.");
            throw;
        }

        var cumulative = 0; var pos = 0; var keyToId = new Dictionary<string, int>(); var deps = new List<(string from, string to)>();
        foreach (var s in stages)
        {
            cumulative += s.Days;
            var st = new WorkStage { ProjectId = project.Id, Name = s.Name, Position = pos++, Weight = s.Weight, RequiresPrevious = s.RequiresPrevious };
            _db.WorkStages.Add(st);
            await _db.SaveChangesAsync();
            var due = start.AddDays(cumulative);
            if (s.GoLive) impl.PlannedGoLive = due;
            foreach (var t in s.Tasks)
            {
                if (t.Condition != null && !t.Condition.Split('|').Any(k => scope.Contains(k.Trim().ToLowerInvariant()))) continue;
                var task = new WorkTask
                {
                    ProjectId = project.Id, StageId = st.Id, Title = t.Title, Weight = t.Weight / Math.Max(1, s.Tasks.Count) * s.Weight,
                    IsRequired = t.Required, DueDate = due, AcceptanceCriteria = t.Criteria, TemplateKey = t.Key,
                    Position = keyToId.Count
                };
                _db.WorkTasks.Add(task);
                await _db.SaveChangesAsync();
                keyToId[t.Key] = task.Id;
                if (t.DependsOn != null) foreach (var d in t.DependsOn.Split(',')) deps.Add((t.Key, d.Trim()));
                if (t.Checklist != null)
                    for (var i = 0; i < t.Checklist.Length; i++)
                        _db.WorkChecklistItems.Add(new WorkChecklistItem { TaskId = task.Id, Text = t.Checklist[i], Position = i });
            }
        }
        foreach (var (f, t) in deps)
            if (keyToId.TryGetValue(f, out var fi) && keyToId.TryGetValue(t, out var ti)) _db.WorkTaskLinks.Add(new WorkTaskLink { FromTaskId = fi, ToTaskId = ti, Type = WorkLinkType.DependeDe });
        project.EstimatedHours = 0;
        await _db.SaveChangesAsync();
        await _audit.LogAsync("implantacoes", "created", "Implementation", impl.Id, newData: $"contrato={c.Id} template={tpl.Name} v{tpl.Version}", userId: userId);
        await _notify.CreateAsync(NotificationType.Info, NotificationSource.Contract, "Nova implantação", customerName, $"/Implementations/Details/{impl.Id}", userId);
        return new(true, impl, null);
    }

    private async Task<ImplementationTemplate?> PickTemplateAsync(Contract c)
    {
        var q = _db.ImplementationTemplates.Where(t => t.IsActive);
        if (c.ProductId.HasValue)
        {
            var byProduct = await q.Where(t => t.ProductId == c.ProductId).OrderBy(t => t.Name).FirstOrDefaultAsync();
            if (byProduct != null) return byProduct;
        }
        var generic = await q.Where(t => t.ProductId == null).OrderBy(t => t.Name).ToListAsync();
        return generic.Count == 1 ? generic[0] : null;
    }

    public async Task SetStatusAsync(int implId, ImplementationStatus status, int? userId)
    {
        var i = await _db.Implementations.FindAsync(implId) ?? throw new WorkException("Implantação não encontrada.");
        if (status is ImplementationStatus.EmProducao or ImplementationStatus.OperacaoAssistida or ImplementationStatus.Concluida && i.ActualGoLive == null)
            throw new WorkException("Registre o go-live antes de mover para produção ou conclusão.");
        var old = i.Status; i.Status = status; i.UpdatedAt = DateTime.UtcNow;
        if (status == ImplementationStatus.EmAndamento && i.ActualStart == null) i.ActualStart = DateTime.UtcNow;
        if (status == ImplementationStatus.Concluida) i.ActualEnd = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        await _audit.LogAsync("implantacoes", "status", "Implementation", i.Id, old.ToString(), status.ToString(), userId);
    }

    /// <summary>Registers go-live. Requires all required tasks of stages up to and including go-live to be done, unless authorized.
    /// It does not touch billing: charges follow the signed contract only.</summary>
    public async Task GoLiveAsync(int implId, DateTime date, int? userId, bool authorizedOverride = false)
    {
        var i = await _db.Implementations.FindAsync(implId) ?? throw new WorkException("Implantação não encontrada.");
        if (i.ActualGoLive != null) throw new WorkException("O go-live já foi registrado.");
        var pending = await _db.WorkTasks.CountAsync(t => t.ProjectId == i.ProjectId && t.ParentId == null && t.IsRequired && !t.IsDismissed
            && t.Status != WorkStatus.Done && t.Status != WorkStatus.Cancelled
            && _db.WorkStages.Any(s => s.Id == t.StageId && s.Name.StartsWith("Homologação")));
        var open = await _db.ImplementationBlockers.CountAsync(b => b.ImplementationId == implId && b.ResolvedAt == null);
        if ((pending > 0 || open > 0) && !authorizedOverride)
            throw new WorkException($"Go-live bloqueado: {pending} atividade(s) obrigatória(s) de homologação pendente(s) e {open} bloqueio(s) em aberto.");
        i.ActualGoLive = DateTime.SpecifyKind(date.Date, DateTimeKind.Utc);
        i.Status = ImplementationStatus.EmProducao;
        await _db.SaveChangesAsync();
        await _audit.LogAsync("implantacoes", authorizedOverride ? "golive_override" : "golive", "Implementation", i.Id, newData: date.ToString("yyyy-MM-dd"), userId: userId);
    }

    public async Task<ImplementationBlocker> AddBlockerAsync(int implId, BlockerCategory cat, string reason, int? ownerId, DateTime? expected, string? impact, int? userId)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new WorkException("Informe o motivo do bloqueio.");
        var i = await _db.Implementations.FindAsync(implId) ?? throw new WorkException("Implantação não encontrada.");
        var b = new ImplementationBlocker { ImplementationId = implId, Category = cat, Reason = reason.Trim(), OwnerId = ownerId, ExpectedAt = expected, Impact = impact };
        _db.ImplementationBlockers.Add(b);
        if (i.Status is ImplementationStatus.EmAndamento or ImplementationStatus.AguardandoInicio or ImplementationStatus.Planejada)
            i.Status = cat switch
            {
                BlockerCategory.Cliente or BlockerCategory.Documental => ImplementationStatus.AguardandoCliente,
                BlockerCategory.Contabilidade or BlockerCategory.Fornecedor => ImplementationStatus.AguardandoTerceiros,
                _ => ImplementationStatus.BloqueadaInternamente
            };
        await _db.SaveChangesAsync();
        await _audit.LogAsync("implantacoes", "blocker_added", "Implementation", implId, newData: $"{cat}: {reason}", userId: userId);
        return b;
    }

    public async Task ResolveBlockerAsync(int blockerId, string? resolution, int? userId)
    {
        var b = await _db.ImplementationBlockers.FindAsync(blockerId) ?? throw new WorkException("Bloqueio não encontrado.");
        if (b.ResolvedAt != null) return;
        b.ResolvedAt = DateTime.UtcNow; b.Resolution = resolution;
        var i = await _db.Implementations.FindAsync(b.ImplementationId);
        if (i != null && !await _db.ImplementationBlockers.AnyAsync(x => x.ImplementationId == i.Id && x.ResolvedAt == null && x.Id != b.Id)
            && i.Status is ImplementationStatus.AguardandoCliente or ImplementationStatus.AguardandoTerceiros or ImplementationStatus.BloqueadaInternamente)
            i.Status = ImplementationStatus.EmAndamento;
        await _db.SaveChangesAsync();
        await _audit.LogAsync("implantacoes", "blocker_resolved", "Implementation", b.ImplementationId, newData: resolution, userId: userId);
    }

    /// <summary>Total elapsed days versus days attributable to SAMOS (elapsed minus time waiting on client/third parties).</summary>
    public async Task<(double Total, double External, double Samos)> TimingAsync(int implId)
    {
        var i = await _db.Implementations.FindAsync(implId) ?? throw new WorkException("Implantação não encontrada.");
        var start = i.ActualStart ?? i.PlannedStart ?? i.CreatedAt;
        var end = i.ActualEnd ?? i.ActualGoLive ?? DateTime.UtcNow;
        var total = Math.Max(0, (end - start).TotalDays);
        var ext = (await _db.ImplementationBlockers.Where(b => b.ImplementationId == implId && b.Category != BlockerCategory.Samos && b.Category != BlockerCategory.Tecnica).ToListAsync())
            .Select(b => (From: b.StartedAt < start ? start : b.StartedAt, To: b.ResolvedAt ?? end)).Where(x => x.To > x.From).OrderBy(x => x.From).ToList();
        double external = 0; DateTime? curEnd = null; DateTime? curStart = null;
        foreach (var (from, to) in ext)
        {
            if (curEnd == null || from > curEnd) { if (curStart != null) external += (curEnd!.Value - curStart.Value).TotalDays; curStart = from; curEnd = to; }
            else if (to > curEnd) curEnd = to;
        }
        if (curStart != null) external += (curEnd!.Value - curStart.Value).TotalDays;
        external = Math.Min(external, total);
        return (Math.Round(total, 1), Math.Round(external, 1), Math.Round(total - external, 1));
    }
}

/// <summary>Initial templates. Samos Motel / Drink are seeded inactive: their functionality must be validated before being enabled.</summary>
public static class ImplementationTemplates
{
    private static TTask T(string title, string? cond = null, bool req = true, string[]? check = null)
        => new(Guid.NewGuid().ToString("N")[..8], title, 1, req, cond, null, check);

    private static TStage S(string name, int days, params TTask[] tasks)
    {
        var i = 0;
        return new(name, 1, days, true, name.StartsWith("Go-live"), tasks.Select(t => t with { Key = $"{name[..Math.Min(3, name.Length)]}-{++i}" }).ToList());
    }

    public static List<TStage> Axis() => new()
    {
        S("Handoff comercial", 2, T("Revisar oportunidade comercial"), T("Conferir dados cadastrais"), T("Conferir produto contratado"), T("Conferir estabelecimentos"),
            T("Conferir valores negociados"), T("Conferir condições especiais"), T("Conferir contrato"), T("Definir responsável pela implantação"), T("Agendar reunião inicial")),
        S("Levantamento de requisitos", 7, T("Identificar segmento empresarial"), T("Identificar estrutura operacional"), T("Identificar quantidade de estabelecimentos"), T("Identificar CNPJs"),
            T("Identificar regime tributário"), T("Identificar sistema anterior"), T("Mapear processos comerciais"), T("Mapear processos financeiros"), T("Mapear processos fiscais"),
            T("Mapear processos de estoque"), T("Identificar integrações necessárias"), T("Identificar equipamentos e infraestrutura"), T("Registrar particularidades do cliente"), T("Validar escopo da implantação")),
        S("Infraestrutura", 5, T("Provisionar ambiente SaaS"), T("Configurar domínio ou subdomínio"), T("Preparar banco de dados"), T("Configurar ambiente do cliente"),
            T("Criar usuário administrativo"), T("Configurar permissões"), T("Validar acessibilidade"), T("Validar segurança"), T("Validar funcionamento inicial")),
        S("Migração de dados", 10, T("Solicitar base de dados anterior"), T("Analisar estrutura dos arquivos"), T("Validar integridade dos dados"), T("Mapear campos"), T("Migrar clientes"),
            T("Migrar fornecedores"), T("Migrar produtos"), T("Migrar variações"), T("Migrar códigos de barras"), T("Migrar saldos de estoque"), T("Migrar informações financeiras conforme escopo", req: false),
            T("Validar registros importados"), T("Registrar inconsistências"), T("Obter aprovação do cliente")),
        S("Parametrização empresarial", 7, T("Configurar empresas"), T("Configurar estabelecimentos"), T("Configurar usuários"), T("Configurar departamentos"), T("Configurar permissões"),
            T("Configurar centros de custo"), T("Configurar formas de pagamento"), T("Configurar condições comerciais"), T("Configurar tabelas de preços"), T("Configurar estoque"),
            T("Configurar compras"), T("Configurar vendas"), T("Configurar financeiro")),
        S("Parametrização fiscal", 7, T("Solicitar informações da contabilidade"), T("Configurar certificado digital"), T("Configurar regime tributário"), T("Configurar regras fiscais"),
            T("Validar NCM"), T("Validar CFOP"), T("Validar CST e CSOSN"), T("Configurar alíquotas"), T("Configurar NF-e"), T("Configurar NFC-e"), T("Configurar NFS-e", "nfs-e|nfse|serviço"),
            T("Realizar testes em ambiente adequado"), T("Obter validação fiscal da contabilidade")),
        S("Integrações", 10, T("Integração Shopify", "shopify", check: Integ), T("Integração Nuvemshop", "nuvemshop", check: Integ), T("Integração Shopee", "shopee", check: Integ),
            T("Integração Mercado Livre", "mercado livre|mercadolivre", check: Integ), T("Integração TikTok Shop", "tiktok", check: Integ), T("Integração SHEIN", "shein", check: Integ),
            T("Integração WhatsApp", "whatsapp", check: Integ), T("Integração com instituições financeiras", "banco|instituiç", check: Integ), T("Integração Asaas", "asaas", check: Integ),
            T("Integração Efí", "efí|efi", check: Integ), T("Integração TEF", "tef", check: Integ), T("Integração RFID", "rfid", check: Integ)),
        S("Treinamento", 7, T("Treinamento administrativo"), T("Treinamento comercial"), T("Treinamento de estoque"), T("Treinamento financeiro"), T("Treinamento fiscal"), T("Treinamento de PDV"),
            T("Treinamento de marketplaces", "marketplace|shopee|mercado livre|shopify|nuvemshop"), T("Registrar participantes"), T("Disponibilizar materiais"), T("Registrar dúvidas"), T("Validar treinamento")),
        S("Homologação", 7, T("Validar cadastro de produtos"), T("Validar movimentações de estoque"), T("Validar vendas"), T("Validar recebimentos"), T("Validar documentos fiscais"),
            T("Validar integrações"), T("Validar permissões"), T("Validar relatórios"), T("Registrar problemas identificados"), T("Corrigir pendências críticas"), T("Obter aprovação do cliente")),
        S("Go-live", 2, T("Confirmar checklist de entrada em produção"), T("Confirmar aprovação das áreas envolvidas"), T("Registrar data de entrada em produção"), T("Validar operações reais"),
            T("Monitorar funcionamento inicial"), T("Comunicar conclusão da entrada em produção"), T("Atualizar situação comercial do cliente")),
        S("Operação assistida", 30, T("Acompanhamento após 24 horas"), T("Acompanhamento após 7 dias"), T("Acompanhamento após 15 dias"), T("Acompanhamento após 30 dias"),
            T("Registrar problemas e solicitações de melhoria"), T("Pesquisa de satisfação"), T("Validar estabilidade"), T("Transferir para suporte recorrente"), T("Encerramento formal da implantação")),
    };

    private static readonly string[] Integ = { "Autorização", "Configuração", "Validação de credenciais", "Sincronização inicial", "Testes funcionais", "Testes de estoque", "Testes de pedidos", "Testes fiscais", "Validação pelo cliente" };

    public static List<TStage> Motel() => new()
    {
        S("Levantamento", 5, T("Cadastro de suítes"), T("Categorias, tarifas e períodos"), T("Consumo e estoque (frigobar)")),
        S("Parametrização", 7, T("Configurar recepção e caixa"), T("Configurar impressoras e equipamentos"), T("Configurar usuários"), T("Automação", "automação|automacao", req: false)),
        S("Treinamento", 5, T("Treinamento operacional")),
        S("Homologação", 5, T("Homologar operação completa")),
        S("Go-live", 2, T("Entrada em produção")),
    };

    public static List<TStage> Drink() => new()
    {
        S("Levantamento", 5, T("Cadastro de produtos e cardápios"), T("Mesas, comandas e pontos de venda"), T("Estoque")),
        S("Parametrização", 7, T("Configurar impressoras"), T("Configurar formas de pagamento"), T("Configurar operadores")),
        S("Treinamento", 5, T("Treinamento e fechamento de caixa")),
        S("Homologação", 5, T("Homologar operação completa")),
        S("Go-live", 2, T("Entrada em produção")),
    };
}
