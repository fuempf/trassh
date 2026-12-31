using Microsoft.AspNetCore.Mvc;
using DB;
using DB.Models;
using Honeypots;
using Web.Live;

namespace Web.Controllers;

public enum TimeRange
{
    Hour,   // last 60 minutes
    Day,    // last 24 hours
    Week,   // last 7 days
    Month,  // last 30 days
    All,    // everything
}

public class DashboardController : Controller
{
    private readonly TrasshContext _db;
    private readonly HoneypotStatus _status;
    private readonly DashboardSnapshotService _snapshots;

    public DashboardController(TrasshContext db, HoneypotStatus status, DashboardSnapshotService snapshots)
    {
        _db = db;
        _status = status;
        _snapshots = snapshots;
    }

    [HttpGet]
    public IActionResult Status()
    {
        var services = _status.All
            .OrderBy(kvp => kvp.Key)
            .Select(kvp => new
            {
                protocol = kvp.Key.ToString(),
                enabled = kvp.Value.Enabled,
                listening = kvp.Value.IsListening,
                port = kvp.Value.Port,
                lastAttemptAt = kvp.Value.LastAttemptAt,
                connections = kvp.Value.ConnectionCount,
                error = kvp.Value.LastError,
            })
            .ToList();

        var enabledServices = _status.All.Values.Where(s => s.Enabled).ToList();
        return Json(new
        {
            listening = enabledServices.Count > 0 && enabledServices.All(s => s.IsListening),
            services,
        });
    }

    public async Task<IActionResult> Index(TimeRange range = TimeRange.Week, int page = 1, Protocol? protocol = null)
    {
        var data = await _snapshots.BuildAsync(range, page, protocol);

        ViewBag.Range = range;
        ViewBag.Protocol = protocol;
        ViewBag.PageSize = DashboardSnapshotService.PageSize;

        return View(data);
    }
}
