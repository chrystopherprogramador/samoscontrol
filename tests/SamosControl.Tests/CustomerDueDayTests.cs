using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SamosControl.Application;
using SamosControl.Domain;
using SamosControl.Infrastructure;
using SamosControl.Integrations;

namespace SamosControl.Tests;

public class CustomerDueDayTests
{
    [Fact]
    public async Task ExtendOverdueCharge_ThenFollowNewDay_WithoutTouchingContract()
    {
        var asaas = new FakeAsaas();
        using var h = new TestHost(configure: s => s.AddSingleton<IAsaasIntegration>(asaas));
        using var sc = h.Scope();
        var db = sc.ServiceProvider.GetRequiredService<AppDbContext>();
        var today = AppTime.Now.Date;
        var ext = today.AddDays(7);
        if (ext.Day > 28) ext = new DateTime(ext.Year, ext.Month, 1).AddMonths(1).AddDays(4);
        var next = new DateTime(ext.Year, ext.Month, 28).AddMonths(1); // later charge, due on the 28th
        var cust = new Customer { Name = "ACME" };
        db.Customers.Add(cust); await db.SaveChangesAsync();
        var k = new Contract { Title = "t", CustomerId = cust.Id, Status = ContractStatus.Assinado, MonthlyValue = 100, MonthlyStart = today.AddDays(-3) };
        db.Contracts.Add(k); await db.SaveChangesAsync();
        DateTime U(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
        db.Charges.AddRange(
            new Charge { CustomerId = cust.Id, ContractId = k.Id, Kind = BillingPlan.Monthly, Sequence = 1, Amount = 100, DueDate = U(today.AddDays(-3)), Status = ChargeStatus.Vencido, Description = "m1" },
            new Charge { CustomerId = cust.Id, ContractId = k.Id, Kind = BillingPlan.Monthly, Sequence = 2, Amount = 100, DueDate = U(next), Status = ChargeStatus.Pendente, Description = "m2" });
        await db.SaveChangesAsync();

        var (moved, _) = await sc.ServiceProvider.GetRequiredService<BillingService>().ChangeDueDayAsync(cust.Id, null, ext);

        var cs = await db.Charges.AsNoTracking().OrderBy(c => c.Sequence).ToListAsync();
        Assert.Equal(ext, cs[0].DueDate.Date);
        Assert.Equal(ChargeStatus.Pendente, cs[0].Status);
        Assert.Equal(ext.Day, (await db.Customers.AsNoTracking().FirstAsync()).BillingDay);
        Assert.Equal(ext.Day, cs[1].DueDate.Day);
        Assert.True(moved >= 1);
        Assert.Equal(k.MonthlyStart, (await db.Contracts.AsNoTracking().FirstAsync()).MonthlyStart);
    }

    [Fact]
    public async Task AwaitingSignature_CanBeBilledOnDemand_AndCancellingCancelsItsCharges()
    {
        var asaas = new FakeAsaas();
        using var h = new TestHost(configure: s => s.AddSingleton<IAsaasIntegration>(asaas));
        using var sc = h.Scope();
        var db = sc.ServiceProvider.GetRequiredService<AppDbContext>();
        var cust = new Customer { Name = "ACME" };
        db.Customers.Add(cust); await db.SaveChangesAsync();
        var k = new Contract { Title = "t", CustomerId = cust.Id, Status = ContractStatus.AguardandoAssinatura, MonthlyValue = 100, MonthlyStart = AppTime.Now.Date.AddDays(5), MonthlyMonths = 2 };
        var draft = new Contract { Title = "r", CustomerId = cust.Id, Status = ContractStatus.Rascunho, MonthlyValue = 100, MonthlyStart = AppTime.Now.Date.AddDays(5), MonthlyMonths = 2 };
        db.Contracts.AddRange(k, draft); await db.SaveChangesAsync();
        var cb = sc.ServiceProvider.GetRequiredService<ContractBillingService>();

        Assert.Equal(2, (await cb.GenerateAsync(k.Id)).Created);
        Assert.Equal(0, (await cb.GenerateAsync(draft.Id)).Created);
        Assert.Equal(0, await cb.GenerateDueAsync()); // the daily job still bills only signed contracts

        await sc.ServiceProvider.GetRequiredService<ContractService>().CancelAsync(k.Id);
        Assert.All(await db.Charges.AsNoTracking().Where(c => c.ContractId == k.Id).ToListAsync(), c => Assert.Equal(ChargeStatus.Cancelado, c.Status));
    }
}


public class DeleteTests
{
    [Fact]
    public async Task DeleteCharge_AndContract_RefusePaid_ButRemoveOpenOnes()
    {
        using var h = new TestHost(configure: s => s.AddSingleton<IAsaasIntegration>(new FakeAsaas()));
        using var sc = h.Scope();
        var db = sc.ServiceProvider.GetRequiredService<AppDbContext>();
        var cust = new Customer { Name = "ACME" };
        db.Customers.Add(cust); await db.SaveChangesAsync();
        var k = new Contract { Title = "t", CustomerId = cust.Id, Status = ContractStatus.Assinado };
        db.Contracts.Add(k); await db.SaveChangesAsync();
        Charge Ch(int seq, ChargeStatus st) => new() { CustomerId = cust.Id, ContractId = k.Id, Kind = BillingPlan.Monthly, Sequence = seq, Amount = 10, DueDate = DateTime.UtcNow.AddDays(5), Status = st, Description = "d", AsaasId = "pay_" + seq };
        var open = Ch(1, ChargeStatus.Pendente); var paid = Ch(2, ChargeStatus.Pago);
        db.Charges.AddRange(open, paid); await db.SaveChangesAsync();
        var billing = sc.ServiceProvider.GetRequiredService<BillingService>();
        var contracts = sc.ServiceProvider.GetRequiredService<ContractService>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => billing.DeleteChargeAsync(paid.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => contracts.DeleteAsync(k.Id)); // has a paid charge
        Assert.Equal(2, await db.Charges.CountAsync());

        await billing.DeleteChargeAsync(open.Id);
        Assert.Equal(1, await db.Charges.CountAsync());

        paid.Status = ChargeStatus.Cancelado; await db.SaveChangesAsync();
        await contracts.DeleteAsync(k.Id);
        Assert.Equal(0, await db.Charges.CountAsync());
        Assert.Equal(0, await db.Contracts.CountAsync());
    }
}
