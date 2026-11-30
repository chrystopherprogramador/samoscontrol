using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SamosControl.Domain;
using SamosControl.Infrastructure;
using SamosControl.Web.Infrastructure;

namespace SamosControl.Web.Controllers;

/// <summary>Global search (Ctrl K): results are filtered by the caller's permissions.</summary>
public class SearchController : AppController
{
    private readonly AppDbContext _db;
    private readonly RequestPermissions _perms;
    public SearchController(AppDbContext db, RequestPermissions perms) { _db = db; _perms = perms; }

    [HttpGet]
    public async Task<IActionResult> Query(string? q)
    {
        q = (q ?? "").Trim();
        var res = new List<object>();
        if (q.Length < 2) return Json(res);
        var like = $"%{q.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
        if (_perms.Has(Perm.CrmView))
        {
            foreach (var c in await _db.Customers.Where(x => EF.Functions.ILike(x.Name, like, "\\")).OrderBy(x => x.Name).Take(5).Select(x => new { x.Id, x.Name }).ToListAsync())
                res.Add(new { text = c.Name, group = "Cliente", href = Url.Action("Details", "Customers", new { id = c.Id }) });
            foreach (var l in await _db.Leads.Where(x => EF.Functions.ILike(x.Name, like, "\\")).OrderBy(x => x.Name).Take(5).Select(x => new { x.Id, x.Name }).ToListAsync())
                res.Add(new { text = l.Name, group = "Lead", href = Url.Action("Details", "Leads", new { id = l.Id }) });
        }
        if (_perms.Has(Perm.ContractsView))
            foreach (var c in await _db.Contracts.Where(x => EF.Functions.ILike(x.Title, like, "\\")).OrderByDescending(x => x.Id).Take(5).Select(x => new { x.Id, x.Title }).ToListAsync())
                res.Add(new { text = c.Title, group = "Contrato", href = Url.Action("Details", "Contracts", new { id = c.Id }) });
        if (_perms.Has(Perm.ProjectsView))
            foreach (var t in await _db.WorkTasks.Where(x => EF.Functions.ILike(x.Title, like, "\\")).OrderByDescending(x => x.Id).Take(5).Select(x => new { x.Id, x.Title }).ToListAsync())
                res.Add(new { text = t.Title, group = "Tarefa", href = Url.Action("Task", "Projects", new { id = t.Id }) });
        return Json(res);
    }
}
