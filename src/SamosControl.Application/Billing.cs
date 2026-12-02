using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using SamosControl.Domain;
using SamosControl.Infrastructure;
using SamosControl.Integrations;

namespace SamosControl.Application;

public record WebhookResult(int StatusCode, string Message);

public static class WebhookUtil
{
    public static bool TokenMatches(string? expected, string? provided)
    {
        if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(provided)) return false;
        var a = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        var b = SHA256.HashData(Encoding.UTF8.GetBytes(provided));
        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    /// <summary>Registers the event; returns null when it was already received (duplicate).</summary>
    public static async Task<WebhookEvent?> RegisterAsync(AppDbContext db, string provider, string externalId, string type, string payload)
    {
        if (await db.WebhookEvents.AnyAsync(w => w.Provider == provider && w.ExternalId == externalId)) return null;
        var ev = new WebhookEvent { Provider = provider, ExternalId = externalId, EventType = type, Payload = payload.Length > 20000 ? payload[..20000] : payload };
        db.WebhookEvents.Add(ev);
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException)
        {
            db.Entry(ev).State = EntityState.Detached;
            return null; // lost a race against a concurrent duplicate (unique index)
        }
        return ev;
    }
}

public class BillingService
{
    private readonly AppDbContext _db;
    private readonly IAsaasIntegration _asaas;
    private readonly IEfiIntegration _efi;
    private readonly SettingsService _settings;
    private readonly AuditService _audit;
    private readonly NotificationService _notify;
    private readonly ICurrentUser _user;
    private readonly CommissionService _commissions;

    public BillingService(AppDbContext db, IAsaasIntegration asaas, IEfiIntegration efi, SettingsService settings, AuditService audit, NotificationService notify, ICurrentUser user, CommissionService commissions)
    { _db = db; _asaas = asaas; _efi = efi; _settings = settings; _audit = audit; _notify = notify; _user = user; _commissions = commissions; }

    /// <summary>Commissions are generated (and paid, when automatic) right after a payment is detected. A failure never blocks billing.</summary>
    private async Task CommissionsAsync(CancellationToken ct = default)
    {
        try { await _commissions.ProcessAsync(ct); } catch (Exception ex) when (ex is IntegrationException or DbUpdateException or InvalidOperationException) { }
    }

    public const string ProviderAsaas = "ASAAS", ProviderEfi = "EFI";

    /// <summary>Gateway used for NEW charges. Existing charges keep the gateway that issued them.</summary>
    public string ActiveProvider
    {
        get
        {
            var chosen = _settings.Get(SettingKeys.BillingProvider)?.Trim();
            if (string.IsNullOrEmpty(chosen)) return _efi.IsConfigured && !_asaas.IsConfigured ? ProviderEfi : ProviderAsaas;
            return string.Equals(chosen, "efi", StringComparison.OrdinalIgnoreCase) ? ProviderEfi : ProviderAsaas;
        }
    }
    public bool IsConfigured => ActiveProvider == ProviderEfi ? _efi.IsConfigured : _asaas.IsConfigured;
    private static string GatewayName(string provider) => provider == ProviderEfi ? "Efí" : "Asaas";

    public static ChargeStatus MapStatus(string asaasStatus) => asaasStatus switch
    {
        "RECEIVED" or "CONFIRMED" or "RECEIVED_IN_CASH" => ChargeStatus.Pago,
        "OVERDUE" => ChargeStatus.Vencido,
        "REFUNDED" or "REFUND_REQUESTED" or "REFUND_IN_PROGRESS" or "CHARGEBACK_REQUESTED" => ChargeStatus.Estornado,
        "DELETED" => ChargeStatus.Cancelado,
        _ => ChargeStatus.Pendente
    };

    private async Task<string> EnsureCustomerAsync(Customer c, CancellationToken ct)
    {
        var req = new AsaasCustomerRequest(c.Name, c.Document, c.Email, c.WhatsApp ?? c.Phone, "samos-customer-" + c.Id);
        if (c.AsaasCustomerId != null) return c.AsaasCustomerId;
        c.AsaasCustomerId = await _asaas.CreateCustomerAsync(req, ct);
        await _db.SaveChangesAsync(ct);
        return c.AsaasCustomerId;
    }

    public async Task SyncCustomerAsync(int customerId, CancellationToken ct = default)
    {
        var c = await _db.Customers.FindAsync(new object[] { customerId }, ct) ?? throw new KeyNotFoundException();
        if (ActiveProvider == ProviderEfi) return; // Efí receives the payer inline with each charge; there is no customer registry
        var req = new AsaasCustomerRequest(c.Name, c.Document, c.Email, c.WhatsApp ?? c.Phone, "samos-customer-" + c.Id);
        if (c.AsaasCustomerId == null) await EnsureCustomerAsync(c, ct);
        else await _asaas.UpdateCustomerAsync(c.AsaasCustomerId, req, ct);
    }

    public async Task<Charge> CreateChargeAsync(int customerId, int? contractId, string? serviceName, decimal amount, DateTime dueDate, BillingType type, string? description,     CancellationToken ct = default, string kind = "AVULSA", int sequence = 0, string? externalRef = null)
    {
        if (amount <= 0) throw new ArgumentException("O valor deve ser maior que zero.");
        if (dueDate.Date < AppTime.Now.Date) throw new ArgumentException("O vencimento não pode estar no passado.");
        var customer = await _db.Customers.FindAsync(new object[] { customerId }, ct) ?? throw new KeyNotFoundException("Cliente não encontrado.");
        var desc = description ?? serviceName ?? "Cobrança";
        var provider = ActiveProvider;
        var charge = new Charge
        {
            CustomerId = customerId, ContractId = contractId, ServiceName = serviceName, Amount = amount, DueDate = DateTime.SpecifyKind(dueDate.Date, DateTimeKind.Utc),
            BillingType = type, Description = desc, CreatedByUserId = _user.UserId,             Kind = kind, Sequence = sequence, Provider = provider, ExternalRef = externalRef
        };
        await IssueAtGatewayAsync(customer, charge, ct);
        _db.Charges.Add(charge);
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync("billing", "create_charge", "Charge", charge.Id, newData: $"customer={customerId}; amount={amount}; provider={provider}; external={charge.AsaasId}");
        return charge;
    }

    /// <summary>
    /// Brings boletos that exist at Efí but not in the system (e.g. created while a response could not be saved) back as charges,
    /// attaching each to the contract installment still missing (same amount, earliest due date first).
    /// </summary>
    public async Task<(int Imported, int Left)> ImportEfiAsync(int customerId, CancellationToken ct = default)
    {
        var customer = await _db.Customers.FindAsync(new object[] { customerId }, ct) ?? throw new KeyNotFoundException("Cliente não encontrado.");
        var doc = new string((customer.Document ?? "").Where(char.IsDigit).ToArray());
        if (doc.Length is not (11 or 14)) throw new ArgumentException("O cliente precisa de CPF/CNPJ válido para localizar os boletos na Efí.");
        var today = AppTime.Now.Date;
        var listed = await _efi.ListBilletsAsync(today.AddDays(-90), today.AddDays(1), ct, doc);
        var known = (await _db.Charges.Where(x => x.Provider == ProviderEfi && x.AsaasId != null).Select(x => x.AsaasId!).ToListAsync(ct)).ToHashSet();
        var pool = listed.Where(l => l.Document == doc && l.ExpireAt.HasValue && !known.Contains(l.Charge.Id) && MapStatus(l.Charge.Status) != ChargeStatus.Cancelado)
            .OrderBy(l => l.ExpireAt).ToList();
        var imported = 0;
        foreach (var c in await _db.Contracts.Where(k => k.CustomerId == customerId && (k.Status == ContractStatus.Assinado || k.Status == ContractStatus.AguardandoAssinatura)).ToListAsync(ct))
        {
            var have = (await _db.Charges.Where(x => x.ContractId == c.Id && x.Kind != "AVULSA").Select(x => new { x.Kind, x.Sequence }).ToListAsync(ct)).Select(x => (x.Kind, x.Sequence)).ToHashSet();
            foreach (var item in BillingPlan.Build(c, today.AddYears(3), customer.BillingDay).Where(i => !have.Contains((i.Kind, i.Sequence))))
            {
                var m = pool.FirstOrDefault(l => l.Total == item.Amount);
                if (m == null) continue;
                pool.Remove(m);
                var ch = m.Charge;
                _db.Charges.Add(new Charge
                {
                    CustomerId = customerId, ContractId = c.Id, ServiceName = c.ServiceName, Amount = item.Amount, DueDate = DateTime.SpecifyKind(m.ExpireAt!.Value.Date, DateTimeKind.Utc),
                    BillingType = c.BillingType, Description = item.Description, CreatedByUserId = _user.UserId, Kind = item.Kind, Sequence = item.Sequence, Provider = ProviderEfi,
                    AsaasId = ch.Id, InvoiceUrl = ch.Url, Status = MapStatus(ch.Status), EfiBillet = true, PixPayload = ch.PixPayload, PixQrCodeBase64 = ch.PixQrCodeBase64,
                    BoletoBarCode = ch.BarCode, BoletoPdfUrl = ch.PdfUrl
                });
                imported++;
            }
        }
        if (imported > 0)
        {
            await _db.SaveChangesAsync(ct);
            await _audit.LogAsync("billing", "import_efi", "Customer", customerId, newData: $"imported={imported}");
        }
        return (imported, pool.Count);
    }

    /// <summary>Creates the payment at the active gateway and fills the charge's gateway fields.</summary>
    private async Task IssueAtGatewayAsync(Customer customer, Charge charge, CancellationToken ct)
    {
        var provider = charge.Provider; var amount = charge.Amount; var type = charge.BillingType; var desc = charge.Description; var dueDate = charge.DueDate;
        if (provider == ProviderEfi)
        {
            // Efí's boleto route already embeds a Pix copy-paste/QR for the same charge, so every Efí charge offers
            // both payment rails through one link regardless of the type picked on the form (no certificate needed).
            var e = await _efi.CreateAsync(false, new EfiDebtor(customer.Name, customer.Document ?? "", customer.Email, customer.WhatsApp ?? customer.Phone), amount, dueDate.Date, desc, ct);
            charge.AsaasId = e.Id; charge.InvoiceUrl = e.Url; charge.Status = MapStatus(e.Status); charge.EfiBillet = true;
            charge.PixPayload = e.PixPayload; charge.PixQrCodeBase64 = e.PixQrCodeBase64; charge.BoletoBarCode = e.BarCode; charge.BoletoPdfUrl = e.PdfUrl;
        }
        else
        {
            var asaasCustomer = await EnsureCustomerAsync(customer, ct);
            var p = await _asaas.CreatePaymentAsync(asaasCustomer, type == BillingType.Pix ? "PIX" : "BOLETO", amount, dueDate.Date, desc, null, ct);
            charge.AsaasId = p.Id; charge.InvoiceUrl = p.InvoiceUrl; charge.Status = MapStatus(p.Status);
            if (type == BillingType.Pix)
            {
                try { var pix = await _asaas.GetPixQrCodeAsync(p.Id, ct); charge.PixPayload = pix.Payload; charge.PixQrCodeBase64 = pix.EncodedImage; }
                catch (IntegrationException) { /* the charge exists; QR code can be refreshed later */ }
            }
        }
    }

    /// <summary>
    /// Sets the customer's due day: open monthly charges due today or later are re-issued on the new day (same month), and charges generated
    /// from now on follow it. The signed contract is untouched. Pass null to go back to the contract's day.
    /// <paramref name="extendTo"/> additionally extends the oldest open charge (even an overdue one) to that exact date; the later charges then
    /// follow the day, except those that would land on or before it. Without a day, the day of <paramref name="extendTo"/> is used.
    /// </summary>
    public async Task<(int Moved, int Skipped)> ChangeDueDayAsync(int customerId, int? day, DateTime? extendTo = null, CancellationToken ct = default)
    {
        var today = DateTime.SpecifyKind(AppTime.Now.Date, DateTimeKind.Utc);
        if (extendTo.HasValue)
        {
            if (extendTo.Value.Date < today.Date) throw new ArgumentException("A nova data da cobrança não pode estar no passado.");
            day ??= extendTo.Value.Day;
        }
        if (day is < 1 or > 28) throw new ArgumentException("O dia de vencimento deve ficar entre 1 e 28.");
        var customer = await _db.Customers.FindAsync(new object[] { customerId }, ct) ?? throw new KeyNotFoundException("Cliente não encontrado.");
        var old = customer.BillingDay;
        customer.BillingDay = day;
        await _db.SaveChangesAsync(ct);

        var signed = _db.Contracts.Where(k => k.CustomerId == customerId && (k.Status == ContractStatus.Assinado || k.Status == ContractStatus.AguardandoAssinatura));
        var open = await _db.Charges
            .Where(c => c.CustomerId == customerId && c.Kind == BillingPlan.Monthly && (c.Status == ChargeStatus.Pendente || c.Status == ChargeStatus.Vencido) && signed.Any(k => k.Id == c.ContractId))
            .OrderBy(c => c.DueDate).ToListAsync(ct);
        var contracts = await signed.ToDictionaryAsync(k => k.Id, ct);
        var first = extendTo.HasValue ? open.FirstOrDefault() : null;
        int moved = 0, skipped = 0;
        var floor = extendTo?.Date ?? today.Date.AddDays(-1); // each charge must land after the previous one of its contract, never in the past
        var lastBy = new Dictionary<int, DateTime>();
        foreach (var ch in open)
        {
            var cid = ch.ContractId ?? 0; var last = lastBy.GetValueOrDefault(cid, floor);
            DateTime target;
            if (ch == first) target = extendTo!.Value.Date;
            else
            {
                if (ch.Status != ChargeStatus.Pendente || ch.DueDate < today) continue;
                if (day.HasValue)
                {
                    target = BillingPlan.ApplyDay(ch.DueDate, day.Value);
                    while (target <= last) target = BillingPlan.ApplyDay(new DateTime(target.Year, target.Month, 1).AddMonths(1), day.Value);
                }
                else target = BillingPlan.MonthlyDue(contracts[ch.ContractId!.Value], ch.Sequence);
            }
            lastBy[cid] = target;
            if (target == ch.DueDate.Date) continue;
            if (target < today.Date) { skipped++; continue; }
            try
            {
                // Issue the new payment first so a gateway failure leaves the original charge intact.
                var fresh = new Charge { Provider = ActiveProvider, Amount = ch.Amount, BillingType = ch.BillingType, Description = ch.Description, DueDate = DateTime.SpecifyKind(target, DateTimeKind.Utc) };
                await IssueAtGatewayAsync(customer, fresh, ct);
                var oldId = ch.AsaasId; var oldProvider = ch.Provider; var oldPix = EfiPixArg(ch);
                ch.DueDate = fresh.DueDate; ch.Status = fresh.Status; ch.Provider = fresh.Provider; ch.AsaasId = fresh.AsaasId; ch.InvoiceUrl = fresh.InvoiceUrl; ch.PixPayload = fresh.PixPayload;
                ch.PixQrCodeBase64 = fresh.PixQrCodeBase64; ch.BoletoBarCode = fresh.BoletoBarCode; ch.BoletoPdfUrl = fresh.BoletoPdfUrl; ch.EfiBillet = fresh.EfiBillet;
                _db.ChargeNotices.RemoveRange(_db.ChargeNotices.Where(n => n.ChargeId == ch.Id));
                await _db.SaveChangesAsync(ct);
                moved++;
                if (oldId != null)
                {
                    try { _ = oldProvider == ProviderEfi ? await _efi.CancelAsync(oldPix, oldId, ct) : await _asaas.CancelPaymentAsync(oldId, ct); }
                    catch (IntegrationException) { /* the old payment stays open at the gateway; it is no longer linked to any charge */ }
                }
            }
            catch (IntegrationException ex)
            {
                skipped++;
                await _notify.CreateAsync(NotificationType.Error, NotificationSource.Billing, "Falha ao remarcar cobrança", $"{customer.Name} • parcela {ch.Sequence}: {ex.Message.Truncate(200)}", $"/Customers/Details/{customerId}");
            }
        }
        await _audit.LogAsync("billing", "change_due_day", "Customer", customerId, oldData: old?.ToString(), newData: $"day={day}; moved={moved}; skipped={skipped}");
        return (moved, skipped);
    }

    /// <summary>
    /// Permanently removes a charge (duplicata). Paid/refunded charges and charges that generated a commission are financial records and cannot be deleted;
    /// an open charge is cancelled at the gateway first so it can no longer be paid.
    /// </summary>
    public async Task DeleteChargeAsync(int id, CancellationToken ct = default)
    {
        var ch = await _db.Charges.FindAsync(new object[] { id }, ct) ?? throw new KeyNotFoundException();
        await DeleteChargeCoreAsync(ch, ct);
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync("billing", "delete_charge", "Charge", id, oldData: $"customer={ch.CustomerId}; amount={ch.Amount}; due={ch.DueDate:yyyy-MM-dd}; kind={ch.Kind}; seq={ch.Sequence}");
    }

    /// <summary>Validates and queues the removal (no save). Throws when the charge must be kept.</summary>
    public async Task DeleteChargeCoreAsync(Charge ch, CancellationToken ct = default)
    {
        if (ch.Status is ChargeStatus.Pago or ChargeStatus.Estornado) throw new InvalidOperationException("Cobrança paga ou estornada não pode ser excluída.");
        if (await _db.Commissions.AnyAsync(c => c.ChargeId == ch.Id, ct)) throw new InvalidOperationException("Esta cobrança já gerou comissão e não pode ser excluída.");
        if (ch.AsaasId != null && ch.Status is ChargeStatus.Pendente or ChargeStatus.Vencido)
        {
            var ok = ch.Provider == ProviderEfi ? await _efi.CancelAsync(EfiPixArg(ch), ch.AsaasId, ct) : await _asaas.CancelPaymentAsync(ch.AsaasId, ct);
            if (!ok) throw new InvalidOperationException($"O {GatewayName(ch.Provider)} não permitiu cancelar esta cobrança; ela não foi excluída.");
        }
        _db.Charges.Remove(ch);
    }

    public async Task RefreshAsync(int id, CancellationToken ct = default)
    {
        var ch = await _db.Charges.FindAsync(new object[] { id }, ct) ?? throw new KeyNotFoundException();
        await RefreshChargeAsync(ch, ct);
        await _db.SaveChangesAsync(ct);
        if (ch.Status == ChargeStatus.Pago) await CommissionsAsync(ct);
    }

    /// <summary>true = use the old mTLS Pix (cobv) endpoint; only for charges created before the combined boleto+Pix route existed.</summary>
    private static bool EfiPixArg(Charge ch) => !ch.EfiBillet && ch.BillingType == BillingType.Pix;

    private async Task<bool> RefreshChargeAsync(Charge ch, CancellationToken ct)
    {
        if (ch.AsaasId == null) return false;
        var pix = EfiPixArg(ch);
        if (ch.Provider == ProviderEfi)
        {
            var e = await _efi.GetAsync(pix, ch.AsaasId, ct);
            var changed = Apply(ch, MapStatus(e.Status), e.PaidAt, e.PaidValue);
            ch.InvoiceUrl = e.Url ?? ch.InvoiceUrl;
            if (ch.EfiBillet) { ch.PixPayload ??= e.PixPayload; ch.PixQrCodeBase64 ??= e.PixQrCodeBase64; ch.BoletoBarCode ??= e.BarCode; ch.BoletoPdfUrl ??= e.PdfUrl; }
            return changed;
        }
        var p = await _asaas.GetPaymentAsync(ch.AsaasId, ct);
        var ch2 = Apply(ch, MapStatus(p.Status), p.PaymentDate, p.Value);
        ch.InvoiceUrl = p.InvoiceUrl ?? ch.InvoiceUrl;
        if (pix && ch.PixPayload == null && ch.Status == ChargeStatus.Pendente)
        {
            try { var q = await _asaas.GetPixQrCodeAsync(ch.AsaasId, ct); ch.PixPayload = q.Payload; ch.PixQrCodeBase64 = q.EncodedImage; } catch (IntegrationException) { }
        }
        return ch2;
    }

    /// <summary>Efí has no usable webhook behind a reverse proxy (mTLS), so open charges are polled. Returns how many changed status.</summary>
    public async Task<int> RefreshOpenEfiAsync(CancellationToken ct = default, int max = 200)
    {
        if (!_efi.IsConfigured) return 0;
        var open = await _db.Charges.Include(c => c.Customer)
            .Where(c => c.Provider == ProviderEfi && c.AsaasId != null && (c.Status == ChargeStatus.Pendente || c.Status == ChargeStatus.Vencido))
            .OrderBy(c => c.DueDate).Take(max).ToListAsync(ct);
        var changedCount = 0;
        foreach (var ch in open)
        {
            try
            {
                var before = ch.Status;
                if (await RefreshChargeAsync(ch, ct) && ch.Status != before)
                {
                    changedCount++;
                    await _notify.CreateAsync(ch.Status == ChargeStatus.Pago ? NotificationType.Success : NotificationType.Warning, NotificationSource.Billing,
                        $"Cobrança {ch.Status}", $"{ch.Customer?.Name} • {ch.Amount:C2}", "/Charges");
                }
            }
            catch (IntegrationException) { /* try again on the next run */ }
        }
        await _db.SaveChangesAsync(ct);
        if (changedCount > 0) await CommissionsAsync(ct);
        return changedCount;
    }

    public async Task CancelAsync(int id, CancellationToken ct = default)
    {
        var ch = await _db.Charges.FindAsync(new object[] { id }, ct) ?? throw new KeyNotFoundException();
        if (ch.Status is not (ChargeStatus.Pendente or ChargeStatus.Vencido)) throw new InvalidOperationException("Somente cobranças pendentes ou vencidas podem ser canceladas.");
        if (ch.AsaasId != null)
        {
            var ok = ch.Provider == ProviderEfi
                ? await _efi.CancelAsync(EfiPixArg(ch), ch.AsaasId, ct)
                : await _asaas.CancelPaymentAsync(ch.AsaasId, ct);
            if (!ok) throw new InvalidOperationException($"O {GatewayName(ch.Provider)} não permitiu cancelar esta cobrança.");
        }
        ch.Status = ChargeStatus.Cancelado;
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync("billing", "cancel_charge", "Charge", id);
    }

    /// <summary>
    /// Baixa manual feita pelo usuário: registra o pagamento no gateway (Efí settle / Asaas receiveInCash) e só então marca como paga.
    /// Se o gateway recusar, nada é alterado aqui, para o sistema e o banco nunca divergirem.
    /// </summary>
    public async Task SettleManualAsync(int id, CancellationToken ct = default)
    {
        var ch = await _db.Charges.FindAsync(new object[] { id }, ct) ?? throw new KeyNotFoundException();
        if (ch.Status is not (ChargeStatus.Pendente or ChargeStatus.Vencido)) throw new InvalidOperationException("Somente cobranças pendentes ou vencidas podem receber baixa.");
        var today = AppTime.Now.Date;
        if (ch.AsaasId != null)
        {
            if (ch.Provider == ProviderEfi) await _efi.SettleAsync(EfiPixArg(ch), ch.AsaasId, ct);
            else await _asaas.ReceiveInCashAsync(ch.AsaasId, today, ch.Amount, ct);
        }
        ch.Status = ChargeStatus.Pago; ch.PaidAt = DateTime.UtcNow; ch.PaidAmount = ch.Amount;
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync("billing", "settle_manual", "Charge", id, newData: $"amount={ch.Amount}; provider={ch.Provider}; external={ch.AsaasId}");
        await CommissionsAsync(ct);
    }

    /// <summary>
    /// Baixa de uma cobrança paga fora do gateway (ex.: o cliente renovou e pagou pelo Axis). Tenta cancelar a cobrança no gateway para
    /// que não seja paga duas vezes (falha do gateway não impede a baixa), marca como paga e dispara as comissões. Devolve false se não estava em aberto.
    /// </summary>
    public async Task<bool> SettleExternallyAsync(int id, string origin, string reference, CancellationToken ct = default)
    {
        var ch = await _db.Charges.Include(c => c.Customer).FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new KeyNotFoundException();
        if (ch.Status is not (ChargeStatus.Pendente or ChargeStatus.Vencido)) return false;
        string? gatewayNote = null;
        if (ch.AsaasId != null)
        {
            try
            {
                var ok = ch.Provider == ProviderEfi
                    ? await _efi.CancelAsync(EfiPixArg(ch), ch.AsaasId, ct)
                    : await _asaas.CancelPaymentAsync(ch.AsaasId, ct);
                if (!ok) gatewayNote = "gateway não cancelou a cobrança";
            }
            catch (IntegrationException ex) { gatewayNote = "gateway: " + ex.Message.Truncate(120); }
        }
        ch.Status = ChargeStatus.Pago; ch.PaidAt = DateTime.UtcNow; ch.PaidAmount = ch.Amount;
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync("billing", "settle_external", "Charge", id, newData: $"origin={origin}; ref={reference}; {gatewayNote}");
        await _notify.CreateAsync(NotificationType.Success, NotificationSource.Billing, "Cobrança paga pelo " + origin, $"{ch.Customer?.Name} • {ch.Amount:C2}" + (gatewayNote != null ? $" (atenção: {gatewayNote})" : ""), "/Charges");
        await CommissionsAsync(ct);
        return true;
    }

    /// <summary>Applies a status transition; a paid charge only moves on to refunded/cancelled.</summary>
    private static bool Apply(Charge ch, ChargeStatus st, DateTime? paidAt, decimal? value)
    {
        if (ch.Status == st) return false;
        if (ch.Status == ChargeStatus.Pago && st is ChargeStatus.Pendente or ChargeStatus.Vencido) return false;
        if (ch.Status is ChargeStatus.Cancelado or ChargeStatus.Estornado && st is ChargeStatus.Pendente or ChargeStatus.Vencido) return false;
        ch.Status = st;
        if (st == ChargeStatus.Pago) { ch.PaidAt = paidAt ?? DateTime.UtcNow; ch.PaidAmount = value ?? ch.Amount; }
        return true;
    }

    public async Task<WebhookResult> HandleWebhookAsync(string body, string? providedToken)
    {
        var expected = _settings.Get(SettingKeys.AsaasWebhookToken);
        if (string.IsNullOrEmpty(expected)) return new(503, "Webhook do Asaas não configurado (ASAAS_WEBHOOK_TOKEN).");
        if (!WebhookUtil.TokenMatches(expected, providedToken)) return new(401, "Token inválido.");

        JsonNode? root;
        try { root = JsonNode.Parse(body); } catch (System.Text.Json.JsonException) { return new(400, "JSON inválido."); }
        var evType = Json(root?["event"]);
        if (root is null || evType is null) return new(400, "Payload inválido.");
        var extId = Json(root["id"]) ?? "sha:" + ContractService.Sha256(body);

        var ev = await WebhookUtil.RegisterAsync(_db, "asaas", extId, evType, body);
        if (ev is null) return new(200, "Evento duplicado ignorado.");

        try
        {
            var payment = root["payment"];
            var asaasId = Json(payment?["id"]);
            var ch = asaasId == null ? null : await _db.Charges.Include(c => c.Customer).FirstOrDefaultAsync(c => c.AsaasId == asaasId);
            if (ch is null) { ev.Status = WebhookStatus.Ignored; ev.Error = "Cobrança não encontrada."; }
            else
            {
                var newStatus = evType switch
                {
                    "PAYMENT_RECEIVED" or "PAYMENT_CONFIRMED" => ChargeStatus.Pago,
                    "PAYMENT_OVERDUE" => ChargeStatus.Vencido,
                    "PAYMENT_DELETED" => ChargeStatus.Cancelado,
                    "PAYMENT_REFUNDED" => ChargeStatus.Estornado,
                    _ => (ChargeStatus?)null
                };
                if (newStatus is null) ev.Status = WebhookStatus.Ignored;
                else
                {
                    decimal? val = decimal.TryParse(Json(payment?["value"]), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;
                    DateTime? paid = DateTime.TryParse(Json(payment?["paymentDate"]), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : null;
                    var changed = Apply(ch, newStatus.Value, paid, val);
                    ev.Status = WebhookStatus.Processed;
                    if (changed)
                    {
                        await _notify.CreateAsync(newStatus == ChargeStatus.Pago ? NotificationType.Success : NotificationType.Warning, NotificationSource.Billing,
                            $"Cobrança {newStatus}", $"{ch.Customer?.Name} • {ch.Amount:C2}", "/Charges");
                    }
                }
            }
            ev.ProcessedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
            if (ch?.Status == ChargeStatus.Pago) await CommissionsAsync();
            return new(200, "OK");
        }
        catch (Exception ex)
        {
            ev.Status = WebhookStatus.Failed; ev.Error = ex.Message.Truncate(500);
            await _db.SaveChangesAsync();
            return new(500, "Erro ao processar.");
        }
    }

    private static string? Json(JsonNode? n) => n is JsonValue v ? (v.TryGetValue<string>(out var s) ? s : v.ToJsonString().Trim('"')) : null;

    public async Task<int> MarkOverdueAsync()
    {
        var today = DateTime.SpecifyKind(AppTime.Now.Date, DateTimeKind.Utc);
        var list = await _db.Charges.Where(c => c.Status == ChargeStatus.Pendente && c.DueDate < today).ToListAsync();
        foreach (var c in list) c.Status = ChargeStatus.Vencido;
        if (list.Count > 0) await _db.SaveChangesAsync();
        return list.Count;
    }
}
