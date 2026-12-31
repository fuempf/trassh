using System.Net;
using System.Net.Sockets;
using DB;
using Microsoft.EntityFrameworkCore;

namespace GeoLocation;

/// <summary>
/// Resolves source IPs of captured login attempts to country, city and coordinates
/// without ever blocking the honeypot hot path. The database is parsed into memory once
/// at startup, so lookups are a local binary search with no external calls.
/// Private/loopback addresses are labeled "Local".
/// </summary>
public class GeoLookupService : BackgroundService
{
    private readonly GeoLookupQueue _queue;
    private readonly GeoIpDbProvider _dbProvider;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly AttemptNotifier _notifier;
    private readonly ILogger<GeoLookupService> _logger;

    public GeoLookupService(
        GeoLookupQueue queue,
        GeoIpDbProvider dbProvider,
        IServiceScopeFactory scopeFactory,
        AttemptNotifier notifier,
        ILogger<GeoLookupService> logger)
    {
        _queue = queue;
        _dbProvider = dbProvider;
        _scopeFactory = scopeFactory;
        _notifier = notifier;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Parsing ~3M rows takes a few seconds; keep it off the request path. The lookup
        // queue buffers in the meantime, so nothing captured during startup is lost.
        await Task.Run(() => _dbProvider.Load(stoppingToken), stoppingToken);

        try
        {
            await BackfillUnresolvedAsync(stoppingToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Geo backfill of unresolved attempts failed; they stay unresolved");
        }

        try
        {
            await foreach (var item in _queue.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await ResolveAsync(item, stoppingToken);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Geo lookup for attempt {AttemptId} failed", item.AttemptId);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // shutdown
        }
    }

    private async Task ResolveAsync(GeoLookupQueue.Item item, CancellationToken cancellationToken)
    {
        if (!TryResolve(item.Ip, out var country, out var city, out var latitude, out var longitude))
        {
            // No database available; leave the attempt unresolved.
            return;
        }

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TrasshContext>();
        await db.LoginAttempts
            .Where(a => a.ID == item.AttemptId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.Country, country)
                .SetProperty(a => a.City, city)
                .SetProperty(a => a.Latitude, latitude)
                .SetProperty(a => a.Longitude, longitude),
                cancellationToken);
        _notifier.Notify();
    }

    /// <summary>
    /// Resolves all attempts that were captured before a database was available (or
    /// before geolocation existed). Runs once after startup; one bulk update per distinct
    /// result keeps the round trips low even for large backlogs.
    /// </summary>
    private async Task BackfillUnresolvedAsync(CancellationToken cancellationToken)
    {
        if (_dbProvider.Database == null) return;

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TrasshContext>();

        var ips = await db.LoginAttempts
            .Where(a => a.Country == null)
            .Select(a => a.IPAddress)
            .Distinct()
            .ToListAsync(cancellationToken);
        if (ips.Count == 0) return;

        // Group the IPs by their resolution result so each distinct location becomes a
        // single UPDATE ... WHERE "IPAddress" IN (...).
        var byResult = new Dictionary<(string?, string?, double?, double?), List<IPAddress>>();
        foreach (var ip in ips)
        {
            if (!TryResolve(ip, out var country, out var city, out var lat, out var lon)) continue;
            if (!byResult.TryGetValue((country, city, lat, lon), out var list))
            {
                byResult[(country, city, lat, lon)] = list = [];
            }
            list.Add(ip);
        }

        var updated = 0;
        foreach (var ((country, city, lat, lon), addresses) in byResult)
        {
            updated += await db.LoginAttempts
                .Where(a => a.Country == null && addresses.Contains(a.IPAddress))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.Country, country)
                    .SetProperty(a => a.City, city)
                    .SetProperty(a => a.Latitude, lat)
                    .SetProperty(a => a.Longitude, lon),
                    cancellationToken);
        }

        _logger.LogInformation("Geo backfill resolved {Count} previously unresolved attempts", updated);
    }

    /// <summary>
    /// Resolves one address. Returns false only when no database is loaded and the
    /// attempt should stay unresolved; otherwise every address gets a result
    /// ("Local", "Unknown", or the located values).
    /// </summary>
    private bool TryResolve(
        IPAddress ip,
        out string? country,
        out string? city,
        out double? latitude,
        out double? longitude)
    {
        latitude = null;
        longitude = null;

        if (IsLocal(ip))
        {
            country = "Local";
            city = null;
            return true;
        }

        var database = _dbProvider.Database;
        if (database == null)
        {
            country = null;
            city = null;
            return false;
        }

        if (!database.TryLookup(ip, out var entry) || !entry.IsKnown)
        {
            country = "Unknown";
            city = null;
            return true;
        }

        country = entry.Country;
        city = entry.City;
        latitude = entry.Latitude;
        longitude = entry.Longitude;
        return true;
    }

    private static bool IsLocal(IPAddress ip)
        => IPAddress.IsLoopback(ip)
            || ip.AddressFamily == AddressFamily.InterNetwork && IsPrivateV4(ip)
            || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal;

    private static bool IsPrivateV4(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        if (b.Length != 4) return false;
        return b[0] == 10
            || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
            || (b[0] == 192 && b[1] == 168)
            || (b[0] == 169 && b[1] == 254)
            || b[0] == 127;
    }
}
