using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using SamosControl.Application;
using SamosControl.Domain;
using SamosControl.Infrastructure;
using SamosControl.Integrations;
using SamosControl.Web.Infrastructure;

namespace SamosControl.Web.Controllers;

/// <summary>Configurações > Documentos e Contratos > Identidade Visual.</summary>
[RequirePermission(Perm.SettingsManage)]
public class DocumentIdentityController : AppController
{
    private readonly VisualIdentityService _visual;
    private readonly ContractService _contracts;
    private readonly SettingsService _settings;
    private readonly AppDbContext _db;
    private readonly AuditService _audit;
    private readonly ILogger<DocumentIdentityController> _logger;

    public DocumentIdentityController(VisualIdentityService visual, ContractService contracts, SettingsService settings, AppDbContext db, AuditService audit, ILogger<DocumentIdentityController> logger)
    { _visual = visual; _contracts = contracts; _settings = settings; _db = db; _audit = audit; _logger = logger; }

    public async Task<IActionResult> Index()
    {
        ViewBag.DefaultStyle = await _visual.DefaultStyleAsync();
        return View(await _visual.LoadAsync());
    }

    [HttpPost]
    public async Task<IActionResult> Save(IFormCollection form)
    {
        var stored = await _visual.LoadAsync();
        var v = Parse(form, stored);
        await _visual.SaveAsync(v, User.Identity?.Name);
        var style = VisualIdentityService.Normalize(form["defaultStyle"]) ?? DocumentStyles.Institucional;
        await _settings.SetAsync(_db, SettingKeys.ContractDefaultStyle, style);
        Flash("Identidade visual salva. Contratos já enviados para assinatura ou assinados não são alterados.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Upload(string slot, IFormFile? file)
    {
        if (file == null || file.Length == 0) { FlashFail("Selecione um arquivo."); return RedirectToAction(nameof(Index)); }
        if (file.Length > VisualIdentityService.MaxRasterBytes) { FlashFail("Arquivo acima de 2 MB."); return RedirectToAction(nameof(Index)); }
        using var ms = new MemoryStream();
        await file.CopyToAsync(ms);
        AssetUploadResult r;
        try { r = await _visual.StoreAssetAsync(ms.ToArray(), file.FileName); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or TypeInitializationException)
        {
            _logger.LogError(ex, "Falha ao armazenar imagem de identidade visual");
            FlashFail("Não foi possível processar a imagem: " + ex.Message);
            return RedirectToAction(nameof(Index));
        }
        if (r.Asset == null) { FlashFail(r.Error ?? "Arquivo inválido."); return RedirectToAction(nameof(Index)); }
        var v = await _visual.LoadAsync();
        if (slot == "watermark") v.WatermarkImage = r.Asset; else v.Logo = r.Asset;
        await _visual.SaveAsync(v, User.Identity?.Name);
        Flash(slot == "watermark" ? "Imagem da marca-d'água atualizada." : "Logomarca atualizada.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> RemoveAsset(string slot)
    {
        var v = await _visual.LoadAsync();
        if (slot == "watermark") v.WatermarkImage = null; else v.Logo = null;
        await _visual.SaveAsync(v, User.Identity?.Name);
        Flash("Imagem removida. Contratos já formalizados continuam usando o recurso original.");
        return RedirectToAction(nameof(Index));
    }

    /// <summary>Serves a stored asset to the preview thumbnails (only content-addressed files under branding/assets).</summary>
    public async Task<IActionResult> Asset(string slot)
    {
        var v = await _visual.LoadAsync();
        var a = slot == "watermark" ? v.WatermarkImage : v.Logo;
        var bytes = await _visual.ReadAssetAsync(a);
        if (a == null || bytes == null) return NotFound();
        Response.Headers["Content-Security-Policy"] = "default-src 'none'; style-src 'unsafe-inline'";
        return File(bytes, a.Kind switch { "svg" => "image/svg+xml", "jpg" => "image/jpeg", _ => "image/png" });
    }

    /// <summary>Real-time preview: renders the demonstration document with the (unsaved) form values. Returns one PNG page.</summary>
    [HttpPost]
    public async Task<IActionResult> Preview(IFormCollection form, int page = 1)
    {
        var v = Parse(form, await _visual.LoadAsync());
        var style = VisualIdentityService.Normalize(form["defaultStyle"]) ?? DocumentStyles.Institucional;
        var r = await _contracts.PreviewAsync(DemoBody, style, null, v, "images");
        var images = r.Images ?? new List<byte[]>();
        if (images.Count == 0) return NotFound();
        Response.Headers["X-Pages"] = images.Count.ToString();
        return File(images[Math.Clamp(page, 1, images.Count) - 1], "image/png");
    }

    private const string DemoBody = "# CONTRATO DE LICENÇA DE USO E PRESTAÇÃO DE SERVIÇOS\n\n## 1. Do objeto\n\nO presente contrato tem por objeto o licenciamento de **{produto_nome}** a *{contratante_nome}*, conforme as condições abaixo.\n\n{{CONDICOES_FINANCEIRAS}}\n\n## 2. Das obrigações\n\n- A **CONTRATADA** prestará suporte técnico em horário comercial.\n- A **CONTRATANTE** manterá seus dados cadastrais atualizados.\n\n## 3. Disposições gerais\n\nTexto de demonstração para avaliar tipografia, margens, marca-d'água e cores. Foro: {contrato_foro}.";

    private static double? D(IFormCollection f, string key) =>
        double.TryParse(((string?)f[key])?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ? x : null;
    private static double D(IFormCollection f, string key, double def) => D(f, key) ?? def;
    private static bool B(IFormCollection f, string key) => f[key].Count > 0 && f[key].ToString() != "false";
    private static string? S(IFormCollection f, string key) => string.IsNullOrWhiteSpace(f[key]) ? null : f[key].ToString().Trim();

    private static VisualSettings Parse(IFormCollection f, VisualSettings stored)
    {
        var v = new VisualSettings { Logo = stored.Logo, WatermarkImage = stored.WatermarkImage };
        foreach (var (box, p) in new[] { (v.CoverLogo, "cover"), (v.HeaderLogo, "header") })
        {
            box.Show = B(f, p + "Show");
            box.Width = D(f, p + "Width", box.Width); box.Height = D(f, p + "Height", box.Height);
            box.Align = S(f, p + "Align") ?? "left";
            box.MarginTop = D(f, p + "MarginTop", 0); box.MarginBottom = D(f, p + "MarginBottom", 0);
            box.MarginLeft = D(f, p + "MarginLeft", 0); box.MarginRight = D(f, p + "MarginRight", 0);
        }
        var w = v.Watermark;
        w.Enabled = B(f, "wmEnabled"); w.Mode = S(f, "wmMode") ?? "logo"; w.Text = S(f, "wmText") ?? "";
        w.OpacityPercent = D(f, "wmOpacity", w.OpacityPercent); w.SizePercent = D(f, "wmSize", w.SizePercent); w.Rotation = D(f, "wmRotation", w.Rotation);
        w.PosX = D(f, "wmPosX", 50); w.PosY = D(f, "wmPosY", 50); w.Scope = S(f, "wmScope") ?? "all";
        v.Primary = S(f, "primary"); v.Secondary = S(f, "secondary"); v.TitleColor = S(f, "titleColor"); v.SubtitleColor = S(f, "subtitleColor");
        v.HeaderColor = S(f, "headerColor"); v.FooterColor = S(f, "footerColor"); v.BorderColor = S(f, "borderColor"); v.TableAccent = S(f, "tableAccent");
        v.FontFamily = S(f, "fontFamily");
        v.BodySize = D(f, "bodySize"); v.TitleSize = D(f, "titleSize"); v.SubtitleSize = D(f, "subtitleSize"); v.AuxSize = D(f, "auxSize");
        v.LineSpacing = D(f, "lineSpacing"); v.ParagraphSpacing = D(f, "paragraphSpacing");
        v.MarginTop = D(f, "marginTop", 54); v.MarginBottom = D(f, "marginBottom", 50); v.MarginLeft = D(f, "marginLeft", 56); v.MarginRight = D(f, "marginRight", 56);
        v.ShowHeader = B(f, "showHeader"); v.ShowFooter = B(f, "showFooter"); v.PageNumbers = B(f, "pageNumbers");
        v.ShowCompany = B(f, "showCompany"); v.ShowContractId = B(f, "showContractId"); v.ShowTemplateVersion = B(f, "showTemplateVersion"); v.ShowVerifyCode = B(f, "showVerifyCode");
        return v;
    }
}
