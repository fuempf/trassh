using DB;
using DB.Models;
using Microsoft.EntityFrameworkCore;
using Web.Controllers;
using Web.Live;

namespace Web.Live;

/// <summary>
/// Computes a complete dashboard snapshot for a (range, protocol, page) filter.
/// Shared by the initial MVC render and the live WebSocket updates so both always
/// show exactly the same data.
/// </summary>
public class DashboardSnapshotService
{
    public const int PageSize = 20;

    private readonly IServiceScopeFactory _scopeFactory;

    public DashboardSnapshotService(IServiceScopeFactory scopeFactory)
    {
        _scopeFactory = scopeFactory;
    }

    public async Task<DashboardData> BuildAsync(TimeRange range, int page, Protocol? protocol, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TrasshContext>();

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
            var q = db.LoginAttempts.AsQueryable();
            if (since != null) q = q.Where(a => a.Timestamp >= since);
            if (protocol != null) q = q.Where(a => a.Protocol == protocol);
            return q;
        }

        int totalAttempts = await Filter().CountAsync(ct);
        int totalPages = Math.Max(1, (int)Math.Ceiling(totalAttempts / (double)PageSize));
        page = Math.Clamp(page, 1, totalPages);

        var attempts = await Filter()
            .OrderByDescending(a => a.Timestamp)
            .Skip((page - 1) * PageSize)
            .Take(PageSize)
            .Select(a => new AttemptRow(
                a.Timestamp.ToString("yyyy-MM-dd HH:mm:ss"),
                a.Protocol.ToString(),
                a.IPAddress.ToString()!,
                a.Country,
                a.City,
                a.Latitude,
                a.Longitude,
                a.Username,
                a.Password))
            .ToListAsync(ct);

        var data = new DashboardData(
            totalAttempts,
            await Filter().Select(a => a.IPAddress).Distinct().CountAsync(ct),
            await Filter().Select(a => a.Username).Distinct().CountAsync(ct),
            await Filter()
                .GroupBy(a => a.Username)
                .OrderByDescending(g => g.Count())
                .Take(10)
                .Select(g => new CountItem(g.Key, g.Count()))
                .ToListAsync(ct),
            await Filter()
                .GroupBy(a => a.Password)
                .OrderByDescending(g => g.Count())
                .Take(10)
                .Select(g => new CountItem(g.Key, g.Count()))
                .ToListAsync(ct),
            await Filter()
                .GroupBy(a => a.IPAddress)
                .OrderByDescending(g => g.Count())
                .Take(10)
                .Select(g => new CountItem(g.Key.ToString()!, g.Count()))
                .ToListAsync(ct),
            await Filter()
                .Where(a => a.Country != null)
                .GroupBy(a => a.Country!)
                .OrderByDescending(g => g.Count())
                .Take(10)
                .Select(g => new CountItem(g.Key, g.Count()))
                .ToListAsync(ct),
            // Full country counts (not just the top 10) drive the choropleth map.
            await Filter()
                .Where(a => a.Country != null)
                .GroupBy(a => a.Country!)
                .Select(g => new CountItem(g.Key, g.Count()))
                .ToListAsync(ct),
            // Protocol counts always cover ALL protocols (not narrowed by the protocol
            // filter) so the widget doubles as a visual filter overview.
            await (since == null
                    ? db.LoginAttempts.AsQueryable()
                    : db.LoginAttempts.Where(a => a.Timestamp >= since))
                .GroupBy(a => a.Protocol)
                .OrderByDescending(g => g.Count())
                .Select(g => new CountItem(g.Key.ToString(), g.Count()))
                .ToListAsync(ct),
            null!, // timeline placeholder, filled below
            null!, // title placeholder, filled below
            attempts,
            page,
            totalPages);

        var (timelines, title) = await BuildTimelineAsync(db, range, since, protocol, ct);
        return data with { ProtocolTimelines = timelines, TimelineTitle = title };
    }

    private static async Task<(List<ProtocolTimeline>, string)> BuildTimelineAsync(
        TrasshContext db, TimeRange range, DateTime? since, Protocol? protocol, CancellationToken ct)
    {
        IQueryable<LoginAttempt> Filter()
        {
            var q = db.LoginAttempts.AsQueryable();
            if (since != null) q = q.Where(a => a.Timestamp >= since);
            if (protocol != null) q = q.Where(a => a.Protocol == protocol);
            return q;
        }

        // Timeline: bucket size adapts to the selected range. One series per protocol.
        var raw = await Filter().Select(a => new { a.Timestamp, a.Protocol }).ToListAsync(ct);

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

        var timelines = perProtocol
            .OrderBy(kvp => kvp.Key)
            .Select(kvp => new ProtocolTimeline(
                kvp.Key.ToString(),
                [.. bucketKeys.Select(k => new TimelinePoint(k.ToString(labelFormat), kvp.Value.GetValueOrDefault(k)))]))
            .ToList();

        string title = range switch
        {
            TimeRange.Hour => "Attempts per minute by protocol (last hour, UTC)",
            TimeRange.Day => "Attempts per hour by protocol (last 24 h, UTC)",
            TimeRange.Month => "Attempts per day by protocol (last 30 days, UTC)",
            TimeRange.All => "Attempts per day by protocol (all time, UTC)",
            _ => "Attempts per hour by protocol (last 7 days, UTC)",
        };

        return (timelines, title);
    }

    private static DateTime FloorTo(DateTime t, TimeSpan bucket)
    {
        var ticks = t.Ticks - t.Ticks % bucket.Ticks;
        return new DateTime(ticks, DateTimeKind.Utc);
    }
}
