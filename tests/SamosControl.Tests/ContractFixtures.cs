using Microsoft.Extensions.DependencyInjection;
using SamosControl.Application;
using SamosControl.Infrastructure;
using SamosControl.Integrations;

namespace SamosControl.Tests;

/// <summary>Minimum data the pre-contract validator requires (company identity and contracted scope).</summary>
public static class ContractFixtures
{
    public static async Task PrepareAsync(IServiceProvider sp, int contractId)
    {
        var db = sp.GetRequiredService<AppDbContext>(); var st = sp.GetRequiredService<SettingsService>();
        foreach (var (k, v) in new Dictionary<string, string>
        {
            [SettingKeys.CompanyName] = "SAMOS INFORMÁTICA LTDA", [SettingKeys.CompanyDocument] = "11222333000181", [SettingKeys.CompanyAddress] = "Rua das Flores, 10, Goiânia, GO"
        }) await st.SetAsync(db, k, v);
        var c = await db.Contracts.FindAsync(contractId);
        if (c != null && string.IsNullOrWhiteSpace(c.ServicesDescription)) { c.ServicesDescription = "Licença de uso, suporte técnico e manutenção"; await db.SaveChangesAsync(); }
    }
}
