using QRCoder;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using SkiaSharp;
using SamosControl.Domain;

namespace SamosControl.Application;

/// <summary>Everything the PDF needs. Protected content comes from the snapshot; status, signatures and events are mutable metadata.</summary>
public class PdfContext
{
    public Contract Contract { get; set; } = new();
    public ContractSnapshot Snapshot { get; set; } = new();
    public string VerifyUrl { get; set; } = "";
    /// <summary>Asset bytes keyed by <see cref="VisualAsset.Path"/>.</summary>
    public IReadOnlyDictionary<string, byte[]> Assets { get; set; } = new Dictionary<string, byte[]>();
    public bool IncludeEvidence { get; set; }
    /// <summary>When set (e.g. "DEMONSTRAÇÃO") a banner marks the document as not a real contract.</summary>
    public string? Banner { get; set; }
    public string DocumentHash { get; set; } = "";
    /// <summary>Resolved markdown including the volatile values (status, hash, signature status...).</summary>
    public string BodyText { get; set; } = "";
}

/// <summary>Re-encodes a raster logo with reduced alpha (watermarks).</summary>
public static class ImageOpacity
{
    public static byte[] Apply(byte[] png, double opacity)
    {
        using var src = SKBitmap.Decode(png);
        if (src == null) return png;
        using var surface = SKSurface.Create(new SKImageInfo(src.Width, src.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var paint = new SKPaint { Color = new SKColor(255, 255, 255, (byte)Math.Clamp(opacity * 255, 1, 255)) };
        surface.Canvas.Clear(SKColors.Transparent);
        surface.Canvas.DrawBitmap(src, 0, 0, paint);
        using var img = surface.Snapshot();
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}

/// <summary>Contract PDF: executive summary, clauses (Markdown), electronic signature page and (when signed) the evidence trail.</summary>
public static class ContractPdf
{
    private const string Ok = "#1f7a52", Warn = "#9a6a00", Bad = "#a32620";

    static ContractPdf() { QuestPDF.Settings.License = LicenseType.Community; DocFonts.EnsureRegistered(); }

    public static string StatusLabel(ContractStatus s) => s switch
    {
        ContractStatus.Assinado => "ASSINADO",
        ContractStatus.AguardandoAssinatura => "AGUARDANDO ASSINATURA",
        ContractStatus.Cancelado => "CANCELADO",
        ContractStatus.Substituido => "SUBSTITUÍDO",
        _ => "RASCUNHO"
    };

    private static string StatusColor(ContractStatus s) => s switch
    {
        ContractStatus.Assinado => Ok, ContractStatus.Cancelado => Bad, ContractStatus.Substituido => Bad,
        ContractStatus.AguardandoAssinatura => Warn, _ => "#5b6675"
    };

    private static string Stamp(DateTime utc) => AppTime.ToLocal(utc).ToString("dd/MM/yyyy HH:mm:ss") + " (Brasília, UTC−3)";

    private static string AuthLabel(ContractSignature s) =>
        s.VerificationMethod == "WHATSAPP_OTP" ? "Código único (OTP) enviado ao WhatsApp + aceite expresso" : "Link pessoal + aceite expresso";

    public static byte[] Build(PdfContext x) { DocFonts.EnsureRegistered(); return Compose(x).GeneratePdf(); }

    /// <summary>One PNG per page (preview / visual QA).</summary>
    public static IList<byte[]> RenderImages(PdfContext x, int dpi = 100)
    {
        DocFonts.EnsureRegistered();
        return Compose(x).GenerateImages(new ImageGenerationSettings { ImageFormat = ImageFormat.Png, RasterDpi = dpi }).ToList();
    }

    private static Document Compose(PdfContext x)
    {
        var s = x.Snapshot; var d = s.Design;
        var coverMark = d.Watermark.Enabled && d.Watermark.Scope == "all";
        var innerMark = d.Watermark.Enabled;
        return Document.Create(doc =>
        {
            doc.Page(p =>
            {
                Setup(p, d);
                if (coverMark) p.Background().Element(e => Watermark(e, x));
                p.Content().Column(col => Cover(col, x));
                if (d.ShowFooter) p.Footer().Element(e => Footer(e, x));
            });
            doc.Page(p =>
            {
                Setup(p, d);
                if (innerMark) p.Background().Element(e => Watermark(e, x));
                if (d.ShowHeader) p.Header().Element(e => InnerHeader(e, x));
                p.Content().PaddingTop(d.ShowHeader ? 10 : 0).Column(col => ContractMarkdown.RenderPdf(col, x.BodyText, d, s.Title));
                if (d.ShowFooter) p.Footer().Element(e => Footer(e, x));
            });
            doc.Page(p =>
            {
                Setup(p, d);
                if (innerMark) p.Background().Element(e => Watermark(e, x));
                if (d.ShowHeader) p.Header().Element(e => InnerHeader(e, x));
                p.Content().PaddingTop(d.ShowHeader ? 10 : 0).Column(col => Signatures(col, x));
                if (d.ShowFooter) p.Footer().Element(e => Footer(e, x));
            });
        });
    }

    private static void Setup(PageDescriptor p, DocDesign d)
    {
        p.Size(PageSizes.A4);
        p.MarginTop((float)d.MarginTop); p.MarginBottom((float)d.MarginBottom); p.MarginLeft((float)d.MarginLeft); p.MarginRight((float)d.MarginRight);
        p.DefaultTextStyle(t => t.FontFamily(d.BodyFont).FontSize((float)d.BodySize).LineHeight((float)d.LineSpacing).FontColor("#1b2430"));
    }

    // ------------------------------------------------------------------ watermark / logo

    private static void Watermark(IContainer e, PdfContext x)
    {
        var d = x.Snapshot.Design; var w = d.Watermark;
        var opacity = Math.Clamp(w.OpacityPercent, 1, 30) / 100.0;
        var printableW = 595.0 - d.MarginLeft - d.MarginRight;
        var boxW = (float)(printableW * w.SizePercent / 100.0);

        // The mark is centred at (PosX%, PosY%) of the page and rotated about its own centre.
        IContainer Place(IContainer inner, float bw, float bh)
        {
            var cx = (float)(595.0 * w.PosX / 100.0); var cy = (float)(842.0 * w.PosY / 100.0);
            return inner.TranslateX(cx - (float)d.MarginLeft - bw / 2).TranslateY(cy - (float)d.MarginTop - bh / 2).Width(bw).Height(bh)
                .TranslateX(bw / 2).TranslateY(bh / 2).Rotate((float)w.Rotation).TranslateX(-bw / 2).TranslateY(-bh / 2);
        }

        if (w.Mode == "text")
        {
            if (string.IsNullOrWhiteSpace(w.Text)) return;
            var size = (float)(boxW / Math.Max(4, w.Text.Length) * 1.7);
            Place(e, boxW, size * 1.6f).AlignCenter().AlignMiddle().Text(w.Text).FontFamily(d.HeadingFont).FontSize(size).Bold().FontColor(Blend(d.Primary, opacity));
            return;
        }
        var asset = d.WatermarkAsset ?? (w.Mode == "logo" ? d.Logo : null);
        if (asset == null || !x.Assets.TryGetValue(asset.Path, out var bytes)) return;
        var target = Place(e, boxW, (float)(boxW / Math.Max(0.1, asset.Aspect)));
        if (asset.Kind == "svg") target.Svg(SvgSanitizer.WithOpacity(System.Text.Encoding.UTF8.GetString(bytes), opacity));
        else target.Image(ImageOpacity.Apply(bytes, opacity)).FitArea();
    }

    private static string Blend(string hex, double opacity)
    {
        var r = Convert.ToInt32(hex.Substring(1, 2), 16); var g = Convert.ToInt32(hex.Substring(3, 2), 16); var b = Convert.ToInt32(hex.Substring(5, 2), 16);
        int M(int v) => (int)Math.Round(255 - (255 - v) * opacity);
        return $"#{M(r):x2}{M(g):x2}{M(b):x2}";
    }

    private static bool HasLogo(PdfContext x, LogoBox box) => box.Show && x.Snapshot.Design.Logo != null && x.Assets.ContainsKey(x.Snapshot.Design.Logo.Path);

    private static void LogoView(IContainer e, PdfContext x, LogoBox box)
    {
        var a = x.Snapshot.Design.Logo;
        if (!box.Show || a == null || !x.Assets.TryGetValue(a.Path, out var bytes)) return;
        var scale = Math.Min(box.Width / Math.Max(1, a.Width), box.Height / Math.Max(1, a.Height));
        var w = (float)(a.Width * scale); var h = (float)(a.Height * scale);
        var wrap = e.PaddingTop((float)box.MarginTop).PaddingBottom((float)box.MarginBottom).PaddingLeft((float)box.MarginLeft).PaddingRight((float)box.MarginRight);
        var aligned = box.Align == "center" ? wrap.AlignCenter() : box.Align == "right" ? wrap.AlignRight() : wrap.AlignLeft();
        var sized = aligned.Width(w).Height(h);
        if (a.Kind == "svg") sized.Svg(System.Text.Encoding.UTF8.GetString(bytes));
        else sized.Image(bytes).FitArea();
    }

    // ------------------------------------------------------------------ header / footer

    private static void InnerHeader(IContainer e, PdfContext x)
    {
        var d = x.Snapshot.Design; var data = x.Snapshot.Data;
        e.Column(h =>
        {
            h.Item().Row(r =>
            {
                r.RelativeItem().Row(l =>
                {
                    if (HasLogo(x, d.HeaderLogo)) l.AutoItem().PaddingRight(8).Element(c => LogoView(c, x, d.HeaderLogo));
                    if (d.ShowCompany) l.RelativeItem().AlignMiddle().Text(data.CompanyName ?? "").FontSize((float)d.AuxSize + 1).Bold().FontColor(d.HeaderColor);
                });
                var parts = new List<string>();
                if (d.ShowContractId) parts.Add($"Contrato nº {x.Snapshot.ContractId:D5}");
                if (d.ShowTemplateVersion && x.Snapshot.TemplateVersion.HasValue) parts.Add($"Modelo v{x.Snapshot.TemplateVersion}");
                if (d.ShowVerifyCode && x.Snapshot.VerificationCode.Length > 0) parts.Add($"Verificação {x.Snapshot.VerificationCode}");
                r.AutoItem().AlignRight().AlignMiddle().Text(string.Join("  ·  ", parts)).FontSize((float)d.AuxSize).FontColor(d.Secondary);
            });
            h.Item().PaddingTop(5).LineHorizontal(0.6f).LineColor(d.HeaderColor);
        });
    }

    private static void Footer(IContainer e, PdfContext x)
    {
        var d = x.Snapshot.Design; var c = x.Contract;
        e.Column(f =>
        {
            f.Item().LineHorizontal(0.4f).LineColor(d.BorderColor);
            f.Item().PaddingTop(3).Row(r =>
            {
                r.RelativeItem().Text(t =>
                {
                    t.DefaultTextStyle(z => z.FontSize((float)d.AuxSize - 0.4f).FontColor(d.FooterColor));
                    t.Span($"{x.Snapshot.Data.CompanyName} · Documento eletrônico · ");
                    t.Span(x.Banner ?? StatusLabel(c.Status)).Bold().FontColor(x.Banner != null ? Bad : StatusColor(c.Status));
                });
                if (d.PageNumbers)
                    r.AutoItem().Text(t =>
                    {
                        t.DefaultTextStyle(z => z.FontSize((float)d.AuxSize - 0.4f).FontColor(d.FooterColor));
                        t.Span("Página "); t.CurrentPageNumber(); t.Span(" de "); t.TotalPages();
                    });
            });
        });
    }

    // ------------------------------------------------------------------ cover (executive summary)

    private static void Label(ColumnDescriptor col, string text, DocDesign d) =>
        col.Item().PaddingTop(9).Column(c =>
        {
            c.Item().Text(text.ToUpperInvariant()).FontFamily(d.HeadingFont).FontSize((float)d.AuxSize + 0.4f).Bold().FontColor(d.SubtitleColor).LetterSpacing(0.1f);
            c.Item().PaddingTop(2).LineHorizontal(0.6f).LineColor(d.BorderColor);
        });

    private static void Cover(ColumnDescriptor col, PdfContext x)
    {
        var s = x.Snapshot; var d = s.Design; var data = s.Data; var c = x.Contract;

        if (x.Banner != null)
            col.Item().PaddingBottom(6).Background("#fbe9e7").Border(0.8f).BorderColor(Bad).Padding(5).AlignCenter()
                .Text($"{x.Banner} — dados fictícios, sem valor contratual").FontSize((float)d.AuxSize + 1).Bold().FontColor(Bad);

        col.Item().Row(r =>
        {
            r.RelativeItem().Column(l =>
            {
                if (HasLogo(x, d.CoverLogo)) l.Item().Element(e => LogoView(e, x, d.CoverLogo));
                l.Item().Text(data.CompanyName ?? "").FontFamily(d.HeadingFont).FontSize((float)d.SubtitleSize + 1).Bold().FontColor(d.HeaderColor);
                if (!string.IsNullOrWhiteSpace(data.CompanyDocument)) l.Item().Text("CNPJ " + ContractFormat.Document(data.CompanyDocument)).FontSize((float)d.AuxSize + 0.6f).FontColor(d.Secondary);
                if (!string.IsNullOrWhiteSpace(data.CompanyAddress)) l.Item().Text(data.CompanyAddress).FontSize((float)d.AuxSize).FontColor(d.Secondary);
            });
            r.ConstantItem(160).AlignRight().Column(m =>
            {
                m.Item().AlignRight().Background(StatusColor(c.Status)).PaddingVertical(3).PaddingHorizontal(8)
                    .Text(StatusLabel(c.Status)).FontSize((float)d.AuxSize).Bold().FontColor(Colors.White).LetterSpacing(0.06f);
                m.Item().PaddingTop(6).AlignRight().Text($"Nº {s.ContractId:D5}").FontSize((float)d.SubtitleSize).Bold().FontColor(d.TitleColor);
                m.Item().AlignRight().Text($"Emitido em {ContractFormat.Date(data.ContractDate)}").FontSize((float)d.AuxSize + 0.6f).FontColor(d.Secondary);
                if (s.TemplateVersion.HasValue) m.Item().AlignRight().Text($"Modelo v{s.TemplateVersion}").FontSize((float)d.AuxSize + 0.6f).FontColor(d.Secondary);
            });
        });

        col.Item().PaddingTop(14).LineHorizontal(1.6f).LineColor(d.Primary);
        col.Item().PaddingTop(10).Text(s.IsPartnership ? "PARCERIA COMERCIAL" : "RESUMO EXECUTIVO DA CONTRATAÇÃO").FontSize((float)d.AuxSize + 0.4f).Bold().FontColor(d.SubtitleColor).LetterSpacing(0.14f);
        col.Item().PaddingTop(2).Text(s.Title).FontFamily(d.HeadingFont).FontSize((float)d.TitleSize).Bold().FontColor(d.TitleColor).LineHeight(1.1f);

        Label(col, "Partes", d);
        col.Item().PaddingTop(5).Row(r =>
        {
            r.Spacing(14);
            if (s.IsPartnership)
            {
                r.RelativeItem().Element(e => PartyBlock(e, d, "Empresa", data.CompanyName, data.CompanyDocument, data.CompanyRepresentative, data.CompanyAddress));
                r.RelativeItem().Element(e => PartyBlock(e, d, "Parceiro comercial", data.SellerName, data.SellerDocument, null, data.SellerAddress));
            }
            else
            {
                r.RelativeItem().Element(e => PartyBlock(e, d, "Contratante", data.CustomerName, data.CustomerDocument, data.CustomerRepresentative, data.CustomerAddress));
                r.RelativeItem().Element(e => PartyBlock(e, d, "Contratada", data.CompanyName, data.CompanyDocument, data.CompanyRepresentative, data.CompanyAddress));
            }
        });

        if (s.IsPartnership)
        {
            Label(col, "Condições de comissão", d);
            col.Item().PaddingTop(4).Element(e => KeyRows(e, d, new List<(string, string, bool)>
            {
                ("Comissão sobre implantação", $"{ContractFormat.Percent(data.SellerImplementationPercent ?? 0)} do valor efetivamente recebido", false),
                ("Comissão sobre mensalidade", $"{ContractFormat.Percent(data.SellerMonthlyPercent ?? 0)} de cada mensalidade efetivamente recebida", false)
            }));
            return;
        }

        Label(col, "Objeto", d);
        col.Item().PaddingTop(4).Column(o =>
        {
            o.Item().Text(t => { t.Span("Produto / serviço: ").FontColor(d.Secondary); t.Span(data.ProductName ?? "—").Bold(); });
            if (!string.IsNullOrWhiteSpace(data.ServicesDescription)) o.Item().PaddingTop(1).Text(data.ServicesDescription).FontSize((float)d.BodySize - 0.4f);
            if (!string.IsNullOrWhiteSpace(data.Establishments)) o.Item().PaddingTop(1).Text(t => { t.Span("Estabelecimentos: ").FontColor(d.Secondary); t.Span(data.Establishments!); });
        });

        Label(col, "Condições comerciais", d);
        var net = data.NetImplementation;
        var figures = new List<(string, string, bool)>();
        if (data.ImplementationValue > 0)
        {
            figures.Add(("Implantação (valor original)", ContractFormat.Money(data.ImplementationValue), false));
            figures.Add(("Descontos concedidos", ContractFormat.Money(data.Discount), false));
            figures.Add(("Implantação líquida", net > 0 ? ContractFormat.Money(net) : ContractFormat.Money(0) + " (isenta)", true));
            if (net > 0)
            {
                figures.Add(("Parcelamento", data.Installments > 1 ? $"{data.Installments} parcelas mensais" : "À vista", false));
                figures.Add(("Vencimento da implantação", ContractFormat.Date(data.ImplementationFirstDue), true));
            }
        }
        if (data.MonthlyValue > 0)
        {
            figures.Add(("Mensalidade", ContractFormat.Money(data.MonthlyValue), true));
            figures.Add(("Primeiro vencimento", ContractFormat.Date(data.MonthlyStart), true));
            figures.Add(("Periodicidade", "Mensal" + (data.MonthlyStart.HasValue ? ", todo dia " + data.MonthlyStart.Value.Day : ""), false));
            figures.Add(("Prazo contratual", data.MonthlyMonths.HasValue ? $"{data.MonthlyMonths} meses" : "Indeterminado", false));
        }
        if (data.ImplementationValue <= 0 && data.MonthlyValue <= 0)
        {
            figures.Add(("Valor", ContractFormat.Money(data.Value), true));
            if (data.DueDate.HasValue) figures.Add(("Vencimento", ContractFormat.Date(data.DueDate), true));
        }
        if (data.GraceEnd.HasValue) figures.Add(("Carência financeira", (data.GraceStart.HasValue ? ContractFormat.Date(data.GraceStart) + " a " : "até ") + ContractFormat.Date(data.GraceEnd), false));
        figures.Add(("Forma de pagamento", data.BillingType == BillingType.Pix ? "PIX" : "Boleto bancário", false));
        col.Item().PaddingTop(4).Element(e => { if (d.Summary == "blocks") KeyBlocks(e, d, figures); else KeyRows(e, d, figures); });

        if (!string.IsNullOrWhiteSpace(data.SpecialConditions))
        {
            Label(col, "Condições comerciais especiais", d);
            col.Item().PaddingTop(4).Border(0.6f).BorderColor(d.BorderColor).Background(d.TableAccent).Padding(7).Text(data.SpecialConditions).FontSize((float)d.BodySize - 0.2f);
        }

        var items = BillingPlan.Build(data.ToPlanContract(), data.MonthlyMonths.HasValue ? null : data.MonthlyStart?.Date.AddMonths(2));
        if (items.Count > 0)
        {
            Label(col, "Cronograma financeiro", d);
            var shown = items.Take(6).ToList();
            col.Item().PaddingTop(4).Table(t =>
            {
                t.ColumnsDefinition(cd => { cd.RelativeColumn(4); cd.ConstantColumn(54); cd.ConstantColumn(78); cd.ConstantColumn(80); });
                t.Header(h =>
                {
                    foreach (var (txt, right) in new[] { ("Descrição", false), ("Parcela", false), ("Vencimento", false), ("Valor", true) })
                    {
                        var cell = h.Cell().BorderBottom(0.8f).BorderColor(d.Primary).PaddingVertical(3).PaddingHorizontal(4);
                        (right ? cell.AlignRight() : cell).Text(txt).FontSize((float)d.AuxSize + 0.4f).Bold().FontColor(d.TitleColor);
                    }
                });
                foreach (var it in shown)
                {
                    IContainer Cell(IContainer cc) => cc.BorderBottom(0.4f).BorderColor(d.BorderColor).PaddingVertical(2.5f).PaddingHorizontal(4);
                    var impl = it.Kind == BillingPlan.Implementation;
                    t.Cell().Element(Cell).Text(impl ? "Implantação" : "Mensalidade").FontSize((float)d.BodySize - 0.6f);
                    t.Cell().Element(Cell).Text(impl ? $"{it.Sequence}/{Math.Max(1, data.Installments)}" : it.Sequence.ToString()).FontSize((float)d.BodySize - 0.6f);
                    t.Cell().Element(Cell).Text(ContractFormat.Date(it.Due)).FontSize((float)d.BodySize - 0.6f).Bold();
                    t.Cell().Element(Cell).AlignRight().Text(ContractFormat.Money(it.Amount)).FontSize((float)d.BodySize - 0.6f).Bold();
                }
            });
            if (data.MonthlyValue > 0)
            {
                var note = data.MonthlyMonths.HasValue
                    ? (items.Count > shown.Count ? $"Demais {items.Count - shown.Count} parcela(s) com vencimento no mesmo dia de cada mês." : "")
                    : "As demais mensalidades vencem no mesmo dia de cada mês, por prazo indeterminado, enquanto vigorar o contrato.";
                if (note.Length > 0) col.Item().PaddingTop(3).Text(note).FontSize((float)d.AuxSize + 0.4f).Italic().FontColor(d.Secondary);
            }
        }
    }

    private static void PartyBlock(IContainer e, DocDesign d, string role, string? name, string? doc, string? rep, string? address) =>
        e.BorderLeft(1.6f).BorderColor(d.Primary).PaddingLeft(8).Column(c =>
        {
            c.Item().Text(role.ToUpperInvariant()).FontSize((float)d.AuxSize).Bold().FontColor(d.Secondary).LetterSpacing(0.08f);
            c.Item().PaddingTop(1).Text(name ?? "—").Bold().FontSize((float)d.BodySize + 0.4f).FontColor(d.TitleColor);
            if (!string.IsNullOrWhiteSpace(doc)) c.Item().Text(ContractFormat.Document(doc)).FontSize((float)d.BodySize - 0.4f);
            if (!string.IsNullOrWhiteSpace(rep)) c.Item().Text("Representante: " + rep).FontSize((float)d.BodySize - 0.4f);
            if (!string.IsNullOrWhiteSpace(address)) c.Item().Text(address).FontSize((float)d.AuxSize + 0.4f).FontColor(d.Secondary);
        });

    private static void KeyRows(IContainer e, DocDesign d, List<(string K, string V, bool Hi)> rows) =>
        e.Table(t =>
        {
            t.ColumnsDefinition(cd => { cd.ConstantColumn(170); cd.RelativeColumn(); });
            foreach (var (k, v, hi) in rows)
            {
                IContainer Cell(IContainer c) => c.BorderBottom(0.4f).BorderColor(d.BorderColor).PaddingVertical(3).PaddingHorizontal(2);
                t.Cell().Element(Cell).Text(k).FontColor(d.Secondary);
                t.Cell().Element(Cell).Text(tt => { var sp = tt.Span(v).FontColor(hi ? d.TitleColor : "#1b2430"); if (hi) sp.Bold(); });
            }
        });

    private static void KeyBlocks(IContainer e, DocDesign d, List<(string K, string V, bool Hi)> rows) =>
        e.Column(c =>
        {
            c.Spacing(5);
            foreach (var chunk in rows.Chunk(3))
                c.Item().Row(r =>
                {
                    r.Spacing(5);
                    foreach (var (k, v, hi) in chunk)
                        r.RelativeItem().Background(hi ? d.TableAccent : Colors.White).Border(0.6f).BorderColor(d.BorderColor).Padding(6).Column(b =>
                        {
                            b.Item().Text(k.ToUpperInvariant()).FontSize((float)d.AuxSize - 0.6f).FontColor(d.Secondary).LetterSpacing(0.05f);
                            var tx = b.Item().PaddingTop(2).Text(v).FontSize(hi ? (float)d.SubtitleSize + 1 : (float)d.BodySize).FontColor(hi ? d.TitleColor : "#1b2430");
                            tx.Bold();
                        });
                    for (var i = chunk.Length; i < 3; i++) r.RelativeItem();
                });
        });

    // ------------------------------------------------------------------ signature page

    private static void Signatures(ColumnDescriptor col, PdfContext x)
    {
        var s = x.Snapshot; var d = s.Design; var c = x.Contract;
        var parties = c.Parties.OrderBy(p => p.Id).ToList();
        col.Item().Text("FORMALIZAÇÃO ELETRÔNICA").FontSize((float)d.AuxSize + 0.6f).Bold().FontColor(d.SubtitleColor).LetterSpacing(0.14f);
        col.Item().PaddingTop(1).Text("Assinaturas e verificação").FontFamily(d.HeadingFont).FontSize((float)d.TitleSize - 3).Bold().FontColor(d.TitleColor);
        col.Item().PaddingTop(2).Text(t =>
        {
            t.DefaultTextStyle(z => z.FontSize((float)d.BodySize - 0.4f));
            t.Span("Situação do documento: ").FontColor(d.Secondary);
            t.Span(x.Banner ?? StatusLabel(c.Status)).Bold().FontColor(x.Banner != null ? Bad : StatusColor(c.Status));
            if (c.Status == ContractStatus.Substituido) t.Span(" — este documento foi substituído por uma nova versão e não produz mais efeitos.").FontColor(Bad);
            if (c.Status == ContractStatus.Cancelado) t.Span(" — documento cancelado" + (c.CancelledAt.HasValue ? " em " + ContractFormat.Date(AppTime.ToLocal(c.CancelledAt.Value)) : "") + ".").FontColor(Bad);
            if (c.Status is ContractStatus.Rascunho or ContractStatus.AguardandoAssinatura) t.Span(" — as assinaturas abaixo ainda não foram concluídas.").FontColor(d.Secondary);
        });

        col.Item().PaddingTop(8).Column(sg =>
        {
            sg.Spacing(7);
            foreach (var p in parties) sg.Item().ShowEntire().Element(e => PartySeal(e, x, p));
            if (parties.Count == 0) sg.Item().Text("Nenhum signatário cadastrado.").Italic();
        });

        col.Item().PaddingTop(10).ShowEntire().Border(0.8f).BorderColor(d.Primary).Padding(9).Row(r =>
        {
            r.RelativeItem().Column(i =>
            {
                i.Spacing(2);
                i.Item().Text("VERIFICAÇÃO E INTEGRIDADE").FontSize((float)d.AuxSize + 0.2f).Bold().FontColor(d.SubtitleColor).LetterSpacing(0.1f);
                i.Item().Text(t => { t.Span("Código de verificação: ").FontColor(d.Secondary); t.Span(s.VerificationCode).Bold(); });
                if (!string.IsNullOrWhiteSpace(x.VerifyUrl)) i.Item().Text(t => { t.Span("Consulta pública: ").FontColor(d.Secondary); t.Span(x.VerifyUrl); });
                i.Item().PaddingTop(2).Text("Hash SHA-256 do conteúdo original (texto, partes, condições comerciais e estilo)").FontSize((float)d.AuxSize).FontColor(d.Secondary);
                i.Item().Text(string.IsNullOrEmpty(x.DocumentHash) ? "gerado ao enviar para assinatura" : x.DocumentHash).FontSize((float)d.AuxSize + 0.6f).Bold();
                i.Item().PaddingTop(3).Text("O hash é calculado sobre uma representação determinística do conteúdo protegido e não inclui status, assinaturas nem o próprio hash. Qualquer alteração material do conteúdo invalida a verificação e exige nova versão e novo aceite. " +
                    $"A assinatura é eletrônica, registrada no sistema {s.Data.CompanyName}, e não constitui certificação digital ICP-Brasil nem assinatura gov.br.")
                    .FontSize((float)d.AuxSize).Italic().FontColor(d.Secondary);
            });
            var qr = Qr(x.VerifyUrl);
            if (qr != null) r.ConstantItem(86).PaddingLeft(8).Column(q =>
            {
                q.Item().Width(78).Height(78).Image(qr).FitArea();
                q.Item().Width(78).AlignCenter().Text("Verificar").FontSize((float)d.AuxSize - 0.6f).FontColor(d.Secondary);
            });
        });

        col.Item().PaddingTop(10).ShowEntire().Column(t =>
        {
            t.Item().Text("TERMO DE ACEITE ELETRÔNICO").FontSize((float)d.AuxSize + 0.2f).Bold().FontColor(d.SubtitleColor).LetterSpacing(0.1f);
            t.Item().PaddingTop(2).Text(s.TermsText).FontSize((float)d.AuxSize + 0.4f).Italic().FontColor(d.Secondary).Justify();
        });

        if (!x.IncludeEvidence) return;
        col.Item().PaddingTop(12).Text("Evidências de assinatura").FontFamily(d.HeadingFont).FontSize((float)d.SubtitleSize + 1).Bold().FontColor(d.TitleColor);
        col.Item().PaddingTop(1).LineHorizontal(0.6f).LineColor(d.BorderColor);
        var n = 0;
        foreach (var p in parties.Where(z => z.Signature != null))
        {
            var sg = p.Signature!; n++;
            col.Item().PaddingTop(6).ShowEntire().Column(b =>
            {
                b.Spacing(1);
                b.Item().Text($"{n:D2}  {sg.Name} — {p.Role.ToUpperInvariant()}").Bold().FontSize((float)d.BodySize).FontColor(d.TitleColor);
                void Row(string k, string? v) => b.Item().Row(r => { r.ConstantItem(112).Text(k).FontSize((float)d.AuxSize + 0.2f).FontColor(d.Secondary); r.RelativeItem().Text(v ?? "—").FontSize((float)d.AuxSize + 0.2f); });
                Row("Data e hora", Stamp(sg.SignedAt) + $"  /  {sg.SignedAt:yyyy-MM-ddTHH:mm:ss}Z");
                Row("Autenticação", sg.VerificationMethod == "WHATSAPP_OTP" ? $"Código único (OTP) enviado ao WhatsApp {sg.VerifiedPhone}, confirmado às {AppTime.ToLocal(sg.VerifiedAt ?? sg.SignedAt):HH:mm:ss}" : AuthLabel(sg));
                Row("CPF/CNPJ", sg.Document); Row("E-mail", sg.Email); Row("Telefone", sg.Phone);
                Row("Endereço IP", sg.Ip); Row("Navegador informado", sg.UserAgent);
                Row("Hash do documento", sg.DocumentHash); Row("Assinatura (SHA-256)", sg.SignatureHash);
                Row("Identificador", $"{c.Id:D5}-{p.Id}-{sg.Id}");
            });
        }
        col.Item().PaddingTop(8).Text("Trilha de eventos").Bold().FontSize((float)d.AuxSize + 1).FontColor(d.TitleColor);
        foreach (var ev in c.Events.OrderBy(z => z.At).Where(z => z.Type is not ("VERIFICACAO_CONSULTADA" or "DOCUMENTO_FINAL_GERADO" or "COBRANCAS_GERADAS" or "COBRANCA_FALHOU")))
            col.Item().Text($"{AppTime.ToLocal(ev.At):dd/MM/yyyy HH:mm:ss}   {ev.Type}   {ev.Ip}").FontSize((float)d.AuxSize).FontColor(d.Secondary);
    }

    private static void PartySeal(IContainer e, PdfContext x, ContractParty p)
    {
        var d = x.Snapshot.Design; var sg = p.Signature; var company = x.Snapshot.Data.CompanyName;
        var signed = sg != null;
        var condition = ContractService.IsCompanyParty(p) ? $"Representante legal da {company}" : p.Role == ContractService.RoleSeller ? "Parceiro comercial, em nome próprio" : "Contratante / representante";
        e.Border(0.7f).BorderColor(signed ? Ok : d.BorderColor).Padding(8).Row(r =>
        {
            r.RelativeItem().Column(k =>
            {
                k.Spacing(1);
                k.Item().Text(p.Role.ToUpperInvariant()).FontSize((float)d.AuxSize).Bold().FontColor(d.Secondary).LetterSpacing(0.08f);
                k.Item().Text(signed ? sg!.Name : p.Name).FontFamily(d.HeadingFont).FontSize((float)d.SubtitleSize + 1).Bold().FontColor(d.TitleColor);
                k.Item().Text(condition + (string.IsNullOrWhiteSpace(p.Document) ? "" : $" · {ContractFormat.Document(p.Document)}")).FontSize((float)d.AuxSize + 0.6f).FontColor(d.Secondary);
                if (signed)
                {
                    k.Item().PaddingTop(2).Text($"Aceite em {Stamp(sg!.SignedAt)}").FontSize((float)d.AuxSize + 0.6f);
                    k.Item().Text($"Autenticação: {AuthLabel(sg)}").FontSize((float)d.AuxSize + 0.6f);
                    k.Item().Text($"Assinatura (SHA-256): {sg.SignatureHash[..Math.Min(32, sg.SignatureHash.Length)]}…").FontSize((float)d.AuxSize).FontColor(d.Secondary);
                }
                else k.Item().PaddingTop(2).Text("Aguardando o aceite eletrônico deste signatário.").FontSize((float)d.AuxSize + 0.6f).Italic().FontColor(d.Secondary);
            });
            r.ConstantItem(80).AlignRight().AlignTop().Background(signed ? Ok : "#8a94a3").PaddingVertical(3).PaddingHorizontal(5).AlignCenter()
                .Text(signed ? "ASSINADO" : "PENDENTE").FontSize((float)d.AuxSize).Bold().FontColor(Colors.White);
        });
    }

    private static byte[]? Qr(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out _)) return null;
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
        return new PngByteQRCode(data).GetGraphic(8);
    }
}
