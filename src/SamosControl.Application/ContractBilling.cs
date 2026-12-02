using Microsoft.EntityFrameworkCore;
using SamosControl.Domain;
using SamosControl.Infrastructure;
using SamosControl.Integrations;

namespace SamosControl.Application;

public record PlanItem(string Kind, int Sequence, decimal Amount, DateTime Due, string Description);

/// <summary>Pure calculation of the charges a contract implies (no I/O).</summary>
public static class BillingPlan
{
    public const string Implementation = "IMPLANTACAO";
    public const string Monthly = "MENSALIDADE";

    public static decimal NetImplementation(Contract c) => Math.Max(0, c.ImplementationValue - c.DiscountValue);

    /// <summary>Splits in cents so the installments always sum exactly to the total (remainder goes to the first ones).</summary>
    public static decimal[] Split(decimal total, int parts)
    {
        parts = Math.Max(1, parts);
        var cents = (long)Math.Round(total * 100m, MidpointRounding.AwayFromZero);
        var baseCents = cents / parts; var rest = (int)(cents % parts);
        return Enumerable.Range(0, parts).Select(i => (baseCents + (i < rest ? 1 : 0)) / 100m).ToArray();
    }

    public static DateTime MonthlyDue(Contract c, int seq, int? dueDay = null)
    {
        var d = c.MonthlyStart!.Value.Date.AddMonths(seq - 1);
        return dueDay is >= 1 ? ApplyDay(d, dueDay.Value) : d;
    }

    /// <summary>Same month, requested day (clamped to the month length).</summary>
    public static DateTime ApplyDay(DateTime d, int day) => new(d.Year, d.Month, Math.Min(day, DateTime.DaysInMonth(d.Year, d.Month)));

    /// <summary>Full plan. Monthly items are limited to the term (or to <paramref name="indefiniteHorizon"/> items when the term is indefinite). <paramref name="dueDay"/> is the customer's due-day override.</summary>
    public static List<PlanItem> Build(Contract c, DateTime? monthlyUntil = null, int? dueDay = null)
    {
        var items = new List<PlanItem>();
        var net = NetImplementation(c);
        if (net > 0 && c.ImplementationFirstDue.HasValue)
        {
            var n = Math.Max(1, c.ImplementationInstallments);
            var parts = Split(net, n);
            for (var i = 0; i < n; i++)
            {
                var due = c.ImplementationFirstDue.Value.Date.AddMonths(i);
                if (InGrace(c, due)) continue;
                items.Add(new PlanItem(Implementation, i + 1, parts[i], due, $"Implantação - {c.ServiceName ?? c.Title} (parcela {i + 1}/{n})"));
            }
        }
        if (c.MonthlyValue > 0 && c.MonthlyStart.HasValue)
        {
            var total = c.MonthlyMonths ?? int.MaxValue;
            for (var s = 1; s <= total; s++)
            {
                var due = MonthlyDue(c, s, dueDay);
                if (monthlyUntil.HasValue && due > monthlyUntil.Value.Date) break;
                if (!c.MonthlyMonths.HasValue && monthlyUntil is null) break; // indefinite needs a horizon
                if (InGrace(c, due)) continue;
                items.Add(new PlanItem(Monthly, s, c.MonthlyValue, due,
                    $"Mensalidade - {c.ServiceName ?? c.Title} ({due:MM/yyyy})"));
            }
        }
        return items;
    }

    /// <summary>No charge may fall on or before the end of the financial grace period (carência).</summary>
    private static bool InGrace(Contract c, DateTime due) => c.GraceEnd.HasValue && due.Date <= c.GraceEnd.Value.Date;
}

public record ContractBillingResult(int Created, int Failed, bool Closed, string? Error = null);

/// <summary>Turns a signed contract into Asaas charges. Idempotent: (contract, kind, sequence) is unique.</summary>
public class ContractBillingService
{
    public const int HorizonDays = 45;
    private readonly AppDbContext _db;
    private readonly BillingService _billing;
    private readonly AuditService _audit;
    private readonly NotificationService _notify;

    public ContractBillingService(AppDbContext db, BillingService billing, AuditService audit, NotificationService notify)
    { _db = db; _billing = billing; _audit = audit; _notify = notify; }

    public async Task<ContractBillingResult> GenerateAsync(int contractId, CancellationToken ct = default, int monthsAhead = 0)
    {
        // One generation at a time per contract (scheduler + signature can race); the DB unique index is the last line of defence.
        var gate = Gates.GetOrAdd(contractId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try { return await GenerateCoreAsync(contractId, monthsAhead, ct); }
        finally { gate.Release(); }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, SemaphoreSlim> Gates = new();

    /// <summary>Contracts that may be billed on demand. Awaiting signature is allowed for manual actions; the daily job still bills only signed ones.</summary>
    public static bool IsBillable(ContractStatus s) => s is ContractStatus.Assinado or ContractStatus.AguardandoAssinatura;

    /// <summary>Cancels every open (pending/overdue) charge of a contract that is being cancelled. Returns how many were cancelled.</summary>
    public async Task<int> CancelOpenChargesAsync(int contractId, CancellationToken ct = default)
    {
        var open = await _db.Charges.Where(x => x.ContractId == contractId && (x.Status == ChargeStatus.Pendente || x.Status == ChargeStatus.Vencido)).Select(x => x.Id).ToListAsync(ct);
        var cancelled = 0;
        foreach (var id in open)
        {
            try { await _billing.CancelAsync(id, ct); cancelled++; } catch (Exception ex) when (ex is InvalidOperationException or IntegrationException) { }
        }
        return cancelled;
    }

    private async Task<ContractBillingResult> GenerateCoreAsync(int contractId, int monthsAhead, CancellationToken ct)
    {
        var c = await _db.Contracts.FirstOrDefaultAsync(x => x.Id == contractId, ct) ?? throw new KeyNotFoundException();
        if (!IsBillable(c.Status) || c.BillingClosed || c.CustomerId is null) return new(0, 0, c.BillingClosed);
        // The schedule must correspond to the signed document: never bill from a contract whose protected content no longer matches its hash.
        if (c.SnapshotJson != null && ContractService.Sha256(c.SnapshotJson) != c.DocumentHash)
        {
            _db.ContractEvents.Add(new ContractEvent { ContractId = c.Id, Type = "COBRANCA_FALHOU", Details = "Integridade do documento não confere; cobranças bloqueadas." });
            await _db.SaveChangesAsync(ct);
            return new(0, 1, false, "integridade do documento não confere");
        }

        var today = AppTime.Now.Date;
        var horizon = monthsAhead > 0 ? today.AddMonths(monthsAhead) : today.AddDays(HorizonDays); // monthsAhead: on-demand generation further ahead than the daily window
        var dueDay = await _db.Customers.Where(x => x.Id == c.CustomerId).Select(x => x.BillingDay).FirstOrDefaultAsync(ct);
        var wanted = BillingPlan.Build(c, horizon, dueDay);
        // Implementation installments are always created in full (future-dated); monthly ones only inside the horizon.
        var existing = (await _db.Charges.Where(x => x.ContractId == contractId && x.Kind != "AVULSA").Select(x => new { x.Kind, x.Sequence }).ToListAsync(ct))
            .Select(x => (x.Kind, x.Sequence)).ToHashSet();

        int created = 0, failed = 0; string? lastError = null;
        var lastMonthly = await _db.Charges.Where(x => x.ContractId == contractId && x.Kind == BillingPlan.Monthly && x.Status != ChargeStatus.Cancelado).Select(x => (DateTime?)x.DueDate).MaxAsync(ct);
        foreach (var item in wanted.Where(w => !existing.Contains((w.Kind, w.Sequence))))
        {
            try
            {
                var due = item.Due < today ? today : item.Due;
                // With a customer due-day override, a new monthly charge never lands on/before the previous one (they may have been shifted).
                if (dueDay.HasValue && item.Kind == BillingPlan.Monthly)
                {
                    while (lastMonthly.HasValue && due <= lastMonthly.Value.Date) due = BillingPlan.ApplyDay(new DateTime(due.Year, due.Month, 1).AddMonths(1), dueDay.Value);
                    lastMonthly = due;
                }
                await _billing.CreateChargeAsync(c.CustomerId.Value, c.Id, c.ServiceName, item.Amount, due, c.BillingType, item.Description, ct, item.Kind, item.Sequence);
                created++;
            }
            catch (Exception ex) when (ex is IntegrationException or ArgumentException or DbUpdateException or InvalidOperationException or HttpRequestException)
            {
                failed++;
                _db.ChangeTracker.Clear();
                var detail = $"{item.Kind} {item.Sequence}: {ex.Message.Truncate(300)}";
                // The retry runs every cycle; keep one event per distinct error per 6h so the trail stays readable.
                var since = DateTime.UtcNow.AddHours(-6);
                if (!await _db.ContractEvents.AnyAsync(e => e.ContractId == c.Id && e.Type == "COBRANCA_FALHOU" && e.Details == detail && e.At > since, ct))
                {
                    _db.ContractEvents.Add(new ContractEvent { ContractId = c.Id, Type = "COBRANCA_FALHOU", Details = detail });
                    await _db.SaveChangesAsync(ct);
                }
                lastError = detail;
            }
        }

        // Closed once the full plan (implementation + finite monthly term) exists as charges.
        var closed = false;
        if (failed == 0 && (c.MonthlyValue <= 0 || c.MonthlyMonths.HasValue))
        {
            var full = BillingPlan.Build(c, DateTime.MaxValue.Date, dueDay);
            var have = (await _db.Charges.Where(x => x.ContractId == contractId && x.Kind != "AVULSA").Select(x => new { x.Kind, x.Sequence }).ToListAsync(ct)).Select(x => (x.Kind, x.Sequence)).ToHashSet();
            closed = full.All(f => have.Contains((f.Kind, f.Sequence)));
        }
        c = await _db.Contracts.FirstAsync(x => x.Id == contractId, ct);
        if (created > 0 || closed != c.BillingClosed)
        {
            c.BillingClosed = closed;
            if (created > 0) _db.ContractEvents.Add(new ContractEvent { ContractId = c.Id, Type = "COBRANCAS_GERADAS", Details = $"{created} cobrança(s) criada(s)" });
            await _db.SaveChangesAsync(ct);
            if (created > 0) await _audit.LogAsync("contracts", "generate_charges", "Contract", c.Id, newData: $"created={created}");
        }
        if (failed > 0)
            await _notify.CreateAsync(NotificationType.Error, NotificationSource.Billing, "Falha ao gerar cobranças do contrato", $"{c.Title}: {failed} cobrança(s) não criada(s). Motivo: {lastError}. Será tentado novamente.", $"/Contracts/Details/{c.Id}");
        return new(created, failed, closed, lastError);
    }

    /// <summary>Daily job: extends monthly charges of signed contracts and retries failures.</summary>
    public async Task<int> GenerateDueAsync(CancellationToken ct = default)
    {
        var ids = await _db.Contracts.Where(c => c.Status == ContractStatus.Assinado && !c.BillingClosed).Select(c => c.Id).ToListAsync(ct);
        var total = 0;
        foreach (var id in ids) total += (await GenerateAsync(id, ct)).Created;
        return total;
    }

    /// <summary>Stops and queues the removal of every charge of a contract (no save). Nothing is touched when any charge must be kept (paid/refunded/commissioned).</summary>
    public async Task QueueDeleteChargesAsync(int contractId, CancellationToken ct = default)
    {
        var charges = await _db.Charges.Where(x => x.ContractId == contractId).ToListAsync(ct);
        if (charges.Any(x => x.Status is ChargeStatus.Pago or ChargeStatus.Estornado) || await _db.Commissions.AnyAsync(x => x.ContractId == contractId, ct))
            throw new InvalidOperationException("Este contrato possui cobranças pagas ou comissões geradas e não pode ser excluído. Cancele-o ou encerre a recorrência.");
        foreach (var ch in charges) await _billing.DeleteChargeCoreAsync(ch, ct);
    }

    /// <summary>Stops recurring billing and cancels charges not yet due. Paid/past-due charges are kept.</summary>
    public async Task<int> EndBillingAsync(int contractId, CancellationToken ct = default)
    {
        var c = await _db.Contracts.FirstOrDefaultAsync(x => x.Id == contractId, ct) ?? throw new KeyNotFoundException();
        if (!IsBillable(c.Status)) throw new InvalidOperationException("Somente contratos assinados ou aguardando assinatura possuem cobrança recorrente.");
        c.BillingClosed = true;
        var today = DateTime.SpecifyKind(AppTime.Now.Date, DateTimeKind.Utc);
        var future = await _db.Charges.Where(x => x.ContractId == contractId && x.Kind == BillingPlan.Monthly && x.Status == ChargeStatus.Pendente && x.DueDate > today).Select(x => x.Id).ToListAsync(ct);
        var cancelled = 0;
        foreach (var id in future)
        {
            try { await _billing.CancelAsync(id, ct); cancelled++; } catch (InvalidOperationException) { }
        }
        _db.ContractEvents.Add(new ContractEvent { ContractId = contractId, Type = "COBRANCA_ENCERRADA", Details = $"{cancelled} cobrança(s) futura(s) cancelada(s)" });
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync("contracts", "end_billing", "Contract", contractId, newData: $"cancelled={cancelled}");
        return cancelled;
    }
}
