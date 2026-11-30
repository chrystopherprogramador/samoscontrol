using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SamosControl.Application;
using SamosControl.Domain;
using SamosControl.Infrastructure;
using SamosControl.Integrations;
using SkiaSharp;

namespace SamosControl.Tests;

public class ContractModernizationTests
{
    private const string Cpf = "529.982.247-25";

    private static (TestHost host, FakeAsaas asaas, FakeEvolution evo) NewHost()
    {
        var asaas = new FakeAsaas(); var evo = new FakeEvolution();
        var h = new TestHost(configure: s => { s.AddSingleton<IAsaasIntegration>(asaas); s.AddSingleton<IEvolutionApiIntegration>(evo); });
        return (h, asaas, evo);
    }

    private static async Task ConfigureCompanyAsync(IServiceProvider sp)
    {
        var db = sp.GetRequiredService<AppDbContext>(); var st = sp.GetRequiredService<SettingsService>();
        foreach (var (k, v) in new Dictionary<string, string>
        {
            [SettingKeys.CompanyName] = "SAMOS INFORMÁTICA LTDA", [SettingKeys.CompanyDocument] = "11222333000181", [SettingKeys.CompanyAddress] = "Rua das Flores, 10, Goiânia, GO",
            [SettingKeys.OwnerName] = "João da Silva", [SettingKeys.OwnerDocument] = "52998224725", [SettingKeys.OwnerPhone] = "62999990001", [SettingKeys.OwnerEmail] = "contato@samos.example",
            [SettingKeys.ContractLatePenalty] = "2", [SettingKeys.ContractInterest] = "1", [SettingKeys.ContractAdjustIndex] = "IPCA", [SettingKeys.ContractAdjustMonths] = "12",
            [SettingKeys.ContractAdjustMin] = "0", [SettingKeys.ContractNoticeDays] = "30", [SettingKeys.ContractForum] = "comarca de Goiânia/GO"
        }) await st.SetAsync(db, k, v);
    }

    private static Customer Padilha() => new()
    {
        Name = "PADILHA MODA LTDA", Document = "11.222.333/0001-81", Email = "padilha@moda.example", WhatsApp = "62999990000", Phone = "6232221111",
        Address = "Av. Brasil, 500", City = "Goiânia", State = "GO", LegalRepresentative = "Maria Padilha", LegalRepresentativeDocument = Cpf
    };

    private static async Task<(Contract c, int templateId)> NewContractAsync(IServiceProvider sp, string body, ContractTerms? terms, Customer? cust = null, string product = "Samos Gestão")
    {
        var db = sp.GetRequiredService<AppDbContext>();
        var tpl = new ContractTemplate { Name = "T" + Guid.NewGuid().ToString("N")[..6], Body = body };
        cust ??= Padilha();
        if (terms != null && string.IsNullOrWhiteSpace(terms.ServicesDescription)) terms = terms with { ServicesDescription = "Licença de uso, suporte técnico e manutenção" };
        db.ContractTemplates.Add(tpl); db.Customers.Add(cust);
        await db.SaveChangesAsync();
        var c = await sp.GetRequiredService<ContractService>().CreateAsync(tpl.Id, cust.Id, "Contrato", product, 0, null, terms);
        return (c, tpl.Id);
    }

    private static ContractTerms Case00010() => new(2000m, 2000m, 1, null, 500m, new DateTime(2027, 2, 5, 0, 0, 0, DateTimeKind.Utc), null, BillingType.Pix);

    private static string AllVariablesBody() => string.Join("\n\n", ContractVariables.All.Select(v => $"{v.Key}={{{v.Key}}}"));

    [Fact]
    public async Task AllVariables_AreResolved_NoPlaceholderRemains()
    {
        var (h, _, _) = NewHost(); using var _h = h; using var sc = h.Scope();
        await ConfigureCompanyAsync(sc.ServiceProvider);
        var db = sc.ServiceProvider.GetRequiredService<AppDbContext>();
        var seller = new Seller { Name = "Vendedor Teste", Document = Cpf, Email = "v@x.example", Address = "Rua V, 1", IsActive = true };
        db.Sellers.Add(seller); await db.SaveChangesAsync();
        var terms = Case00010() with { SpecialConditions = "Isenção integral da implantação.", ServicesDescription = "Licença e suporte", Establishments = "Matriz" };
        var (c, _) = await NewContractAsync(sc.ServiceProvider, AllVariablesBody(), terms);
        var svc = sc.ServiceProvider.GetRequiredService<ContractService>();
        await svc.ChangeSellerAsync(c.Id, seller.Id, "teste");
        await svc.SendForSignatureAsync(c.Id, true);
        c = await db.Contracts.Include(x => x.Parties).ThenInclude(p => p.Signature).FirstAsync(x => x.Id == c.Id);
        var shown = ContractService.DisplayText(c);
        var leftovers = Regex.Matches(shown, @"\{[A-Za-z_]+\}").Select(m => m.Value).ToList();
        Assert.True(leftovers.Count == 0, "Não resolvidos: " + string.Join(", ", leftovers));
        Assert.Contains("contratante_nome=PADILHA MODA LTDA", shown);
        Assert.Contains("contratante_documento=11.222.333/0001-81", shown);
        Assert.Contains("contratante_telefone=(62) 99999-0000", shown);
        Assert.Contains("mensalidade_valor=R$ 500,00", shown);
        Assert.Contains("implantacao_extenso=dois mil reais", shown);
        Assert.Contains("implantacao_liquido_extenso=zero reais", shown);
        Assert.Contains("mensalidade_primeiro_vencimento=05/02/2027", shown);
    }

    [Fact]
    public void Engine_CaseInsensitive_LegacyAndNewSyntax_AndUnknown()
    {
        var values = new Dictionary<string, string?> { ["contratante_nome"] = "Ana" };
        var r = ContractTemplateEngine.Resolve("{CONTRATANTE_NOME} {Contratante_Nome} {{CLIENTE_NOME}} {{ contratante_nome }} {xpto}", values);
        Assert.StartsWith("Ana Ana Ana Ana", r.Text);
        Assert.Contains("xpto", r.Unknown);
        Assert.False(r.Ok);
        Assert.Contains("{xpto}", r.Describe());
    }

    [Fact]
    public void Engine_MissingRequired_IsReportedByName_AndNeverBlankedSilently()
    {
        var r = ContractTemplateEngine.Resolve("Cliente {contratante_nome} doc {contratante_documento}", new Dictionary<string, string?> { ["contratante_nome"] = "Ana" });
        Assert.Contains(r.MissingRequired, m => m.Key == "contratante_documento");
        Assert.Contains("{contratante_documento}", r.Text);
        Assert.Contains("contratante_documento", r.Describe());
    }

    [Fact]
    public void Engine_OptionalSection_IsHiddenWhenEmpty_AndValuesAreEscaped()
    {
        var tpl = "A\n{{#condicoes_especiais}}Especiais: {condicoes_especiais}{{/condicoes_especiais}}\nB";
        var hidden = ContractTemplateEngine.Resolve(tpl, new Dictionary<string, string?>());
        Assert.DoesNotContain("Especiais", hidden.Text);
        Assert.True(hidden.Ok);
        var shown = ContractTemplateEngine.Resolve(tpl, new Dictionary<string, string?> { ["condicoes_especiais"] = ContractTemplateEngine.Escape("**negrito** <script>alert(1)</script> | a_b") });
        Assert.Contains("Especiais:", shown.Text);
        var html = ContractMarkdown.ToHtml(shown.Text);
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("<strong>negrito", html);
        Assert.Contains("**negrito**", System.Net.WebUtility.HtmlDecode(html));
    }

    [Fact]
    public void Formatting_BrazilianPatterns_AndAmountInWords()
    {
        Assert.Equal("R$ 1.234,50", ContractFormat.Money(1234.5m));
        Assert.Equal("05/02/2027", ContractFormat.Date(new DateTime(2027, 2, 5)));
        Assert.Equal("123.456.789-09", ContractFormat.Document("12345678909"));
        Assert.Equal("(62) 99999-0000", ContractFormat.Phone("5562999990000"));
        Assert.Equal("2,5%", ContractFormat.Percent(2.5m));
        Assert.Equal("dois mil reais", NumberToWords.Currency(2000m));
        Assert.Equal("um real", NumberToWords.Currency(1m));
        Assert.Equal("mil e quinhentos reais e cinquenta centavos", NumberToWords.Currency(1500.5m));
        Assert.Equal("zero", NumberToWords.Currency(0m).Replace(" reais", "").Replace(" real", ""));
    }

    [Fact]
    public void Markdown_RendersStructure_NotLiterals()
    {
        var md = "# Título\n\n## Sub\n\n**forte** *itálico* ++sublinhado++ [site](https://exemplo.com)\n\n- a\n- b\n\n1. um\n2. dois\n\n| A | B |\n|---|---|\n| 1 | 2 |\n\n> citação\n\n---\n\nfim";
        var html = ContractMarkdown.ToHtml(md);
        foreach (var tag in new[] { "<h1", "<h2", "<strong>", "<em>", "<ins>", "<a href", "<ul>", "<ol>", "<table>", "<blockquote>", "<hr" }) Assert.Contains(tag, html);
        Assert.DoesNotContain("**", html);
        Assert.DoesNotContain("javascript:", ContractMarkdown.ToHtml("[x](javascript:alert(1))"));
    }

    [Fact]
    public async Task Regression_Contract00010_FullDiscount_NoZeroCharge_FirstDueRespected_IndefiniteMonthly()
    {
        var (h, asaas, _) = NewHost(); using var _h = h; using var sc = h.Scope();
        await ConfigureCompanyAsync(sc.ServiceProvider);
        var db = sc.ServiceProvider.GetRequiredService<AppDbContext>();
        var body = "# Contrato\n{contratante_nome}\n\n{{CONDICOES_FINANCEIRAS}}\n\nImplantação líquida {implantacao_valor_liquido} / {implantacao_desconto}. Mensalidade {mensalidade_valor} em {mensalidade_primeiro_vencimento} ({mensalidade_forma_pagamento}).";
        var (c, _) = await NewContractAsync(sc.ServiceProvider, body, Case00010());
        Assert.Contains("R$ 0,00", c.RenderedText);
        Assert.Contains("R$ 500,00", c.RenderedText);
        Assert.Contains("05/02/2027", c.RenderedText);
        Assert.Contains("indeterminado", c.RenderedText);
        Assert.Contains("PIX", c.RenderedText, StringComparison.OrdinalIgnoreCase);

        var plan = BillingPlan.Build(c, new DateTime(2027, 5, 31));
        Assert.DoesNotContain(plan, p => p.Kind == BillingPlan.Implementation);
        Assert.Equal(4, plan.Count(p => p.Kind == BillingPlan.Monthly)); // fev, mar, abr, mai
        Assert.All(plan, p => Assert.True(p.Due >= new DateTime(2027, 2, 5)));
        Assert.All(plan, p => Assert.True(p.Amount > 0));

        var svc = sc.ServiceProvider.GetRequiredService<ContractService>();
        await svc.SendForSignatureAsync(c.Id, true);
        var party = await db.ContractParties.Where(p => p.ContractId == c.Id).OrderBy(p => p.Id).FirstAsync();
        var sent = await db.Contracts.FindAsync(c.Id);
        Assert.Equal(ContractStatus.AguardandoAssinatura, sent!.Status);
        Assert.Equal(0, asaas.Created); // nothing is billed before the signature
        Assert.Empty(await db.Charges.Where(x => x.ContractId == c.Id).ToListAsync());
    }

    [Fact]
    public void Billing_FullDiscount_FreeImplementation_AndGrace()
    {
        var free = new Contract { Title = "x", ImplementationValue = 0, MonthlyValue = 100, MonthlyStart = new DateTime(2030, 1, 10), MonthlyMonths = 3 };
        Assert.DoesNotContain(BillingPlan.Build(free), p => p.Kind == BillingPlan.Implementation);
        var grace = new Contract { Title = "x", ImplementationValue = 1000, ImplementationInstallments = 2, ImplementationFirstDue = new DateTime(2030, 3, 1), MonthlyValue = 100, MonthlyStart = new DateTime(2030, 1, 10), MonthlyMonths = 4, GraceEnd = new DateTime(2030, 2, 15) };
        var plan = BillingPlan.Build(grace);
        Assert.All(plan, p => Assert.True(p.Due > grace.GraceEnd!.Value));
        Assert.Equal(new[] { 3, 4 }, plan.Where(p => p.Kind == BillingPlan.Monthly).Select(p => p.Sequence).ToArray());
        Assert.Throws<ArgumentException>(() => ContractService.ValidateTerms(new ContractTerms(1000, 0, 1, new DateTime(2030, 1, 1), 0, null, null, BillingType.Pix, null, new DateTime(2030, 2, 1))));
    }

    [Fact]
    public async Task Billing_IsIdempotent_NoDuplicates_AndRecordsProviderFailure()
    {
        var (h, asaas, evo) = NewHost(); using var _h = h; using var sc = h.Scope();
        await ConfigureCompanyAsync(sc.ServiceProvider);
        await sc.ServiceProvider.GetRequiredService<SettingsService>().SetAsync(sc.ServiceProvider.GetRequiredService<AppDbContext>(), SettingKeys.OwnerName, ""); // single signer: billing starts at the client's signature
        var db = sc.ServiceProvider.GetRequiredService<AppDbContext>();
        var start = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(3), DateTimeKind.Utc);
        var (c, _) = await NewContractAsync(sc.ServiceProvider, "# C\n{contratante_nome}\n{{CONDICOES_FINANCEIRAS}}", new ContractTerms(0, 0, 1, null, 300m, start, null, BillingType.Pix));
        var svc = sc.ServiceProvider.GetRequiredService<ContractService>();
        await svc.SendForSignatureAsync(c.Id, true);
        var token = (await db.ContractParties.OrderBy(p => p.Id).FirstAsync(p => p.ContractId == c.Id)).Token;
        asaas.Fail = true;
        await svc.RequestOtpAsync(token, null, null);
        var code = Regex.Match(evo.Sent.Last().Text, @"\*(\d{6})\*").Groups[1].Value;
        Assert.True((await svc.SignAsync(token, new SignRequest("Maria Padilha", Cpf, null, null, true, code), "1.1.1.1", "ua")).Success);
        Assert.Contains(await db.ContractEvents.Where(e => e.ContractId == c.Id).ToListAsync(), e => e.Type == "COBRANCA_FALHOU");
        Assert.Empty(await db.Charges.Where(x => x.ContractId == c.Id).ToListAsync());

        asaas.Fail = false;
        var billing = sc.ServiceProvider.GetRequiredService<ContractBillingService>();
        var r1 = await billing.GenerateAsync(c.Id);
        var r2 = await billing.GenerateAsync(c.Id);
        Assert.Equal(2, r1.Created); Assert.Equal(0, r2.Created);
        var charges = await db.Charges.Where(x => x.ContractId == c.Id).ToListAsync();
        Assert.Equal(2, charges.Count);
        Assert.Equal(2, asaas.Created);
        Assert.All(charges, x => { Assert.Equal(c.Id, x.ContractId); Assert.True(x.DueDate.Date >= start); });
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => billing.GenerateAsync(c.Id)));
        Assert.Equal(2, await db.Charges.CountAsync(x => x.ContractId == c.Id));
    }

    [Fact]
    public async Task Send_IsBlocked_ListingExactMissingFields()
    {
        var (h, _, _) = NewHost(); using var _h = h; using var sc = h.Scope();
        // no company data and customer without e-mail
        var (c, _) = await NewContractAsync(sc.ServiceProvider, "{contratante_documento} {contratada_cnpj} {xyz}", null, new Customer { Name = "Sem Email" });
        var ex = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => sc.ServiceProvider.GetRequiredService<ContractService>().SendForSignatureAsync(c.Id, true));
        Assert.Contains("contratante_documento", ex.Message);
        Assert.Contains("contratada_cnpj", ex.Message);
        Assert.Contains("xyz", ex.Message);
        Assert.Equal(ContractStatus.Rascunho, (await sc.ServiceProvider.GetRequiredService<AppDbContext>().Contracts.FindAsync(c.Id))!.Status);
    }

    private static byte[] Png(int w = 120, int h = 40)
    {
        using var bmp = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp); canvas.Clear(SKColors.Transparent);
        using var p = new SKPaint { Color = new SKColor(20, 40, 75) }; canvas.DrawRect(5, 5, w - 10, h - 10, p);
        using var img = SKImage.FromBitmap(bmp); return img.Encode(SKEncodedImageFormat.Png, 100).ToArray();
    }

    [Fact]
    public async Task Logo_Upload_Replace_Svg_Sanitized_AndInvalidRejected()
    {
        var (h, _, _) = NewHost(); using var _h = h; using var sc = h.Scope();
        var vis = sc.ServiceProvider.GetRequiredService<VisualIdentityService>();
        var a = await vis.StoreAssetAsync(Png(), "logo.png");
        Assert.NotNull(a.Asset); Assert.Equal("png", a.Asset!.Kind);
        var b = await vis.StoreAssetAsync(Png(200, 60), "logo2.png");
        Assert.NotEqual(a.Asset.Sha256, b.Asset!.Sha256);
        Assert.NotNull(await vis.ReadAssetAsync(a.Asset)); // the old resource is never deleted

        var svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"100\" height=\"40\"><script>alert(1)</script><rect width=\"100\" height=\"40\" onclick=\"x()\"/><image href=\"http://evil.example/a.png\"/></svg>";
        var s = await vis.StoreAssetAsync(System.Text.Encoding.UTF8.GetBytes(svg), "l.svg");
        Assert.NotNull(s.Asset);
        var stored = System.Text.Encoding.UTF8.GetString((await vis.ReadAssetAsync(s.Asset))!);
        Assert.DoesNotContain("script", stored, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onclick", stored, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("evil.example", stored);

        Assert.NotNull((await vis.StoreAssetAsync(System.Text.Encoding.UTF8.GetBytes("MZ not an image"), "x.exe")).Error);
        Assert.NotNull((await vis.StoreAssetAsync(new byte[3 * 1024 * 1024].Select((_, i) => i < 8 ? new byte[] { 0x89, 0x50, 0x4E, 0x47, 0, 0, 0, 0 }[i] : (byte)0).ToArray(), "big.png")).Error);
    }

    [Fact]
    public async Task Styles_AndWatermark_RenderPdf_WithAccents()
    {
        var (h, _, _) = NewHost(); using var _h = h; using var sc = h.Scope();
        var svc = sc.ServiceProvider.GetRequiredService<ContractService>();
        var vis = sc.ServiceProvider.GetRequiredService<VisualIdentityService>();
        var logo = (await vis.StoreAssetAsync(Png(), "logo.png")).Asset;
        var body = "# Cláusula única — ação, coração, ÇÃO\n\nTexto com acentuação: áéíóú âêô ãõ ç, símbolos § º ª R$ €.\n\n{{CONDICOES_FINANCEIRAS}}";
        foreach (var style in new[] { "institucional", "executivo", "classico" })
        {
            var v = new VisualSettings { Logo = logo };
            v.Watermark.Enabled = true; v.Watermark.Mode = "text"; v.Watermark.Text = "CONFIDENCIAL";
            var r = await svc.PreviewAsync(body, style, null, v, "pdf");
            Assert.NotNull(r.Pdf);
            Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(r.Pdf!, 0, 4));
            Assert.True(r.Pdf!.Length > 5000);
        }
        var w = new VisualSettings { Logo = logo }; w.Watermark.Enabled = true; w.Watermark.Mode = "logo";
        Assert.NotEmpty((await svc.PreviewAsync(body, "institucional", null, w, "images")).Images!);
    }

    [Fact]
    public async Task LongTable_SpansMultiplePages()
    {
        var (h, _, _) = NewHost(); using var _h = h; using var sc = h.Scope();
        var svc = sc.ServiceProvider.GetRequiredService<ContractService>();
        var rows = string.Join("\n", Enumerable.Range(1, 160).Select(i => $"| Item {i} | Descrição do item número {i} | R$ {i},00 |"));
        var body = "# Anexo\n\n| Item | Descrição | Valor |\n|---|---|---|\n" + rows + "\n\nFim.";
        var r = await svc.PreviewAsync(body, "institucional", null, null, "images");
        Assert.True(r.Images!.Count >= 4, "páginas: " + r.Images.Count);
    }

    [Fact]
    public async Task Immutability_IdentityChangeAfterSend_DoesNotAlterContract_AndHashIsStable()
    {
        var (h, _, evo) = NewHost(); using var _h = h; using var sc = h.Scope();
        await ConfigureCompanyAsync(sc.ServiceProvider);
        var db = sc.ServiceProvider.GetRequiredService<AppDbContext>();
        var svc = sc.ServiceProvider.GetRequiredService<ContractService>();
        var vis = sc.ServiceProvider.GetRequiredService<VisualIdentityService>();
        var (c, tplId) = await NewContractAsync(sc.ServiceProvider, "# Contrato\n{contratante_nome} — {{CONDICOES_FINANCEIRAS}}", Case00010());
        var v = await vis.LoadAsync(); v.Logo = (await vis.StoreAssetAsync(Png(), "a.png")).Asset; v.Primary = "#112233";
        await vis.SaveAsync(v, "teste");
        await svc.SendForSignatureAsync(c.Id, true);
        c = await db.Contracts.Include(x => x.Parties).ThenInclude(p => p.Signature).FirstAsync(x => x.Id == c.Id);
        var hash = c.DocumentHash; var snapJson = c.SnapshotJson; var original = await svc.GetOriginalPdfAsync(c.Id);
        Assert.NotNull(original); Assert.Equal(c.OriginalPdfHash, ContractService.Sha256(original!));
        Assert.True(ContractService.HashMatches(c));
        Assert.DoesNotContain(hash!, snapJson!); // the hash is never part of the content it protects

        // administrator changes the identity and the template afterwards
        v.Logo = (await vis.StoreAssetAsync(Png(300, 90), "b.png")).Asset; v.Primary = "#aa0000"; v.Watermark.Enabled = true; v.Watermark.Mode = "text"; v.Watermark.Text = "NOVO";
        await vis.SaveAsync(v, "teste");
        var tpl = (await db.ContractTemplates.FindAsync(tplId))!; tpl.Body = "# Outro texto completamente diferente"; await db.SaveChangesAsync();

        var after = await db.Contracts.Include(x => x.Parties).ThenInclude(p => p.Signature).FirstAsync(x => x.Id == c.Id);
        Assert.Equal(hash, after.DocumentHash); Assert.Equal(snapJson, after.SnapshotJson);
        Assert.Equal("#112233", ContractSnapshot.FromJson(after.SnapshotJson)!.Design.Primary);
        Assert.Equal(original, await svc.GetOriginalPdfAsync(c.Id));
        Assert.True(ContractService.HashMatches(after));

        // signing still works and the PDF is built from the frozen snapshot
        var token = after.Parties.OrderBy(p => p.Id).First().Token;
        await svc.RequestOtpAsync(token, null, null);
        var code = Regex.Match(evo.Sent.Last().Text, @"\*(\d{6})\*").Groups[1].Value;
        Assert.True((await svc.SignAsync(token, new SignRequest("Maria Padilha", Cpf, null, null, true, code), "1.1.1.1", "ua")).Success);
        Assert.Equal(hash, (await db.Contracts.FindAsync(c.Id))!.DocumentHash);
        Assert.True((await svc.VerifyIntegrityAsync(c.Id)).DocumentOk);

        // tampering is detected
        var t = await db.Contracts.FindAsync(c.Id); t!.RenderedText += " alterado"; await db.SaveChangesAsync();
        Assert.False(ContractService.HashMatches(t));
    }

    [Fact]
    public async Task MaterialChange_CreatesNewRevision_AndSupersedesOnSend()
    {
        var (h, _, _) = NewHost(); using var _h = h; using var sc = h.Scope();
        await ConfigureCompanyAsync(sc.ServiceProvider);
        var db = sc.ServiceProvider.GetRequiredService<AppDbContext>();
        var svc = sc.ServiceProvider.GetRequiredService<ContractService>();
        var (c, _) = await NewContractAsync(sc.ServiceProvider, "# C\n{contratante_nome}\n{{CONDICOES_FINANCEIRAS}}", Case00010());
        await svc.SendForSignatureAsync(c.Id, true);
        var rev = await svc.CreateRevisionAsync(c.Id, Case00010() with { MonthlyValue = 450m, SpecialConditions = "Desconto de 10%.", ServicesDescription = "Licença de uso, suporte técnico e manutenção" }, "teste");
        Assert.Equal(2, rev.Revision); Assert.Equal(c.Id, rev.PreviousContractId); Assert.Equal(ContractStatus.Rascunho, rev.Status);
        Assert.Equal(ContractStatus.AguardandoAssinatura, (await db.Contracts.FindAsync(c.Id))!.Status);
        await svc.SendForSignatureAsync(rev.Id, true);
        Assert.Equal(ContractStatus.Substituido, (await db.Contracts.FindAsync(c.Id))!.Status);
        Assert.Equal(ContractStatus.AguardandoAssinatura, (await db.Contracts.FindAsync(rev.Id))!.Status);
        Assert.NotEqual((await db.Contracts.FindAsync(c.Id))!.DocumentHash, (await db.Contracts.FindAsync(rev.Id))!.DocumentHash);
    }

    [Fact]
    public async Task VisualSettings_AreClamped_AndAuditedAsAdminAction()
    {
        var (h, _, _) = NewHost(); using var _h = h; using var sc = h.Scope();
        var vis = sc.ServiceProvider.GetRequiredService<VisualIdentityService>();
        var v = new VisualSettings { Primary = "javascript:alert(1)", FontFamily = "Comic Sans", BodySize = 500 };
        v.Watermark.OpacityPercent = 100; v.CoverLogo.Width = -5;
        await vis.SaveAsync(v, "admin");
        var s = await vis.LoadAsync();
        Assert.Null(s.Primary); Assert.Null(s.FontFamily); Assert.Equal(14, s.BodySize); Assert.Equal(30, s.Watermark.OpacityPercent); Assert.Equal(16, s.CoverLogo.Width);
        var db = sc.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Contains(await db.AuditLogs.ToListAsync(), a => a.Action == "visual_identity_update");
    }
}
