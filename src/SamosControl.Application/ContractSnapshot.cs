using System.Text.Encodings.Web;
using System.Text.Json;
using SamosControl.Domain;

namespace SamosControl.Application;

public class SnapshotParty
{
    public string Role { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Document { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public bool IsCompany { get; set; }
}

/// <summary>
/// The protected content of a contract, frozen when it is sent for signature. Serialised deterministically (fixed property order, invariant culture,
/// no indentation, no hash/status/signature fields); DocumentHash = SHA-256 of exactly that string.
/// </summary>
public class ContractSnapshot
{
    public int Schema { get; set; } = 1;
    public int ContractId { get; set; }
    public int Revision { get; set; } = 1;
    public string Kind { get; set; } = ContractService.KindService;
    public string Title { get; set; } = "";
    public string VerificationCode { get; set; } = "";
    public int? TemplateId { get; set; }
    public int? TemplateVersion { get; set; }
    public string StyleKey { get; set; } = "";
    /// <summary>Resolved markdown (volatile placeholders such as status/hash stay as tokens; they are filled when displayed).</summary>
    public string Text { get; set; } = "";
    public ContractData Data { get; set; } = new();
    public List<SnapshotParty> Parties { get; set; } = new();
    public DocDesign Design { get; set; } = new();
    public string TermsText { get; set; } = ContractService.TermsText;

    private static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, PropertyNamingPolicy = null
    };

    public string ToJson() => JsonSerializer.Serialize(this, Opts);
    public static ContractSnapshot? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<ContractSnapshot>(json, Opts); }
        catch (JsonException) { return null; }
    }

    public bool IsPartnership => Kind == ContractService.KindPartnership;
}

public static class ContractDataExtensions
{
    /// <summary>Transient contract carrying only the financial fields, so <see cref="BillingPlan"/> stays the single source of the schedule.</summary>
    public static Contract ToPlanContract(this ContractData d) => new()
    {
        Title = d.Title, ServiceName = d.ProductName, ImplementationValue = d.ImplementationValue, DiscountValue = d.Discount,
        ImplementationInstallments = Math.Max(1, d.Installments), ImplementationFirstDue = d.ImplementationFirstDue, MonthlyValue = d.MonthlyValue,
        MonthlyStart = d.MonthlyStart, MonthlyMonths = d.MonthlyMonths, BillingType = d.BillingType, GraceStart = d.GraceStart, GraceEnd = d.GraceEnd,
        Value = d.Value, DueDate = d.DueDate
    };
}
