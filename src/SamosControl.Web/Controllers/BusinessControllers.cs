using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SamosControl.Application;
using SamosControl.Domain;
using SamosControl.Infrastructure;
using SamosControl.Integrations;
using SamosControl.Web.Infrastructure;

namespace SamosControl.Web.Controllers;

/// <summary>Override fields posted as text and parsed with the invariant culture (the browser posts "2.5").</summary>
public class ParamsForm
{
    public string? LatePenalty { get; set; } public string? Interest { get; set; } public string? AdjustIndex { get; set; } public string? AdjustMonths { get; set; }
    public string? AdjustMin { get; set; } public string? NoticeDays { get; set; } public string? Forum { get; set; } public string? SuspensionDays { get; set; } public string? TerminationDays { get; set; }

    public ContractParams ToParams() => new()
    {
        LatePenalty = ContractParameters.Dec(LatePenalty), Interest = ContractParameters.Dec(Interest), AdjustMin = ContractParameters.Dec(AdjustMin),
        AdjustIndex = string.IsNullOrWhiteSpace(AdjustIndex) ? null : AdjustIndex.Trim(), Forum = string.IsNullOrWhiteSpace(Forum) ? null : Forum.Trim(),
        AdjustMonths = ContractParameters.Int(AdjustMonths), NoticeDays = ContractParameters.Int(NoticeDays),
        SuspensionDays = ContractParameters.Int(SuspensionDays), TerminationDays = ContractParameters.Int(TerminationDays)
    };

    public static ParamsForm From(ContractParams? p)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        return new()
        {
            LatePenalty = p?.LatePenalty?.ToString(inv), Interest = p?.Interest?.ToString(inv), AdjustIndex = p?.AdjustIndex, AdjustMonths = p?.AdjustMonths?.ToString(inv),
            AdjustMin = p?.AdjustMin?.ToString(inv), NoticeDays = p?.NoticeDays?.ToString(inv), Forum = p?.Forum, SuspensionDays = p?.SuspensionDays?.ToString(inv), TerminationDays = p?.TerminationDays?.ToString(inv)
        };
    }
}

public class ContractCreateForm
{
    public int Id { get; set; }
    public int? ProductId { get; set; }
    public string? LinkedCnpjs { get; set; }
    public ParamsForm? Params { get; set; }
    public int TemplateId { get; set; }
    public int CustomerId { get; set; }
    public string? Title { get; set; }
    public string? Service { get; set; }
    public decimal Value { get; set; }
    public DateTime? Due { get; set; }
    public decimal ImplementationValue { get; set; }
    public decimal Discount { get; set; }
    public int Installments { get; set; } = 1;
    public DateTime? FirstDue { get; set; }
    public decimal MonthlyValue { get; set; }
    public DateTime? MonthlyStart { get; set; }
    public int? MonthlyMonths { get; set; }
    public BillingType BillingType { get; set; } = BillingType.Pix;
    public int? SellerId { get; set; }
    public string? SpecialConditions { get; set; }
    public string? ServicesDescription { get; set; }
    public string? Establishments { get; set; }
    public DateTime? GraceStart { get; set; }
    public DateTime? GraceEnd { get; set; }
}

[RequirePermission(Perm.ContractsView)]
public class ContractsController : AppController
{
    private readonly AppDbContext _db;
    private readonly ContractService _svc;
    private readonly WhatsAppService _wa;
    private readonly ContractBillingService _cb;
    public ContractsController(AppDbContext db, ContractService svc, WhatsAppService wa, ContractBillingService cb) { _db = db; _svc = svc; _wa = wa; _cb = cb; }

    public async Task<IActionResult> Index(ContractStatus? status)
    {
        var q = _db.Contracts.Include(c => c.Customer).AsQueryable();
        if (status.HasValue) q = q.Where(c => c.Status == status);
        ViewBag.Status = status;
        return View(await q.OrderByDescending(c => c.Id).Take(300).ToListAsync());
    }

    [RequirePermission(Perm.ContractsCreate)]
    public async Task<IActionResult> Create(int? customerId)
    {
        await Lookups();
        return View(new ContractCreateForm { CustomerId = customerId ?? 0 });
    }

    private async Task Lookups()
    {
        ViewBag.Templates = await _db.ContractTemplates.Where(t => t.IsActive).OrderBy(t => t.Name).ToListAsync();
        ViewBag.Customers = await _db.Customers.Where(c => c.IsActive).OrderBy(c => c.Name).Take(1000).ToListAsync();
        ViewBag.Sellers = await _db.Sellers.Where(s => s.IsActive).OrderBy(s => s.Name).ToListAsync();
        ViewBag.Products = await _db.ContractProducts.Where(p => p.IsActive).OrderBy(p => p.Name).ToListAsync();
        ViewBag.OwnerConfigured = _svc.OwnerInfo().Configured;
    }

    private static ContractTerms TermsOf(ContractCreateForm f) => new(f.ImplementationValue, f.Discount, f.Installments, UtcDate(f.FirstDue), f.MonthlyValue, UtcDate(f.MonthlyStart), f.MonthlyMonths, f.BillingType,
        UtcDate(f.GraceStart), UtcDate(f.GraceEnd), f.SpecialConditions?.Trim(), f.ServicesDescription?.Trim(), f.Establishments?.Trim(),
        f.ProductId, f.LinkedCnpjs?.Trim(), f.Params?.ToParams() ?? new ContractParams(), f.Service?.Trim());

    [RequirePermission(Perm.ContractsCreate)]
    public async Task<IActionResult> Edit(int id)
    {
        var c = await _db.Contracts.FindAsync(id);
        if (c == null) return NotFound();
        if (c.Status != ContractStatus.Rascunho || c.Kind != ContractService.KindService) { FlashFail("Só é possível editar rascunhos de contratos de serviço."); return RedirectToAction(nameof(Details), new { id }); }
        await Lookups();
        return View("Create", new ContractCreateForm
        {
            Id = c.Id, TemplateId = c.TemplateId ?? 0, CustomerId = c.CustomerId ?? 0, Title = c.Title, Service = c.ServiceName, ProductId = c.ProductId, Value = c.Value, Due = c.DueDate,
            ImplementationValue = c.ImplementationValue, Discount = c.DiscountValue, Installments = c.ImplementationInstallments, FirstDue = c.ImplementationFirstDue,
            MonthlyValue = c.MonthlyValue, MonthlyStart = c.MonthlyStart, MonthlyMonths = c.MonthlyMonths, BillingType = c.BillingType, SellerId = c.SellerId,
            SpecialConditions = c.SpecialConditions, ServicesDescription = c.ServicesDescription, Establishments = c.Establishments, LinkedCnpjs = c.LinkedCnpjs,
            GraceStart = c.GraceStart, GraceEnd = c.GraceEnd, Params = ParamsForm.From(ContractParams.FromJson(c.ParamsJson))
        });
    }

    [HttpPost, RequirePermission(Perm.ContractsCreate)]
    public async Task<IActionResult> Edit(ContractCreateForm f)
    {
        try
        {
            await _svc.UpdateDraftAsync(f.Id, TermsOf(f), f.Title, User.Identity?.Name);
            Flash("Rascunho atualizado. Revise o checklist antes de enviar.");
            return RedirectToAction(nameof(Details), new { id = f.Id });
        }
        catch (Exception ex) when (ex is KeyNotFoundException or ArgumentException or InvalidOperationException) { FlashFail(ex.Message); await Lookups(); return View("Create", f); }
    }

    [HttpPost, RequirePermission(Perm.ContractsCreate)]
    public async Task<IActionResult> Create(ContractCreateForm f)
    {
        try
        {
            var tpl = await _db.ContractTemplates.FindAsync(f.TemplateId);
            if (tpl != null && (ContractService.IsPartnershipTemplate(tpl) || (f.CustomerId == 0 && f.SellerId.HasValue)))
            {
                if (f.SellerId is null) throw new ArgumentException("Selecione o vendedor do contrato de parceria.");
                var pc = await _svc.CreatePartnershipAsync(f.TemplateId, f.SellerId.Value, f.Title);
                Flash("Contrato de parceria criado. Revise e envie para assinatura.");
                return RedirectToAction(nameof(Details), new { id = pc.Id });
            }
            var terms = TermsOf(f);
            var c = await _svc.CreateAsync(f.TemplateId, f.CustomerId, f.Title?.Trim(), f.Service?.Trim(), f.Value, UtcDate(f.Due), terms, f.SellerId);
            Flash("Contrato criado.");
            return RedirectToAction(nameof(Details), new { id = c.Id });
        }
        catch (Exception ex) when (ex is KeyNotFoundException or ArgumentException) { FlashFail(ex.Message); await Lookups(); return View(f); }
    }

    public async Task<IActionResult> Details(int id)
    {
        var c = await _db.Contracts.Include(x => x.Customer).Include(x => x.Parties).ThenInclude(p => p.Signature).Include(x => x.Events.OrderByDescending(e => e.At)).FirstOrDefaultAsync(x => x.Id == id);
        if (c == null) return NotFound();
        ViewBag.Svc = _svc;
        ViewBag.Sellers = await _db.Sellers.Where(s => s.IsActive).OrderBy(s => s.Name).ToListAsync();
        ViewBag.CurrentSellerName = c.SellerId.HasValue ? await _db.Sellers.Where(s => s.Id == c.SellerId).Select(s => s.Name).FirstOrDefaultAsync() : null;
        ViewBag.Charges = await _db.Charges.Where(x => x.ContractId == id).OrderBy(x => x.DueDate).ToListAsync();
        ViewBag.WaConfigured = _wa.IsConfigured;
        if (c.Status == ContractStatus.Rascunho) ViewBag.Report = await _svc.ValidateAsync(id);
        return View(c);
    }

    [HttpPost, RequirePermission(Perm.BillingCreate)]
    public async Task<IActionResult> GenerateCharges(int id)
    {
        try
        {
            var r = await _cb.GenerateAsync(id);
            if (r.Failed > 0) FlashWarn($"{r.Created} cobrança(s) criada(s); {r.Failed} falharam (veja a trilha de eventos).");
            else Flash(r.Created > 0 ? $"{r.Created} cobrança(s) criada(s)." : "Nenhuma cobrança nova a gerar.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException) { FlashFail(ex.Message); }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, RequirePermission(Perm.BillingCreate)]
    public async Task<IActionResult> EndBilling(int id)
    {
        try { var n = await _cb.EndBillingAsync(id); Flash($"Cobrança recorrente encerrada; {n} cobrança(s) futura(s) cancelada(s)."); }
        catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException) { FlashFail(ex.Message); }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, RequirePermission(Perm.ContractsCreate)]
    public async Task<IActionResult> AddParty(int id, string role, string name, string? doc, string? email, string? phone)
    {
        if (string.IsNullOrWhiteSpace(name)) FlashFail("Informe o nome da parte.");
        else
        {
            try { await _svc.AddPartyAsync(id, string.IsNullOrWhiteSpace(role) ? "TESTEMUNHA" : role.Trim().ToUpperInvariant(), name.Trim(), doc?.Trim(), email?.Trim(), phone?.Trim()); Flash("Parte adicionada."); }
            catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException) { FlashFail(ex.Message); }
        }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, RequirePermission(Perm.ContractsCreate)]
    public async Task<IActionResult> Send(int id, bool confirmWarnings = false)
    {
        try
        {
            var res = await _svc.SendForSignatureAsync(id, confirmWarnings);
            var ok = res.Count(r => r.Sent);
            if (ok == res.Count) Flash($"Contrato enviado: link de assinatura entregue por WhatsApp a {ok} signatário(s).");
            else FlashWarn("Contrato liberado para assinatura, mas nem todos os links foram enviados: " + string.Join("; ", res.Where(r => !r.Sent).Select(r => $"{r.Party} ({r.Message})")) + ". Use \"Reenviar link\".");
        }
        catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException) { FlashFail(ex.Message); }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, RequirePermission(Perm.ContractsCreate)]
    public async Task<IActionResult> Cancel(int id)
    {
        try { await _svc.CancelAsync(id); Flash("Contrato cancelado."); }
        catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException) { FlashFail(ex.Message); }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, RequirePermission(Perm.ContractsDelete)]
    public async Task<IActionResult> Delete(int id)
    {
        try { await _svc.DeleteAsync(id); Flash("Contrato excluído."); return RedirectToAction(nameof(Index)); }
        catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException or IntegrationException) { FlashFail(ex.Message); }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, RequirePermission(Perm.ContractsCreate)]
    public async Task<IActionResult> SendLink(int id, int partyId)
    {
        try
        {
            var r = await _svc.ResendLinkAsync(id, partyId);
            if (r.Sent) Flash("Link enviado por WhatsApp."); else FlashFail($"Não foi possível enviar: {r.Message}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException) { FlashFail(ex.Message); }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, RequirePermission(Perm.ContractsChangeSeller)]
    public async Task<IActionResult> ChangeSeller(int id, int? sellerId)
    {
        try
        {
            await _svc.ChangeSellerAsync(id, sellerId, User.Identity?.Name);
            Flash("Vendedor do contrato atualizado.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException) { FlashFail(ex.Message); }
        return RedirectToAction(nameof(Details), new { id });
    }

    public async Task<IActionResult> Pdf(int id)
    {
        var c = await _db.Contracts.FindAsync(id);
        if (c == null) return NotFound();
        return File(await _svc.GetPdfAsync(id), "application/pdf", $"contrato-{id}.pdf");
    }

    public async Task<IActionResult> OriginalPdf(int id)
    {
        var bytes = await _svc.GetOriginalPdfAsync(id);
        return bytes == null ? NotFound() : File(bytes, "application/pdf", $"contrato-{id}-original.pdf");
    }

    [HttpPost, RequirePermission(Perm.ContractsCreate)]
    public async Task<IActionResult> Revise(int id)
    {
        try
        {
            var r = await _svc.CreateRevisionAsync(id, null, User.Identity?.Name);
            Flash("Nova versão criada como rascunho. Revise e envie para assinatura; a versão anterior será substituída no envio.");
            return RedirectToAction(nameof(Details), new { id = r.Id });
        }
        catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException or ArgumentException) { FlashFail(ex.Message); return RedirectToAction(nameof(Details), new { id }); }
    }
}

public class TemplateForm
{
    public int Id { get; set; } public string Name { get; set; } = ""; public string Body { get; set; } = ""; public bool IsActive { get; set; } = true;
    public string? StyleKey { get; set; }
    public string? ChangeNote { get; set; }
    public ParamsForm? Params { get; set; }
}

[RequirePermission(Perm.ContractsTemplates)]
public class TemplatesController : AppController
{
    private readonly AppDbContext _db;
    private readonly AuditService _audit;
    private readonly ContractService _svc;
    public TemplatesController(AppDbContext db, AuditService audit, ContractService svc) { _db = db; _audit = audit; _svc = svc; }

    public async Task<IActionResult> Index() => View(await _db.ContractTemplates.OrderBy(t => t.Name).ToListAsync());

    private async Task EditorLookups(int id = 0)
    {
        ViewBag.Customers = await _db.Customers.Where(c => c.IsActive).OrderBy(c => c.Name).Take(500).ToListAsync();
        ViewBag.Versions = id == 0 ? new List<ContractTemplateVersion>() : await _db.ContractTemplateVersions.Where(v => v.TemplateId == id).OrderByDescending(v => v.Version).Take(50).ToListAsync();
        ViewBag.Variables = ContractVariables.All;
    }

    public async Task<IActionResult> Create() { await EditorLookups(); return View("Form", new TemplateForm()); }

    [HttpPost]
    public async Task<IActionResult> Create(TemplateForm f)
    {
        if (string.IsNullOrWhiteSpace(f.Name) || string.IsNullOrWhiteSpace(f.Body)) { FlashFail("Nome e texto são obrigatórios."); await EditorLookups(); return View("Form", f); }
        var t = new ContractTemplate { Name = f.Name.Trim(), Body = f.Body, IsActive = f.IsActive, Version = 1, StyleKey = VisualIdentityService.Normalize(f.StyleKey), ParamsJson = (f.Params?.ToParams() ?? new ContractParams()).ToJson() };
        _db.ContractTemplates.Add(t);
        await _db.SaveChangesAsync();
        _db.ContractTemplateVersions.Add(new ContractTemplateVersion { TemplateId = t.Id, Version = 1, Name = t.Name, Body = t.Body, StyleKey = t.StyleKey, ChangedBy = User.Identity?.Name, Note = "Versão inicial", ChangedAt = DateTime.UtcNow });
        await _db.SaveChangesAsync();
        await _audit.LogAsync("contracts", "template_create", "ContractTemplate", t.Id, newData: t.Name);
        Flash("Modelo criado.");
        return RedirectToAction(nameof(Edit), new { id = t.Id });
    }

    public async Task<IActionResult> Edit(int id)
    {
        var t = await _db.ContractTemplates.FindAsync(id);
        if (t == null) return NotFound();
        await EditorLookups(id);
        return View("Form", new TemplateForm { Id = t.Id, Name = t.Name, Body = t.Body, IsActive = t.IsActive, StyleKey = t.StyleKey, Params = ParamsForm.From(ContractParams.FromJson(t.ParamsJson)) });
    }

    [HttpPost]
    public async Task<IActionResult> Edit(int id, TemplateForm f)
    {
        var t = await _db.ContractTemplates.FindAsync(id);
        if (t == null) return NotFound();
        if (string.IsNullOrWhiteSpace(f.Name) || string.IsNullOrWhiteSpace(f.Body)) { FlashFail("Nome e texto são obrigatórios."); await EditorLookups(id); return View("Form", f); }
        var contentChanged = t.Body != f.Body || t.Name != f.Name.Trim() || t.StyleKey != VisualIdentityService.Normalize(f.StyleKey);
        t.Name = f.Name.Trim(); t.Body = f.Body; t.IsActive = f.IsActive; t.StyleKey = VisualIdentityService.Normalize(f.StyleKey);
        t.ParamsJson = (f.Params?.ToParams() ?? new ContractParams()).ToJson();
        if (contentChanged)
        {
            t.Version = (await _db.ContractTemplateVersions.Where(v => v.TemplateId == id).MaxAsync(v => (int?)v.Version) ?? t.Version) + 1;
            _db.ContractTemplateVersions.Add(new ContractTemplateVersion { TemplateId = id, Version = t.Version, Name = t.Name, Body = t.Body, StyleKey = t.StyleKey, ChangedBy = User.Identity?.Name, Note = f.ChangeNote?.Trim(), ChangedAt = DateTime.UtcNow });
        }
        await _db.SaveChangesAsync();
        await _audit.LogAsync("contracts", "template_update", "ContractTemplate", t.Id, newData: $"{t.Name} v{t.Version}");
        Flash(contentChanged ? $"Modelo salvo como versão {t.Version}. Contratos já criados não são alterados." : "Modelo salvo.");
        return RedirectToAction(nameof(Edit), new { id });
    }

    [HttpPost]
    public async Task<IActionResult> Duplicate(int id)
    {
        var t = await _db.ContractTemplates.FindAsync(id);
        if (t == null) return NotFound();
        var copy = new ContractTemplate { Name = (t.Name + " (cópia)").Length > 150 ? t.Name[..140] + " (cópia)" : t.Name + " (cópia)", Body = t.Body, IsActive = false, Version = 1, StyleKey = t.StyleKey };
        _db.ContractTemplates.Add(copy);
        await _db.SaveChangesAsync();
        _db.ContractTemplateVersions.Add(new ContractTemplateVersion { TemplateId = copy.Id, Version = 1, Name = copy.Name, Body = copy.Body, StyleKey = copy.StyleKey, ChangedBy = User.Identity?.Name, Note = $"Duplicado do modelo #{t.Id}", ChangedAt = DateTime.UtcNow });
        await _db.SaveChangesAsync();
        await _audit.LogAsync("contracts", "template_duplicate", "ContractTemplate", copy.Id, newData: $"origem #{t.Id}");
        Flash("Modelo duplicado (inativo). Revise e ative quando estiver pronto.");
        return RedirectToAction(nameof(Edit), new { id = copy.Id });
    }

    [HttpPost]
    public async Task<IActionResult> Restore(int id, int version)
    {
        var t = await _db.ContractTemplates.FindAsync(id);
        var v = await _db.ContractTemplateVersions.FirstOrDefaultAsync(x => x.TemplateId == id && x.Version == version);
        if (t == null || v == null) return NotFound();
        t.Name = v.Name; t.Body = v.Body; t.StyleKey = v.StyleKey;
        t.Version = (await _db.ContractTemplateVersions.Where(x => x.TemplateId == id).MaxAsync(x => x.Version)) + 1;
        _db.ContractTemplateVersions.Add(new ContractTemplateVersion { TemplateId = id, Version = t.Version, Name = t.Name, Body = t.Body, StyleKey = t.StyleKey, ChangedBy = User.Identity?.Name, Note = $"Restaurado da versão {version}", ChangedAt = DateTime.UtcNow });
        await _db.SaveChangesAsync();
        await _audit.LogAsync("contracts", "template_restore", "ContractTemplate", id, newData: $"v{version} -> v{t.Version}");
        Flash($"Versão {version} restaurada como versão {t.Version}.");
        return RedirectToAction(nameof(Edit), new { id });
    }

    public class PreviewRequest { public string Body { get; set; } = ""; public string? StyleKey { get; set; } public int? CustomerId { get; set; } public string Output { get; set; } = "html"; }

    /// <summary>Real-time placeholder validation (no data needed).</summary>
    [HttpPost]
    public IActionResult Validate([FromBody] PreviewRequest r)
    {
        var a = ContractTemplateEngine.Analyze(r.Body ?? "");
        return Json(new
        {
            unknown = a.Unknown,
            structure = a.Structure,
            required = a.MissingRequired.Select(m => new { m.Key, m.Label }),
            used = a.Used
        });
    }

    /// <summary>Preview with demonstration data (labelled) or a real customer. Uses the same engine and design as the signed document.</summary>
    [HttpPost]
    public async Task<IActionResult> Preview([FromBody] PreviewRequest r)
    {
        try
        {
            var res = await _svc.PreviewAsync(r.Body ?? "", r.StyleKey, r.CustomerId, null, r.Output == "pdf" ? "pdf" : "html");
            if (r.Output == "pdf" && res.Pdf != null) return File(res.Pdf, "application/pdf");
            return Json(new { html = res.Html, demo = res.Demo, ok = res.Resolution.Ok, problems = res.Resolution.Ok ? "" : res.Resolution.Describe() });
        }
        catch (KeyNotFoundException ex) { return NotFound(ex.Message); }
    }
}

public class ChargeForm
{
    public int CustomerId { get; set; }
    public int? ContractId { get; set; }
    public string? Service { get; set; }
    public decimal Amount { get; set; }
    public DateTime? Due { get; set; }
    public BillingType Type { get; set; } = BillingType.Pix;
    public string? Description { get; set; }
}

[RequirePermission(Perm.BillingView)]
public class ChargesController : AppController
{
    private readonly AppDbContext _db;
    private readonly BillingService _billing;
    private readonly WhatsAppService _wa;
    public ChargesController(AppDbContext db, BillingService billing, WhatsAppService wa) { _db = db; _billing = billing; _wa = wa; }

    public const int ListLimit = 300;

    public async Task<IActionResult> Index(ChargeStatus? status, string? q, DateTime? from, DateTime? to, BillingType? type, string? provider, string? kind, bool canceled = false)
    {
        var query = _db.Charges.Include(c => c.Customer).AsQueryable();
        if (status.HasValue) query = query.Where(c => c.Status == status);
        else if (!canceled) query = query.Where(c => c.Status != ChargeStatus.Cancelado);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            var digits = new string(term.Where(char.IsDigit).ToArray());
            var like = "%" + term + "%";
            query = int.TryParse(term, out var id) && digits.Length < 11
                ? query.Where(c => c.Id == id)
                : query.Where(c => (c.Customer != null && (EF.Functions.ILike(c.Customer.Name, like) || (digits.Length >= 3 && c.Customer.Document != null && (c.Customer.Document.Contains(digits) || EF.Functions.ILike(c.Customer.Document, like)))))
                                   || (c.ServiceName != null && EF.Functions.ILike(c.ServiceName, like)));
        }
        if (from.HasValue) { var f = DateTime.SpecifyKind(from.Value.Date, DateTimeKind.Utc); query = query.Where(c => c.DueDate >= f); }
        if (to.HasValue) { var t = DateTime.SpecifyKind(to.Value.Date.AddDays(1), DateTimeKind.Utc); query = query.Where(c => c.DueDate < t); }
        if (type.HasValue) query = query.Where(c => c.BillingType == type);
        if (!string.IsNullOrWhiteSpace(provider)) query = query.Where(c => c.Provider == provider);
        if (!string.IsNullOrWhiteSpace(kind)) query = query.Where(c => c.Kind == kind);

        ViewBag.Status = status; ViewBag.Q = q; ViewBag.From = from; ViewBag.To = to; ViewBag.Type = type; ViewBag.Provider = provider; ViewBag.Kind = kind; ViewBag.Canceled = canceled;
        ViewBag.Total = await query.CountAsync();
        ViewBag.TotalAmount = await query.SumAsync(c => (decimal?)c.Amount) ?? 0m;
        ViewBag.Providers = await _db.Charges.Select(c => c.Provider).Distinct().OrderBy(p => p).ToListAsync();
        ViewBag.Kinds = await _db.Charges.Select(c => c.Kind).Distinct().OrderBy(k => k).ToListAsync();
        return View(await query.OrderByDescending(c => c.Id).Take(ListLimit).ToListAsync());
    }

    [RequirePermission(Perm.BillingCreate)]
    public async Task<IActionResult> Create(int? customerId)
    {
        ViewBag.Customers = await _db.Customers.Where(c => c.IsActive).OrderBy(c => c.Name).Take(1000).ToListAsync();
        return View(new ChargeForm { CustomerId = customerId ?? 0, Due = DateTime.Today.AddDays(3) });
    }

    [HttpPost, RequirePermission(Perm.BillingCreate)]
    public async Task<IActionResult> Create(ChargeForm f, CancellationToken ct)
    {
        if (f.Amount <= 0 || f.Due == null || f.CustomerId == 0) { FlashFail("Informe cliente, valor positivo e vencimento."); return RedirectToAction(nameof(Create), new { customerId = f.CustomerId }); }
        try
        {
            var c = await _billing.CreateChargeAsync(f.CustomerId, f.ContractId, f.Service?.Trim(), f.Amount, UtcDate(f.Due)!.Value, f.Type, f.Description?.Trim(), ct);
            Flash("Cobrança criada.");
            return RedirectToAction(nameof(Details), new { id = c.Id });
        }
        catch (NotConfiguredException ex) { FlashWarn(ex.Message + " Veja Configurações."); }
        catch (IntegrationException ex) { FlashFail("Falha no provedor de cobrança: " + ex.Message); }
        catch (ArgumentException ex) { FlashFail(ex.Message); }
        catch (KeyNotFoundException ex) { FlashFail(ex.Message); }
        catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException or HttpRequestException)
        {
            FlashFail("Não foi possível criar a cobrança: " + (ex.InnerException?.Message ?? ex.Message).Truncate(300));
        }
        return RedirectToAction(nameof(Create), new { customerId = f.CustomerId });
    }

    public async Task<IActionResult> Details(int id)
    {
        var c = await _db.Charges.Include(x => x.Customer).FirstOrDefaultAsync(x => x.Id == id);
        return c == null ? NotFound() : View(c);
    }

    [HttpPost]
    public async Task<IActionResult> Refresh(int id, CancellationToken ct)
    {
        try { await _billing.RefreshAsync(id, ct); Flash("Cobrança atualizada."); }
        catch (NotConfiguredException ex) { FlashWarn(ex.Message); }
        catch (IntegrationException ex) { FlashFail("Falha no provedor de cobrança: " + ex.Message); }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, RequirePermission(Perm.BillingCancel)]
    public async Task<IActionResult> Cancel(int id, CancellationToken ct)
    {
        try { await _billing.CancelAsync(id); Flash("Cobrança cancelada."); }
        catch (NotConfiguredException ex) { FlashWarn(ex.Message); }
        catch (Exception ex) when (ex is IntegrationException or InvalidOperationException) { FlashFail("Não foi possível cancelar: " + ex.Message); }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, RequirePermission(Perm.BillingCancel)]
    public async Task<IActionResult> Bulk(List<int>? ids, string op, string? back, CancellationToken ct)
    {
        ids = (ids ?? new()).Distinct().ToList();
        if (ids.Count == 0) { FlashWarn("Selecione ao menos uma cobrança."); return BackToList(back); }
        if (op is not ("baixar" or "cancelar")) return BadRequest();
        int ok = 0; var errors = new List<string>();
        foreach (var id in ids)
        {
            try
            {
                if (op == "baixar") await _billing.SettleManualAsync(id, ct); else await _billing.CancelAsync(id, ct);
                ok++;
            }
            catch (Exception ex) when (ex is IntegrationException or InvalidOperationException or KeyNotFoundException or NotConfiguredException)
            {
                _db.ChangeTracker.Clear();
                errors.Add($"#{id}: {ex.Message.Truncate(150)}");
            }
        }
        var verb = op == "baixar" ? "baixada(s) como paga(s)" : "cancelada(s)";
        var msg = $"{ok} cobrança(s) {verb} no sistema e no banco." + (errors.Count > 0 ? $" {errors.Count} falharam: " + string.Join("; ", errors.Take(10)) + (errors.Count > 10 ? "…" : "") : "");
        if (errors.Count > 0) FlashWarn(msg); else Flash(msg);
        return BackToList(back);
    }

    private IActionResult BackToList(string? query) =>
        Redirect(Url.Action(nameof(Index))! + (query != null && query.StartsWith('?') && !query.Contains('#') ? query : ""));

    [HttpPost, RequirePermission(Perm.BillingCancel)]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        try { await _billing.DeleteChargeAsync(id, ct); Flash("Cobrança excluída."); return RedirectToAction(nameof(Index)); }
        catch (NotConfiguredException ex) { FlashWarn(ex.Message); }
        catch (Exception ex) when (ex is IntegrationException or InvalidOperationException or KeyNotFoundException) { FlashFail("Não foi possível excluir: " + ex.Message); }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, RequirePermission(Perm.WhatsAppSend)]
    public async Task<IActionResult> SendWhatsApp(int id)
    {
        try { await HttpContext.RequestServices.GetRequiredService<ChargeNoticeService>().SendManualAsync(id, ChargeNoticeService.WhatsApp); Flash("Cobrança enviada por WhatsApp."); }
        catch (NotConfiguredException) { FlashWarn("Evolution API não configurada."); }
        catch (Exception ex) when (ex is IntegrationException or InvalidOperationException) { FlashFail("Falha no envio: " + ex.Message); }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, RequirePermission(Perm.WhatsAppSend)]
    public async Task<IActionResult> SendEmail(int id)
    {
        try { await HttpContext.RequestServices.GetRequiredService<ChargeNoticeService>().SendManualAsync(id, ChargeNoticeService.Email); Flash("Cobrança enviada por e-mail."); }
        catch (NotConfiguredException) { FlashWarn("E-mail (SMTP) não configurado."); }
        catch (Exception ex) when (ex is IntegrationException or InvalidOperationException) { FlashFail("Falha no envio: " + ex.Message); }
        return RedirectToAction(nameof(Details), new { id });
    }
}



[RequirePermission(Perm.ContractsTemplates)]
public class ProductsController : AppController
{
    private readonly AppDbContext _db;
    private readonly AuditService _audit;
    public ProductsController(AppDbContext db, AuditService audit) { _db = db; _audit = audit; }

    public async Task<IActionResult> Index() => View(await _db.ContractProducts.OrderBy(p => p.Name).ToListAsync());

    [HttpPost]
    public async Task<IActionResult> Save(int id, string name, string? description, bool isActive = false)
    {
        if (string.IsNullOrWhiteSpace(name)) { FlashFail("Informe o nome do produto."); return RedirectToAction(nameof(Index)); }
        var p = id == 0 ? new ContractProduct() : await _db.ContractProducts.FindAsync(id);
        if (p == null) return NotFound();
        p.Name = name.Trim(); p.Description = description?.Trim(); p.IsActive = id == 0 || isActive;
        if (id == 0) _db.ContractProducts.Add(p);
        await _db.SaveChangesAsync();
        await _audit.LogAsync("contracts", "product_save", "ContractProduct", p.Id, newData: p.Name);
        Flash("Produto salvo. Contratos já criados não são alterados.");
        return RedirectToAction(nameof(Index));
    }
}
