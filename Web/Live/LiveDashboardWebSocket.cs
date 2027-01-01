using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DB;
using DB.Models;
using Web.Controllers;

namespace Web.Live;

/// <summary>
/// WebSocket endpoint at <c>/dashboard/live</c> that keeps a dashboard view up to date.
/// The client first (and optionally on every change of filter) sends
/// <c>{"range":"Week","protocol":"Ftp","page":1}</c>; the server answers with a
/// <see cref="DashboardData"/> snapshot and pushes a fresh one whenever new attempts
/// are logged or geolocated (debounced).
/// </summary>
public class LiveDashboardWebSocket
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private record ClientFilter(
        [property: JsonPropertyName("range")] string? Range,
        [property: JsonPropertyName("protocol")] string? Protocol,
        [property: JsonPropertyName("page")] int? Page);

    private readonly DashboardSnapshotService _snapshots;
    private readonly AttemptNotifier _notifier;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ILogger<LiveDashboardWebSocket> _logger;

    public LiveDashboardWebSocket(
        DashboardSnapshotService snapshots,
        AttemptNotifier notifier,
        IHostApplicationLifetime lifetime,
        ILogger<LiveDashboardWebSocket> logger)
    {
        _snapshots = snapshots;
        _notifier = notifier;
        _lifetime = lifetime;
        _logger = logger;
    }

    public async Task HandleAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        // Linked to both the request and host shutdown: without the lifetime token an
        // open dashboard socket would block graceful shutdown until the 30s timeout.
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(
            context.RequestAborted, _lifetime.ApplicationStopping);
        var ct = cts.Token;

        // The filter the client last sent; refreshes reuse it until told otherwise.
        var current = new ClientFilter(null, null, null);
        var sendLock = new SemaphoreSlim(1, 1);
        var pending = 0;
        var debounce = new Timer(_ => _ = PushSnapshotAsync(), null, Timeout.Infinite, Timeout.Infinite);

        async Task SendAsync(string json)
        {
            if (socket.State != WebSocketState.Open) return;
            var bytes = Encoding.UTF8.GetBytes(json);
            await sendLock.WaitAsync(ct);
            try
            {
                await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct);
            }
            finally
            {
                sendLock.Release();
            }
        }

        async Task PushSnapshotAsync()
        {
            if (Interlocked.Exchange(ref pending, 0) == 0) return;
            try
            {
                var snapshot = await BuildSnapshotAsync(current, ct);
                await SendAsync(JsonSerializer.Serialize(snapshot, JsonOptions));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Live dashboard snapshot push failed");
            }
        }

        void OnChanged()
        {
            Interlocked.Exchange(ref pending, 1);
            debounce.Change(300, Timeout.Infinite);
        }

        // Even without new attempts the timeline window has to slide on with time,
        // so refresh periodically as well.
        using var ticker = new Timer(_ => OnChanged(), null,
            dueTime: TimeSpan.FromSeconds(30), period: TimeSpan.FromSeconds(30));

        _notifier.Changed += OnChanged;
        try
        {
            var buffer = new byte[4096];
            while (!ct.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                string? text = await ReceiveTextAsync(socket, buffer, ct);
                if (text == null) break; // client closed

                try
                {
                    current = JsonSerializer.Deserialize<ClientFilter>(text, JsonOptions) ?? current;
                }
                catch (JsonException)
                {
                    continue; // ignore malformed messages
                }

                Interlocked.Exchange(ref pending, 1);
                await PushSnapshotAsync();
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException)
        {
            // client went away; nothing to report
        }
        finally
        {
            _notifier.Changed -= OnChanged;
            debounce.Dispose();
            sendLock.Dispose();
        }
    }

    private async Task<DashboardData> BuildSnapshotAsync(ClientFilter filter, CancellationToken ct)
    {
        var range = Enum.TryParse<TimeRange>(filter.Range, ignoreCase: true, out var r) ? r : TimeRange.Week;
        Protocol? protocol = Enum.TryParse<Protocol>(filter.Protocol, ignoreCase: true, out var p) ? p : null;
        var page = Math.Max(1, filter.Page ?? 1);
        return await _snapshots.BuildAsync(range, page, protocol, ct);
    }

    private static async Task<string?> ReceiveTextAsync(WebSocket socket, byte[] buffer, CancellationToken ct)
    {
        var sb = new StringBuilder();
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close) return null;
            sb.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
            if (result.EndOfMessage) return sb.ToString();
        }
    }
}
