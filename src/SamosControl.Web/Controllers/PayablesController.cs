using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SamosControl.Application;
using SamosControl.Domain;
using SamosControl.Infrastructure;
using SamosControl.Web.Infrastructure;

namespace SamosControl.Web.Controllers;

public class PayableForm
{
    public int Id { get; set; }
    public string Description { get; set; } = "";
    public string? Payee { get; set; }
    public string? Category { get; set; }
    public decimal Amount { get; set; }
    public DateTime DueDate { get; set; } = DateTime.Today;
    public string? PixKeyType { get; set; }
    public string? PixKey { get; set; }
    public string? BarCode { get; set; }
    public string? Notes { get; set; }
}

/// <summary>One line of the "Contas a pagar" list: a manual payable or a seller commission.</summary>
public record PayableRow(string Key, bool IsCommission, int Id, string Description, string? Payee, decimal Amount, DateTime Due,
    string State, string? Pix, string? BarCode, string? Error, string? Reference, DateTime? PaidAt, bool Open)
{
    public bool Authorizable => State == PayablesController.Waiting;
}

[RequirePermission(Perm.PayablesView)]
public class PayablesController : AppController
{
    public const string Waiting = "Aguardando autorização";
    public const string Authorized = "Autorizada";
    public const string Processing = "Em processamento";
    public const string Paid = "Paga";
    public const string Failed = "Erro";
    public const string Canceled = "Cancelada";
    public static readonly string[] States = { Waiting, Authorized, Processing, Failed, Paid, Canceled };
    private const int ListLimit = 500;

    private readonly AppDbContext _db;
    private readonly PayableService _svc;
    private readonly CommissionService _commissions;
    private readonly RequestPermissions _perms;
    public PayablesController(AppDbContext db, PayableService svc, CommissionService commissions, RequestPermissions perms)
    { _db = db; _svc = svc; _commissions = commissions; _perms = perms; }

    private static string StateOf(PayableStatus s, DateTime? authorizedAt) => s switch
    {
        PayableStatus.Pendente => authorizedAt == null ? Waiting : Authorized,
        PayableStatus.EmProcessamento => Processing,
        PayableStatus.Paga => Paid,
        PayableStatus.Erro => Failed,
        _ => Canceled
    };

    private static string StateOf(CommissionStatus s, DateTime? authorizedAt) => s switch
    {
        CommissionStatus.Pendente => authorizedAt == null ? Waiting : Authorized,
        CommissionStatus.EmProcessamento => Processing,
        CommissionStatus.Paga => Paid,
        CommissionStatus.Erro => Failed,
        _ => Canceled
    };

    public static string BadgeOf(string state) => state switch
    {
        Waiting => "bg-warning text-dark",
        Authorized or Processing => "bg-info text-dark",
        Paid => "bg-success",
        Failed => "bg-danger",
        _ => "bg-secondary"
    };

    public async Task<IActionResult> Index(string? q, string? state, string? origin, DateTime? from, DateTime? to, bool canceled = false)
    {
        var f = UtcDate(from); var t = UtcDate(to);
        var rows = new List<PayableRow>();
        if (origin != "comissao")
        {
            var pq = _db.Payables.AsNoTracking().AsQueryable();
            if (!string.IsNullOrWhiteSpace(q))
            {
                var like = $"%{q.Trim()}%";
                pq = pq.Where(p => EF.Functions.ILike(p.Description, like) || (p.Payee != null && EF.Functions.ILike(p.Payee, like)) || (p.Category != null && EF.Functions.ILike(p.Category, like)));
            }
            if (f.HasValue) pq = pq.Where(p => p.DueDate >= f);
            if (t.HasValue) pq = pq.Where(p => p.DueDate <= t);
            rows.AddRange((await pq.OrderByDescending(p => p.DueDate).Take(ListLimit).ToListAsync()).Select(p => new PayableRow(
                "p:" + p.Id, false, p.Id, p.Description + (p.Category != null ? $" ({p.Category})" : ""), p.Payee, p.Amount, p.DueDate,
                StateOf(p.Status, p.AuthorizedAt), p.PixKey, p.BarCode, p.Error, p.PayoutReference, p.PaidAt,
                p.Status is PayableStatus.Pendente or PayableStatus.Erro or PayableStatus.EmProcessamento)));
        }
        if (origin != "conta")
        {
            var cq = _db.Commissions.AsNoTracking().Include(c => c.Seller).Include(c => c.Customer).AsQueryable();
            if (!string.IsNullOrWhiteSpace(q))
            {
                var like = $"%{q.Trim()}%";
                cq = cq.Where(c => EF.Functions.ILike(c.Seller!.Name, like) || EF.Functions.ILike(c.Customer!.Name, like));
            }
            if (f.HasValue) cq = cq.Where(c => c.CreatedAt >= f);
            if (t.HasValue) { var end = t.Value.AddDays(1); cq = cq.Where(c => c.CreatedAt < end); }
            rows.AddRange((await cq.OrderByDescending(c => c.Id).Take(ListLimit).ToListAsync()).Select(c => new PayableRow(
                "c:" + c.Id, true, c.Id, $"Comissão {c.Kind} {c.Sequence} — {c.Customer?.Name}", c.Seller?.Name, c.Amount, DateTime.SpecifyKind(c.CreatedAt.Date, DateTimeKind.Utc),
                StateOf(c.Status, c.AuthorizedAt), c.PixKey ?? c.Seller?.PixKey, null, c.Error, c.PayoutReference, c.PaidAt,
                c.Status is CommissionStatus.Pendente or CommissionStatus.Erro or CommissionStatus.EmProcessamento)));
        }
        if (!string.IsNullOrWhiteSpace(state)) rows = rows.Where(r => r.State == state).ToList();
        else if (!canceled) rows = rows.Where(r => r.State != Canceled).ToList();
        rows = rows.OrderByDescending(r => r.Open).ThenBy(r => r.Open ? r.Due : DateTime.MaxValue).ThenByDescending(r => r.Due).ToList();

        ViewBag.Q = q; ViewBag.State = state; ViewBag.Origin = origin; ViewBag.From = from; ViewBag.To = to; ViewBag.Canceled = canceled;
        ViewBag.Total = rows.Count;
        ViewBag.TotalAmount = rows.Sum(r => r.Amount);
        ViewBag.OpenAmount = rows.Where(r => r.Open).Sum(r => r.Amount);
        ViewBag.WaitingAmount = rows.Where(r => r.Authorizable).Sum(r => r.Amount);
        ViewBag.Auto = _svc.AutoPayout;
        return View(rows.Take(ListLimit).ToList());
    }

    /// <summary>Bulk action on the selected lines (keys "p:{id}" = conta, "c:{id}" = comissão).</summary>
    [HttpPost]
    public async Task<IActionResult> Bulk(string[]? keys, string op, string? back)
    {
        var (payIds, comIds) = Split(keys);
        if (payIds.Count + comIds.Count == 0) { FlashWarn("Selecione ao menos uma conta."); return BackToList(back); }
        if (payIds.Count > 0 && !_perms.Has(Perm.PayablesManage) || comIds.Count > 0 && !_perms.Has(Perm.CommissionsPay))
        { FlashFail("Você não tem permissão para esta ação em todos os itens selecionados."); return BackToList(back); }
        var msgs = new List<string>();
        try
        {
            switch (op)
            {
                case "autorizar":
                    if (payIds.Count > 0)
                    {
                        var r = await _svc.AuthorizeAsync(payIds);
                        msgs.Add($"{r.Authorized} conta(s) autorizada(s): {r.Paid} paga(s) via Pix, {r.Processing} em processamento, {r.Failed} com erro, {r.Manual} para pagamento manual.");
                    }
                    if (comIds.Count > 0) msgs.Add(CommissionsController.AuthorizationMessage(await _commissions.AuthorizeAsync(comIds)));
                    break;
                case "cancelar":
                    int ok = 0; var fails = new List<string>();
                    foreach (var id in payIds) { try { await _svc.CancelAsync(id); ok++; } catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException) { fails.Add($"#{id}: {ex.Message}"); } }
                    foreach (var id in comIds) { try { await _commissions.CancelAsync(id); ok++; } catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException) { fails.Add($"comissão #{id}: {ex.Message}"); } }
                    msgs.Add($"{ok} item(ns) cancelado(s)." + (fails.Count > 0 ? " Falhas: " + string.Join("; ", fails) : ""));
                    break;
                default:
                    FlashFail("Ação inválida."); return BackToList(back);
            }
            Flash(string.Join(" ", msgs));
        }
        catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException) { FlashFail(ex.Message); }
        return BackToList(back);
    }

    private static (List<int> Payables, List<int> Commissions) Split(string[]? keys)
    {
        var p = new List<int>(); var c = new List<int>();
        foreach (var k in keys ?? Array.Empty<string>())
        {
            var parts = k.Split(':', 2);
            if (parts.Length != 2 || !int.TryParse(parts[1], out var id)) continue;
            if (parts[0] == "p") p.Add(id); else if (parts[0] == "c") c.Add(id);
        }
        return (p.Distinct().ToList(), c.Distinct().ToList());
    }

    private IActionResult BackToList(string? back) =>
        !string.IsNullOrEmpty(back) && back.StartsWith('?') && !back.Contains("//") ? LocalRedirect(Url.Action(nameof(Index)) + back) : RedirectToAction(nameof(Index));

    [RequirePermission(Perm.PayablesManage)]
    public IActionResult Create() => View("Form", new PayableForm());

    [RequirePermission(Perm.PayablesManage)]
    public async Task<IActionResult> Edit(int id)
    {
        var p = await _db.Payables.FindAsync(id);
        if (p == null) return NotFound();
        return View("Form", new PayableForm
        {
            Id = p.Id, Description = p.Description, Payee = p.Payee, Category = p.Category, Amount = p.Amount, DueDate = p.DueDate.Date,
            PixKeyType = p.PixKeyType, PixKey = p.PixKey, BarCode = p.BarCode, Notes = p.Notes
        });
    }

    [HttpPost, RequirePermission(Perm.PayablesManage)]
    public async Task<IActionResult> Save(PayableForm m)
    {
        var input = new PayableInput(m.Description, m.Payee, m.Category, m.Amount, m.DueDate, m.PixKeyType, m.PixKey, m.BarCode, m.Notes);
        try
        {
            if (m.Id == 0) await _svc.CreateAsync(input); else await _svc.UpdateAsync(m.Id, input);
            Flash(m.Id == 0 ? "Conta lançada. Ela aguarda a sua autorização para ser paga." : "Conta atualizada.");
            return RedirectToAction(nameof(Index));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            ModelState.AddModelError("", ex.Message);
            return View("Form", m);
        }
    }

    [HttpPost, RequirePermission(Perm.PayablesManage)]
    public async Task<IActionResult> Authorize(int id, string? back)
    {
        try
        {
            var r = await _svc.AuthorizeAsync(new[] { id });
            if (r.Authorized == 0) FlashWarn("Esta conta não está aguardando autorização.");
            else if (r.Paid > 0) Flash("Conta autorizada e paga via Pix.");
            else if (r.Processing > 0) Flash("Conta autorizada; Pix em processamento no banco.");
            else if (r.Failed > 0) FlashFail("Conta autorizada, mas o Pix falhou. Veja o erro na lista.");
            else Flash("Conta autorizada. Faça o pagamento e clique em \"Marcar paga\".");
        }
        catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException) { FlashFail(ex.Message); }
        return BackToList(back);
    }

    [HttpPost, RequirePermission(Perm.PayablesManage)]
    public async Task<IActionResult> MarkPaid(int id, string? reference, string? back) => await Act(() => _svc.MarkPaidAsync(id, reference), "Conta marcada como paga.", back);

    [HttpPost, RequirePermission(Perm.PayablesManage)]
    public async Task<IActionResult> Retry(int id, string? back) => await Act(() => _svc.RetryAsync(id), "Pix reenviado.", back);

    [HttpPost, RequirePermission(Perm.PayablesManage)]
    public async Task<IActionResult> Cancel(int id, string? back) => await Act(() => _svc.CancelAsync(id), "Conta cancelada.", back);

    private async Task<IActionResult> Act(Func<Task> a, string ok, string? back)
    {
        try { await a(); Flash(ok); }
        catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException) { FlashFail(ex.Message); }
        return BackToList(back);
    }
}
