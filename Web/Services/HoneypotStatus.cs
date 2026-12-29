using System.Collections.Concurrent;
using DB.Models;

namespace Web.Services;

/// <summary>
/// Shared, thread-safe status of all honeypot services, updated by the protocol
/// services and read by the dashboard status indicator.
/// </summary>
public class HoneypotStatus
{
    private readonly ConcurrentDictionary<Protocol, ServiceState> _states = new();

    /// <summary>Status record for a single protocol service.</summary>
    public sealed class ServiceState
    {
        private DateTime? _lastAttemptAt;
        private long _connectionCount;

        /// <summary>True when the service is configured to run.</summary>
        public bool Enabled { get; set; }

        /// <summary>True while the listener is accepting connections.</summary>
        public bool IsListening { get; set; }

        /// <summary>Port the service is configured to listen on.</summary>
        public int Port { get; set; }

        /// <summary>Set when the service failed; null while healthy.</summary>
        public string? LastError { get; set; }

        /// <summary>Timestamp of the most recent captured credential attempt (UTC).</summary>
        public DateTime? LastAttemptAt => _lastAttemptAt;

        /// <summary>Total number of connections accepted since startup.</summary>
        public long ConnectionCount => Interlocked.Read(ref _connectionCount);

        public void RecordAttempt() => _lastAttemptAt = DateTime.UtcNow;

        public void RecordConnection() => Interlocked.Increment(ref _connectionCount);
    }

    public ServiceState For(Protocol protocol) =>
        _states.GetOrAdd(protocol, _ => new ServiceState());

    /// <summary>All protocol states registered by the services.</summary>
    public IReadOnlyDictionary<Protocol, ServiceState> All => _states;
}
