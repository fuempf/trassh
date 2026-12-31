namespace DB;

/// <summary>
/// Singleton that signals "the dashboard data may have changed". Honeypot and
/// geolocation code raise it after writing attempts; the web layer subscribes and
/// pushes fresh snapshots to live dashboard clients over WebSockets.
/// </summary>
public class AttemptNotifier
{
    public event Action? Changed;

    public void Notify() => Changed?.Invoke();
}
