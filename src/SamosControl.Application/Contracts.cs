using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using SamosControl.Domain;
using SamosControl.Infrastructure;
using SamosControl.Integrations;

namespace SamosControl.Application;

public record SignRequest(string Name, string? Document, string? Email, string? Phone, bool AcceptedTerms, string? Otp = null);
public record SignResult(bool Success, string? Error, bool ContractCompleted);
public record ContractTerms(decimal ImplementationValue, decimal Discount, int Installments, DateTime? FirstDue,
    decimal MonthlyValue, DateTime? MonthlyStart, int? MonthlyMonths, BillingType BillingType,
    DateTime? GraceStart = null, DateTime? GraceEnd = null, string? SpecialConditions = null, string? ServicesDescription = null, string? Establishments = null,
    int? ProductId = null, string? LinkedCnpjs = null, ContractParams? Params = null, string? ProductName = null);
public record LinkSendResult(string Party, bool Sent, string Message);

public static class DocumentUtil
{
    public static string Digits(string? s) => new((s ?? "").Where(char.IsDigit).ToArray());

    public static bool IsValid(string? doc)
    {
        var d = Digits(doc);
        return d.Length switch { 11 => ValidCpf(d), 14 => ValidCnpj(d), _ => false };
    }

    private static bool ValidCpf(string d)
    {
        if (d.Distinct().Count() == 1) return false;
        for (var t = 9; t < 11; t++)
        {
            var sum = 0;
            for (var i = 0; i < t; i++) sum += (d[i] - '0') * (t + 1 - i);
            var dv = sum * 10 % 11 % 10;
            if (dv != d[t] - '0') return false;
        }
        return true;
    }

    private static bool ValidCnpj(string d)
    {
        if (d.Distinct().Count() == 1) return false;
        int[] w1 = { 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2 }, w2 = { 6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2 };
        int Dv(int[] w) { var s = 0; for (var i = 0; i < w.Length; i++) s += (d[i] - '0') * w[i]; var r = s % 11; return r < 2 ? 0 : 11 - r; }
        return Dv(w1) == d[12] - '0' && Dv(w2) == d[13] - '0';
    }

    /// <summary>Masks a CPF/CNPJ for public display (LGPD data minimisation).</summary>
    public static string Mask(string? doc)
    {
        var d = Digits(doc);
        return d.Length == 11 ? $"***.{d[3..6]}.{d[6..9]}-**" : d.Length == 14 ? $"**.{d[2..5]}.{d[5..8]}/****-**" : "—";
    }
}

public class ContractService
{
    public const string TermsText =
        "Li e concordo com o conteúdo integral deste contrato e aceito que a assinatura eletrônica aqui realizada seja admitida como válida e " +
        "suficiente para comprovar minha autoria e a integridade do documento, nos termos do art. 10, §2º, da MP nº 2.200-2/2001 e da Lei nº 14.063/2020. " +
        "Declaro que sou a pessoa identificada, que os dados informados são verdadeiros e que autorizo o tratamento dos dados desta sessão (IP, data e hora, " +
        "dispositivo/navegador, telefone e documentos informados) como trilha de auditoria, com a finalidade de execução e comprovação deste contrato (Lei nº 13.709/2018 - LGPD).";

    public static readonly string[] Placeholders =
    {
        "CLIENTE_NOME", "CLIENTE_CPF_CNPJ", "CLIENTE_ENDERECO", "CLIENTE_EMAIL", "EMPRESA_NOME", "EMPRESA_CNPJ", "EMPRESA_ENDERECO",
        "REPRESENTANTE_NOME", "REPRESENTANTE_CPF", "REPRESENTANTE_CARGO",
        "SERVICO", "VALOR", "VENCIMENTO", "DATA_CONTRATO",
        "VALOR_IMPLANTACAO", "DESCONTO", "VALOR_IMPLANTACAO_LIQUIDO", "PARCELAS_IMPLANTACAO", "VALOR_PARCELA_IMPLANTACAO", "PRIMEIRO_VENCIMENTO_IMPLANTACAO",
        "VALOR_MENSALIDADE", "INICIO_MENSALIDADE", "DIA_VENCIMENTO", "PRAZO_MESES", "FORMA_PAGAMENTO", "CONDICOES_FINANCEIRAS", "CODIGO_VERIFICACAO",
        "VENDEDOR_NOME", "VENDEDOR_CPF_CNPJ", "VENDEDOR_EMAIL", "VENDEDOR_ENDERECO", "VENDEDOR_PIX", "COMISSAO_IMPLANTACAO", "COMISSAO_MENSALIDADE", "COMISSAO_PRAZO"
    };

    public const string RoleClient = "CONTRATANTE", RoleCompany = "CONTRATADA", RoleSeller = "PARCEIRO COMERCIAL", RoleCompanyPartnership = "EMPRESA";
    public const string KindService = "SERVICO", KindPartnership = "PARCERIA";

    private static readonly CultureInfo Br = new("pt-BR");
    private const string Brand = "#1f3a68";

    private readonly AppDbContext _db;
    private readonly SettingsService _settings;
    private readonly FileStorage _storage;
    private readonly AuditService _audit;
    private readonly NotificationService _notify;
    private readonly IConfiguration _cfg;
    private readonly WhatsAppService _wa;
    private readonly ContractBillingService _billing;
    private readonly VisualIdentityService _visual;

    static ContractService() { QuestPDF.Settings.License = LicenseType.Community; }

    public ContractService(AppDbContext db, SettingsService settings, FileStorage storage, AuditService audit, NotificationService notify, IConfiguration cfg,
        WhatsAppService wa, ContractBillingService billing, VisualIdentityService visual, ImplementationService? implementations = null)
    { _db = db; _settings = settings; _storage = storage; _audit = audit; _notify = notify; _cfg = cfg; _wa = wa; _billing = billing; _visual = visual; _impl = implementations; }
    private readonly ImplementationService? _impl;

    public static string Sha256(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
    public static string Sha256(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();

    /// <summary>Hash covers the rendered text AND the commercial terms, so neither can change after sending.</summary>
    public static string ComputeHash(Contract c)
    {
        if (c.VerificationCode is null) return Sha256(c.RenderedText); // contracts created before the financial terms existed
        var inv = CultureInfo.InvariantCulture;
        var terms = string.Join("|", c.ImplementationValue.ToString(inv), c.DiscountValue.ToString(inv), c.ImplementationInstallments,
            c.ImplementationFirstDue?.ToString("yyyy-MM-dd"), c.MonthlyValue.ToString(inv), c.MonthlyStart?.ToString("yyyy-MM-dd"), c.MonthlyMonths, c.BillingType, c.VerificationCode);
        return Sha256(c.RenderedText + "\n#TERMS#" + terms);
    }

    public static string Render(string template, IDictionary<string, string> values) =>
        Regex.Replace(template, @"\{\{\s*([A-Za-z_]+)\s*\}\}", m =>
            values.TryGetValue(m.Groups[1].Value.ToUpperInvariant(), out var v) ? v : m.Value);

    public static string Money(decimal v) =>
        "R$ " + v.ToString("N2", CultureInfo.InvariantCulture).Replace(",", "X").Replace(".", ",").Replace("X", ".");

    private static decimal? Dec(string? s) => decimal.TryParse((s ?? "").Trim().Replace("%", "").Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : null;
    private static int? Int(string? s) => int.TryParse((s ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    /// <summary>The raw facts of a contract (customer, company, terms, default clauses, seller). Single input of the template engine.</summary>
    public ContractData BuildData(Customer? c, Contract k, Seller? seller, DateTime? asOf = null, ContractParams? templateParams = null)
    {
        var owner = OwnerInfo();
        string? Opt(string key) => _settings.Get(key) is { Length: > 0 } v && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;
        var pr = ContractParameters.Resolve(ContractParameters.Global(_settings.Get), templateParams, ContractParams.FromJson(k.ParamsJson));
        return new ContractData
        {
            ContractId = k.Id, Title = k.Title, ContractDate = asOf ?? AppTime.Now.Date, CreatedDate = AppTime.ToLocal(k.CreatedAt).Date,
            VerificationCode = k.VerificationCode, TemplateVersion = k.TemplateVersion,
            CustomerName = c?.Name, CustomerDocument = c?.Document,
            CustomerAddress = string.Join(", ", new[] { c?.Address, c?.City, c?.State }.Where(x => !string.IsNullOrWhiteSpace(x))) is { Length: > 0 } ad ? ad : null,
            CustomerEmail = c?.Email, CustomerPhone = c?.WhatsApp ?? c?.Phone,
            CustomerRepresentative = c?.LegalRepresentative, CustomerRepresentativeDocument = c?.LegalRepresentativeDocument, CustomerRepresentativeRole = c?.LegalRepresentativeRole,
            LinkedCnpjs = k.LinkedCnpjs, ProductId = k.ProductId,
            CompanyName = Opt(SettingKeys.CompanyName) ?? "Samos", CompanyDocument = Opt(SettingKeys.CompanyDocument), CompanyAddress = Opt(SettingKeys.CompanyAddress),
            CompanyEmail = Opt(SettingKeys.OwnerEmail), CompanyPhone = owner.Phone,
            CompanyRepresentative = owner.Name, CompanyRepresentativeDocument = owner.Document, CompanyRepresentativeTitle = Opt(SettingKeys.OwnerTitle) ?? "representante legal",
            ProductName = k.ServiceName, ServicesDescription = k.ServicesDescription, Establishments = k.Establishments, SpecialConditions = k.SpecialConditions,
            Value = k.Value, DueDate = k.DueDate,
            ImplementationValue = k.ImplementationValue, Discount = k.DiscountValue, Installments = Math.Max(1, k.ImplementationInstallments), ImplementationFirstDue = k.ImplementationFirstDue,
            MonthlyValue = k.MonthlyValue, MonthlyStart = k.MonthlyStart, MonthlyMonths = k.MonthlyMonths, BillingType = k.BillingType,
            GraceStart = k.GraceStart, GraceEnd = k.GraceEnd,
            Params = pr, LatePenaltyPercent = pr.LatePenalty, InterestPercent = pr.Interest, AdjustmentMinPercent = pr.AdjustMin, AdjustmentIndex = pr.AdjustIndex,
            AdjustmentMonths = pr.AdjustMonths, NoticeDays = pr.NoticeDays, Forum = pr.Forum, SuspensionDays = pr.SuspensionDays, TerminationDays = pr.TerminationDays,
            SellerName = seller?.Name, SellerDocument = seller?.Document, SellerEmail = seller?.Email, SellerAddress = seller?.Address,
            SellerPix = string.IsNullOrWhiteSpace(seller?.PixKey) ? null : $"{seller!.PixKey} ({seller.PixKeyType ?? "chave Pix"})",
            SellerImplementationPercent = seller?.ImplementationPercent, SellerMonthlyPercent = seller?.MonthlyPercent, SellerCommissionMonths = seller?.MonthlyCommissionMonths
        };
    }

    /// <summary>Resolves the template of a contract with the current data and the current visual identity. Nothing is persisted.</summary>
    private async Task<(ContractSnapshot Snapshot, TemplateResolution Resolution)> BuildSnapshotAsync(Contract c, DateTime? asOf = null)
    {
        var customer = c.Customer ?? (c.CustomerId.HasValue ? await _db.Customers.FindAsync(c.CustomerId.Value) : null);
        var seller = c.SellerId.HasValue ? await _db.Sellers.FindAsync(c.SellerId.Value) : null;
        var data = BuildData(customer, c, seller, asOf, await TemplateParamsAsync(c.TemplateId));
        var res = ResolveBody(c.SourceBody ?? c.RenderedText, data);
        var design = await _visual.ResolveCurrentAsync(c.StyleKey);
        return (MakeSnapshot(c, data, res.Text, design), res);
    }

    private static TemplateResolution ResolveBody(string body, ContractData d) => ContractTemplateEngine.Resolve(ContractValues.ComposeBody(body, d), ContractValues.Build(d));

    private async Task<ContractParams?> TemplateParamsAsync(int? templateId) =>
        templateId.HasValue && await _db.ContractTemplates.FindAsync(templateId.Value) is { } t ? ContractParams.FromJson(t.ParamsJson) : null;

    private static ContractSnapshot MakeSnapshot(Contract c, ContractData data, string text, DocDesign design) => new()
    {
        ContractId = c.Id, Revision = c.Revision, Kind = c.Kind, Title = c.Title, VerificationCode = c.VerificationCode ?? "", TemplateId = c.TemplateId,
        TemplateVersion = c.TemplateVersion, StyleKey = design.StyleKey, Text = text, Data = data, Design = design,
        Parties = c.Parties.OrderBy(p => p.Id).Select(p => new SnapshotParty { Role = p.Role, Name = p.Name, Document = p.Document, Email = p.Email, Phone = p.Phone, IsCompany = IsCompanyParty(p) }).ToList()
    };

    /// <summary>Same resolver as the PDF; fills only the volatile values (status, hash, signatures) from mutable metadata.</summary>
    public static string DisplayText(Contract c, ContractSnapshot? snap = null)
    {
        var text = (snap ?? ContractSnapshot.FromJson(c.SnapshotJson))?.Text ?? c.RenderedText;
        if (!ContractTemplateEngine.HasVolatile(text)) return text;
        string Sig(ContractParty? p) => p == null ? "Não aplicável" : p.Signature is { } s ? $"Assinado em {AppTime.ToLocal(s.SignedAt):dd/MM/yyyy HH:mm}" : "Pendente";
        var vals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["contrato_status"] = c.Status switch { ContractStatus.Assinado => "Assinado", ContractStatus.AguardandoAssinatura => "Aguardando assinatura", ContractStatus.Cancelado => "Cancelado", ContractStatus.Substituido => "Substituído", _ => "Rascunho" },
            ["contrato_hash"] = c.DocumentHash ?? "gerado ao enviar para assinatura",
            ["contratante_assinatura_status"] = Sig(c.Parties.OrderBy(p => p.Id).FirstOrDefault(p => !IsCompanyParty(p))),
            ["contratada_assinatura_status"] = Sig(c.Parties.OrderBy(p => p.Id).FirstOrDefault(IsCompanyParty)),
            ["contrato_cancelamento"] = c.CancelledAt.HasValue ? ContractFormat.Date(AppTime.ToLocal(c.CancelledAt.Value)) : "—",
            ["vigencia_inicio"] = c.SignedAt.HasValue ? ContractFormat.Date(AppTime.ToLocal(c.SignedAt.Value)) : "data da última assinatura"
        };
        return ContractTemplateEngine.ResolveVolatile(text, vals);
    }

    /// <summary>True when the protected content is exactly what was hashed when the contract was sent.</summary>
    public static bool HashMatches(Contract c)
    {
        if (c.SnapshotJson == null) return ComputeHash(c) == c.DocumentHash;
        if (Sha256(c.SnapshotJson) != c.DocumentHash) return false;
        return ContractSnapshot.FromJson(c.SnapshotJson) is { } s && s.Text == c.RenderedText;
    }

    private async Task<PdfContext> MakeContextAsync(Contract c, ContractSnapshot snap, bool evidence, string? banner)
    {
        var assets = new Dictionary<string, byte[]>();
        foreach (var a in new[] { snap.Design.Logo, snap.Design.WatermarkAsset })
            if (a != null && !assets.ContainsKey(a.Path) && await _visual.ReadAssetAsync(a) is { } bytes) assets[a.Path] = bytes;
        var url = VerifyUrl(c.VerificationCode);
        return new PdfContext
        {
            Contract = c, Snapshot = snap, Assets = assets, IncludeEvidence = evidence, Banner = banner, DocumentHash = c.DocumentHash ?? "",
            VerifyUrl = Uri.TryCreate(url, UriKind.Absolute, out _) ? url : "", BodyText = DisplayText(c, snap)
        };
    }

    /// <summary>PDF built from the frozen snapshot (or, for drafts and legacy contracts, from the live data).</summary>
    private async Task<byte[]> BuildPdfAsync(Contract c, bool includeEvidence)
    {
        var snap = ContractSnapshot.FromJson(c.SnapshotJson);
        if (snap == null)
        {
            snap = (await BuildSnapshotAsync(c)).Snapshot;
            // legacy contracts that were already sent keep the plain institutional look, whatever the current identity is
            if (c.Status != ContractStatus.Rascunho) snap.Design = VisualIdentityService.Resolve(new VisualSettings(), DocumentStyles.Institucional);
            if (c.Status != ContractStatus.Rascunho) snap.Text = c.RenderedText;
        }
        return ContractPdf.Build(await MakeContextAsync(c, snap, includeEvidence, null));
    }

    public record PreviewResult(TemplateResolution Resolution, string Html, byte[]? Pdf, IList<byte[]>? Images, bool Demo);

    /// <summary>Preview for the template editor / identity page. Demo data is labelled as such; a real customer uses real registry data.</summary>
    public async Task<PreviewResult> PreviewAsync(string body, string? styleKey, int? customerId, VisualSettings? visual = null, string output = "html")
    {
        var customer = customerId.HasValue ? await _db.Customers.FindAsync(customerId.Value) ?? throw new KeyNotFoundException("Cliente não encontrado.") : null;
        var demo = customer == null;
        var k = new Contract
        {
            Id = 0, Title = demo ? "Contrato de demonstração" : "Pré-visualização do contrato", Status = ContractStatus.Rascunho, VerificationCode = "0000-0000-0000", Kind = KindService,
            ServiceName = demo ? "Samos Sistemas (demonstração)" : "Produto de exemplo", ServicesDescription = "Licença de uso, implantação, treinamento e suporte técnico (texto de demonstração).",
            Establishments = demo ? "Matriz e 1 filial (demonstração)" : null, ImplementationValue = 2000, DiscountValue = 500, ImplementationInstallments = 1,
            ImplementationFirstDue = AppTime.Now.Date.AddDays(10), MonthlyValue = 500, MonthlyStart = AppTime.Now.Date.AddMonths(1), BillingType = BillingType.Pix, TemplateVersion = 1, StyleKey = styleKey
        };
        var data = BuildData(customer, k, null);
        if (demo)
        {
            data.CustomerName = "CLIENTE DEMONSTRAÇÃO LTDA"; data.CustomerDocument = "11222333000181"; data.CustomerAddress = "Rua Exemplo, 100, Centro, Cidade, UF";
            data.CustomerEmail = "contato@demonstracao.example"; data.CustomerPhone = "11999990000"; data.CustomerRepresentative = "Fulano de Tal"; data.CustomerRepresentativeDocument = "52998224725";
            data.SpecialConditions = "Isenção parcial da implantação (demonstração).";
        }
        data.SellerName ??= demo ? "Vendedor Demonstração" : null;
        var res = ResolveBody(body, data);
        var design = visual != null ? VisualIdentityService.Resolve(VisualIdentityService.Clamp(visual), VisualIdentityService.Normalize(styleKey) ?? await _visual.DefaultStyleAsync()) : await _visual.ResolveCurrentAsync(styleKey);
        var snap = MakeSnapshot(k, data, res.Text, design);
        snap.Parties = new() { new() { Role = RoleClient, Name = data.CustomerName ?? "", Document = data.CustomerDocument }, new() { Role = RoleCompany, Name = data.CompanyRepresentative ?? "", IsCompany = true } };
        k.Parties = new() { new() { Id = 1, Role = RoleClient, Name = data.CustomerName ?? "", Document = data.CustomerDocument }, new() { Id = 2, Role = RoleCompany, Name = data.CompanyRepresentative ?? "", Document = data.CompanyRepresentativeDocument } };
        var html = ContractMarkdown.ToHtml(DisplayText(k, snap));
        if (output == "html") return new(res, html, null, null, demo);
        var ctx = await MakeContextAsync(k, snap, false, demo ? "DEMONSTRAÇÃO" : "PRÉ-VISUALIZAÇÃO");
        return output == "images" ? new(res, html, null, ContractPdf.RenderImages(ctx), demo) : new(res, html, ContractPdf.Build(ctx), null, demo);
    }

    /// <summary>Validates and copies the negotiated terms (and product/scope/overrides) onto a contract.</summary>
    private async Task ApplyTermsAsync(Contract contract, ContractTerms terms)
    {
        ValidateTerms(terms);
        contract.ImplementationValue = terms.ImplementationValue; contract.DiscountValue = terms.Discount;
        contract.ImplementationInstallments = Math.Max(1, terms.Installments); contract.ImplementationFirstDue = terms.FirstDue;
        contract.MonthlyValue = terms.MonthlyValue; contract.MonthlyStart = terms.MonthlyStart; contract.MonthlyMonths = terms.MonthlyMonths;
        contract.BillingType = terms.BillingType;
        contract.GraceStart = terms.GraceStart; contract.GraceEnd = terms.GraceEnd;
        string? N(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        contract.SpecialConditions = N(terms.SpecialConditions);
        contract.Establishments = N(terms.Establishments);
        contract.LinkedCnpjs = N(terms.LinkedCnpjs);
        contract.ServicesDescription = N(terms.ServicesDescription);
        if (terms.ProductId.HasValue)
        {
            var p = await _db.ContractProducts.FindAsync(terms.ProductId.Value) ?? throw new ArgumentException("Produto não encontrado no catálogo.");
            contract.ProductId = p.Id;
            contract.ServiceName = N(terms.ProductName) ?? p.Name;
            contract.ServicesDescription ??= N(p.Description);
        }
        else
        {
            contract.ProductId = null;
            if (N(terms.ProductName) is { } pn) contract.ServiceName = pn;
        }
        if (terms.Params != null) contract.ParamsJson = terms.Params.ToJson();
    }

    /// <summary>Edits a draft in place (never a contract already sent). Dates and values are only changed by what the user submits.</summary>
    public async Task UpdateDraftAsync(int id, ContractTerms terms, string? title, string? userName = null)
    {
        var c = await _db.Contracts.Include(x => x.Parties).FirstOrDefaultAsync(x => x.Id == id) ?? throw new KeyNotFoundException();
        if (c.Status != ContractStatus.Rascunho) throw new InvalidOperationException("Só é possível editar contratos em rascunho. Para contratos enviados, crie uma revisão.");
        if (c.Kind != KindService) throw new InvalidOperationException("Edição disponível apenas para contratos de serviço.");
        var before = $"impl={c.ImplementationValue}; desc={c.DiscountValue}; mens={c.MonthlyValue}; 1ºvenc={c.MonthlyStart:yyyy-MM-dd}; carência={c.GraceStart:yyyy-MM-dd}..{c.GraceEnd:yyyy-MM-dd}";
        await ApplyTermsAsync(c, terms);
        if (!string.IsNullOrWhiteSpace(title)) c.Title = title.Trim();
        c.Value = BillingPlan.NetImplementation(c) + (terms.MonthlyMonths.HasValue ? terms.MonthlyValue * terms.MonthlyMonths.Value : 0);
        var customer = c.CustomerId.HasValue ? await _db.Customers.FindAsync(c.CustomerId.Value) : null;
        var seller = c.SellerId.HasValue ? await _db.Sellers.FindAsync(c.SellerId.Value) : null;
        c.RenderedText = ResolveBody(c.SourceBody ?? c.RenderedText, BuildData(customer, c, seller, null, await TemplateParamsAsync(c.TemplateId))).Text;
        _db.ContractEvents.Add(new ContractEvent { ContractId = id, Type = "RASCUNHO_EDITADO", Details = "Condições do rascunho alteradas pelo administrador." });
        await _db.SaveChangesAsync();
        await _audit.LogAsync("contracts", "update_draft", "Contract", id, oldData: before, newData: $"impl={c.ImplementationValue}; desc={c.DiscountValue}; mens={c.MonthlyValue}; 1ºvenc={c.MonthlyStart:yyyy-MM-dd}; carência={c.GraceStart:yyyy-MM-dd}..{c.GraceEnd:yyyy-MM-dd}", userName: userName);
    }

    public static void ValidateTerms(ContractTerms t)
    {
        if (t.ImplementationValue < 0 || t.MonthlyValue < 0 || t.Discount < 0) throw new ArgumentException("Valores não podem ser negativos.");
        if (t.Discount > t.ImplementationValue) throw new ArgumentException("O desconto não pode ser maior que o valor da implantação.");
        if (t.ImplementationValue - t.Discount > 0)
        {
            if (t.Installments is < 1 or > 24) throw new ArgumentException("Parcelas da implantação: de 1 a 24.");
            if (t.FirstDue is null) throw new ArgumentException("Informe o primeiro vencimento da implantação.");
        }
        if (t.MonthlyValue > 0 && t.MonthlyStart is null) throw new ArgumentException("Informe o primeiro vencimento da mensalidade.");
        if (t.MonthlyMonths is < 1 or > 120) throw new ArgumentException("Prazo da mensalidade: de 1 a 120 meses (ou vazio para indeterminado).");
        if (t.GraceEnd.HasValue)
        {
            if (t.GraceStart.HasValue && t.GraceStart > t.GraceEnd) throw new ArgumentException("Carência: o início não pode ser posterior ao fim.");
            if (t.ImplementationValue - t.Discount > 0 && t.FirstDue.HasValue && t.FirstDue.Value.Date <= t.GraceEnd.Value.Date)
                throw new ArgumentException("O primeiro vencimento da implantação deve ser posterior ao fim da carência financeira.");
            if (t.MonthlyValue > 0 && t.MonthlyStart.HasValue && t.MonthlyStart.Value.Date <= t.GraceEnd.Value.Date)
                throw new ArgumentException("O primeiro vencimento da mensalidade deve ser posterior ao fim da carência financeira.");
        }
        if (t.SpecialConditions is { Length: > 4000 }) throw new ArgumentException("Condições especiais: máximo de 4.000 caracteres.");
    }

    public record OwnerData(string Name, string? Document, string? Phone, string? Email, bool Configured);

    /// <summary>The company representative who co-signs every contract. Phone falls back to the first monitoring alert number.</summary>
    public OwnerData OwnerInfo()
    {
        var name = _settings.Get(SettingKeys.OwnerName)?.Trim();
        var phone = _settings.Get(SettingKeys.OwnerPhone)?.Trim();
        if (string.IsNullOrWhiteSpace(phone))
            phone = (_settings.Get(SettingKeys.AlertNumbers) ?? "").Split(',', ';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        var configured = !string.IsNullOrWhiteSpace(name);
        return new(configured ? name! : _settings.Get(SettingKeys.CompanyName) ?? "Samos", _settings.Get(SettingKeys.OwnerDocument) ?? _settings.Get(SettingKeys.CompanyDocument), phone, _settings.Get(SettingKeys.OwnerEmail), configured);
    }

    public static bool IsCompanyParty(ContractParty p) => p.Role is RoleCompany or RoleCompanyPartnership;

    /// <summary>Adds the company representative as a signer (idempotent). Skipped when no representative was configured in Settings.</summary>
    public bool EnsureOwnerParty(Contract c)
    {
        if (c.Parties.Any(IsCompanyParty)) return true;
        var o = OwnerInfo();
        if (!o.Configured) return false;
        c.Parties.Add(new ContractParty
        {
            Role = c.Kind == KindPartnership ? RoleCompanyPartnership : RoleCompany, Name = o.Name, Document = o.Document, Email = o.Email, Phone = o.Phone, Token = NewToken()
        });
        return true;
    }

    public async Task<Contract> CreateAsync(int templateId, int customerId, string? title, string? service, decimal value, DateTime? due, ContractTerms? terms = null, int? sellerId = null)
    {
        var t = await _db.ContractTemplates.FindAsync(templateId) ?? throw new KeyNotFoundException("Modelo não encontrado.");
        var c = await _db.Customers.FindAsync(customerId) ?? throw new KeyNotFoundException("Cliente não encontrado.");
        sellerId ??= c.SellerId;
        var seller = sellerId.HasValue ? await _db.Sellers.FindAsync(sellerId.Value) ?? throw new KeyNotFoundException("Vendedor não encontrado.") : null;
        var contract = new Contract
        {
            Title = string.IsNullOrWhiteSpace(title) ? $"{t.Name} - {c.Name}" : title.Trim(), TemplateId = t.Id, CustomerId = c.Id,
            ServiceName = service, Value = value, DueDate = due, VerificationCode = NewVerificationCode(), Kind = KindService,
            SellerId = seller?.Id, ImplementationCommissionPercent = seller?.ImplementationPercent ?? 0, MonthlyCommissionPercent = seller?.MonthlyPercent ?? 0,
            SourceBody = t.Body, TemplateVersion = t.Version, StyleKey = t.StyleKey
        };
        if (seller != null && c.SellerId is null) c.SellerId = seller.Id; // the client joins the seller's carteira
        if (terms != null)
        {
            await ApplyTermsAsync(contract, terms);
            if (value <= 0) contract.Value = BillingPlan.NetImplementation(contract) + (terms.MonthlyMonths.HasValue ? terms.MonthlyValue * terms.MonthlyMonths.Value : 0);
        }
        contract.RenderedText = ResolveBody(t.Body, BuildData(c, contract, seller, null, ContractParams.FromJson(t.ParamsJson))).Text;
        contract.Parties.Add(new ContractParty
        {
            Role = RoleClient, Name = c.Name, Document = c.Document, Email = c.Email, Phone = c.WhatsApp ?? c.Phone, Token = NewToken()
        });
        var ownerOk = EnsureOwnerParty(contract);
        contract.Events.Add(new ContractEvent { Type = "CRIADO", Details = ownerOk ? null : "Representante da empresa não configurado: o contrato não terá a assinatura da CONTRATADA." });
        _db.Contracts.Add(contract);
        await _db.SaveChangesAsync();
        // the contract number only exists now: resolve again so {contrato_id} is filled
        contract.RenderedText = ResolveBody(t.Body, BuildData(c, contract, seller, null, ContractParams.FromJson(t.ParamsJson))).Text;
        await _db.SaveChangesAsync();
        await _audit.LogAsync("contracts", "create", "Contract", contract.Id, newData: contract.Title);
        return contract;
    }

    /// <summary>Partnership contract between the company and a seller (commission terms). It generates no charges.</summary>
    public static bool IsPartnershipTemplate(ContractTemplate t) =>
        t.Name == DbInitializer.PartnershipTemplateName ||
        (Regex.IsMatch(t.Body, @"\{\{?\s*VENDEDOR_", RegexOptions.IgnoreCase) && !Regex.IsMatch(t.Body, @"\{\{?\s*(CLIENTE_|CONTRATANTE_)", RegexOptions.IgnoreCase));

    public async Task<Contract> CreatePartnershipAsync(int templateId, int sellerId, string? title = null)
    {
        var t = await _db.ContractTemplates.FindAsync(templateId) ?? throw new KeyNotFoundException("Modelo não encontrado.");
        var s = await _db.Sellers.FindAsync(sellerId) ?? throw new KeyNotFoundException("Vendedor não encontrado.");
        if (string.IsNullOrWhiteSpace(s.Document) || !DocumentUtil.IsValid(s.Document)) throw new ArgumentException("Informe um CPF/CNPJ válido para o vendedor antes de gerar o contrato.");
        if (string.IsNullOrWhiteSpace(s.Phone)) throw new ArgumentException("Informe o WhatsApp do vendedor para enviar o link de assinatura.");
        var contract = new Contract
        {
            Title = string.IsNullOrWhiteSpace(title) ? $"Parceria comercial - {s.Name}" : title.Trim(), TemplateId = t.Id, ServiceName = "Parceria comercial (vendas)", VerificationCode = NewVerificationCode(), Kind = KindPartnership,
            SellerId = s.Id, ImplementationCommissionPercent = s.ImplementationPercent, MonthlyCommissionPercent = s.MonthlyPercent, BillingClosed = true,
            SourceBody = t.Body, TemplateVersion = t.Version, StyleKey = t.StyleKey
        };
        contract.RenderedText = ContractTemplateEngine.Resolve(t.Body, ContractValues.Build(BuildData(null, contract, s))).Text;
        contract.Parties.Add(new ContractParty { Role = RoleSeller, Name = s.Name, Document = s.Document, Email = s.Email, Phone = s.Phone, Token = NewToken() });
        var ownerOk = EnsureOwnerParty(contract);
        contract.Events.Add(new ContractEvent { Type = "CRIADO", Details = ownerOk ? null : "Representante da empresa não configurado." });
        _db.Contracts.Add(contract);
        await _db.SaveChangesAsync();
        contract.RenderedText = ContractTemplateEngine.Resolve(t.Body, ContractValues.Build(BuildData(null, contract, s))).Text;
        s.PartnerContractId = contract.Id;
        await _db.SaveChangesAsync();
        await _audit.LogAsync("contracts", "create_partnership", "Contract", contract.Id, newData: s.Name);
        return contract;
    }

    public static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();

    private static string NewVerificationCode()
    {
        var h = Convert.ToHexString(RandomNumberGenerator.GetBytes(6));
        return $"{h[..4]}-{h[4..8]}-{h[8..12]}";
    }

    public static string NormalizeCode(string? code) => Regex.Replace((code ?? "").ToUpperInvariant(), "[^A-F0-9]", "") is { Length: 12 } s ? $"{s[..4]}-{s[4..8]}-{s[8..12]}" : "";

    public async Task AddPartyAsync(int contractId, string role, string name, string? doc, string? email, string? phone)
    {
        var c = await _db.Contracts.FindAsync(contractId) ?? throw new KeyNotFoundException();
        if (c.Status != ContractStatus.Rascunho) throw new InvalidOperationException("Só é possível alterar partes de contratos em rascunho.");
        _db.ContractParties.Add(new ContractParty { ContractId = contractId, Role = role, Name = name, Document = doc, Email = email, Phone = phone, Token = NewToken() });
        await _db.SaveChangesAsync();
    }

    public string SigningUrl(string token) => $"{(_cfg["APP_URL"] ?? "").TrimEnd('/')}/sign/{token}";
    public string VerifyUrl(string? code) => $"{(_cfg["APP_URL"] ?? "").TrimEnd('/')}/verify/{code}";

    /// <summary>Pre-signature checklist for a draft (same rules the backend enforces when sending).</summary>
    public async Task<ValidationReport> ValidateAsync(int id)
    {
        var c = await _db.Contracts.Include(x => x.Parties).Include(x => x.Customer).FirstOrDefaultAsync(x => x.Id == id) ?? throw new KeyNotFoundException();
        var (snap, res) = await BuildSnapshotAsync(c);
        var parties = c.Parties.ToList();
        if (c.Status == ContractStatus.Rascunho && !parties.Any(IsCompanyParty) && OwnerInfo() is { Configured: true } o) // in-memory only: the signer is added when sending
            parties.Add(new ContractParty { Role = c.Kind == KindPartnership ? RoleCompanyPartnership : RoleCompany, Name = o.Name, Document = o.Document, Phone = o.Phone, Token = "-" });
        return await ValidateCoreAsync(c, snap, res, parties);
    }

    private async Task<ValidationReport> ValidateCoreAsync(Contract c, ContractSnapshot snap, TemplateResolution res, IReadOnlyList<ContractParty>? parties = null)
    {
        var logoMissing = snap.Design.Logo != null && await _visual.ReadAssetAsync(snap.Design.Logo) == null;
        return ContractValidator.Validate(new ValidatorInput(c, snap.Data, res, parties ?? c.Parties.ToList(), AppTime.Now.Date, OwnerInfo().Configured, logoMissing, snap.Design.Logo != null));
    }

    /// <summary>Locks the document (hash) and sends the signing link to every signer's WhatsApp.</summary>
    public async Task<List<LinkSendResult>> SendForSignatureAsync(int id, bool confirmWarnings = false)
    {
        var c = await _db.Contracts.Include(x => x.Parties).Include(x => x.Customer).FirstOrDefaultAsync(x => x.Id == id) ?? throw new KeyNotFoundException();
        if (c.Status != ContractStatus.Rascunho) throw new InvalidOperationException("O contrato não está em rascunho.");
        EnsureOwnerParty(c); // contracts drafted before the owner was configured still get the company signature
        if (c.Parties.Count == 0) throw new InvalidOperationException("Adicione ao menos uma parte signatária.");
        c.VerificationCode ??= NewVerificationCode();

        // Freeze the protected content: resolved text, parties, terms, template version, design and asset references.
        var (snap, res) = await BuildSnapshotAsync(c);
        var report = await ValidateCoreAsync(c, snap, res);
        if (!report.CanSend) throw new ContractValidationException("Não é possível enviar para assinatura. " + report.Describe(), report);
        if (report.NeedsConfirmation && !confirmWarnings)
            throw new ContractValidationException("Há advertências que exigem revisão e confirmação antes do envio. " + report.Describe(Severity.Warning), report);
        c.RenderedText = res.Text;
        c.SnapshotJson = snap.ToJson();
        c.DocumentHash = Sha256(c.SnapshotJson);
        c.StyleKey = snap.Design.StyleKey;
        c.Status = ContractStatus.AguardandoAssinatura;
        c.SentAt = DateTime.UtcNow;
        var original = await BuildPdfAsync(c, includeEvidence: false); // the exact document presented for acceptance
        c.OriginalPdfPath = $"contracts/{c.Id}/contrato-{c.Id}-original.pdf";
        await _storage.SaveAsync(c.OriginalPdfPath, original);
        c.OriginalPdfHash = Sha256(original);
        _db.ContractEvents.Add(new ContractEvent { ContractId = id, Type = "ENVIADO_PARA_ASSINATURA", Details = "hash=" + c.DocumentHash });
        if (c.PreviousContractId is { } prevId && await _db.Contracts.FindAsync(prevId) is { } prev && prev.Status is not (ContractStatus.Cancelado or ContractStatus.Substituido))
        {
            prev.Status = ContractStatus.Substituido; prev.BillingClosed = true; prev.CancelledAt ??= null;
            _db.ContractEvents.Add(new ContractEvent { ContractId = prev.Id, Type = "SUBSTITUIDO", Details = $"Substituído pelo contrato nº {c.Id:D5} (revisão {c.Revision})" });
        }
        await _db.SaveChangesAsync();
        await _audit.LogAsync("contracts", "send_for_signature", "Contract", id, newData: c.DocumentHash);

        var results = new List<LinkSendResult>();
        foreach (var p in c.Parties.OrderBy(x => x.Id)) results.Add(await SendLinkAsync(c, p));
        return results;
    }

    /// <summary>
    /// Any material change after sending creates a NEW contract (revision + 1) that must be accepted again; the previous one becomes
    /// "Substituído" only when the new one is sent, so a draft revision never invalidates a contract in force.
    /// </summary>
    public async Task<Contract> CreateRevisionAsync(int contractId, ContractTerms? terms = null, string? userName = null)
    {
        var o = await _db.Contracts.Include(x => x.Parties).FirstOrDefaultAsync(x => x.Id == contractId) ?? throw new KeyNotFoundException();
        if (o.Status is ContractStatus.Rascunho or ContractStatus.Cancelado or ContractStatus.Substituido) throw new InvalidOperationException("Só é possível revisar contratos enviados para assinatura ou assinados.");
        if (o.Kind != KindService) throw new InvalidOperationException("Revisão disponível apenas para contratos de serviço.");
        if (await _db.Contracts.AnyAsync(x => x.PreviousContractId == contractId && x.Status != ContractStatus.Cancelado)) throw new InvalidOperationException("Já existe uma revisão em andamento para este contrato.");
        var n = new Contract
        {
            Title = o.Title, TemplateId = o.TemplateId, CustomerId = o.CustomerId, ServiceName = o.ServiceName, Value = o.Value, DueDate = o.DueDate,
            ImplementationValue = o.ImplementationValue, DiscountValue = o.DiscountValue, ImplementationInstallments = o.ImplementationInstallments, ImplementationFirstDue = o.ImplementationFirstDue,
            MonthlyValue = o.MonthlyValue, MonthlyStart = o.MonthlyStart, MonthlyMonths = o.MonthlyMonths, BillingType = o.BillingType, Kind = o.Kind, SellerId = o.SellerId,
            ImplementationCommissionPercent = o.ImplementationCommissionPercent, MonthlyCommissionPercent = o.MonthlyCommissionPercent,
            ServicesDescription = o.ServicesDescription, Establishments = o.Establishments, SpecialConditions = o.SpecialConditions, GraceStart = o.GraceStart, GraceEnd = o.GraceEnd,
            SourceBody = o.SourceBody ?? o.RenderedText, TemplateVersion = o.TemplateVersion, StyleKey = o.StyleKey, Revision = o.Revision + 1, PreviousContractId = o.Id,
            VerificationCode = NewVerificationCode(), ProductId = o.ProductId, ParamsJson = o.ParamsJson, LinkedCnpjs = o.LinkedCnpjs
        };
        if (terms != null) await ApplyTermsAsync(n, terms);
        foreach (var p in o.Parties.Where(x => !IsCompanyParty(x)))
            n.Parties.Add(new ContractParty { Role = p.Role, Name = p.Name, Document = p.Document, Email = p.Email, Phone = p.Phone, Token = NewToken() });
        EnsureOwnerParty(n);
        n.Events.Add(new ContractEvent { Type = "CRIADO", Details = $"Revisão {n.Revision} do contrato nº {o.Id:D5}" });
        _db.Contracts.Add(n);
        await _db.SaveChangesAsync();
        n.RenderedText = n.SourceBody!;
        await _db.SaveChangesAsync();
        var customer = n.CustomerId.HasValue ? await _db.Customers.FindAsync(n.CustomerId.Value) : null;
        var seller = n.SellerId.HasValue ? await _db.Sellers.FindAsync(n.SellerId.Value) : null;
        n.RenderedText = ResolveBody(n.SourceBody!, BuildData(customer, n, seller, null, await TemplateParamsAsync(n.TemplateId))).Text;
        await _db.SaveChangesAsync();
        await _audit.LogAsync("contracts", "create_revision", "Contract", n.Id, oldData: $"#{o.Id}", newData: $"rev {n.Revision}", userName: userName);
        return n;
    }

    public async Task<LinkSendResult> ResendLinkAsync(int contractId, int partyId)
    {
        var c = await _db.Contracts.Include(x => x.Parties).FirstOrDefaultAsync(x => x.Id == contractId) ?? throw new KeyNotFoundException();
        var p = c.Parties.FirstOrDefault(x => x.Id == partyId) ?? throw new KeyNotFoundException();
        if (c.Status != ContractStatus.AguardandoAssinatura) throw new InvalidOperationException("Contrato não está aguardando assinatura.");
        if (p.Signature != null || await _db.ContractSignatures.AnyAsync(s => s.PartyId == p.Id)) throw new InvalidOperationException("Esta parte já assinou.");
        return await SendLinkAsync(c, p);
    }

    private async Task<LinkSendResult> SendLinkAsync(Contract c, ContractParty p)
    {
        LinkSendResult res;
        if (string.IsNullOrWhiteSpace(p.Phone)) res = new(p.Name, false, "sem telefone/WhatsApp cadastrado");
        else if (!_wa.IsConfigured) res = new(p.Name, false, "Evolution API não configurada");
        else
        {
            var company = _settings.Get(SettingKeys.CompanyName) ?? "Samos";
            var first = p.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? p.Name;
            var other = c.Parties.Where(x => x.Id != p.Id && !IsCompanyParty(x)).Select(x => x.Name).FirstOrDefault();
            var intro = IsCompanyParty(p)
                ? $"Olá, {first}! 👋\n\nO contrato *{c.Title}*{(other != null ? $" (parte: {other})" : "")} foi emitido e aguarda a *sua assinatura* como representante da {company}."
                : $"Olá, {first}! 👋\n\n{company} enviou o contrato *{c.Title}* para a sua assinatura eletrônica.";
            var msg = $"{intro}\n\n" +
                      $"🔗 Leia e assine pelo celular:\n{SigningUrl(p.Token)}\n\n" +
                      "Para sua segurança, enviaremos um código de confirmação neste mesmo WhatsApp antes de concluir a assinatura. " +
                      "Este link é pessoal e intransferível. Se você não reconhece esta solicitação, ignore esta mensagem.";
            try { await _wa.SendTextAsync(p.Phone, msg); res = new(p.Name, true, "enviado"); }
            catch (Exception ex) when (ex is IntegrationException or ArgumentException) { res = new(p.Name, false, ex.Message.Truncate(200)); }
        }
        _db.ContractEvents.Add(new ContractEvent { ContractId = c.Id, PartyId = p.Id, Type = res.Sent ? "LINK_ENVIADO_WHATSAPP" : "LINK_NAO_ENVIADO", Details = $"{p.Name}: {res.Message}" });
        await _db.SaveChangesAsync();
        return res;
    }

    public async Task CancelAsync(int id)
    {
        var c = await _db.Contracts.FindAsync(id) ?? throw new KeyNotFoundException();
        if (c.Status == ContractStatus.Assinado) throw new InvalidOperationException("Contrato assinado não pode ser cancelado.");
        c.Status = ContractStatus.Cancelado;
        c.CancelledAt = DateTime.UtcNow;
        c.BillingClosed = true;
        _db.ContractEvents.Add(new ContractEvent { ContractId = id, Type = "CANCELADO" });
        await _db.SaveChangesAsync();
        // Charges may already exist for a contract awaiting signature (billed on demand); a cancelled contract keeps none open.
        var cancelledCharges = await _billing.CancelOpenChargesAsync(id);
        await _audit.LogAsync("contracts", "cancel", "Contract", id, newData: cancelledCharges > 0 ? $"charges_cancelled={cancelledCharges}" : null);
    }

    /// <summary>
    /// Permanently deletes a contract with its parties, signatures, events, PDFs and charges (open ones are cancelled at the gateway).
    /// Refused when a charge was paid or a commission was generated. The linked implementation project, if any, is kept but detached.
    /// </summary>
    public async Task DeleteAsync(int id)
    {
        var c = await _db.Contracts.FindAsync(id) ?? throw new KeyNotFoundException("Contrato não encontrado.");
        await _billing.QueueDeleteChargesAsync(id);
        foreach (var impl in await _db.Implementations.Where(x => x.ContractId == id).ToListAsync()) impl.ContractId = null;
        foreach (var next in await _db.Contracts.Where(x => x.PreviousContractId == id).ToListAsync()) next.PreviousContractId = null;
        var files = new[] { c.OriginalPdfPath, c.FinalPdfPath }.Where(p => !string.IsNullOrEmpty(p)).Select(p => p!).ToList();
        var info = $"title={c.Title}; customer={c.CustomerId}; status={c.Status}; revision={c.Revision}";
        _db.Contracts.Remove(c);
        await _db.SaveChangesAsync();
        foreach (var f in files) { try { _storage.Delete(f); } catch (IOException) { /* orphan file is harmless */ } }
        await _audit.LogAsync("contracts", "delete", "Contract", id, oldData: info);
    }

    /// <summary>Troca o vendedor (carteira) do contrato — permitido mesmo após assinado. Só afeta comissões de cobranças pagas depois da troca; as já geradas não são alteradas.</summary>
    public async Task ChangeSellerAsync(int contractId, int? newSellerId, string? changedByUserName = null)
    {
        var c = await _db.Contracts.FindAsync(contractId) ?? throw new KeyNotFoundException("Contrato não encontrado.");
        if (c.Kind != KindService) throw new InvalidOperationException("Contratos de parceria já pertencem ao próprio vendedor.");
        var oldSellerId = c.SellerId;
        if (oldSellerId == newSellerId) return;
        Seller? newSeller = null;
        if (newSellerId.HasValue)
            newSeller = await _db.Sellers.FindAsync(newSellerId.Value) ?? throw new KeyNotFoundException("Vendedor não encontrado.");
        c.SellerId = newSeller?.Id;
        // For service contracts the commission % isn't printed in the signed PDF (only partnership contracts show it),
        // so it's safe to pick up the new seller's current rates here instead of leaving the old/zeroed values.
        c.ImplementationCommissionPercent = newSeller?.ImplementationPercent ?? 0;
        c.MonthlyCommissionPercent = newSeller?.MonthlyPercent ?? 0;
        var oldName = oldSellerId.HasValue ? (await _db.Sellers.FindAsync(oldSellerId.Value))?.Name ?? $"#{oldSellerId}" : "nenhum";
        var newName = newSeller?.Name ?? "nenhum";
        _db.ContractEvents.Add(new ContractEvent { ContractId = contractId, Type = "VENDEDOR_ALTERADO", Details = $"{oldName} → {newName}" });
        await _db.SaveChangesAsync();
        await _audit.LogAsync("contracts", "change_seller", "Contract", contractId, oldData: oldName, newData: newName, userName: changedByUserName);
    }

    public async Task<ContractParty?> OpenForSigningAsync(string token, string? ip, string? ua)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 64) return null;
        var p = await _db.ContractParties.Include(x => x.Contract).Include(x => x.Signature).FirstOrDefaultAsync(x => x.Token == token);
        if (p?.Contract is null) return null;
        _db.ContractEvents.Add(new ContractEvent { ContractId = p.ContractId, PartyId = p.Id, Type = "LINK_ACESSADO", Ip = ip, UserAgent = Trunc(ua, 500) });
        await _db.SaveChangesAsync();
        return p;
    }

    /// <summary>The one-time WhatsApp code is mandatory whenever WhatsApp is configured and the signer has a phone.</summary>
    public bool RequiresOtp(ContractParty p) => !string.IsNullOrWhiteSpace(p.Phone) && _wa.IsConfigured;

    private static string OtpHash(string token, string code) => Sha256(token + ":" + code);

    public async Task<(bool Ok, string Message)> RequestOtpAsync(string token, string? ip, string? ua)
    {
        var p = await _db.ContractParties.Include(x => x.Contract).Include(x => x.Signature).FirstOrDefaultAsync(x => x.Token == token);
        if (p?.Contract is null || p.Contract.Status != ContractStatus.AguardandoAssinatura || p.Signature != null) return (false, "Link inválido ou contrato indisponível.");
        if (!RequiresOtp(p)) return (false, "Confirmação por código não é necessária.");
        if (p.OtpSentAt.HasValue && DateTime.UtcNow - p.OtpSentAt < TimeSpan.FromSeconds(60)) return (false, "Aguarde 1 minuto para solicitar um novo código.");
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        try { await _wa.SendTextAsync(p.Phone!, $"Seu código de confirmação para assinar o contrato \"{p.Contract.Title}\" é: *{code}*\nVálido por 10 minutos. Não compartilhe este código."); }
        catch (Exception ex) when (ex is IntegrationException or ArgumentException)
        {
            _db.ContractEvents.Add(new ContractEvent { ContractId = p.ContractId, PartyId = p.Id, Type = "CODIGO_NAO_ENVIADO", Ip = ip, Details = ex.Message.Truncate(200) });
            await _db.SaveChangesAsync();
            return (false, "Não foi possível enviar o código por WhatsApp. Tente novamente em instantes.");
        }
        p.OtpHash = OtpHash(token, code); p.OtpExpiresAt = DateTime.UtcNow.AddMinutes(10); p.OtpAttempts = 0; p.OtpSentAt = DateTime.UtcNow;
        _db.ContractEvents.Add(new ContractEvent { ContractId = p.ContractId, PartyId = p.Id, Type = "CODIGO_ENVIADO", Ip = ip, UserAgent = Trunc(ua, 500) });
        await _db.SaveChangesAsync();
        return (true, "Código enviado para o seu WhatsApp.");
    }

    public async Task<SignResult> SignAsync(string token, SignRequest r, string? ip, string? ua)
    {
        var p = await _db.ContractParties.Include(x => x.Contract).ThenInclude(c => c!.Parties).Include(x => x.Signature)
            .FirstOrDefaultAsync(x => x.Token == token);
        if (p?.Contract is null) return new(false, "Link inválido.", false);
        var c = p.Contract;
        if (c.Status != ContractStatus.AguardandoAssinatura) return new(false, "Este contrato não está disponível para assinatura.", false);
        if (p.Signature != null) return new(false, "Você já assinou este contrato.", false);
        if (!r.AcceptedTerms) return new(false, "É necessário aceitar os termos para assinar.", false);
        if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Trim().Length < 3) return new(false, "Informe seu nome completo.", false);
        if (!DocumentUtil.IsValid(r.Document)) return new(false, "Informe um CPF ou CNPJ válido.", false);
        if (!HashMatches(c)) return new(false, "Integridade do documento não confere. Contate o remetente.", false);

        var verified = false;
        if (RequiresOtp(p))
        {
            var code = DocumentUtil.Digits(r.Otp);
            if (p.OtpHash is null || p.OtpExpiresAt is null || p.OtpExpiresAt < DateTime.UtcNow) return new(false, "Solicite o código de confirmação por WhatsApp e informe-o para assinar.", false);
            if (p.OtpAttempts >= 5) return new(false, "Muitas tentativas. Solicite um novo código.", false);
            p.OtpAttempts++;
            var ok = code.Length == 6 && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(OtpHash(token, code)), Encoding.UTF8.GetBytes(p.OtpHash));
            if (!ok)
            {
                _db.ContractEvents.Add(new ContractEvent { ContractId = c.Id, PartyId = p.Id, Type = "CODIGO_INVALIDO", Ip = ip, UserAgent = Trunc(ua, 500) });
                await _db.SaveChangesAsync();
                return new(false, "Código de confirmação inválido.", false);
            }
            p.OtpHash = null; verified = true;
        }

        var now = DateTime.UtcNow;
        var sig = new ContractSignature
        {
            ContractId = c.Id, PartyId = p.Id, SignedAt = now, Name = r.Name.Trim(), Document = Trunc(r.Document?.Trim(), 30),
            Email = Trunc(r.Email?.Trim(), 200), Phone = Trunc(verified ? p.Phone : r.Phone?.Trim(), 40), Ip = ip, UserAgent = Trunc(ua, 500),
            DocumentHash = c.DocumentHash!, AcceptedTerms = true, AcceptedTermsText = TermsText,
            VerificationMethod = verified ? "WHATSAPP_OTP" : null, VerifiedPhone = verified ? p.Phone : null, VerifiedAt = verified ? now : null
        };
        sig.SignatureHash = Sha256(string.Join("|", c.DocumentHash, p.Token, sig.Name, sig.Document, sig.Email, sig.Phone, ip, ua, now.ToString("O"), sig.VerificationMethod));
        _db.ContractSignatures.Add(sig);
        _db.ContractEvents.Add(new ContractEvent { ContractId = c.Id, PartyId = p.Id, Type = "ASSINADO", Ip = ip, UserAgent = Trunc(ua, 500), Details = $"{sig.Name}; sig={sig.SignatureHash}" + (verified ? "; otp=ok" : "") });
        try { await _db.SaveChangesAsync(); }
        catch (DbUpdateException) { return new(false, "Assinatura já registrada.", false); }
        await _audit.LogAsync("contracts", "sign", "Contract", c.Id, newData: $"party={p.Id}; sig={sig.SignatureHash}", userName: sig.Name);

        var all = await _db.ContractParties.Where(x => x.ContractId == c.Id).Select(x => x.Signature != null).ToListAsync();
        if (all.All(x => x))
        {
            await FinalizeAsync(c.Id);
            return new(true, null, true);
        }
        return new(true, null, false);
    }

    private async Task FinalizeAsync(int contractId)
    {
        var c = await _db.Contracts.Include(x => x.Customer).Include(x => x.Parties).ThenInclude(p => p.Signature).Include(x => x.Events).FirstAsync(x => x.Id == contractId);
        c.Status = ContractStatus.Assinado;
        c.SignedAt = DateTime.UtcNow;
        var pdf = await BuildPdfAsync(c, includeEvidence: true); // the signed PDF shows the "assinado" status and the signature dates
        var path = $"contracts/{c.Id}/contrato-{c.Id}-assinado.pdf";
        await _storage.SaveAsync(path, pdf);
        c.FinalPdfPath = path;
        c.FinalPdfHash = Sha256(pdf);
        _db.ContractEvents.Add(new ContractEvent { ContractId = c.Id, Type = "DOCUMENTO_FINAL_GERADO", Details = "pdfHash=" + c.FinalPdfHash });
        await _db.SaveChangesAsync();
        await _audit.LogAsync("contracts", "completed", "Contract", c.Id, newData: c.FinalPdfHash);
        await _notify.CreateAsync(NotificationType.Success, NotificationSource.Contract, "Contrato assinado", c.Title, $"/Contracts/Details/{c.Id}");

        // Billing and copies are best-effort: the signature is already valid and recorded.
        try { if (c.Kind == KindService) await _billing.GenerateAsync(c.Id); }
        catch (Exception ex)
        {
            _db.ChangeTracker.Clear();
            _db.ContractEvents.Add(new ContractEvent { ContractId = contractId, Type = "COBRANCA_FALHOU", Details = ex.Message.Truncate(300) });
            await _db.SaveChangesAsync();
        }
        // Onboarding is best-effort and idempotent (one implementation per contract); it never alters the signed terms.
        try { if (c.Kind == KindService && _impl != null) await _impl.OnContractSignedAsync(c.Id); }
        catch (Exception ex)
        {
            _db.ChangeTracker.Clear();
            _db.ContractEvents.Add(new ContractEvent { ContractId = contractId, Type = "IMPLANTACAO_FALHOU", Details = ex.Message.Truncate(300) });
            await _db.SaveChangesAsync();
        }
        if (_wa.IsConfigured)
            foreach (var p in c.Parties.Where(x => !string.IsNullOrWhiteSpace(x.Phone)))
            {
                try
                {
                    await _wa.SendDocumentAsync(p.Phone!, pdf, $"contrato-{c.Id}-assinado.pdf", $"✅ Contrato \"{c.Title}\" assinado. Segue a cópia com o certificado de assinatura. Código de verificação: {c.VerificationCode}");
                    _db.ContractEvents.Add(new ContractEvent { ContractId = c.Id, PartyId = p.Id, Type = "COPIA_ENVIADA_WHATSAPP", Details = p.Name });
                }
                catch (Exception ex) when (ex is IntegrationException or ArgumentException)
                {
                    _db.ContractEvents.Add(new ContractEvent { ContractId = c.Id, PartyId = p.Id, Type = "COPIA_NAO_ENVIADA", Details = $"{p.Name}: {ex.Message.Truncate(200)}" });
                }
            }
        await _db.SaveChangesAsync();
    }

    /// <summary>PDF of the current document (preview) or the stored final PDF when signed.</summary>
    public async Task<byte[]> GetPdfAsync(int id)
    {
        var c = await _db.Contracts.Include(x => x.Customer).Include(x => x.Parties).ThenInclude(p => p.Signature).FirstOrDefaultAsync(x => x.Id == id) ?? throw new KeyNotFoundException();
        if (c.FinalPdfPath != null && _storage.Exists(c.FinalPdfPath)) return await _storage.ReadAsync(c.FinalPdfPath);
        return await BuildPdfAsync(c, includeEvidence: false);
    }

    /// <summary>The PDF exactly as presented for acceptance (stored when the contract was sent); null for drafts and legacy contracts.</summary>
    public async Task<byte[]?> GetOriginalPdfAsync(int id)
    {
        var c = await _db.Contracts.FindAsync(id) ?? throw new KeyNotFoundException();
        return c.OriginalPdfPath != null && _storage.Exists(c.OriginalPdfPath) ? await _storage.ReadAsync(c.OriginalPdfPath) : null;
    }

    public async Task<(bool DocumentOk, bool? PdfOk)> VerifyIntegrityAsync(int id)
    {
        var c = await _db.Contracts.FindAsync(id) ?? throw new KeyNotFoundException();
        var docOk = c.DocumentHash == null || HashMatches(c);
        bool? pdfOk = null;
        if (c.FinalPdfPath != null) pdfOk = _storage.Exists(c.FinalPdfPath) && Sha256(await _storage.ReadAsync(c.FinalPdfPath)) == c.FinalPdfHash;
        return (docOk, pdfOk);
    }

    public async Task<Contract?> FindByCodeAsync(string? code)
    {
        var n = NormalizeCode(code);
        if (n.Length == 0) return null;
        var c = await _db.Contracts.Include(x => x.Parties).ThenInclude(p => p.Signature).FirstOrDefaultAsync(x => x.VerificationCode == n && x.Status != ContractStatus.Rascunho);
        if (c != null) _db.ContractEvents.Add(new ContractEvent { ContractId = c.Id, Type = "VERIFICACAO_CONSULTADA" });
        await _db.SaveChangesAsync();
        return c;
    }

    private static string? Trunc(string? s, int max) => s is null ? null : s.Length > max ? s[..max] : s;
}
