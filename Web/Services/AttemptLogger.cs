using System.Net;
using DB;
using DB.Models;

namespace Web.Services;

/// <summary>
/// Single write path for captured credentials, shared by all honeypot protocols.
/// </summary>
public class AttemptLogger
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly HoneypotStatus _status;
    private readonly ILogger<AttemptLogger> _logger;

    public AttemptLogger(
        IServiceScopeFactory scopeFactory,
        HoneypotStatus status,
        ILogger<AttemptLogger> logger)
    {
        _scopeFactory = scopeFactory;
        _status = status;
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

            dbContext.LoginAttempts.Add(new LoginAttempt
            {
                ID = Guid.NewGuid(),
                Username = username,
                Password = password,
                IPAddress = ipAddress,
                Timestamp = DateTime.UtcNow,
                Protocol = protocol,
            });
            await dbContext.SaveChangesAsync();
            _status.For(protocol).RecordAttempt();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to log {Protocol} attempt to database", protocol);
        }
    }
}
