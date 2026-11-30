using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using SamosControl.Domain;

namespace SamosControl.Application;

/// <summary>One placeholder a contract template may use.</summary>
public record VariableDef(string Key, string Category, string Label, string Description, string Example, bool Required = true, bool Volatile = false);

/// <summary>Catalog of every placeholder (single source of truth for the resolver, the editor and the validation).</summary>
public static class ContractVariables
{
    public const string CatContratante = "Contratante", CatContratada = "Contratada", CatObjeto = "Objeto e serviços", CatImplantacao = "Implantação",
        CatMensalidade = "Mensalidade e recorrência", CatEncargos = "Encargos e reajuste", CatVigencia = "Vigência e foro", CatDocumento = "Documento",
        CatAssinaturas = "Assinaturas e situação (preenchidas ao exibir)", CatParceria = "Parceria comercial (vendedor)";

    public static readonly IReadOnlyList<VariableDef> All = new List<VariableDef>
    {
        new("contratante_nome", CatContratante, "Nome / razão social", "Nome do cliente cadastrado.", "PADILHA MODA LTDA"),
        new("contratante_documento", CatContratante, "CPF/CNPJ", "Documento do cliente, formatado.", "12.345.678/0001-90"),
        new("contratante_endereco", CatContratante, "Endereço", "Endereço, cidade e UF do cliente.", "Rua das Flores, 100, Goiânia, GO"),
        new("contratante_email", CatContratante, "E-mail", "E-mail do cliente.", "contato@cliente.com.br", false),
        new("contratante_telefone", CatContratante, "Telefone", "Telefone/WhatsApp do cliente, formatado.", "(62) 99999-0000", false),
        new("contratante_representante", CatContratante, "Representante legal", "Quem assina pelo cliente (cadastro do cliente).", "Maria da Silva", false),
        new("contratante_representante_cpf", CatContratante, "CPF do representante", "CPF do representante do cliente.", "529.982.247-25", false),
        new("contratante_representante_cargo", CatContratante, "Cargo / qualidade do representante", "Cargo ou qualidade de representação (cadastro do cliente).", "sócio-administrador", false),

        new("contratada_nome", CatContratada, "Razão social", "Empresa emissora (Configurações > Empresa).", "Samos Informática Ltda"),
        new("contratada_cnpj", CatContratada, "CNPJ", "CNPJ da empresa emissora.", "00.000.000/0001-00"),
        new("contratada_endereco", CatContratada, "Endereço", "Endereço da empresa emissora.", "Av. Brasil, 1000, Cuiabá, MT"),
        new("contratada_representante", CatContratada, "Representante legal", "Representante que assina pela empresa.", "João Souza"),
        new("contratada_representante_cpf", CatContratada, "CPF do representante", "Documento do representante da empresa.", "529.982.247-25"),
        new("contratada_representante_cargo", CatContratada, "Cargo do representante", "Cargo do representante (padrão: representante legal).", "sócio-administrador", false),
        new("contratada_email", CatContratada, "E-mail", "E-mail do representante da empresa.", "contato@samos.com.br", false),
        new("contratada_telefone", CatContratada, "Telefone", "Telefone do representante da empresa, formatado.", "(65) 3000-0000", false),

        new("produto_nome", CatObjeto, "Produto / sistema", "Nome do produto ou serviço contratado.", "Samos Gestão"),
        new("servicos_descricao", CatObjeto, "Descrição dos serviços", "Texto livre informado no contrato.", "Licença de uso, implantação e suporte."),
        new("estabelecimentos_contratados", CatObjeto, "Estabelecimentos contratados", "Unidades/lojas cobertas pelo contrato.", "Matriz e Filial Centro", false),
        new("cnpjs_vinculados", CatObjeto, "CNPJs vinculados", "CNPJs dos estabelecimentos cobertos pela operação contratada.", "12.345.678/0001-90; 12.345.678/0002-71", false),
        new("carencia_descricao", CatVigencia, "Carência financeira (texto)", "Redação da carência financeira (vazio quando não há carência).", "A CONTRATANTE terá carência financeira ...", false),
        new("condicoes_especiais", CatObjeto, "Condições especiais", "Condições negociadas individualmente. Use {{#condicoes_especiais}}...{{/condicoes_especiais}} para ocultar a seção quando vazio.", "Implantação isenta.", false),
        new("condicoes_financeiras", CatObjeto, "Resumo das condições financeiras", "Bloco gerado com implantação, mensalidade, carência e forma de pagamento.", "- Implantação: R$ 2.000,00 ...", true),
        new("valor_avulso", CatObjeto, "Valor avulso", "Valor total/avulso do contrato (modelos antigos: {{VALOR}}).", "R$ 2.700,00", false),
        new("vencimento_avulso", CatObjeto, "Vencimento avulso", "Vencimento do valor avulso (modelos antigos: {{VENCIMENTO}}).", "05/02/2027", false),

        new("implantacao_valor", CatImplantacao, "Valor da implantação (bruto)", "Valor original (bruto) da implantação, em reais.", "R$ 2.000,00"),
        new("implantacao_extenso", CatImplantacao, "Valor por extenso (bruto)", "Valor bruto da implantação por extenso: mesma base de {implantacao_valor}.", "dois mil reais"),
        new("implantacao_valor_bruto", CatImplantacao, "Valor bruto (explícito)", "Igual a {implantacao_valor}.", "R$ 2.000,00"),
        new("implantacao_valor_extenso", CatImplantacao, "Valor bruto por extenso (explícito)", "Igual a {implantacao_extenso}.", "dois mil reais"),
        new("implantacao_desconto", CatImplantacao, "Desconto concedido", "Desconto sobre a implantação.", "R$ 2.000,00"),
        new("implantacao_valor_liquido", CatImplantacao, "Valor líquido", "Valor original menos o desconto.", "R$ 0,00"),
        new("implantacao_liquido_extenso", CatImplantacao, "Valor líquido por extenso", "Valor líquido da implantação por extenso.", "zero reais"),
        new("implantacao_descricao", CatImplantacao, "Descrição da implantação (texto)", "Frase completa: valor original, desconto, valor líquido e condição. Use em cláusulas no lugar de valores soltos.", "O valor original dos serviços de implantação é de R$ 2.000,00, ...", false),
        new("implantacao_condicao_pagamento", CatImplantacao, "Condição de pagamento (texto)", "Ex.: pagamento à vista; pagamento em 2 parcelas mensais de R$ 1.000,00; implantação isenta de cobrança.", "Pagamento à vista, com vencimento em 05/02/2027", false),
        new("implantacao_parcelas", CatImplantacao, "Número de parcelas", "Quantidade de parcelas da implantação (numérico).", "1"),
        new("implantacao_valor_parcela", CatImplantacao, "Valor da parcela", "Valor da primeira parcela da implantação.", "R$ 1.000,00", false),
        new("implantacao_primeiro_vencimento", CatImplantacao, "Primeiro vencimento", "Vencimento da 1ª parcela (só existe com valor líquido > 0).", "05/02/2027", false),

        new("mensalidade_valor", CatMensalidade, "Valor da mensalidade", "Valor mensal, em reais.", "R$ 500,00"),
        new("mensalidade_vencimento", CatMensalidade, "Dia de vencimento", "Dia do mês dos vencimentos.", "dia 5 de cada mês"),
        new("mensalidade_dia", CatMensalidade, "Dia (número)", "Somente o número do dia (modelos antigos: {{DIA_VENCIMENTO}}).", "5"),
        new("mensalidade_primeiro_vencimento", CatMensalidade, "Primeiro vencimento", "Data do primeiro vencimento da mensalidade.", "05/02/2027"),
        new("mensalidade_forma_pagamento", CatMensalidade, "Forma de pagamento", "PIX ou boleto bancário.", "PIX"),
        new("mensalidade_prazo_meses", CatMensalidade, "Prazo em meses", "Número de meses ou \"indeterminado\" (modelos antigos: {{PRAZO_MESES}}).", "indeterminado", false),
        new("recorrencia_ativa", CatMensalidade, "Recorrência ativa", "Sim/Não: há mensalidade recorrente.", "Sim"),

        new("multa_percentual", CatEncargos, "Multa por atraso", "Percentual (Configurações > Documentos e Contratos).", "2%"),
        new("juros_percentual", CatEncargos, "Juros de mora", "Percentual ao mês.", "1%"),
        new("reajuste_indice", CatEncargos, "Índice de reajuste", "Índice contratual.", "IPCA"),
        new("reajuste_periodicidade", CatEncargos, "Periodicidade do reajuste", "Intervalo entre reajustes.", "12 meses"),
        new("reajuste_minimo_percentual", CatEncargos, "Reajuste mínimo", "Piso percentual do reajuste.", "5%", false),
        new("suspensao_dias", CatEncargos, "Suspensão por inadimplência (dias)", "Dias de atraso para suspensão do acesso.", "5", false),
        new("rescisao_dias", CatEncargos, "Rescisão por inadimplência (dias)", "Dias de atraso para rescisão.", "30", false),

        new("vigencia_inicio", CatVigencia, "Início da vigência", "Data da última assinatura (antes disso: \"data da assinatura\").", "05/02/2027", true, true),
        new("vigencia_prazo", CatVigencia, "Prazo", "Prazo da mensalidade ou prazo indeterminado.", "prazo indeterminado"),
        new("aviso_previo_dias", CatVigencia, "Aviso prévio (dias)", "Dias de aviso prévio para rescisão.", "30"),
        new("contrato_foro", CatVigencia, "Foro", "Foro eleito (Configurações > Documentos e Contratos).", "Comarca de Cuiabá/MT"),
        new("contrato_carencia_inicio", CatVigencia, "Início da carência", "Início da carência financeira.", "05/11/2026", false),
        new("contrato_carencia_fim", CatVigencia, "Fim da carência", "Fim da carência financeira.", "05/02/2027", false),

        new("contrato_data", CatDocumento, "Data do contrato", "Data de emissão.", "30/11/2026"),
        new("contrato_titulo", CatDocumento, "Título", "Título do contrato.", "Licença de uso - PADILHA MODA LTDA"),
        new("contrato_id", CatDocumento, "Número", "Número de referência com 5 dígitos.", "00010"),
        new("contrato_criacao", CatDocumento, "Data de criação", "Data de criação do rascunho.", "30/11/2026"),
        new("contrato_versao_modelo", CatDocumento, "Versão do modelo", "Versão do modelo contratual usado.", "3", false),
        new("contrato_codigo_verificacao", CatDocumento, "Código de verificação", "Código público (modelos antigos: {{CODIGO_VERIFICACAO}}).", "A1B2-C3D4-E5F6"),

        new("contrato_status", CatAssinaturas, "Situação do contrato", "Rascunho, aguardando assinatura, assinado, cancelado ou substituído.", "Aguardando assinatura", true, true),
        new("contrato_hash", CatAssinaturas, "Hash SHA-256", "Hash do conteúdo original (não faz parte do próprio cálculo).", "9f86d0...", true, true),
        new("contratante_assinatura_status", CatAssinaturas, "Assinatura do contratante", "Pendente ou assinado com data/hora.", "Assinado em 06/12/2026 10:15", true, true),
        new("contratada_assinatura_status", CatAssinaturas, "Assinatura da contratada", "Pendente ou assinado com data/hora.", "Pendente", true, true),
        new("contrato_cancelamento", CatAssinaturas, "Cancelamento", "Data do cancelamento, quando houver.", "—", false, true),

        new("vendedor_nome", CatParceria, "Nome do vendedor", "Parceiro comercial.", "Carlos Lima"),
        new("vendedor_documento", CatParceria, "CPF/CNPJ do vendedor", "Documento do parceiro (modelos antigos: {{VENDEDOR_CPF_CNPJ}}).", "529.982.247-25"),
        new("vendedor_email", CatParceria, "E-mail do vendedor", "", "carlos@email.com", false),
        new("vendedor_endereco", CatParceria, "Endereço do vendedor", "", "Rua A, 10", false),
        new("vendedor_pix", CatParceria, "Chave Pix do vendedor", "", "carlos@email.com (e-mail)", false),
        new("comissao_implantacao", CatParceria, "Comissão sobre implantação", "", "30%"),
        new("comissao_mensalidade", CatParceria, "Comissão sobre mensalidade", "", "10%"),
        new("comissao_prazo", CatParceria, "Prazo da comissão", "", "enquanto o cliente permanecer ativo e adimplente")
    };

    private static readonly Dictionary<string, VariableDef> ByKey = All.ToDictionary(v => v.Key, StringComparer.OrdinalIgnoreCase);

    /// <summary>Old upper-case placeholders ({{CLIENTE_NOME}}...) kept working.</summary>
    public static readonly IReadOnlyDictionary<string, string> LegacyAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["CLIENTE_NOME"] = "contratante_nome", ["CLIENTE_CPF_CNPJ"] = "contratante_documento", ["CLIENTE_ENDERECO"] = "contratante_endereco", ["CLIENTE_EMAIL"] = "contratante_email",
        ["EMPRESA_NOME"] = "contratada_nome", ["EMPRESA_CNPJ"] = "contratada_cnpj", ["EMPRESA_ENDERECO"] = "contratada_endereco",
        ["REPRESENTANTE_NOME"] = "contratada_representante", ["REPRESENTANTE_CPF"] = "contratada_representante_cpf", ["REPRESENTANTE_CARGO"] = "contratada_representante_cargo",
        ["SERVICO"] = "produto_nome", ["VALOR"] = "valor_avulso", ["VENCIMENTO"] = "vencimento_avulso", ["DATA_CONTRATO"] = "contrato_data",
        ["VALOR_IMPLANTACAO"] = "implantacao_valor", ["DESCONTO"] = "implantacao_desconto", ["VALOR_IMPLANTACAO_LIQUIDO"] = "implantacao_valor_liquido",
        ["PARCELAS_IMPLANTACAO"] = "implantacao_parcelas", ["VALOR_PARCELA_IMPLANTACAO"] = "implantacao_valor_parcela", ["PRIMEIRO_VENCIMENTO_IMPLANTACAO"] = "implantacao_primeiro_vencimento",
        ["VALOR_MENSALIDADE"] = "mensalidade_valor", ["INICIO_MENSALIDADE"] = "mensalidade_primeiro_vencimento", ["DIA_VENCIMENTO"] = "mensalidade_dia",
        ["PRAZO_MESES"] = "mensalidade_prazo_meses", ["FORMA_PAGAMENTO"] = "mensalidade_forma_pagamento", ["CONDICOES_FINANCEIRAS"] = "condicoes_financeiras",
        ["CODIGO_VERIFICACAO"] = "contrato_codigo_verificacao",
        ["VENDEDOR_NOME"] = "vendedor_nome", ["VENDEDOR_CPF_CNPJ"] = "vendedor_documento", ["VENDEDOR_EMAIL"] = "vendedor_email", ["VENDEDOR_ENDERECO"] = "vendedor_endereco",
        ["VENDEDOR_PIX"] = "vendedor_pix", ["COMISSAO_IMPLANTACAO"] = "comissao_implantacao", ["COMISSAO_MENSALIDADE"] = "comissao_mensalidade", ["COMISSAO_PRAZO"] = "comissao_prazo"
    };

    public static VariableDef? Find(string name) =>
        ByKey.TryGetValue(name, out var d) ? d : LegacyAliases.TryGetValue(name, out var k) ? ByKey[k] : null;

    public static IEnumerable<IGrouping<string, VariableDef>> ByCategory() => All.GroupBy(v => v.Category);
}

/// <summary>Raw (unformatted, unescaped) facts a contract document is built from. Serialised inside the snapshot.</summary>
public class ContractData
{
    public int ContractId { get; set; }
    public string Title { get; set; } = "";
    public DateTime ContractDate { get; set; }
    public DateTime CreatedDate { get; set; }
    public string? VerificationCode { get; set; }
    public int? TemplateVersion { get; set; }

    public string? CustomerName { get; set; }
    public string? CustomerDocument { get; set; }
    public string? CustomerAddress { get; set; }
    public string? CustomerEmail { get; set; }
    public string? CustomerPhone { get; set; }
    public string? CustomerRepresentative { get; set; }
    public string? CustomerRepresentativeDocument { get; set; }
    public string? CustomerRepresentativeRole { get; set; }
    public string? LinkedCnpjs { get; set; }
    public int? SuspensionDays { get; set; }
    public int? TerminationDays { get; set; }
    /// <summary>Effective contractual parameters (with the level each came from), frozen with the document.</summary>
    public EffectiveParams? Params { get; set; }
    public int? ProductId { get; set; }

    public string? CompanyName { get; set; }
    public string? CompanyDocument { get; set; }
    public string? CompanyAddress { get; set; }
    public string? CompanyEmail { get; set; }
    public string? CompanyPhone { get; set; }
    public string? CompanyRepresentative { get; set; }
    public string? CompanyRepresentativeDocument { get; set; }
    public string? CompanyRepresentativeTitle { get; set; }

    public string? ProductName { get; set; }
    public string? ServicesDescription { get; set; }
    public string? Establishments { get; set; }
    public string? SpecialConditions { get; set; }
    public decimal Value { get; set; }
    public DateTime? DueDate { get; set; }

    public decimal ImplementationValue { get; set; }
    public decimal Discount { get; set; }
    public int Installments { get; set; } = 1;
    public DateTime? ImplementationFirstDue { get; set; }
    public decimal MonthlyValue { get; set; }
    public DateTime? MonthlyStart { get; set; }
    public int? MonthlyMonths { get; set; }
    public BillingType BillingType { get; set; } = BillingType.Pix;
    public DateTime? GraceStart { get; set; }
    public DateTime? GraceEnd { get; set; }

    public decimal? LatePenaltyPercent { get; set; }
    public decimal? InterestPercent { get; set; }
    public decimal? AdjustmentMinPercent { get; set; }
    public string? AdjustmentIndex { get; set; }
    public int? AdjustmentMonths { get; set; }
    public int? NoticeDays { get; set; }
    public string? Forum { get; set; }

    public string? SellerName { get; set; }
    public string? SellerDocument { get; set; }
    public string? SellerEmail { get; set; }
    public string? SellerAddress { get; set; }
    public string? SellerPix { get; set; }
    public decimal? SellerImplementationPercent { get; set; }
    public decimal? SellerMonthlyPercent { get; set; }
    public int? SellerCommissionMonths { get; set; }

    public decimal NetImplementation => Math.Max(0, ImplementationValue - Discount);
}

/// <summary>Brazilian formatting helpers.</summary>
public static class ContractFormat
{
    private static readonly CultureInfo Br = new CultureInfo("pt-BR") { NumberFormat = new NumberFormatInfo { NumberDecimalSeparator = ",", NumberGroupSeparator = ".", PercentDecimalSeparator = ",", PercentGroupSeparator = "." } };

    public static string Money(decimal v) => "R$ " + v.ToString("N2", Br);
    public static string Date(DateTime? d) => d?.ToString("dd/MM/yyyy", Br) ?? "";
    public static string Percent(decimal v) => v.ToString("0.####", Br) + "%";

    public static string Document(string? doc)
    {
        var d = DocumentUtil.Digits(doc);
        return d.Length switch
        {
            11 => $"{d[..3]}.{d[3..6]}.{d[6..9]}-{d[9..]}",
            14 => $"{d[..2]}.{d[2..5]}.{d[5..8]}/{d[8..12]}-{d[12..]}",
            _ => (doc ?? "").Trim()
        };
    }

    public static string Phone(string? phone)
    {
        var d = DocumentUtil.Digits(phone);
        if (d.Length is 12 or 13 && d.StartsWith("55")) d = d[2..];
        return d.Length switch
        {
            11 => $"({d[..2]}) {d[2..7]}-{d[7..]}",
            10 => $"({d[..2]}) {d[2..6]}-{d[6..]}",
            _ => (phone ?? "").Trim()
        };
    }

    public static string Ordinary(string? s) => s?.Trim() ?? "";
}

/// <summary>Currency amounts written out in Portuguese ("dois mil reais").</summary>
public static class NumberToWords
{
    private static readonly string[] Units = { "zero", "um", "dois", "três", "quatro", "cinco", "seis", "sete", "oito", "nove", "dez", "onze", "doze", "treze", "quatorze", "quinze", "dezesseis", "dezessete", "dezoito", "dezenove" };
    private static readonly string[] Tens = { "", "", "vinte", "trinta", "quarenta", "cinquenta", "sessenta", "setenta", "oitenta", "noventa" };
    private static readonly string[] Hundreds = { "", "cento", "duzentos", "trezentos", "quatrocentos", "quinhentos", "seiscentos", "setecentos", "oitocentos", "novecentos" };

    private static string Below1000(int n)
    {
        if (n == 0) return "";
        if (n == 100) return "cem";
        var parts = new List<string>();
        if (n >= 100) parts.Add(Hundreds[n / 100]);
        var r = n % 100;
        if (r > 0) parts.Add(r < 20 ? Units[r] : Tens[r / 10] + (r % 10 > 0 ? " e " + Units[r % 10] : ""));
        return string.Join(" e ", parts);
    }

    public static string Integer(long n)
    {
        if (n == 0) return "zero";
        var groups = new List<(long Value, string Text)>();
        var scales = new[] { ("", ""), ("mil", "mil"), ("milhão", "milhões"), ("bilhão", "bilhões"), ("trilhão", "trilhões") };
        var i = 0;
        for (var rest = n; rest > 0; rest /= 1000, i++)
        {
            var g = (int)(rest % 1000);
            if (g == 0) continue;
            string text;
            if (i == 1) text = g == 1 ? "mil" : Below1000(g) + " mil";
            else if (i >= 2) text = Below1000(g) + " " + (g == 1 ? scales[i].Item1 : scales[i].Item2);
            else text = Below1000(g);
            groups.Insert(0, (g, text));
        }
        var sb = new StringBuilder();
        for (var k = 0; k < groups.Count; k++)
        {
            if (k > 0)
            {
                var last = k == groups.Count - 1;
                var v = groups[k].Value;
                sb.Append(last && (v < 100 || v % 100 == 0) ? " e " : " ");
            }
            sb.Append(groups[k].Text);
        }
        return sb.ToString();
    }

    public static string Currency(decimal amount)
    {
        var cents = (long)Math.Round(Math.Abs(amount) * 100m, MidpointRounding.AwayFromZero);
        var reais = cents / 100; var cts = (int)(cents % 100);
        var parts = new List<string>();
        if (reais > 0 || cts == 0)
        {
            var words = Integer(reais);
            // "um milhão de reais": the "de" appears when only millions/billions (no thousands or units) remain
            var de = reais >= 1_000_000 && reais % 1_000_000 == 0 ? " de" : "";
            parts.Add($"{words}{de} {(reais == 1 ? "real" : "reais")}");
        }
        if (cts > 0) parts.Add($"{Integer(cts)} {(cts == 1 ? "centavo" : "centavos")}");
        return string.Join(" e ", parts);
    }
}

public record TemplateResolution(string Text, IReadOnlyList<string> Unknown, IReadOnlyList<VariableDef> MissingRequired,
    IReadOnlyList<string> Used, IReadOnlyList<string> Structure)
{
    public bool Ok => Unknown.Count == 0 && MissingRequired.Count == 0 && Structure.Count == 0;

    /// <summary>Message naming exactly what must be fixed before the contract can be sent.</summary>
    public string Describe()
    {
        var sb = new List<string>();
        if (MissingRequired.Count > 0)
            sb.Add("Campos obrigatórios sem valor: " + string.Join(", ", MissingRequired.Select(m => $"{{{m.Key}}} ({m.Label} — {Where(m)})")) + ".");
        if (Unknown.Count > 0) sb.Add("Variáveis desconhecidas no modelo: " + string.Join(", ", Unknown.Select(u => "{" + u + "}")) + ".");
        if (Structure.Count > 0) sb.Add(string.Join(" ", Structure));
        return string.Join(" ", sb);
    }

    private static string Where(VariableDef d) => d.Category switch
    {
        ContractVariables.CatContratante => "complete o cadastro do cliente ou os dados do contrato",
        ContractVariables.CatContratada => "complete Configurações > Empresa",
        ContractVariables.CatEncargos or ContractVariables.CatVigencia when d.Key is not ("contrato_carencia_inicio" or "contrato_carencia_fim") => "complete Configurações > Documentos e Contratos > Condições padrão",
        _ => "complete os dados do contrato"
    };
}

/// <summary>The single resolver used by preview, signing page and PDF.</summary>
public static class ContractTemplateEngine
{
    private static readonly Regex Token = new(@"\{\{\s*([#/^]?)\s*([A-Za-z_][A-Za-z0-9_]*)\s*\}\}|\{\s*([A-Za-z_][A-Za-z0-9_]*)\s*\}", RegexOptions.Compiled);
    private static readonly Regex Section = new(@"\{\{\s*([#^])\s*([A-Za-z_][A-Za-z0-9_]*)\s*\}\}(.*?)\{\{\s*/\s*\2\s*\}\}", RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);

    /// <summary>Makes a user-controlled value harmless inside markdown (no formatting, no raw HTML, no placeholder re-expansion).</summary>
    public static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var lines = value.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var sb = new StringBuilder();
        for (var li = 0; li < lines.Length; li++)
        {
            var line = new string(lines[li].Where(ch => ch == '\t' || !char.IsControl(ch)).ToArray()).TrimEnd();
            if (li > 0) sb.Append('\n');
            if (Regex.IsMatch(line, @"^\s*[-+=#>]")) sb.Append('\\');
            var listMark = Regex.Match(line, @"^\s*\d+([.)])(?=\s)");
            var listMarkIdx = listMark.Success ? listMark.Groups[1].Index : -1;
            for (var i = 0; i < line.Length; i++)
            {
                var ch = line[i];
                if (i == listMarkIdx || "\\`*_[]<>|~&{}".IndexOf(ch) >= 0) sb.Append('\\');
                sb.Append(ch);
            }
        }
        return sb.ToString().Trim('\n');
    }

    private static string Canon(string name) => ContractVariables.Find(name)?.Key ?? name.ToLowerInvariant();

    /// <summary>Static analysis used by the template editor (no data needed).</summary>
    public static TemplateResolution Analyze(string body)
    {
        var unknown = new List<string>(); var used = new List<string>(); var structure = new List<string>();
        foreach (Match m in Token.Matches(body))
        {
            var name = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
            var def = ContractVariables.Find(name);
            if (def == null) { if (!unknown.Contains(name, StringComparer.OrdinalIgnoreCase)) unknown.Add(name); }
            else if (!used.Contains(def.Key)) used.Add(def.Key);
        }
        var opens = Regex.Matches(body, @"\{\{\s*[#^]\s*([A-Za-z_]\w*)\s*\}\}").Select(x => x.Groups[1].Value.ToLowerInvariant()).OrderBy(x => x).ToList();
        var closes = Regex.Matches(body, @"\{\{\s*/\s*([A-Za-z_]\w*)\s*\}\}").Select(x => x.Groups[1].Value.ToLowerInvariant()).OrderBy(x => x).ToList();
        if (!opens.SequenceEqual(closes)) structure.Add("Há blocos {{#campo}} ... {{/campo}} sem fechamento correspondente.");
        var required = used.Select(u => ContractVariables.Find(u)!).Where(d => d.Required && !d.Volatile).ToList();
        return new TemplateResolution(body, unknown, required, used, structure);
    }

    /// <summary>
    /// Resolves a template. <paramref name="values"/> maps canonical keys to markdown-safe text; a missing/blank value is "absent".
    /// Absent required variables and unknown placeholders stay visible in the text and are reported; absent optional ones disappear.
    /// Volatile variables (status, hash, signature states) are left untouched for <see cref="ResolveVolatile"/>.
    /// </summary>
    public static TemplateResolution Resolve(string template, IReadOnlyDictionary<string, string?> values)
    {
        var unknown = new List<string>(); var missing = new List<VariableDef>(); var used = new List<string>();
        var structure = Analyze(template).Structure.ToList();
        var text = template.Replace("\r\n", "\n").Replace('\r', '\n');

        string Value(string key) => values.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v! : "";

        for (var pass = 0; pass < 6; pass++)
        {
            var next = Section.Replace(text, m =>
            {
                var def = ContractVariables.Find(m.Groups[2].Value);
                if (def == null) { if (!unknown.Contains(m.Groups[2].Value, StringComparer.OrdinalIgnoreCase)) unknown.Add(m.Groups[2].Value); return m.Value; }
                if (def.Volatile) return m.Value;
                var has = Value(def.Key).Length > 0;
                return (m.Groups[1].Value == "#") == has ? m.Groups[3].Value.Trim('\n') : "";
            });
            if (next == text) break;
            text = next;
        }

        var output = new List<string>();
        foreach (var line in text.Split('\n'))
        {
            var removedByEmpty = false;
            var replaced = Token.Replace(line, m =>
            {
                if (m.Groups[1].Success && m.Groups[1].Value.Length > 0) return m.Value; // stray block marker (already reported)
                var name = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
                if (m.Groups[2].Success && m.Groups[1].Value == "/") return m.Value;
                var def = ContractVariables.Find(name);
                if (def == null) { if (!unknown.Contains(name, StringComparer.OrdinalIgnoreCase)) unknown.Add(name); return m.Value; }
                if (!used.Contains(def.Key)) used.Add(def.Key);
                if (def.Volatile) return "{" + def.Key + "}";
                var v = Value(def.Key);
                if (v.Length > 0) return v;
                if (def.Required) { if (missing.All(x => x.Key != def.Key)) missing.Add(def); return m.Value; }
                removedByEmpty = true;
                return "";
            });
            if (removedByEmpty && string.IsNullOrWhiteSpace(replaced)) continue;
            output.Add(replaced);
        }
        var result = string.Join("\n", output);
        result = Regex.Replace(result, @"\n{3,}", "\n\n").Trim();
        return new TemplateResolution(result, unknown, missing, used, structure);
    }

    /// <summary>Second pass at display time: fills the volatile placeholders from mutable metadata.</summary>
    public static string ResolveVolatile(string text, IReadOnlyDictionary<string, string> volatileValues) =>
        Token.Replace(text, m =>
        {
            if (m.Groups[1].Success && m.Groups[1].Value.Length > 0) return m.Value;
            var name = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
            var def = ContractVariables.Find(name);
            return def is { Volatile: true } && volatileValues.TryGetValue(def.Key, out var v) ? Escape(v) : m.Value;
        });

    /// <summary>Whether any volatile token remains (used to hide the unresolved marker).</summary>
    public static bool HasVolatile(string text) => Token.Matches(text).Any(m => ContractVariables.Find(m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value) is { Volatile: true });
}

/// <summary>Turns <see cref="ContractData"/> into the markdown-safe value map the engine consumes.</summary>
public static class ContractValues
{
    private static string? E(string? s) => string.IsNullOrWhiteSpace(s) ? null : ContractTemplateEngine.Escape(s.Trim());

    public static string FinancialMarkdown(ContractData d, string indefiniteWord = "por prazo indeterminado")
    {
        var lines = new List<string>();
        var net = d.NetImplementation;
        if (d.ImplementationValue > 0)
        {
            var parts = BillingPlan.Split(net, d.Installments);
            var s = $"**Implantação:** valor de {ContractFormat.Money(d.ImplementationValue)}";
            if (d.Discount > 0) s += net == 0
                ? $", com desconto integral de {ContractFormat.Money(d.Discount)}; valor líquido de {ContractFormat.Money(0)} (zero reais), sem cobrança."
                : $", com desconto negociado de {ContractFormat.Money(d.Discount)}, totalizando {ContractFormat.Money(net)}";
            if (net > 0)
                s += parts.Length > 1
                    ? $", pago em {parts.Length} parcelas mensais de {ContractFormat.Money(parts[0])}" + (parts.Distinct().Count() > 1 ? " (a primeira parcela absorve eventual diferença de centavos)" : "") + $", a primeira com vencimento em {ContractFormat.Date(d.ImplementationFirstDue)}."
                    : $", com vencimento em {ContractFormat.Date(d.ImplementationFirstDue)}.";
            else if (d.Discount <= 0) s += ".";
            lines.Add(s);
        }
        if (d.MonthlyValue > 0)
            lines.Add($"**Mensalidade:** {ContractFormat.Money(d.MonthlyValue)} por mês, com primeiro vencimento em {ContractFormat.Date(d.MonthlyStart)} e demais no dia {d.MonthlyStart?.Day} de cada mês, " +
                      (d.MonthlyMonths.HasValue ? $"por {d.MonthlyMonths} mês(es)." : indefiniteWord + "."));
        if (d.GraceEnd.HasValue)
            lines.Add($"**Carência financeira:** {(d.GraceStart.HasValue ? $"de {ContractFormat.Date(d.GraceStart)} " : "até ")}{(d.GraceStart.HasValue ? "a " : "")}{ContractFormat.Date(d.GraceEnd)}, sem cobranças nesse período.");
        if (d.ImplementationValue <= 0 && d.MonthlyValue <= 0) lines.Add($"**Valor:** {ContractFormat.Money(d.Value)}" + (d.DueDate.HasValue ? $", com vencimento em {ContractFormat.Date(d.DueDate)}." : "."));
        lines.Add("**Forma de pagamento:** " + (d.BillingType == BillingType.Pix ? "PIX" : "boleto bancário") + ", por cobrança emitida pela CONTRATADA.");
        return string.Join("\n", lines.Select(l => "- " + l));
    }

    private static string Money(decimal v) => ContractFormat.Money(v);

    /// <summary>Full sentence about the implantation: gross, discount, net (all with the same financial base) and the payment condition.</summary>
    public static string? ImplementationDescription(ContractData d)
    {
        if (d.ImplementationValue <= 0) return "Não há valor de implantação contratado.";
        var net = d.NetImplementation;
        if (d.Discount <= 0)
            return $"O valor dos serviços de implantação é de {Money(d.ImplementationValue)} ({NumberToWords.Currency(d.ImplementationValue)}). {PaymentCondition(d)}.";
        if (net == 0)
            return $"O valor original dos serviços de implantação é de {Money(d.ImplementationValue)}, sobre o qual foi concedido desconto comercial integral, resultando em valor líquido de {Money(0)} ({NumberToWords.Currency(0)}), não havendo obrigação financeira referente à implantação.";
        return $"O valor original dos serviços de implantação é de {Money(d.ImplementationValue)}, sobre o qual foi concedido desconto comercial de {Money(d.Discount)}, resultando em valor líquido de {Money(net)} ({NumberToWords.Currency(net)}). {PaymentCondition(d)}.";
    }

    /// <summary>Readable payment condition (never a bare number).</summary>
    public static string? PaymentCondition(ContractData d)
    {
        if (d.ImplementationValue <= 0) return null;
        var net = d.NetImplementation;
        if (net == 0) return d.Discount > 0 ? "Implantação integralmente bonificada, sem cobrança" : "Implantação isenta de cobrança";
        var due = d.ImplementationFirstDue.HasValue ? $", com vencimento em {ContractFormat.Date(d.ImplementationFirstDue)}" : "";
        if (d.Installments <= 1) return "Pagamento à vista" + due;
        var parts = BillingPlan.Split(net, d.Installments);
        return parts.Distinct().Count() == 1
            ? $"Pagamento em {parts.Length} parcelas mensais de {Money(parts[0])}, a primeira{due.Replace(", com", " com")}"
            : $"Pagamento em {parts.Length} parcelas mensais, conforme cronograma financeiro, a primeira de {Money(parts[0])}{due.Replace(", com", " com")}";
    }

    public static string? GraceDescription(ContractData d)
    {
        if (!d.GraceEnd.HasValue) return null;
        var period = d.GraceStart.HasValue ? $"de {ContractFormat.Date(d.GraceStart)} a {ContractFormat.Date(d.GraceEnd)}, inclusive" : $"até {ContractFormat.Date(d.GraceEnd)}, inclusive";
        var first = d.MonthlyStart.HasValue ? $" ({ContractFormat.Date(d.MonthlyStart)})" : "";
        return $"A CONTRATANTE terá carência financeira sobre o licenciamento mensal até a data estabelecida nas condições comerciais especiais ({period}), não sendo exigíveis mensalidades referentes ao período de carência. O primeiro vencimento observará a data expressamente acordada entre as partes{first}.";
    }

    /// <summary>Appended section (built from placeholders, so values stay escaped by the single resolver). Null when nothing special was negotiated.</summary>
    public static string? SpecialSection(ContractData d, string body = "")
    {
        bool Has(string key) => Regex.IsMatch(body, @"\{\{?\s*[#^]?\s*" + key + @"\s*\}\}?", RegexOptions.IgnoreCase);
        var hasSpecial = Has("condicoes_especiais");
        var paras = new List<string>();
        if (!hasSpecial && !string.IsNullOrWhiteSpace(d.SpecialConditions)) paras.Add("{condicoes_especiais}");
        if (d.Discount > 0 && !Has("implantacao_descricao")) paras.Add("{implantacao_descricao}");
        if (d.GraceEnd.HasValue && !Has("carencia_descricao")) paras.Add("{carencia_descricao}");
        if (paras.Count == 0) return null;
        paras.Add("As condições comerciais especiais acima, expressamente aceitas pelas partes, prevalecem sobre quaisquer cláusulas gerais deste contrato com elas incompatíveis.");
        return "# CONDIÇÕES COMERCIAIS ESPECIAIS" + (hasSpecial ? " (COMPLEMENTO)" : "") + "\n\n" + string.Join("\n\n", paras);
    }

    /// <summary>Template body plus the special-conditions section when the template does not already place the negotiated terms.</summary>
    public static string ComposeBody(string body, ContractData d)
    {
        var sec = SpecialSection(d, body);
        return sec == null ? body : body.TrimEnd() + "\n\n" + sec + "\n";
    }

    public static Dictionary<string, string?> Build(ContractData d)
    {
        var net = d.NetImplementation;
        var inst = BillingPlan.Split(net, d.Installments);
        var monthly = d.MonthlyValue > 0;
        string? Pct(decimal? v) => v.HasValue ? ContractFormat.Percent(v.Value) : null;
        var map = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["contratante_nome"] = E(d.CustomerName), ["contratante_documento"] = E(ContractFormat.Document(d.CustomerDocument)), ["contratante_endereco"] = E(d.CustomerAddress),
            ["contratante_email"] = E(d.CustomerEmail), ["contratante_telefone"] = E(ContractFormat.Phone(d.CustomerPhone)),
            ["contratante_representante"] = E(d.CustomerRepresentative), ["contratante_representante_cpf"] = E(ContractFormat.Document(d.CustomerRepresentativeDocument)),
            ["contratada_nome"] = E(d.CompanyName), ["contratada_cnpj"] = E(ContractFormat.Document(d.CompanyDocument)), ["contratada_endereco"] = E(d.CompanyAddress),
            ["contratada_representante"] = E(d.CompanyRepresentative), ["contratada_representante_cpf"] = E(ContractFormat.Document(d.CompanyRepresentativeDocument)),
            ["contratada_representante_cargo"] = E(d.CompanyRepresentativeTitle) ?? "representante legal",
            ["contratada_email"] = E(d.CompanyEmail), ["contratada_telefone"] = E(ContractFormat.Phone(d.CompanyPhone)),
            ["produto_nome"] = E(d.ProductName), ["servicos_descricao"] = E(d.ServicesDescription), ["estabelecimentos_contratados"] = E(d.Establishments),
            ["condicoes_especiais"] = E(d.SpecialConditions), ["condicoes_financeiras"] = FinancialMarkdown(d),
            ["valor_avulso"] = d.Value > 0 ? ContractFormat.Money(d.Value) : null, ["vencimento_avulso"] = d.DueDate.HasValue ? ContractFormat.Date(d.DueDate) : null,
            ["implantacao_valor"] = ContractFormat.Money(d.ImplementationValue), ["implantacao_extenso"] = NumberToWords.Currency(d.ImplementationValue),
            ["implantacao_valor_bruto"] = ContractFormat.Money(d.ImplementationValue), ["implantacao_valor_extenso"] = NumberToWords.Currency(d.ImplementationValue),
            ["implantacao_liquido_extenso"] = NumberToWords.Currency(net),
            ["implantacao_descricao"] = ImplementationDescription(d), ["implantacao_condicao_pagamento"] = PaymentCondition(d),
            ["carencia_descricao"] = GraceDescription(d),
            ["contratante_representante_cargo"] = E(d.CustomerRepresentativeRole), ["cnpjs_vinculados"] = E(d.LinkedCnpjs),
            ["suspensao_dias"] = d.SuspensionDays?.ToString(CultureInfo.InvariantCulture), ["rescisao_dias"] = d.TerminationDays?.ToString(CultureInfo.InvariantCulture),
            ["implantacao_desconto"] = ContractFormat.Money(d.Discount), ["implantacao_valor_liquido"] = ContractFormat.Money(net),
            ["implantacao_parcelas"] = d.Installments.ToString(CultureInfo.InvariantCulture),
            ["implantacao_valor_parcela"] = net > 0 ? ContractFormat.Money(inst[0]) : null,
            ["implantacao_primeiro_vencimento"] = net > 0 && d.ImplementationFirstDue.HasValue ? ContractFormat.Date(d.ImplementationFirstDue) : null,
            ["mensalidade_valor"] = ContractFormat.Money(d.MonthlyValue),
            ["mensalidade_vencimento"] = monthly && d.MonthlyStart.HasValue ? $"dia {d.MonthlyStart.Value.Day} de cada mês" : null,
            ["mensalidade_dia"] = monthly && d.MonthlyStart.HasValue ? d.MonthlyStart.Value.Day.ToString(CultureInfo.InvariantCulture) : null,
            ["mensalidade_primeiro_vencimento"] = monthly && d.MonthlyStart.HasValue ? ContractFormat.Date(d.MonthlyStart) : null,
            ["mensalidade_forma_pagamento"] = d.BillingType == BillingType.Pix ? "PIX" : "boleto bancário",
            ["mensalidade_prazo_meses"] = d.MonthlyMonths?.ToString(CultureInfo.InvariantCulture) ?? "indeterminado",
            ["recorrencia_ativa"] = monthly ? "Sim" : "Não",
            ["multa_percentual"] = Pct(d.LatePenaltyPercent), ["juros_percentual"] = Pct(d.InterestPercent), ["reajuste_indice"] = E(d.AdjustmentIndex),
            ["reajuste_periodicidade"] = d.AdjustmentMonths.HasValue ? $"{d.AdjustmentMonths} {(d.AdjustmentMonths == 1 ? "mês" : "meses")}" : null,
            ["reajuste_minimo_percentual"] = Pct(d.AdjustmentMinPercent),
            ["vigencia_prazo"] = d.MonthlyMonths.HasValue ? $"{d.MonthlyMonths} {(d.MonthlyMonths == 1 ? "mês" : "meses")}" : "prazo indeterminado",
            ["aviso_previo_dias"] = d.NoticeDays?.ToString(CultureInfo.InvariantCulture), ["contrato_foro"] = E(d.Forum),
            ["contrato_carencia_inicio"] = ContractFormat.Date(d.GraceStart) is { Length: > 0 } gs ? gs : null,
            ["contrato_carencia_fim"] = ContractFormat.Date(d.GraceEnd) is { Length: > 0 } ge ? ge : null,
            ["contrato_data"] = ContractFormat.Date(d.ContractDate), ["contrato_titulo"] = E(d.Title), ["contrato_id"] = d.ContractId.ToString("D5", CultureInfo.InvariantCulture),
            ["contrato_criacao"] = ContractFormat.Date(d.CreatedDate), ["contrato_versao_modelo"] = d.TemplateVersion?.ToString(CultureInfo.InvariantCulture),
            ["contrato_codigo_verificacao"] = E(d.VerificationCode),
            ["vendedor_nome"] = E(d.SellerName), ["vendedor_documento"] = E(ContractFormat.Document(d.SellerDocument)), ["vendedor_email"] = E(d.SellerEmail),
            ["vendedor_endereco"] = E(d.SellerAddress),
            ["vendedor_pix"] = string.IsNullOrWhiteSpace(d.SellerPix) ? "a ser informada pelo PARCEIRO" : E(d.SellerPix),
            ["comissao_implantacao"] = Pct(d.SellerImplementationPercent ?? 0), ["comissao_mensalidade"] = Pct(d.SellerMonthlyPercent ?? 0),
            ["comissao_prazo"] = d.SellerCommissionMonths is { } cm ? $"pelos primeiros {cm} mês(es) de cada cliente" : "enquanto o cliente permanecer ativo e adimplente"
        };
        return map;
    }
}
