using System.Collections.Concurrent;
using System.Net;
using DB;
using Microsoft.EntityFrameworkCore;

namespace GeoLocation;

/// <summary>
/// Resolves source IPs of captured login attempts to country/city without ever
/// blocking the honeypot hot path. Lookups run against the offline MaxMind
/// database; private/loopback addresses are labeled "Local".
/// </summary>
public class GeoLookupService : BackgroundService
{
    /// <summary>Hard safety limit per attempt; real lookups take microseconds.</summary>
    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(10);

    private readonly GeoLookupQueue _queue;
    private readonly GeoIpDbProvider _dbProvider;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<GeoLookupService> _logger;
    private readonly ConcurrentDictionary<IPAddress, (string? Country, string? City)> _cache = new();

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
        try
        {
            await foreach (var item in _queue.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    timeout.CancelAfter(AttemptTimeout);
                    await ResolveAsync(item, timeout.Token);
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                {
                    _logger.LogWarning(
                        "Geo lookup for attempt {AttemptId} exceeded {Timeout}", item.AttemptId, AttemptTimeout);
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

        if (IsLocal(item.Ip))
        {
            country = "Local";
            city = null;
        }
        else if (_cache.TryGetValue(item.Ip, out var cached))
        {
            country = cached.Country;
            city = cached.City;
        }
        else
        {
            var reader = await _dbProvider.GetReaderAsync(cancellationToken);
            if (reader == null)
            {
                // No database available yet; leave the attempt unresolved.
                return;
            }

            try
            {
                if (reader.TryCity(item.Ip, out var response) && response != null)
                {
                    country = string.IsNullOrWhiteSpace(response.Country.Name) ? null : response.Country.Name;
                    city = string.IsNullOrWhiteSpace(response.City.Name) ? null : response.City.Name;
                }
                else
                {
                    country = "Unknown";
                    city = null;
                }
            }
            catch (Exception ex) when (ex is MaxMind.GeoIP2.Exceptions.GeoIP2Exception)
            {
                country = "Unknown";
                city = null;
            }

            _cache[item.Ip] = (country, city);
        }

        if (country == null && city == null) return;

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TrasshContext>();
        await db.LoginAttempts
            .Where(a => a.ID == item.AttemptId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.Country, country)
                .SetProperty(a => a.City, city),
                cancellationToken);
    }

    private static bool IsLocal(IPAddress ip)
        => IPAddress.IsLoopback(ip)
            || ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && IsPrivateV4(ip)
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
