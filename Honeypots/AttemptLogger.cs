using System.Net;
using DB;
using DB.Models;
using GeoLocation;

namespace Honeypots;

/// <summary>
/// Single write path for captured credentials, shared by all honeypot protocols.
/// </summary>
public class AttemptLogger
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly HoneypotStatus _status;
    private readonly GeoLookupQueue _geoQueue;
    private readonly AttemptNotifier _notifier;
    private readonly ILogger<AttemptLogger> _logger;

    public AttemptLogger(
        IServiceScopeFactory scopeFactory,
        HoneypotStatus status,
        GeoLookupQueue geoQueue,
        AttemptNotifier notifier,
        ILogger<AttemptLogger> logger)
    {
        _scopeFactory = scopeFactory;
        _status = status;
        _geoQueue = geoQueue;
        _notifier = notifier;
        _logger = logger;
    }

    public async Task LogAsync(
        string username, string password, IPAddress? ipAddress, Protocol protocol)
    {
        if (ipAddress == null) return;

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<TrasshContext>();

            var id = Guid.NewGuid();
            dbContext.LoginAttempts.Add(new LoginAttempt
            {
                ID = id,
                Username = username,
                Password = password,
                IPAddress = ipAddress,
                Timestamp = DateTime.UtcNow,
                Protocol = protocol,
            });
            await dbContext.SaveChangesAsync();
            _status.For(protocol).RecordAttempt();
            _notifier.Notify();
            // Fire-and-forget: geolocation happens in the background.
            _geoQueue.Enqueue(id, ipAddress);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to log {Protocol} attempt to database", protocol);
        }
    }
}
