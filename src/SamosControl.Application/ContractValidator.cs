using System.Text.RegularExpressions;
using SamosControl.Domain;

namespace SamosControl.Application;

public enum Severity { Info, Warning, Critical }

/// <summary>One line of the pre-signature checklist. <see cref="Where"/> tells the administrator where to fix it.</summary>
public record CheckItem(string Area, Severity Severity, string Message, string? Where = null);

public class ValidationReport
{
    public List<CheckItem> Items { get; } = new();
    public IEnumerable<CheckItem> Critical => Items.Where(i => i.Severity == Severity.Critical);
    public IEnumerable<CheckItem> Warnings => Items.Where(i => i.Severity == Severity.Warning);
    public bool CanSend => !Critical.Any();
    public bool NeedsConfirmation => Warnings.Any();

    public static readonly string[] Areas =
    {
        "Identificação das partes", "Representantes", "Produto e serviços", "Variáveis obrigatórias", "Valores financeiros", "Valores por extenso", "Descontos",
        "Carência financeira", "Cronograma financeiro", "Vigência", "Foro e parâmetros", "Condições especiais", "Identidade visual", "Signatários", "Integridade documental"
    };

    public void Add(string area, Severity s, string msg, string? where = null) => Items.Add(new CheckItem(area, s, msg, where));

    public string Describe(Severity min = Severity.Critical) =>
        string.Join(" ", Items.Where(i => i.Severity >= min).Select(i => $"[{i.Area}] {i.Message}" + (i.Where != null ? $" ({i.Where})" : "")));
}

public class ContractValidationException : InvalidOperationException
{
    public ValidationReport Report { get; }
    public ContractValidationException(string message, ValidationReport report) : base(message) { Report = report; }
}

public record ValidatorInput(Contract Contract, ContractData Data, TemplateResolution Resolution, IReadOnlyList<ContractParty> Parties, DateTime Today,
    bool OwnerConfigured, bool LogoMissing, bool HasLogo);

/// <summary>Single pre-contract checklist, used by the Details page and enforced again by the backend when sending for signature.</summary>
public static class ContractValidator
{
    private static readonly Regex MoneyWords = new(@"R\$\s*([\d.]+,\d{2})\s*\(([^)]+)\)", RegexOptions.Compiled);

    public static ValidationReport Validate(ValidatorInput x)
    {
        var r = new ValidationReport(); var c = x.Contract; var d = x.Data; var today = x.Today.Date;
        var net = d.NetImplementation;
        const string cad = "cadastro do cliente", emp = "Configurações > Empresa", ctr = "dados do contrato", par = "Configurações > Documentos e Contratos > Parâmetros";

        if (c.Kind != ContractService.KindService)
        {
            // partnership contracts have no customer, charges or product: only the document itself is checked
            foreach (var m in x.Resolution.MissingRequired) r.Add("Variáveis obrigatórias", Severity.Critical, $"{{{m.Key}}} ({m.Label}) sem valor.", WhereOf(m));
            foreach (var u in x.Resolution.Unknown) r.Add("Variáveis obrigatórias", Severity.Critical, $"Variável desconhecida no modelo: {{{u}}}.", "edite o modelo contratual");
            foreach (var s in x.Resolution.Structure) r.Add("Integridade documental", Severity.Critical, s, "edite o modelo contratual");
            if (x.Parties.Count == 0) r.Add("Signatários", Severity.Critical, "Nenhum signatário cadastrado.", ctr);
            if (!x.OwnerConfigured) r.Add("Representantes", Severity.Warning, "Representante da empresa não configurado.", emp);
            return r;
        }

        // 1. parties
        if (string.IsNullOrWhiteSpace(d.CustomerName)) r.Add("Identificação das partes", Severity.Critical, "Contratante sem nome.", cad);
        if (!DocumentUtil.IsValid(d.CustomerDocument)) r.Add("Identificação das partes", Severity.Critical, "CPF/CNPJ do contratante ausente ou inválido.", cad);
        if (string.IsNullOrWhiteSpace(d.CompanyName) || d.CompanyName == "Samos" && string.IsNullOrWhiteSpace(d.CompanyDocument)) r.Add("Identificação das partes", Severity.Critical, "Razão social da contratada não configurada.", emp);
        if (!DocumentUtil.IsValid(d.CompanyDocument)) r.Add("Identificação das partes", Severity.Critical, "CNPJ da contratada ausente ou inválido.", emp);
        if (string.IsNullOrWhiteSpace(d.CompanyAddress)) r.Add("Identificação das partes", Severity.Critical, "Endereço completo da contratada não informado.", emp);
        if (string.IsNullOrWhiteSpace(d.CustomerAddress)) r.Add("Identificação das partes", Severity.Warning, "Endereço do contratante não informado.", cad);

        // 2. representatives (legal entity is not the signing person)
        var cnpjClient = DocumentUtil.Digits(d.CustomerDocument).Length == 14;
        if (cnpjClient && string.IsNullOrWhiteSpace(d.CustomerRepresentative)) r.Add("Representantes", Severity.Warning, "Pessoa jurídica sem representante legal informado.", cad);
        if (!string.IsNullOrWhiteSpace(d.CustomerRepresentative))
        {
            if (!DocumentUtil.IsValid(d.CustomerRepresentativeDocument) || DocumentUtil.Digits(d.CustomerRepresentativeDocument).Length != 11)
                r.Add("Representantes", Severity.Warning, "CPF do representante legal do contratante ausente ou inválido.", cad);
            if (string.IsNullOrWhiteSpace(d.CustomerRepresentativeRole)) r.Add("Representantes", Severity.Info, "Cargo/qualidade do representante não informado.", cad);
        }
        if (!x.OwnerConfigured) r.Add("Representantes", Severity.Warning, "Representante da contratada não configurado: o contrato não terá a assinatura da CONTRATADA.", "Configurações > Empresa");

        // 3. product and scope
        if (string.IsNullOrWhiteSpace(d.ProductName)) r.Add("Produto e serviços", Severity.Critical, "Produto/serviço contratado não informado.", "selecione o produto no contrato");
        if (string.IsNullOrWhiteSpace(d.ServicesDescription)) r.Add("Produto e serviços", Severity.Critical, "Descrição/escopo dos serviços não informado.", "complemente o escopo no contrato");

        // 4. required variables
        foreach (var m in x.Resolution.MissingRequired)
            r.Add("Variáveis obrigatórias", Severity.Critical, $"{{{m.Key}}} ({m.Label}) sem valor.", WhereOf(m));
        foreach (var u in x.Resolution.Unknown) r.Add("Variáveis obrigatórias", Severity.Critical, $"Variável desconhecida no modelo: {{{u}}}.", "edite o modelo contratual");
        foreach (var s in x.Resolution.Structure) r.Add("Integridade documental", Severity.Critical, s, "edite o modelo contratual");

        // 5. financial values
        if (c.Kind == ContractService.KindService)
        {
            if (d.ImplementationValue <= 0 && d.MonthlyValue <= 0 && d.Value <= 0) r.Add("Valores financeiros", Severity.Critical, "Nenhum valor financeiro informado (implantação, mensalidade ou valor avulso).", ctr);
            if (d.MonthlyValue > 0 && !d.MonthlyStart.HasValue) r.Add("Valores financeiros", Severity.Critical, "Mensalidade sem primeiro vencimento.", ctr);
            if (net > 0 && !d.ImplementationFirstDue.HasValue) r.Add("Valores financeiros", Severity.Critical, "Implantação com valor líquido sem primeiro vencimento.", ctr);
        }
        if (d.ImplementationValue < 0 || d.MonthlyValue < 0 || d.Discount < 0) r.Add("Valores financeiros", Severity.Critical, "Valores negativos não são permitidos.", ctr);

        // 6. amounts in words (also protects hard-coded values inside old templates)
        foreach (Match m in MoneyWords.Matches(x.Resolution.Text))
        {
            var amount = decimal.Parse(m.Groups[1].Value.Replace(".", "").Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture);
            if (!string.Equals(NumberToWords.Currency(amount), m.Groups[2].Value.Trim(), StringComparison.OrdinalIgnoreCase))
                r.Add("Valores por extenso", Severity.Critical, $"Valor numérico R$ {m.Groups[1].Value} diverge do extenso \"{m.Groups[2].Value.Trim()}\" (esperado: \"{NumberToWords.Currency(amount)}\").", "revise o modelo contratual");
        }

        // 7. discounts
        if (d.Discount > d.ImplementationValue) r.Add("Descontos", Severity.Critical, "O desconto é maior que o valor da implantação.", ctr);
        else if (d.Discount > 0 && net == 0) r.Add("Descontos", Severity.Info, "Desconto integral: implantação sem cobrança (valor líquido R$ 0,00).");
        else if (d.Discount > 0) r.Add("Descontos", Severity.Info, $"Desconto de {ContractFormat.Money(d.Discount)} aplicado; valor líquido {ContractFormat.Money(net)}.");
        if (net == 0 && d.Installments > 1) r.Add("Descontos", Severity.Warning, "Parcelas informadas para implantação sem valor líquido; nenhuma cobrança será gerada.", ctr);

        // 8. grace
        if (d.GraceEnd.HasValue)
        {
            var ge = d.GraceEnd.Value.Date;
            if (d.GraceStart.HasValue && d.GraceStart.Value.Date > ge) r.Add("Carência financeira", Severity.Critical, "A data final da carência é anterior à data inicial.", ctr);
            if (d.MonthlyValue > 0 && d.MonthlyStart.HasValue && d.MonthlyStart.Value.Date <= ge)
                r.Add("Carência financeira", Severity.Critical, $"O primeiro vencimento da mensalidade ({ContractFormat.Date(d.MonthlyStart)}) está dentro da carência (até {ContractFormat.Date(ge)}).", ctr);
            if (net > 0 && d.ImplementationFirstDue.HasValue && d.ImplementationFirstDue.Value.Date <= ge)
                r.Add("Carência financeira", Severity.Critical, $"O primeiro vencimento da implantação ({ContractFormat.Date(d.ImplementationFirstDue)}) está dentro da carência (até {ContractFormat.Date(ge)}).", ctr);
            if (ge < today) r.Add("Carência financeira", Severity.Warning, $"Carência retroativa (terminou em {ContractFormat.Date(ge)}): confirme que está correta.", ctr);
            else r.Add("Carência financeira", Severity.Info, $"Carência financeira até {ContractFormat.Date(ge)}.");
        }

        // 9. financial schedule
        var plan = BillingPlan.Build(c, monthlyUntil: today.AddMonths(12));
        foreach (var p in plan.Where(p => p.Due.Date < today).Take(3))
            r.Add("Cronograma financeiro", Severity.Warning, $"Cobrança retroativa: {p.Description} com vencimento em {ContractFormat.Date(p.Due)}, anterior à data atual.", ctr);
        if (net == 0 && plan.Any(p => p.Kind == BillingPlan.Implementation)) r.Add("Cronograma financeiro", Severity.Critical, "Cobrança de implantação gerada com valor líquido zero.");
        if (c.Kind == ContractService.KindService && d.MonthlyValue > 0 && !x.Resolution.Text.Contains(ContractFormat.Money(d.MonthlyValue)))
            r.Add("Cronograma financeiro", Severity.Warning, $"O texto do contrato não menciona a mensalidade de {ContractFormat.Money(d.MonthlyValue)}: confira se o modelo possui o resumo financeiro.", "modelo contratual");
        if (plan.Count > 0) r.Add("Cronograma financeiro", Severity.Info, $"{plan.Count} cobrança(s) no horizonte de 12 meses; primeira em {ContractFormat.Date(plan.Min(p => p.Due))}.");

        // 10. validity
        if (d.MonthlyValue > 0) r.Add("Vigência", Severity.Info, d.MonthlyMonths.HasValue ? $"Prazo determinado de {d.MonthlyMonths} mês(es)." : "Prazo indeterminado.");
        if (d.MonthlyStart.HasValue && d.MonthlyStart.Value.Date < today) r.Add("Vigência", Severity.Warning, $"Primeiro vencimento ({ContractFormat.Date(d.MonthlyStart)}) anterior à vigência (início na assinatura).", ctr);

        // 11. forum and parameters (effective values + where they came from; divergences against fixed clauses)
        if (string.IsNullOrWhiteSpace(d.Forum)) r.Add("Foro e parâmetros", Severity.Critical, "Foro contratual não definido.", par);
        else r.Add("Foro e parâmetros", Severity.Info, $"Foro: {d.Forum}.");
        foreach (var msg in ParameterDivergences(x.Resolution.Text, d)) r.Add("Foro e parâmetros", Severity.Warning, msg, "ajuste o modelo ou o parâmetro (as cláusulas fixas não são alteradas automaticamente)");

        // 12. special conditions
        if (!string.IsNullOrWhiteSpace(d.SpecialConditions))
        {
            r.Add("Condições especiais", Severity.Info, "Condições especiais fazem parte do conteúdo assinado.");
            if (Regex.IsMatch(d.SpecialConditions, @"car[eê]ncia", RegexOptions.IgnoreCase) && !d.GraceEnd.HasValue)
                r.Add("Condições especiais", Severity.Warning, "As condições especiais citam carência, mas nenhuma carência financeira foi cadastrada: o cronograma não a respeitará.", ctr);
            if (Regex.IsMatch(d.SpecialConditions, @"isen|gratuit|bonific", RegexOptions.IgnoreCase) && net > 0)
                r.Add("Condições especiais", Severity.Warning, "As condições especiais citam isenção/gratuidade, mas a implantação tem valor líquido a cobrar.", ctr);
            var probe = ContractTemplateEngine.Escape(d.SpecialConditions).Split('\n')[0].Trim();
            if (probe.Length > 0 && !x.Resolution.Text.Contains(probe[..Math.Min(20, probe.Length)]))
                r.Add("Condições especiais", Severity.Critical, "As condições especiais não integram o texto do contrato.", "modelo contratual");
        }
        else if (d.GraceEnd.HasValue) r.Add("Condições especiais", Severity.Info, "Carência financeira registrada nas condições comerciais especiais do contrato.");

        // 13. visual identity
        if (x.LogoMissing) r.Add("Identidade visual", Severity.Critical, "O arquivo da logomarca configurada não foi encontrado.", "Configurações > Documentos e Contratos > Identidade Visual");
        else if (!x.HasLogo) r.Add("Identidade visual", Severity.Info, "Nenhuma logomarca configurada: o documento usará apenas o nome da empresa.", "Configurações > Documentos e Contratos > Identidade Visual");

        // 14. signers
        if (x.Parties.Count == 0) r.Add("Signatários", Severity.Critical, "Nenhum signatário cadastrado.", ctr);
        foreach (var p in x.Parties)
        {
            if (string.IsNullOrWhiteSpace(p.Phone)) r.Add("Signatários", Severity.Warning, $"{p.Name}: sem WhatsApp; o link e o código de confirmação não poderão ser enviados.", "cadastro do signatário");
            if (string.IsNullOrWhiteSpace(p.Document)) r.Add("Signatários", Severity.Warning, $"{p.Name}: sem CPF/CNPJ cadastrado.", "cadastro do signatário");
        }
        if (x.Parties.Count > 0 && !x.Parties.Any(p => !ContractService.IsCompanyParty(p))) r.Add("Signatários", Severity.Critical, "Nenhum signatário pelo contratante.", ctr);

        // 15. integrity
        if (c.Status == ContractStatus.Rascunho && x.Resolution.Ok) r.Add("Integridade documental", Severity.Info, "O hash SHA-256 será gerado e congelado ao enviar para assinatura.");
        if (c.Status != ContractStatus.Rascunho && !ContractService.HashMatches(c)) r.Add("Integridade documental", Severity.Critical, "O conteúdo protegido não confere com o hash registrado.");
        return r;
    }

    private static string WhereOf(VariableDef m) => m.Key switch
    {
        "multa_percentual" or "juros_percentual" or "reajuste_indice" or "reajuste_periodicidade" or "aviso_previo_dias" or "contrato_foro" or "reajuste_minimo_percentual"
            or "suspensao_dias" or "rescisao_dias" => "Configurações > Documentos e Contratos > Parâmetros Contratuais",
        "produto_nome" or "servicos_descricao" => "selecione o produto e informe o escopo no contrato",
        _ when m.Category == ContractVariables.CatContratante => "cadastro do cliente ou dados do contrato",
        _ when m.Category == ContractVariables.CatContratada => "Configurações > Empresa",
        _ => "dados do contrato"
    };

    /// <summary>Fixed clauses of existing templates are never rewritten; differences from the configured parameters are only reported.</summary>
    public static List<string> ParameterDivergences(string text, ContractData d)
    {
        var list = new List<string>();
        if (d.Params == null) return list;
        void Check(string label, decimal configured, string pattern)
        {
            foreach (Match m in Regex.Matches(text, pattern, RegexOptions.IgnoreCase))
                if (decimal.TryParse(m.Groups[1].Value.Replace(',', '.'), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var v) && v != configured)
                { list.Add($"{label}: o texto do contrato diz {m.Groups[1].Value}%, mas o parâmetro efetivo é {ContractFormat.Percent(configured)}."); break; }
        }
        Check("Multa", d.Params.LatePenalty, @"multa de\s+(\d+(?:[.,]\d+)?)\s*%");
        Check("Juros", d.Params.Interest, @"juros de mora de\s+(\d+(?:[.,]\d+)?)\s*%");
        foreach (Match m in Regex.Matches(text, @"aviso pr[eé]vio[^.\d]{0,40}?(\d+)\s*\(", RegexOptions.IgnoreCase))
            if (int.TryParse(m.Groups[1].Value, out var n) && n != d.Params.NoticeDays) { list.Add($"Aviso prévio: o texto do contrato diz {n} dias, mas o parâmetro efetivo é {d.Params.NoticeDays}."); break; }
        if (!string.IsNullOrEmpty(d.Params.AdjustIndex) && Regex.Match(text, @"pela variação acumulada do\s+([A-Z-]{3,8})") is { Success: true } mi && !mi.Groups[1].Value.Equals(d.Params.AdjustIndex, StringComparison.OrdinalIgnoreCase))
            list.Add($"Índice de reajuste: o texto do contrato cita {mi.Groups[1].Value}, mas o parâmetro efetivo é {d.Params.AdjustIndex}.");
        return list;
    }
}
