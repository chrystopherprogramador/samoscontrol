using Microsoft.EntityFrameworkCore;
using SamosControl.Domain;
using SamosControl.Infrastructure;
using SamosControl.Integrations;

namespace SamosControl.Application;

public record PayableInput(string Description, string? Payee, string? Category, decimal Amount, DateTime DueDate, string? PixKeyType, string? PixKey, string? BarCode, string? Notes);
public record PayableAuthorization(int Authorized, int Paid, int Processing, int Failed, int Manual);

/// <summary>
/// Contas a pagar. Nada sai da conta sem autorização: ao autorizar uma conta com chave Pix (e PAYOUT_MODE=efi), o Pix é enviado
/// na hora pela Efí (idEnvio idempotente) e o status é capturado; sem Pix, a autorização fica registrada e o pagamento é manual.
/// </summary>
public class PayableService
{
    private readonly AppDbContext _db;
    private readonly IEfiIntegration _efi;
    private readonly SettingsService _settings;
    private readonly AuditService _audit;
    private readonly ICurrentUser _user;

    public PayableService(AppDbContext db, IEfiIntegration efi, SettingsService settings, AuditService audit, ICurrentUser user)
    { _db = db; _efi = efi; _settings = settings; _audit = audit; _user = user; }

    public bool AutoPayout => string.Equals(_settings.Get(SettingKeys.PayoutMode)?.Trim(), "efi", StringComparison.OrdinalIgnoreCase) && _efi.IsConfigured;

    public bool PaysByPix(Payable p) => AutoPayout && !string.IsNullOrWhiteSpace(p.PixKey);

    private static DateTime Day(DateTime d) => DateTime.SpecifyKind(d.Date, DateTimeKind.Utc);

    private static void Validate(PayableInput i)
    {
        if (string.IsNullOrWhiteSpace(i.Description)) throw new ArgumentException("Informe a descrição.");
        if (i.Amount < 0.01m) throw new ArgumentException("Informe um valor maior que zero.");
        if (i.DueDate == default) throw new ArgumentException("Informe o vencimento.");
    }

    private static void Apply(Payable p, PayableInput i)
    {
        p.Description = i.Description.Trim().Truncate(200); p.Payee = Clean(i.Payee, 200); p.Category = Clean(i.Category, 60);
        p.Amount = Math.Round(i.Amount, 2); p.DueDate = Day(i.DueDate); p.PixKeyType = Clean(i.PixKeyType, 20)?.ToUpperInvariant();
        p.PixKey = Clean(i.PixKey, 200); p.BarCode = Clean(i.BarCode, 120); p.Notes = Clean(i.Notes, 1000);
    }

    private static string? Clean(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Truncate(max);

    public async Task<Payable> CreateAsync(PayableInput i, CancellationToken ct = default)
    {
        Validate(i);
        var p = new Payable { CreatedByUserId = _user.UserId };
        Apply(p, i);
        _db.Payables.Add(p);
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync("payables", "create", "Payable", p.Id, newData: $"{p.Description}; amount={p.Amount}; due={p.DueDate:yyyy-MM-dd}");
        return p;
    }

    public async Task UpdateAsync(int id, PayableInput i, CancellationToken ct = default)
    {
        var p = await GetAsync(id, ct);
        if (p.Status is not (PayableStatus.Pendente or PayableStatus.Erro))
            throw new InvalidOperationException("Somente contas pendentes ou com erro podem ser alteradas.");
        Validate(i);
        Apply(p, i);
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync("payables", "update", "Payable", id, newData: $"{p.Description}; amount={p.Amount}; due={p.DueDate:yyyy-MM-dd}");
    }

    private async Task<Payable> GetAsync(int id, CancellationToken ct) => await _db.Payables.FindAsync(new object[] { id }, ct) ?? throw new KeyNotFoundException();

    /// <summary>Authorizes the selected payables; those with Pix are sent right away (when the Efí payout is on).</summary>
    public async Task<PayableAuthorization> AuthorizeAsync(IReadOnlyCollection<int> ids, CancellationToken ct = default)
    {
        var list = await _db.Payables.Where(x => ids.Contains(x.Id) && x.Status == PayableStatus.Pendente && x.AuthorizedAt == null).OrderBy(x => x.Id).ToListAsync(ct);
        int paid = 0, processing = 0, failed = 0, manual = 0;
        foreach (var p in list)
        {
            p.AuthorizedAt = DateTime.UtcNow; p.AuthorizedByUserId = _user.UserId; p.Error = null;
            await _db.SaveChangesAsync(ct);
            await _audit.LogAsync("payables", "authorize", "Payable", p.Id, newData: $"amount={p.Amount}");
            if (!PaysByPix(p)) { manual++; continue; }
            await SendPixAsync(p, ct);
            switch (p.Status) { case PayableStatus.Paga: paid++; break; case PayableStatus.Erro: failed++; break; case PayableStatus.EmProcessamento: processing++; break; }
        }
        return new(list.Count, paid, processing, failed, manual);
    }

    private static string NewPayoutId(int id) => $"samospag{id:D8}n{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";

    private async Task SendPixAsync(Payable p, CancellationToken ct)
    {
        var key = PixKeyUtil.Normalize(p.PixKeyType, p.PixKey);
        // Retrying keeps the old id: ask the bank first so the same bill is never paid twice.
        if (p.PayoutId != null && await TryAdoptExistingAsync(p, ct)) return;
        p.PayoutId ??= NewPayoutId(p.Id);
        try
        {
            p.Attempts++;
            var t = await _efi.SendPixAsync(p.PayoutId, p.Amount, key, $"Conta Samos #{p.Id}", ct);
            p.Error = null;
            await ApplyTransferAsync(p, t, ct);
        }
        catch (Exception ex) when (ex is IntegrationException or ArgumentException)
        {
            if (ex.Message.StartsWith("Efí 409") && await TryAdoptExistingAsync(p, ct)) return;
            p.Error = ex.Message.Truncate(300);
            p.Status = PayableStatus.Erro;
            await _db.SaveChangesAsync(ct);
        }
    }

    private async Task<bool> TryAdoptExistingAsync(Payable p, CancellationToken ct)
    {
        EfiPixTransfer? t = null;
        try { t = await _efi.GetPixTransferAsync(p.PayoutId!, ct); }
        catch (Exception ex) when (ex is IntegrationException or ArgumentException) { }
        if (t != null && !string.IsNullOrEmpty(t.Status) && t.Status != "NAO_REALIZADO") { p.Error = null; await ApplyTransferAsync(p, t, ct); return true; }
        p.PayoutId = NewPayoutId(p.Id);
        return false;
    }

    private async Task ApplyTransferAsync(Payable p, EfiPixTransfer t, CancellationToken ct)
    {
        switch (t.Status)
        {
            case "REALIZADO":
                p.Status = PayableStatus.Paga; p.PaidAt = DateTime.UtcNow; p.PaidAmount = p.Amount; p.PayoutReference = t.E2eId?.Truncate(60); p.Error = null;
                await _db.SaveChangesAsync(ct);
                await _audit.LogAsync("payables", "paid_pix", "Payable", p.Id, newData: $"amount={p.Amount}; e2e={t.E2eId}");
                return;
            case "NAO_REALIZADO":
                p.Status = PayableStatus.Erro;
                p.Error = ("Pix não realizado pelo banco" + (string.IsNullOrWhiteSpace(t.Reason) ? "" : $" ({t.Reason})") + $". Chave usada: {p.PixKey}.").Truncate(300);
                break;
            default:
                p.Status = PayableStatus.EmProcessamento;
                break;
        }
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>Captures the result of Pix transfers still being processed by the bank. Returns (paid, failed).</summary>
    public async Task<(int Paid, int Failed)> ProcessAsync(CancellationToken ct = default)
    {
        if (!_efi.IsConfigured) return (0, 0);
        int paid = 0, failed = 0;
        foreach (var p in await _db.Payables.Where(x => x.Status == PayableStatus.EmProcessamento && x.PayoutId != null).ToListAsync(ct))
        {
            try
            {
                await ApplyTransferAsync(p, await _efi.GetPixTransferAsync(p.PayoutId!, ct), ct);
                if (p.Status == PayableStatus.Paga) paid++; else if (p.Status == PayableStatus.Erro) failed++;
            }
            catch (IntegrationException ex) { p.Error = ex.Message.Truncate(300); await _db.SaveChangesAsync(ct); }
        }
        return (paid, failed);
    }

    /// <summary>Tries the Pix again for a payable with error (a new authorization by the user).</summary>
    public async Task RetryAsync(int id, CancellationToken ct = default)
    {
        var p = await GetAsync(id, ct);
        if (p.Status != PayableStatus.Erro) throw new InvalidOperationException("Somente contas com erro podem ser reenviadas.");
        if (!PaysByPix(p)) throw new InvalidOperationException("Pagamento via Pix indisponível para esta conta (sem chave Pix ou PAYOUT_MODE diferente de efi).");
        p.Status = PayableStatus.Pendente; p.Error = null; p.AuthorizedAt = DateTime.UtcNow; p.AuthorizedByUserId = _user.UserId;
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync("payables", "retry", "Payable", id);
        await SendPixAsync(p, ct);
    }

    public async Task MarkPaidAsync(int id, string? reference, CancellationToken ct = default)
    {
        var p = await GetAsync(id, ct);
        if (p.Status is PayableStatus.Paga or PayableStatus.Cancelada) throw new InvalidOperationException("Esta conta não pode ser marcada como paga.");
        if (p.Status == PayableStatus.EmProcessamento) throw new InvalidOperationException("O Pix desta conta ainda está em processamento no banco.");
        p.Status = PayableStatus.Paga; p.PaidAt = DateTime.UtcNow; p.PaidAmount = p.Amount; p.PayoutReference = Clean(reference, 60); p.Error = null;
        p.AuthorizedAt ??= DateTime.UtcNow; p.AuthorizedByUserId ??= _user.UserId;
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync("payables", "mark_paid", "Payable", id, newData: $"amount={p.Amount}; ref={p.PayoutReference}");
    }

    public async Task CancelAsync(int id, CancellationToken ct = default)
    {
        var p = await GetAsync(id, ct);
        if (p.Status is not (PayableStatus.Pendente or PayableStatus.Erro)) throw new InvalidOperationException("Somente contas pendentes ou com erro podem ser canceladas.");
        p.Status = PayableStatus.Cancelada;
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync("payables", "cancel", "Payable", id);
    }
}
