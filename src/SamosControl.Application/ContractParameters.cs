using System.Globalization;
using System.Text.Json;

namespace SamosControl.Application;

/// <summary>Contractual parameters. As an override set (template/contract) every field is optional; null = inherit.</summary>
public class ContractParams
{
    public decimal? LatePenalty { get; set; }
    public decimal? Interest { get; set; }
    public string? AdjustIndex { get; set; }
    public int? AdjustMonths { get; set; }
    public decimal? AdjustMin { get; set; }
    public int? NoticeDays { get; set; }
    public string? Forum { get; set; }
    public int? SuspensionDays { get; set; }
    public int? TerminationDays { get; set; }

    public bool IsEmpty => LatePenalty == null && Interest == null && string.IsNullOrWhiteSpace(AdjustIndex) && AdjustMonths == null && AdjustMin == null
        && NoticeDays == null && string.IsNullOrWhiteSpace(Forum) && SuspensionDays == null && TerminationDays == null;

    public string? ToJson() => IsEmpty ? null : JsonSerializer.Serialize(this);
    public static ContractParams FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try { return JsonSerializer.Deserialize<ContractParams>(json) ?? new(); } catch (JsonException) { return new(); }
    }
}

public enum ParamSource { Contrato, Modelo, Global, Padrao }

/// <summary>Values actually used by a contract, with the level each one came from. Frozen into the snapshot on sending.</summary>
public class EffectiveParams
{
    public decimal LatePenalty { get; set; }
    public decimal Interest { get; set; }
    public string AdjustIndex { get; set; } = "";
    public int AdjustMonths { get; set; }
    public decimal AdjustMin { get; set; }
    public int NoticeDays { get; set; }
    public string Forum { get; set; } = "";
    public int SuspensionDays { get; set; }
    public int TerminationDays { get; set; }
    public string DefaultTerm { get; set; } = "Prazo indeterminado";
    public Dictionary<string, string> Sources { get; set; } = new();
}

/// <summary>Precedence: contract > template > global settings > built-in initial values.</summary>
public static class ContractParameters
{
    public static readonly ContractParams Defaults = new()
    {
        LatePenalty = 2m, Interest = 1m, AdjustIndex = "IPCA", AdjustMonths = 12, AdjustMin = 5m, NoticeDays = 30,
        Forum = "Goiânia/GO", SuspensionDays = 5, TerminationDays = 30
    };

    public static decimal? Dec(string? s) => decimal.TryParse((s ?? "").Trim().Replace("%", "").Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) && v >= 0 ? v : null;
    public static int? Int(string? s) => int.TryParse((s ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v >= 0 ? v : null;

    /// <summary>Reads the global level from the settings (blank = not set, so the initial value applies).</summary>
    public static ContractParams Global(Func<string, string?> get) => new()
    {
        LatePenalty = Dec(get(Integrations.SettingKeys.ContractLatePenalty)), Interest = Dec(get(Integrations.SettingKeys.ContractInterest)),
        AdjustIndex = get(Integrations.SettingKeys.ContractAdjustIndex) is { } i && !string.IsNullOrWhiteSpace(i) ? i.Trim() : null,
        AdjustMonths = Int(get(Integrations.SettingKeys.ContractAdjustMonths)), AdjustMin = Dec(get(Integrations.SettingKeys.ContractAdjustMin)),
        NoticeDays = Int(get(Integrations.SettingKeys.ContractNoticeDays)),
        Forum = get(Integrations.SettingKeys.ContractForum) is { } f && !string.IsNullOrWhiteSpace(f) ? f.Trim() : null,
        SuspensionDays = Int(get(Integrations.SettingKeys.ContractSuspensionDays)), TerminationDays = Int(get(Integrations.SettingKeys.ContractTerminationDays))
    };

    public static EffectiveParams Resolve(ContractParams global, ContractParams? template, ContractParams? contract)
    {
        var e = new EffectiveParams();
        T Pick<T>(string key, Func<ContractParams, T?> get) where T : struct
        {
            foreach (var (src, p) in Levels()) if (p != null && get(p) is { } v) { e.Sources[key] = src.ToString(); return v; }
            return default;
        }
        string PickS(string key, Func<ContractParams, string?> get)
        {
            foreach (var (src, p) in Levels()) if (p != null && get(p) is { Length: > 0 } v && !string.IsNullOrWhiteSpace(v)) { e.Sources[key] = src.ToString(); return v.Trim(); }
            return "";
        }
        IEnumerable<(ParamSource, ContractParams?)> Levels() => new[]
        {
            (ParamSource.Contrato, contract), (ParamSource.Modelo, template), (ParamSource.Global, global), (ParamSource.Padrao, Defaults)
        };
        e.LatePenalty = Pick("multa", p => p.LatePenalty); e.Interest = Pick("juros", p => p.Interest); e.AdjustIndex = PickS("indice", p => p.AdjustIndex);
        e.AdjustMonths = Pick("periodicidade", p => p.AdjustMonths); e.AdjustMin = Pick("reajuste_minimo", p => p.AdjustMin); e.NoticeDays = Pick("aviso", p => p.NoticeDays);
        e.Forum = PickS("foro", p => p.Forum); e.SuspensionDays = Pick("suspensao", p => p.SuspensionDays); e.TerminationDays = Pick("rescisao", p => p.TerminationDays);
        return e;
    }
}
