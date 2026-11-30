using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Drawing;
using SamosControl.Infrastructure;
using SamosControl.Integrations;
using SkiaSharp;

namespace SamosControl.Application;

/// <summary>Immutable, content-addressed graphic resource (stored once under branding/assets/{sha}.{ext}, never overwritten or deleted).</summary>
public class VisualAsset
{
    public string Sha256 { get; set; } = "";
    public string Path { get; set; } = "";
    public string Kind { get; set; } = "png"; // png | jpg | svg
    public int Width { get; set; }
    public int Height { get; set; }
    public string? Name { get; set; }
    [JsonIgnore] public double Aspect => Height > 0 ? (double)Width / Height : 1;
}

public class LogoBox
{
    public bool Show { get; set; } = true;
    public double Width { get; set; } = 150;   // pt (maximum box)
    public double Height { get; set; } = 54;   // pt (maximum box)
    public string Align { get; set; } = "left"; // left | center | right
    public double MarginTop { get; set; }
    public double MarginBottom { get; set; } = 6;
    public double MarginLeft { get; set; }
    public double MarginRight { get; set; }
}

public class WatermarkSettings
{
    public bool Enabled { get; set; }
    public string Mode { get; set; } = "logo"; // logo | image | text
    public string Text { get; set; } = "";
    public double OpacityPercent { get; set; } = 6;   // 1..30 (keeps reading comfortable)
    public double SizePercent { get; set; } = 60;     // % of the printable width
    public double Rotation { get; set; } = -30;       // degrees
    public double PosX { get; set; } = 50;            // % horizontal centre
    public double PosY { get; set; } = 50;            // % vertical centre
    public string Scope { get; set; } = "all";        // all | inner (every page except the first)
}

/// <summary>Everything an administrator can configure. Null/blank = use the selected style's value.</summary>
public class VisualSettings
{
    public VisualAsset? Logo { get; set; }
    public VisualAsset? WatermarkImage { get; set; }
    public LogoBox CoverLogo { get; set; } = new() { Width = 170, Height = 60, Align = "left", MarginBottom = 10 };
    public LogoBox HeaderLogo { get; set; } = new() { Width = 90, Height = 26, Align = "left", MarginBottom = 0 };
    public WatermarkSettings Watermark { get; set; } = new();

    public string? Primary { get; set; } public string? Secondary { get; set; }
    public string? TitleColor { get; set; } public string? SubtitleColor { get; set; }
    public string? HeaderColor { get; set; } public string? FooterColor { get; set; }
    public string? BorderColor { get; set; } public string? TableAccent { get; set; }

    public string? FontFamily { get; set; }
    public double? BodySize { get; set; } public double? TitleSize { get; set; } public double? SubtitleSize { get; set; } public double? AuxSize { get; set; }
    public double? LineSpacing { get; set; } public double? ParagraphSpacing { get; set; }

    public string PageSize { get; set; } = "A4";
    public double MarginTop { get; set; } = 54; public double MarginBottom { get; set; } = 50; public double MarginLeft { get; set; } = 56; public double MarginRight { get; set; } = 56;
    public bool ShowHeader { get; set; } = true; public bool ShowFooter { get; set; } = true; public bool PageNumbers { get; set; } = true;
    public bool ShowCompany { get; set; } = true; public bool ShowContractId { get; set; } = true; public bool ShowTemplateVersion { get; set; } = true; public bool ShowVerifyCode { get; set; } = true;
}

/// <summary>A reusable visual style, independent from the contract text. Register more with <see cref="DocumentStyles.Register"/>.</summary>
public class DocStyle
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string BodyFont { get; set; } = "IBM Plex Sans";
    public string HeadingFont { get; set; } = "IBM Plex Sans";
    public string Primary { get; set; } = "#14284b"; public string Secondary { get; set; } = "#5b6675";
    public string TitleColor { get; set; } = "#14284b"; public string SubtitleColor { get; set; } = "#14284b";
    public string HeaderColor { get; set; } = "#14284b"; public string FooterColor { get; set; } = "#5b6675";
    public string BorderColor { get; set; } = "#cfd6e0"; public string TableAccent { get; set; } = "#eef1f6";
    public double BodySize { get; set; } = 9.6; public double TitleSize { get; set; } = 22; public double SubtitleSize { get; set; } = 11.5; public double AuxSize { get; set; } = 7.8;
    public double LineSpacing { get; set; } = 1.32; public double ParagraphSpacing { get; set; } = 4;
    /// <summary>table = labelled rows; blocks = boxed key figures (executive); legal = plain legal identification.</summary>
    public string Summary { get; set; } = "table";
    public bool UpperHeadings { get; set; } = true;
    public bool Justify { get; set; } = true;
}

public static class DocumentStyles
{
    public const string Institucional = "institucional", Executivo = "executivo", Classico = "classico";
    private static readonly Dictionary<string, DocStyle> Items = new(StringComparer.OrdinalIgnoreCase);

    static DocumentStyles()
    {
        Register(new DocStyle { Key = Institucional, Name = "Institucional", Description = "Corporativo tradicional: predominância de branco, linhas discretas e forte hierarquia tipográfica." });
        Register(new DocStyle
        {
            Key = Executivo, Name = "Executivo", Description = "Corporativo contemporâneo: resumo comercial em blocos destacados; indicado para propostas e contratos de tecnologia.",
            Primary = "#0f3d5e", Secondary = "#4f6372", TitleColor = "#0f3d5e", SubtitleColor = "#1d5b86", HeaderColor = "#0f3d5e", FooterColor = "#4f6372",
            BorderColor = "#c9d6df", TableAccent = "#e6eef4", Summary = "blocks", Justify = false, TitleSize = 24
        });
        Register(new DocStyle
        {
            Key = Classico, Name = "Clássico jurídico", Description = "Tipografia tradicional com serifa, cláusulas com numeração destacada e uso mínimo de cores.",
            BodyFont = "PT Serif", HeadingFont = "PT Serif", Primary = "#222222", Secondary = "#555555", TitleColor = "#111111", SubtitleColor = "#222222",
            HeaderColor = "#333333", FooterColor = "#555555", BorderColor = "#b8b8b8", TableAccent = "#f0f0f0", BodySize = 10.4, TitleSize = 20, SubtitleSize = 11.5,
            LineSpacing = 1.35, Summary = "legal"
        });
    }

    public static void Register(DocStyle s) => Items[s.Key] = s;
    public static IReadOnlyList<DocStyle> All => Items.Values.OrderBy(s => s.Key == Institucional ? 0 : s.Key == Executivo ? 1 : s.Key == Classico ? 2 : 3).ToList();
    public static DocStyle Get(string? key) => key != null && Items.TryGetValue(key, out var s) ? s : Items[Institucional];
    public static bool Exists(string? key) => key != null && Items.ContainsKey(key);
}

public class ResolvedLogo { public bool Show { get; set; } public LogoBox Box { get; set; } = new(); }

/// <summary>Fully concrete design copied into the contract snapshot: later changes to settings, styles or assets never affect it.</summary>
public class DocDesign
{
    public string StyleKey { get; set; } = "";
    public string StyleName { get; set; } = "";
    public string Summary { get; set; } = "table";
    public bool UpperHeadings { get; set; } = true;
    public bool Justify { get; set; } = true;
    public string BodyFont { get; set; } = "";
    public string HeadingFont { get; set; } = "";
    public string Primary { get; set; } = ""; public string Secondary { get; set; } = "";
    public string TitleColor { get; set; } = ""; public string SubtitleColor { get; set; } = "";
    public string HeaderColor { get; set; } = ""; public string FooterColor { get; set; } = "";
    public string BorderColor { get; set; } = ""; public string TableAccent { get; set; } = "";
    public double BodySize { get; set; } public double TitleSize { get; set; } public double SubtitleSize { get; set; } public double AuxSize { get; set; }
    public double LineSpacing { get; set; } public double ParagraphSpacing { get; set; }
    public double MarginTop { get; set; } public double MarginBottom { get; set; } public double MarginLeft { get; set; } public double MarginRight { get; set; }
    public bool ShowHeader { get; set; } public bool ShowFooter { get; set; } public bool PageNumbers { get; set; }
    public bool ShowCompany { get; set; } public bool ShowContractId { get; set; } public bool ShowTemplateVersion { get; set; } public bool ShowVerifyCode { get; set; }
    public VisualAsset? Logo { get; set; }
    public LogoBox CoverLogo { get; set; } = new(); public LogoBox HeaderLogo { get; set; } = new();
    public VisualAsset? WatermarkAsset { get; set; }
    public WatermarkSettings Watermark { get; set; } = new();
}

public static class DocFonts
{
    public static readonly string[] Supported = { "IBM Plex Sans", "PT Serif", "Lato" };
    private static bool _registered;
    private static readonly object Lock = new();

    /// <summary>Registers the embedded OFL fonts (full Latin coverage: accents, ç, º, ª, §, R$, —). Skia embeds the used glyphs in the PDF.</summary>
    public static void EnsureRegistered()
    {
        lock (Lock)
        {
            if (_registered) return;
            var asm = typeof(DocFonts).Assembly;
            foreach (var name in asm.GetManifestResourceNames().Where(n => n.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase)))
            {
                using var s = asm.GetManifestResourceStream(name)!;
                FontManager.RegisterFont(s);
            }
            _registered = true;
        }
    }
}

public static class SvgSanitizer
{
    private static readonly HashSet<string> AllowedElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "svg", "g", "path", "rect", "circle", "ellipse", "line", "polyline", "polygon", "text", "tspan", "defs", "lineargradient", "radialgradient", "stop", "clippath", "title", "desc", "use", "symbol"
    };

    /// <summary>Whitelist sanitizer: drops scripts, foreignObject, images, styles, event handlers and any external reference. Returns null when the markup is not a valid SVG.</summary>
    public static string? Sanitize(string svg)
    {
        try
        {
            var doc = new XmlDocument { XmlResolver = null };
            using (var reader = XmlReader.Create(new StringReader(svg), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                doc.Load(reader);
            var root = doc.DocumentElement;
            if (root == null || !string.Equals(root.LocalName, "svg", StringComparison.OrdinalIgnoreCase)) return null;
            Clean(root);
            if (!root.HasAttribute("xmlns")) root.SetAttribute("xmlns", "http://www.w3.org/2000/svg");
            var sb = new StringBuilder();
            using (var w = XmlWriter.Create(sb, new XmlWriterSettings { OmitXmlDeclaration = true, Indent = false })) doc.Save(w);
            return sb.ToString();
        }
        catch (XmlException) { return null; }
    }

    private static void Clean(XmlElement el)
    {
        foreach (var child in el.ChildNodes.Cast<XmlNode>().ToList())
        {
            if (child is XmlElement ce)
            {
                if (!AllowedElements.Contains(ce.LocalName)) { el.RemoveChild(ce); continue; }
                Clean(ce);
            }
            else if (child is not (XmlText or XmlWhitespace or XmlSignificantWhitespace or XmlCDataSection)) el.RemoveChild(child);
        }
        foreach (var attr in el.Attributes.Cast<XmlAttribute>().ToList())
        {
            var n = attr.LocalName.ToLowerInvariant(); var v = attr.Value.Trim();
            var bad = n.StartsWith("on") || n == "style" && Unsafe(v) || n == "href" && !v.StartsWith('#') || Unsafe(v) && n != "d" && n != "points" && n != "transform";
            if (bad || attr.Prefix is "xlink" && !v.StartsWith('#') && n != "href") el.Attributes.Remove(attr);
        }
    }

    private static bool Unsafe(string v)
    {
        var l = v.ToLowerInvariant();
        if (l.Contains("javascript:") || l.Contains("expression(") || l.Contains("@import") || l.Contains("data:")) return true;
        var i = 0;
        while ((i = l.IndexOf("url(", i, StringComparison.Ordinal)) >= 0)
        {
            var rest = l[(i + 4)..].TrimStart('\'', '"', ' ');
            if (!rest.StartsWith('#')) return true;
            i += 4;
        }
        return false;
    }

    /// <summary>Intrinsic aspect from width/height or viewBox.</summary>
    public static (int W, int H) Size(string svg)
    {
        var doc = new XmlDocument { XmlResolver = null }; doc.LoadXml(svg);
        var r = doc.DocumentElement!;
        static double N(string? s) { var m = System.Text.RegularExpressions.Regex.Match(s ?? "", @"^\s*([0-9.]+)"); return m.Success ? double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0; }
        var vb = (r.GetAttribute("viewBox") ?? "").Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
        double w = N(r.GetAttribute("width")), h = N(r.GetAttribute("height"));
        if ((w <= 0 || h <= 0) && vb.Length == 4) { w = N(vb[2]); h = N(vb[3]); }
        if (w <= 0 || h <= 0) { w = 100; h = 100; }
        return ((int)Math.Round(w * 100), (int)Math.Round(h * 100));
    }

    /// <summary>Sets the root opacity (used for watermarks).</summary>
    public static string WithOpacity(string svg, double opacity)
    {
        var doc = new XmlDocument { XmlResolver = null }; doc.LoadXml(svg);
        doc.DocumentElement!.SetAttribute("opacity", opacity.ToString("0.###", CultureInfo.InvariantCulture));
        return doc.OuterXml;
    }
}

public record AssetUploadResult(VisualAsset? Asset, string? Error);

public class VisualIdentityService
{
    public const long MaxRasterBytes = 2 * 1024 * 1024, MaxSvgBytes = 512 * 1024;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly AppDbContext _db;
    private readonly SettingsService _settings;
    private readonly FileStorage _storage;
    private readonly AuditService _audit;

    public VisualIdentityService(AppDbContext db, SettingsService settings, FileStorage storage, AuditService audit)
    { _db = db; _settings = settings; _storage = storage; _audit = audit; }

    public async Task<VisualSettings> LoadAsync()
    {
        var raw = await _db.AppSettings.AsNoTracking().Where(s => s.Key == SettingKeys.ContractVisual).Select(s => s.Value).FirstOrDefaultAsync();
        if (string.IsNullOrWhiteSpace(raw)) return new VisualSettings();
        try { return JsonSerializer.Deserialize<VisualSettings>(raw, Json) ?? new VisualSettings(); }
        catch (JsonException) { return new VisualSettings(); }
    }

    public async Task<string> DefaultStyleAsync()
    {
        var raw = await _db.AppSettings.AsNoTracking().Where(s => s.Key == SettingKeys.ContractDefaultStyle).Select(s => s.Value).FirstOrDefaultAsync();
        return Normalize(raw) ?? DocumentStyles.Institucional;
    }

    public static string? Normalize(string? key)
    {
        var k = (key ?? "").Trim().ToLowerInvariant().Replace("á", "a").Replace("é", "e");
        if (k.StartsWith("cl")) k = DocumentStyles.Classico;
        return DocumentStyles.Exists(k) ? k : null;
    }

    public static readonly System.Text.RegularExpressions.Regex ColorRx = new("^#[0-9a-fA-F]{6}$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Validates and clamps user input so a bad value can never reach the PDF generator.</summary>
    public static VisualSettings Clamp(VisualSettings v)
    {
        string? C(string? c) => c != null && ColorRx.IsMatch(c.Trim()) ? c.Trim().ToLowerInvariant() : null;
        double R(double x, double lo, double hi) => double.IsNaN(x) ? lo : Math.Clamp(x, lo, hi);
        double? RN(double? x, double lo, double hi) => x.HasValue ? R(x.Value, lo, hi) : null;
        v.Primary = C(v.Primary); v.Secondary = C(v.Secondary); v.TitleColor = C(v.TitleColor); v.SubtitleColor = C(v.SubtitleColor);
        v.HeaderColor = C(v.HeaderColor); v.FooterColor = C(v.FooterColor); v.BorderColor = C(v.BorderColor); v.TableAccent = C(v.TableAccent);
        v.FontFamily = DocFonts.Supported.FirstOrDefault(f => f.Equals(v.FontFamily, StringComparison.OrdinalIgnoreCase));
        v.BodySize = RN(v.BodySize, 7, 14); v.TitleSize = RN(v.TitleSize, 12, 40); v.SubtitleSize = RN(v.SubtitleSize, 8, 24); v.AuxSize = RN(v.AuxSize, 5, 11);
        v.LineSpacing = RN(v.LineSpacing, 1.0, 2.0); v.ParagraphSpacing = RN(v.ParagraphSpacing, 0, 20);
        v.PageSize = "A4";
        v.MarginTop = R(v.MarginTop, 20, 140); v.MarginBottom = R(v.MarginBottom, 20, 140); v.MarginLeft = R(v.MarginLeft, 24, 140); v.MarginRight = R(v.MarginRight, 24, 140);
        foreach (var b in new[] { v.CoverLogo, v.HeaderLogo })
        {
            b.Width = R(b.Width, 16, 400); b.Height = R(b.Height, 10, 200);
            b.Align = b.Align is "center" or "right" ? b.Align : "left";
            b.MarginTop = R(b.MarginTop, 0, 80); b.MarginBottom = R(b.MarginBottom, 0, 80); b.MarginLeft = R(b.MarginLeft, 0, 200); b.MarginRight = R(b.MarginRight, 0, 200);
        }
        var w = v.Watermark;
        w.Mode = w.Mode is "image" or "text" ? w.Mode : "logo";
        w.Text = (w.Text ?? "").Trim(); if (w.Text.Length > 60) w.Text = w.Text[..60];
        w.OpacityPercent = R(w.OpacityPercent, 1, 30); w.SizePercent = R(w.SizePercent, 10, 100); w.Rotation = R(w.Rotation, -90, 90);
        w.PosX = R(w.PosX, 0, 100); w.PosY = R(w.PosY, 0, 100); w.Scope = w.Scope == "inner" ? "inner" : "all";
        return v;
    }

    public async Task SaveAsync(VisualSettings v, string? userName)
    {
        Clamp(v);
        var old = await LoadAsync();
        await _settings.SetAsync(_db, SettingKeys.ContractVisual, JsonSerializer.Serialize(v, Json));
        await _audit.LogAsync("contracts", "visual_identity_update", "AppSetting", SettingKeys.ContractVisual,
            oldData: Summary(old), newData: Summary(v), userName: userName);
    }

    private static string Summary(VisualSettings v) =>
        $"logo={v.Logo?.Sha256[..Math.Min(12, v.Logo.Sha256.Length)] ?? "-"}; marca={(v.Watermark.Enabled ? v.Watermark.Mode : "off")}; fonte={v.FontFamily ?? "estilo"}; cores={v.Primary ?? "estilo"}/{v.Secondary ?? "estilo"}";

    /// <summary>Validates (type, size, real decoding, sanitised SVG) and stores the file content-addressed.</summary>
    public async Task<AssetUploadResult> StoreAssetAsync(byte[] data, string? fileName)
    {
        if (data.Length == 0) return new(null, "Arquivo vazio.");
        var name = Path.GetFileName(fileName ?? "imagem");
        string kind; int w, h;
        if (data.Length >= 8 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47) kind = "png";
        else if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) kind = "jpg";
        else
        {
            var head = Encoding.UTF8.GetString(data, 0, Math.Min(data.Length, 600)).TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
            if (!head.StartsWith('<')) return new(null, "Formato não suportado. Envie PNG, JPEG ou SVG.");
            kind = "svg";
        }
        if (kind == "svg")
        {
            if (data.Length > MaxSvgBytes) return new(null, "SVG acima de 512 KB.");
            var clean = SvgSanitizer.Sanitize(Encoding.UTF8.GetString(data).TrimStart('\uFEFF'));
            if (clean == null) return new(null, "SVG inválido ou não permitido.");
            data = Encoding.UTF8.GetBytes(clean);
            (w, h) = SvgSanitizer.Size(clean);
        }
        else
        {
            if (data.Length > MaxRasterBytes) return new(null, "Imagem acima de 2 MB.");
            using var codec = SKCodec.Create(new MemoryStream(data));
            if (codec == null) return new(null, "Imagem corrompida ou formato inválido.");
            w = codec.Info.Width; h = codec.Info.Height;
            if (w < 16 || h < 16 || w > 6000 || h > 6000) return new(null, "Dimensões da imagem fora do permitido (16 a 6000 px).");
        }
        var sha = ContractService.Sha256(data);
        var path = $"branding/assets/{sha}.{kind}";
        if (!_storage.Exists(path)) await _storage.SaveAsync(path, data);
        return new(new VisualAsset { Sha256 = sha, Path = path, Kind = kind, Width = w, Height = h, Name = name }, null);
    }

    public async Task<byte[]?> ReadAssetAsync(VisualAsset? a) =>
        a != null && a.Path.StartsWith("branding/assets/", StringComparison.Ordinal) && _storage.Exists(a.Path) ? await _storage.ReadAsync(a.Path) : null;

    /// <summary>Merges the style, the administrator overrides and the template choice into a concrete, serialisable design.</summary>
    public static DocDesign Resolve(VisualSettings v, string styleKey)
    {
        var s = DocumentStyles.Get(styleKey);
        var body = v.FontFamily ?? s.BodyFont;
        var wmAsset = v.Watermark.Mode switch { "image" => v.WatermarkImage, "logo" => v.Logo, _ => null };
        return new DocDesign
        {
            StyleKey = s.Key, StyleName = s.Name, Summary = s.Summary, UpperHeadings = s.UpperHeadings, Justify = s.Justify,
            BodyFont = body, HeadingFont = v.FontFamily ?? s.HeadingFont,
            Primary = v.Primary ?? s.Primary, Secondary = v.Secondary ?? s.Secondary, TitleColor = v.TitleColor ?? s.TitleColor, SubtitleColor = v.SubtitleColor ?? s.SubtitleColor,
            HeaderColor = v.HeaderColor ?? s.HeaderColor, FooterColor = v.FooterColor ?? s.FooterColor, BorderColor = v.BorderColor ?? s.BorderColor, TableAccent = v.TableAccent ?? s.TableAccent,
            BodySize = v.BodySize ?? s.BodySize, TitleSize = v.TitleSize ?? s.TitleSize, SubtitleSize = v.SubtitleSize ?? s.SubtitleSize, AuxSize = v.AuxSize ?? s.AuxSize,
            LineSpacing = v.LineSpacing ?? s.LineSpacing, ParagraphSpacing = v.ParagraphSpacing ?? s.ParagraphSpacing,
            MarginTop = v.MarginTop, MarginBottom = v.MarginBottom, MarginLeft = v.MarginLeft, MarginRight = v.MarginRight,
            ShowHeader = v.ShowHeader, ShowFooter = v.ShowFooter, PageNumbers = v.PageNumbers, ShowCompany = v.ShowCompany, ShowContractId = v.ShowContractId,
            ShowTemplateVersion = v.ShowTemplateVersion, ShowVerifyCode = v.ShowVerifyCode,
            Logo = v.Logo, CoverLogo = v.CoverLogo, HeaderLogo = v.HeaderLogo,
            WatermarkAsset = wmAsset, Watermark = v.Watermark
        };
    }

    public async Task<DocDesign> ResolveCurrentAsync(string? templateStyle)
    {
        var v = await LoadAsync();
        var style = Normalize(templateStyle) ?? await DefaultStyleAsync();
        return Resolve(v, style);
    }
}
