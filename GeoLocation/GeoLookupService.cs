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
    private readonly ILogger<GeoLookupService> _logger;

    public GeoLookupService(
        GeoLookupQueue queue,
        GeoIpDbProvider dbProvider,
        IServiceScopeFactory scopeFactory,
        ILogger<GeoLookupService> logger)
    {
        _queue = queue;
        _dbProvider = dbProvider;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Parsing ~3M rows takes a few seconds; keep it off the request path. The lookup
        // queue buffers in the meantime, so nothing captured during startup is lost.
        await Task.Run(() => _dbProvider.Load(stoppingToken), stoppingToken);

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
        string? country;
        string? city;
        double? latitude = null;
        double? longitude = null;

        if (IsLocal(item.Ip))
        {
            country = "Local";
            city = null;
        }
        else
        {
            var database = _dbProvider.Database;
            if (database == null)
            {
                // No database available; leave the attempt unresolved.
                return;
            }

            if (!database.TryLookup(item.Ip, out var entry) || !entry.IsKnown)
            {
                country = "Unknown";
                city = null;
            }
            else
            {
                country = entry.Country;
                city = entry.City;
                latitude = entry.Latitude;
                longitude = entry.Longitude;
            }
        }

        if (country == null && city == null && latitude == null) return;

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
