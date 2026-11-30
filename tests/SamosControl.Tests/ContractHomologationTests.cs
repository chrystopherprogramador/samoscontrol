using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SamosControl.Application;
using SamosControl.Domain;
using SamosControl.Infrastructure;
using SamosControl.Integrations;

namespace SamosControl.Tests;

/// <summary>Final homologation round, using contract nº 00011 (PADILHA MODA LTDA) as the reference scenario. Providers are fakes: no real charge or message is ever sent.</summary>
public class ContractHomologationTests
{
    private const string Cpf = "529.982.247-25";
    private static DateTime D(int y, int m, int d) => new(y, m, d, 0, 0, 0, DateTimeKind.Utc);

    private static (TestHost host, FakeAsaas asaas, FakeEvolution evo) NewHost()
    {
        var asaas = new FakeAsaas(); var evo = new FakeEvolution();
        var h = new TestHost(configure: s => { s.AddSingleton<IAsaasIntegration>(asaas); s.AddSingleton<IEvolutionApiIntegration>(evo); });
        return (h, asaas, evo);
    }

    private static async Task SetAsync(IServiceProvider sp, params (string Key, string Value)[] values)
    {
        var db = sp.GetRequiredService<AppDbContext>(); var st = sp.GetRequiredService<SettingsService>();
        foreach (var (k, v) in values) await st.SetAsync(db, k, v);
    }

    private static Task CompanyAsync(IServiceProvider sp, bool owner = false) => SetAsync(sp,
        (SettingKeys.CompanyName, "SAMOS INFORMÁTICA LTDA"), (SettingKeys.CompanyDocument, "11222333000181"), (SettingKeys.CompanyAddress, "Rua das Flores, 10, Goiânia, GO"),
        (SettingKeys.OwnerName, owner ? "João da Silva" : ""), (SettingKeys.OwnerDocument, "52998224725"), (SettingKeys.OwnerPhone, owner ? "62999990001" : ""));

    private static Customer Padilha() => new()
    {
        Name = "PADILHA MODA LTDA", Document = "11.222.333/0001-81", Email = "padilha@moda.example", WhatsApp = "62999990000", Phone = "6232221111",
        Address = "Av. Brasil, 500", City = "Goiânia", State = "GO", LegalRepresentative = "Maria Padilha", LegalRepresentativeDocument = Cpf, LegalRepresentativeRole = "Sócia-administradora"
    };

    // 00011 as it was found: full discount, grace 05/11–01/12/2026, first due 05/12/2026.
    private static ContractTerms Case00011() => new(2000m, 2000m, 1, null, 500m, D(2026, 12, 5), null, BillingType.Pix, D(2026, 11, 5), D(2026, 12, 1),
        ServicesDescription: "Licenciamento de uso, hospedagem, suporte e atualizações.", ProductName: "Axis ERP – Licenciamento SaaS");

    private static async Task<Contract> NewAsync(IServiceProvider sp, string body, ContractTerms? terms, string? templateParams = null)
    {
        var db = sp.GetRequiredService<AppDbContext>();
        var tpl = new ContractTemplate { Name = "T" + Guid.NewGuid().ToString("N")[..6], Body = body, ParamsJson = templateParams };
        var cust = Padilha();
        db.ContractTemplates.Add(tpl); db.Customers.Add(cust);
        await db.SaveChangesAsync();
        return await sp.GetRequiredService<ContractService>().CreateAsync(tpl.Id, cust.Id, "Contrato 00011", terms?.ProductName, 0, null, terms);
    }

    private const string Clauses = "# Contrato\n**Produto:** {produto_nome}\n\n{servicos_descricao}\n\n5.1 {implantacao_valor} ({implantacao_extenso}); líquido {implantacao_liquido_extenso}.\n\n5.2 {implantacao_condicao_pagamento}\n\n" +
        "Multa {multa_percentual}, juros {juros_percentual}, {reajuste_indice} a cada {reajuste_periodicidade}, aviso {aviso_previo_dias}, foro {contrato_foro}.\n\n{{CONDICOES_FINANCEIRAS}}";

    [Fact]
    public async Task Contract00011_NumericAndWrittenAmountsShareTheSameBase_AndFullDiscountIsExplicit()
    {
        var (h, _, _) = NewHost(); using var _h = h; using var sc = h.Scope();
        var c = await NewAsync(sc.ServiceProvider, Clauses + "\n\n{implantacao_descricao}", Case00011());
        Assert.Contains("R$ 2.000,00 (dois mil reais)", c.RenderedText);
        Assert.DoesNotContain("R$ 2.000,00 (zero reais)", c.RenderedText);
        Assert.Contains("líquido zero reais", c.RenderedText);
        Assert.Contains("O valor original dos serviços de implantação é de R$ 2.000,00, sobre o qual foi concedido desconto comercial integral, resultando em valor líquido de R$ 0,00 (zero reais), não havendo obrigação financeira referente à implantação.", c.RenderedText);
        Assert.Contains("integralmente bonificada", c.RenderedText);
        Assert.DoesNotMatch(@"5\.2 1\s*$", c.RenderedText);
    }

    [Fact]
    public async Task Contract00011_SettingsBasedVariables_FallBackToInitialParameters_WhenNothingIsConfigured()
    {
        var (h, _, _) = NewHost(); using var _h = h; using var sc = h.Scope();
        var c = await NewAsync(sc.ServiceProvider, Clauses, Case00011());
        Assert.Contains("Multa 2%", c.RenderedText);
        Assert.Contains("juros 1%", c.RenderedText);
        Assert.Contains("IPCA", c.RenderedText);
        Assert.Contains("aviso 30", c.RenderedText);
        Assert.Contains("foro Goiânia/GO", c.RenderedText);
        Assert.Contains("Axis ERP – Licenciamento SaaS", c.RenderedText);
        Assert.Contains("Licenciamento de uso, hospedagem", c.RenderedText);
        Assert.DoesNotMatch(@"\{[a-z_]+\}", c.RenderedText);
    }

    [Fact]
    public void Parameters_Precedence_ContractOverTemplateOverGlobalOverInitial()
    {
        var global = new ContractParams { LatePenalty = 3m, Forum = "Anápolis/GO" };
        var template = new ContractParams { LatePenalty = 4m, Interest = 2m };
        var contract = new ContractParams { LatePenalty = 5m };
        var e = ContractParameters.Resolve(global, template, contract);
        Assert.Equal(5m, e.LatePenalty); Assert.Equal("Contrato", e.Sources["multa"]);
        Assert.Equal(2m, e.Interest); Assert.Equal("Modelo", e.Sources["juros"]);
        Assert.Equal("Anápolis/GO", e.Forum); Assert.Equal("Global", e.Sources["foro"]);
        Assert.Equal("IPCA", e.AdjustIndex); Assert.Equal("Padrao", e.Sources["indice"]);
        Assert.Equal(5m, e.AdjustMin); Assert.Equal(5, e.SuspensionDays); Assert.Equal(30, e.TerminationDays);
    }

    [Fact]
    public async Task Parameters_AreFrozenInTheSnapshot_GlobalChangesDoNotAlterSentContracts()
    {
        var (h, _, _) = NewHost(); using var _h = h; using var sc = h.Scope();
        await CompanyAsync(sc.ServiceProvider);
        await SetAsync(sc.ServiceProvider, (SettingKeys.ContractForum, "Goiânia/GO"));
        var db = sc.ServiceProvider.GetRequiredService<AppDbContext>(); var svc = sc.ServiceProvider.GetRequiredService<ContractService>();
        var c = await NewAsync(sc.ServiceProvider, Clauses, Case00011() with { Params = new ContractParams { LatePenalty = 3m } });
        await svc.SendForSignatureAsync(c.Id, true);
        await SetAsync(sc.ServiceProvider, (SettingKeys.ContractForum, "Brasília/DF"), (SettingKeys.ContractLatePenalty, "9"));
        var tpl = await db.ContractTemplates.FirstAsync(); tpl.Body = "# Outro\nTexto alterado"; await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        c = await db.Contracts.Include(x => x.Parties).ThenInclude(p => p.Signature).FirstAsync(x => x.Id == c.Id);
        var shown = ContractService.DisplayText(c);
        Assert.Contains("Multa 3%", shown); Assert.Contains("foro Goiânia/GO", shown);
        Assert.DoesNotContain("Brasília", shown); Assert.DoesNotContain("Texto alterado", shown);
    }

    [Fact]
    public async Task SpecialConditions_AreInTheSignedText_WithPrevalenceClause_AndChangeTheHash()
    {
        var (h, _, _) = NewHost(); using var _h = h; using var sc = h.Scope();
        await CompanyAsync(sc.ServiceProvider);
        var svc = sc.ServiceProvider.GetRequiredService<ContractService>();
        var t = Case00011() with { SpecialConditions = "Carência até 04/02/2027, inclusive.", GraceStart = D(2026, 11, 5), GraceEnd = D(2027, 2, 4), MonthlyStart = D(2027, 2, 5) };
        var c = await NewAsync(sc.ServiceProvider, "# Contrato\n{{CONDICOES_FINANCEIRAS}}", t);
        Assert.Contains("CONDIÇÕES COMERCIAIS ESPECIAIS", c.RenderedText.ToUpperInvariant());
        Assert.Contains("Carência até 04/02/2027, inclusive.", c.RenderedText);
        Assert.Contains("prevalec", c.RenderedText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("carência financeira", c.RenderedText, StringComparison.OrdinalIgnoreCase);
        await svc.SendForSignatureAsync(c.Id, true);
        var sent = await sc.ServiceProvider.GetRequiredService<AppDbContext>().Contracts.AsNoTracking().FirstAsync(x => x.Id == c.Id);
        var rev = await svc.CreateRevisionAsync(c.Id, t with { SpecialConditions = "Carência até 04/03/2027, inclusive." }, "teste");
        await svc.SendForSignatureAsync(rev.Id, true);
        var db = sc.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.NotEqual(sent.DocumentHash, (await db.Contracts.FindAsync(rev.Id))!.DocumentHash);
    }

    [Fact]
    public async Task Grace_Validations_RejectIncoherentDates_AndTheDraftCanBeCorrectedToTheNegotiatedTerms()
    {
        var (h, _, _) = NewHost(); using var _h = h; using var sc = h.Scope();
        var svc = sc.ServiceProvider.GetRequiredService<ContractService>();
        Assert.Throws<ArgumentException>(() => ContractService.ValidateTerms(Case00011() with { GraceStart = D(2026, 12, 10), GraceEnd = D(2026, 12, 1) }));
        Assert.Throws<ArgumentException>(() => ContractService.ValidateTerms(Case00011() with { MonthlyStart = D(2026, 12, 1) }));

        var c = await NewAsync(sc.ServiceProvider, Clauses, Case00011());
        await svc.UpdateDraftAsync(c.Id, Case00011() with { GraceEnd = D(2027, 2, 4), MonthlyStart = D(2027, 2, 5) }, null, "admin");
        var db = sc.ServiceProvider.GetRequiredService<AppDbContext>(); db.ChangeTracker.Clear();
        var fixedDraft = await db.Contracts.FirstAsync(x => x.Id == c.Id);
        Assert.Equal(D(2027, 2, 4), fixedDraft.GraceEnd); Assert.Equal(D(2027, 2, 5), fixedDraft.MonthlyStart);
        Assert.Contains("05/02/2027", fixedDraft.RenderedText);
        var plan = BillingPlan.Build(fixedDraft, D(2027, 6, 30));
        Assert.DoesNotContain(plan, p => p.Kind == BillingPlan.Implementation);
        Assert.All(plan, p => Assert.True(p.Due >= D(2027, 2, 5)));
        Assert.All(plan, p => Assert.Equal(5, p.Due.Day));
    }

    [Fact]
    public async Task Validator_BlocksSending_ListingTheFieldAndWhereToFixIt_AndBackendEnforcesIt()
    {
        var (h, _, _) = NewHost(); using var _h = h; using var sc = h.Scope();
        var svc = sc.ServiceProvider.GetRequiredService<ContractService>();
        var c = await NewAsync(sc.ServiceProvider, Clauses, Case00011() with { ServicesDescription = null });
        var r = await svc.ValidateAsync(c.Id);
        Assert.False(r.CanSend);
        Assert.Contains(r.Critical, i => i.Area == "Produto e serviços");
        Assert.Contains(r.Critical, i => i.Area == "Identificação das partes" && i.Message.Contains("contratada"));
        var ex = await Assert.ThrowsAsync<ContractValidationException>(() => svc.SendForSignatureAsync(c.Id, true));
        Assert.Contains("Configurações", ex.Message);
        Assert.Equal(ContractStatus.Rascunho, (await sc.ServiceProvider.GetRequiredService<AppDbContext>().Contracts.FindAsync(c.Id))!.Status);
    }

    [Fact]
    public async Task Validator_Warnings_RequireExplicitConfirmation()
    {
        var (h, _, _) = NewHost(); using var _h = h; using var sc = h.Scope();
        await CompanyAsync(sc.ServiceProvider);
        var svc = sc.ServiceProvider.GetRequiredService<ContractService>();
        var db = sc.ServiceProvider.GetRequiredService<AppDbContext>();
        var c = await NewAsync(sc.ServiceProvider, Clauses, Case00011());
        var cust = await db.Customers.FirstAsync(); cust.LegalRepresentative = null; cust.LegalRepresentativeDocument = null; await db.SaveChangesAsync();
        var r = await svc.ValidateAsync(c.Id);
        Assert.True(r.CanSend); Assert.True(r.NeedsConfirmation);
        await Assert.ThrowsAsync<ContractValidationException>(() => svc.SendForSignatureAsync(c.Id));
        await svc.SendForSignatureAsync(c.Id, true);
        Assert.Equal(ContractStatus.AguardandoAssinatura, (await db.Contracts.FindAsync(c.Id))!.Status);
    }

    [Fact]
    public async Task DraftEdit_FillsProductAndScopeFromTheCatalog_AndSnapshotStoresRepresentative()
    {
        var (h, _, _) = NewHost(); using var _h = h; using var sc = h.Scope();
        await CompanyAsync(sc.ServiceProvider);
        var db = sc.ServiceProvider.GetRequiredService<AppDbContext>(); var svc = sc.ServiceProvider.GetRequiredService<ContractService>();
        var prod = new ContractProduct { Name = "Axis ERP – Licenciamento SaaS", Description = "Licenciamento de uso do Axis ERP, hospedagem, suporte técnico e atualizações.", IsActive = true };
        db.ContractProducts.Add(prod); await db.SaveChangesAsync();
        var c = await NewAsync(sc.ServiceProvider, "# C\n{produto_nome}\n\n{servicos_descricao}\n\n{contratante_representante}, {contratante_representante_cargo}, CPF {contratante_representante_cpf}", Case00011() with { ServicesDescription = null, ProductName = null });
        await svc.UpdateDraftAsync(c.Id, Case00011() with { ServicesDescription = null, ProductName = null, ProductId = prod.Id }, null, "admin");
        db.ChangeTracker.Clear();
        var d = await db.Contracts.FirstAsync(x => x.Id == c.Id);
        Assert.Equal(prod.Id, d.ProductId);
        Assert.Contains("Axis ERP – Licenciamento SaaS", d.RenderedText);
        Assert.Contains("hospedagem, suporte técnico", d.RenderedText);
        Assert.Contains("Maria Padilha, Sócia-administradora, CPF 529.982.247-25", d.RenderedText);
    }

    // ---- financial homologation (pure plan + fake providers) ----

    private static Contract Fin(decimal impl, decimal disc, int parcels, DateTime? implDue, decimal monthly, DateTime? start, int? months, DateTime? gs = null, DateTime? ge = null) => new()
    {
        Title = "t", ImplementationValue = impl, DiscountValue = disc, ImplementationInstallments = parcels, ImplementationFirstDue = implDue,
        MonthlyValue = monthly, MonthlyStart = start, MonthlyMonths = months, GraceStart = gs, GraceEnd = ge
    };

    [Fact] public void Fin1_FreeImplementation_GeneratesNoImplementationCharge() =>
        Assert.DoesNotContain(BillingPlan.Build(Fin(2000, 2000, 1, D(2027, 1, 5), 0, null, null)), p => p.Kind == BillingPlan.Implementation);

    [Fact] public void Fin2_PartialDiscount_ChargesNetValue() =>
        Assert.Equal(1500m, BillingPlan.Build(Fin(2000, 500, 1, D(2027, 1, 5), 0, null, null)).Where(p => p.Kind == BillingPlan.Implementation).Sum(p => p.Amount));

    [Fact]
    public void Fin3_InstallmentsSumToNet_OnMonthlyDates()
    {
        var plan = BillingPlan.Build(Fin(2000, 0, 3, D(2027, 1, 5), 0, null, null)).Where(p => p.Kind == BillingPlan.Implementation).ToList();
        Assert.Equal(3, plan.Count); Assert.Equal(2000m, plan.Sum(p => p.Amount));
        Assert.Equal(new[] { D(2027, 1, 5), D(2027, 2, 5), D(2027, 3, 5) }, plan.OrderBy(p => p.Due).Select(p => p.Due));
    }

    [Fact] public void Fin4_MonthlyWithoutGrace_StartsOnFirstDue() =>
        Assert.Equal(D(2027, 1, 5), BillingPlan.Build(Fin(0, 0, 1, null, 500, D(2027, 1, 5), null), D(2027, 3, 31)).Min(p => p.Due));

    [Fact]
    public void Fin5_MonthlyWithGrace_NothingIsChargedInsideTheGrace()
    {
        var plan = BillingPlan.Build(Fin(0, 0, 1, null, 500, D(2027, 2, 5), null, D(2026, 11, 5), D(2027, 2, 4)), D(2027, 4, 30));
        Assert.All(plan, p => Assert.True(p.Due > D(2027, 2, 4)));
        Assert.Equal(3, plan.Count);
    }

    [Fact] public void Fin6_CustomFirstDue_IsRespectedAndDayIsKept() =>
        Assert.All(BillingPlan.Build(Fin(0, 0, 1, null, 500, D(2027, 2, 5), null), D(2027, 6, 30)), p => Assert.Equal(5, p.Due.Day));

    [Fact] public void Fin7_Indefinite_IsLimitedByTheHorizon() =>
        Assert.Equal(4, BillingPlan.Build(Fin(0, 0, 1, null, 500, D(2027, 1, 5), null), D(2027, 4, 30)).Count);

    [Fact] public void Fin8_FixedTerm_NeverExceedsTheNumberOfMonths() =>
        Assert.Equal(12, BillingPlan.Build(Fin(0, 0, 1, null, 500, D(2027, 1, 5), 12), D(2030, 1, 1)).Count);

    [Fact]
    public async Task Fin9_10_11_12_CancelBeforeFirstCharge_ProviderFailure_Reprocess_NoDuplicates()
    {
        var (h, asaas, evo) = NewHost(); using var _h = h; using var sc = h.Scope();
        await CompanyAsync(sc.ServiceProvider);
        var db = sc.ServiceProvider.GetRequiredService<AppDbContext>(); var svc = sc.ServiceProvider.GetRequiredService<ContractService>();
        var billing = sc.ServiceProvider.GetRequiredService<ContractBillingService>();
        var start = D(DateTime.UtcNow.Year, DateTime.UtcNow.Month, DateTime.UtcNow.Day).AddDays(3);

        // 9. cancelled before the first charge: nothing is generated
        var cancelled = await NewAsync(sc.ServiceProvider, Clauses, new ContractTerms(0, 0, 1, null, 300m, start, null, BillingType.Pix, ServicesDescription: "Licença", ProductName: "Sistema"));
        await svc.SendForSignatureAsync(cancelled.Id, true);
        await svc.CancelAsync(cancelled.Id);
        try { await billing.GenerateAsync(cancelled.Id); } catch (InvalidOperationException) { }
        Assert.Empty(await db.Charges.Where(x => x.ContractId == cancelled.Id).ToListAsync());
        Assert.Equal(0, asaas.Created);

        // 10–12. provider down, then reprocessed twice and concurrently
        var c = await NewAsync(sc.ServiceProvider, Clauses, new ContractTerms(0, 0, 1, null, 300m, start, null, BillingType.Pix, ServicesDescription: "Licença", ProductName: "Sistema"));
        await svc.SendForSignatureAsync(c.Id, true);
        asaas.Fail = true;
        var token = (await db.ContractParties.FirstAsync(p => p.ContractId == c.Id)).Token;
        await svc.RequestOtpAsync(token, null, null);
        var code = System.Text.RegularExpressions.Regex.Match(evo.Sent.Last().Text, @"\*(\d{6})\*").Groups[1].Value;
        Assert.True((await svc.SignAsync(token, new SignRequest("Maria Padilha", Cpf, null, null, true, code), "1.1.1.1", "ua")).Success);
        Assert.Contains(await db.ContractEvents.Where(e => e.ContractId == c.Id).ToListAsync(), e => e.Type == "COBRANCA_FALHOU");
        asaas.Fail = false;
        await billing.GenerateAsync(c.Id); await billing.GenerateAsync(c.Id);
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => billing.GenerateAsync(c.Id)));
        Assert.Equal(await db.Charges.CountAsync(x => x.ContractId == c.Id), asaas.Created);
        Assert.Equal(2, asaas.Created);
    }

    // ---- document rendering ----

    [Fact]
    public async Task Pdf_RendersTablesListsAndSpecialCharacters_WithoutRawMarkdown()
    {
        var (h, _, _) = NewHost(); using var _h = h; using var sc = h.Scope();
        await CompanyAsync(sc.ServiceProvider);
        var svc = sc.ServiceProvider.GetRequiredService<ContractService>();
        var body = "# Contrato\n\n## Cláusula 9ª – Níveis de serviço (SLA)\n\nOs prazos de atendimento são:\n\n| Prioridade | Descrição | Resposta | Solução |\n|---|---|---|---|\n| Crítica | Sistema indisponível, ação imediata necessária | 1h | 4h |\n| Alta | Funcionalidade essencial comprometida | 2h | 8h |\n\n- **Item** ç ã é ü “aspas” – R$ 1.000,00\n- Segundo item\n\n---\n\n> Observação importante\n\n" + Clauses;
        var c = await NewAsync(sc.ServiceProvider, body, Case00011());
        await svc.SendForSignatureAsync(c.Id, true);
        var pdf = await svc.GetPdfAsync(c.Id);
        Assert.True(pdf.Length > 5000);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
        var text = ContractMarkdown.ToPlainText(c.RenderedText);
        Assert.DoesNotContain("**", text); Assert.DoesNotContain("|---|", text);
    }
}
