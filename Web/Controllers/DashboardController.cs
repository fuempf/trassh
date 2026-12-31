using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using DB;
using DB.Models;
using Honeypots;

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

    public DashboardController(TrasshContext db, HoneypotStatus status)
    {
        _db = db;
        _status = status;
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

    private const int PageSize = 20;

    public async Task<IActionResult> Index(TimeRange range = TimeRange.Week, int page = 1, Protocol? protocol = null)
    {
        // Start of the selected window; null means "all time".
        DateTime? since = range switch
        {
            TimeRange.Hour => DateTime.UtcNow.AddHours(-1),
            TimeRange.Day => DateTime.UtcNow.AddHours(-24),
            TimeRange.Week => DateTime.UtcNow.AddDays(-7),
            TimeRange.Month => DateTime.UtcNow.AddDays(-30),
            _ => null,
        };

        IQueryable<LoginAttempt> Filter()
        {
            var q = _db.LoginAttempts.AsQueryable();
            if (since != null) q = q.Where(a => a.Timestamp >= since);
            if (protocol != null) q = q.Where(a => a.Protocol == protocol);
            return q;
        }

        int totalAttempts = await Filter().CountAsync();
        int totalPages = Math.Max(1, (int)Math.Ceiling(totalAttempts / (double)PageSize));
        page = Math.Clamp(page, 1, totalPages);

        var attempts = await Filter()
            .OrderByDescending(a => a.Timestamp)
            .Skip((page - 1) * PageSize)
            .Take(PageSize)
            .ToListAsync();

        ViewBag.Range = range;
        ViewBag.Protocol = protocol;
        ViewBag.Page = page;
        ViewBag.PageSize = PageSize;
        ViewBag.TotalPages = totalPages;
        ViewBag.TotalAttempts = totalAttempts;
        ViewBag.UniqueIps = await Filter()
            .Select(a => a.IPAddress)
            .Distinct()
            .CountAsync();
        ViewBag.UniqueUsers = await Filter()
            .Select(a => a.Username)
            .Distinct()
            .CountAsync();

        ViewBag.TopUsernames = await Filter()
            .GroupBy(a => a.Username)
            .OrderByDescending(g => g.Count())
            .Take(10)
            .Select(g => new CountItem(g.Key, g.Count()))
            .ToListAsync();

        ViewBag.TopPasswords = await Filter()
            .GroupBy(a => a.Password)
            .OrderByDescending(g => g.Count())
            .Take(10)
            .Select(g => new CountItem(g.Key, g.Count()))
            .ToListAsync();

        ViewBag.TopIps = await Filter()
            .GroupBy(a => a.IPAddress)
            .OrderByDescending(g => g.Count())
            .Take(10)
            .Select(g => new CountItem(g.Key.ToString()!, g.Count()))
            .ToListAsync();

        // Protocol counts always cover ALL protocols (not narrowed by the protocol
        // filter) so the widget doubles as a visual filter overview.
        IQueryable<LoginAttempt> FilterIgnoringProtocol()
        {
            var q = _db.LoginAttempts.AsQueryable();
            return since == null ? q : q.Where(a => a.Timestamp >= since);
        }

        ViewBag.ProtocolCounts = await FilterIgnoringProtocol()
            .GroupBy(a => a.Protocol)
            .OrderByDescending(g => g.Count())
            .Select(g => new CountItem(g.Key.ToString(), g.Count()))
            .ToListAsync();

        ViewBag.TopCountries = await Filter()
            .Where(a => a.Country != null)
            .GroupBy(a => a.Country!)
            .OrderByDescending(g => g.Count())
            .Take(10)
            .Select(g => new CountItem(g.Key, g.Count()))
            .ToListAsync();

        // Full country counts (not just the top 10) drive the choropleth map.
        ViewBag.CountryCounts = await Filter()
            .Where(a => a.Country != null)
            .GroupBy(a => a.Country!)
            .Select(g => new CountItem(g.Key, g.Count()))
            .ToListAsync();

        // Timeline: bucket size adapts to the selected range. One series per protocol.
        var raw = await Filter().Select(a => new { a.Timestamp, a.Protocol }).ToListAsync();

        DateTime start;
        TimeSpan bucketSize;
        string labelFormat;
        switch (range)
        {
            case TimeRange.Hour:
                start = FloorTo(DateTime.UtcNow.AddHours(-1), TimeSpan.FromMinutes(1));
                bucketSize = TimeSpan.FromMinutes(1);
                labelFormat = "HH:mm";
                break;
            case TimeRange.Day:
                start = FloorTo(DateTime.UtcNow.AddHours(-24), TimeSpan.FromHours(1));
                bucketSize = TimeSpan.FromHours(1);
                labelFormat = "HH:mm";
                break;
            case TimeRange.Month:
                start = DateTime.UtcNow.Date.AddDays(-29);
                bucketSize = TimeSpan.FromDays(1);
                labelFormat = "MM-dd";
                break;
            case TimeRange.All:
                bucketSize = TimeSpan.FromDays(1);
                labelFormat = "yyyy-MM-dd";
                var oldest = raw.Count > 0 ? raw.Min(a => a.Timestamp).Date : DateTime.UtcNow.Date.AddDays(-6);
                // daily buckets, but never more than needed; cap at 10 years
                start = oldest < DateTime.UtcNow.Date.AddYears(-10)
                    ? DateTime.UtcNow.Date.AddYears(-10)
                    : oldest;
                break;
            default: // Week
                start = FloorTo(DateTime.UtcNow.AddDays(-7), TimeSpan.FromHours(1));
                bucketSize = TimeSpan.FromHours(1);
                labelFormat = "MM-dd HH:mm";
                break;
        }

        var end = DateTime.UtcNow;
        var bucketKeys = new List<DateTime>();
        for (var t = start; t <= end; t += bucketSize)
        {
            bucketKeys.Add(t);
        }
        var bucketSet = bucketKeys.ToHashSet();

        // Bucket counts per protocol; protocols without attempts in the window are omitted.
        var perProtocol = new Dictionary<Protocol, Dictionary<DateTime, int>>();
        foreach (var item in raw)
        {
            var bucket = FloorTo(item.Timestamp, bucketSize);
            if (!bucketSet.Contains(bucket)) continue;
            if (!perProtocol.TryGetValue(item.Protocol, out var protoBuckets))
            {
                protoBuckets = [];
                perProtocol[item.Protocol] = protoBuckets;
            }
            protoBuckets[bucket] = protoBuckets.GetValueOrDefault(bucket) + 1;
        }

        ViewBag.ProtocolTimelines = perProtocol
            .OrderBy(kvp => kvp.Key)
            .Select(kvp => new ProtocolTimeline(
                kvp.Key.ToString(),
                [.. bucketKeys.Select(k => new TimelinePoint(k.ToString(labelFormat), kvp.Value.GetValueOrDefault(k)))]))
            .ToList();

        ViewBag.TimelineTitle = range switch
        {
            TimeRange.Hour => "Attempts per minute by protocol (last hour, UTC)",
            TimeRange.Day => "Attempts per hour by protocol (last 24 h, UTC)",
            TimeRange.Month => "Attempts per day by protocol (last 30 days, UTC)",
            TimeRange.All => "Attempts per day by protocol (all time, UTC)",
            _ => "Attempts per hour by protocol (last 7 days, UTC)",
        };

        return View(attempts);
    }

    private static DateTime FloorTo(DateTime t, TimeSpan bucket)
    {
        var ticks = t.Ticks - t.Ticks % bucket.Ticks;
        return new DateTime(ticks, DateTimeKind.Utc);
    }

    public record CountItem(string Name, int Count);
    public record TimelinePoint(string Label, int Count);
    public record ProtocolTimeline(string Protocol, List<TimelinePoint> Points);
}
