using System.Net;
using System.Text;
using DB.Models;

namespace Web.Services;

/// <summary>
/// HTTP honeypot: challenges every request with 401 Basic auth (realm
/// "Restricted area") and logs the credentials from the Authorization header.
/// </summary>
public class HttpHoneypotService : BackgroundService
{
    private const string Realm = "Restricted area";

    private readonly ILogger<HttpHoneypotService> _logger;
    private readonly IConfiguration _configuration;
    private readonly HoneypotStatus _status;
    private readonly AttemptLogger _attempts;

    public HttpHoneypotService(
        ILogger<HttpHoneypotService> logger,
        IConfiguration configuration,
        HoneypotStatus status,
        AttemptLogger attempts)
    {
        _logger = logger;
        _configuration = configuration;
        _status = status;
        _attempts = attempts;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        const string section = "Honeypots:Http";
        bool enabled = _configuration.GetValue($"{section}:Enabled", true);
        int port = _configuration.GetValue($"{section}:Port", 8080);
        var state = _status.For(Protocol.Http);
        state.Enabled = enabled;
        state.Port = port;

        if (!enabled)
        {
            _logger.LogInformation("HTTP honeypot disabled");
            return;
        }

        var listener = new HttpListener();
        try
        {
            try
            {
                // Wildcard binding needs a URL ACL (admin); try it first so the
                // honeypot is reachable from the network.
                listener.Prefixes.Add($"http://+:{port}/");
                listener.Start();
            }
            catch (HttpListenerException)
            {
                _logger.LogWarning(
                    "Could not bind HTTP honeypot to port {Port} on all interfaces " +
                    "(missing URL ACL / not admin); falling back to localhost", port);
                // A failed HttpListener cannot be restarted; use a fresh instance.
                listener.Close();
                listener = new HttpListener();
                listener.Prefixes.Add($"http://localhost:{port}/");
                listener.Start();
            }
        }
        catch (Exception ex)
        {
            state.LastError = ex.Message;
            _logger.LogCritical(ex, "HTTP honeypot failed to start on port {Port}", port);
            return;
        }

        state.IsListening = true;
        state.LastError = null;
        _logger.LogInformation("HTTP honeypot listening on port {Port}", port);

        stoppingToken.Register(() => listener.Stop());
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var context = await listener.GetContextAsync();
                _ = Task.Run(() => HandleRequestAsync(context, stoppingToken), CancellationToken.None);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            state.LastError = ex.Message;
            _logger.LogCritical(ex, "HTTP honeypot failed");
        }
        finally
        {
            state.IsListening = false;
            try { listener.Close(); } catch { /* already closed */ }
            _logger.LogInformation("HTTP honeypot service stopped");
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        try
        {
            var request = context.Request;
            var response = context.Response;
            var remoteIp = request.RemoteEndPoint.Address;
            if (remoteIp.IsIPv4MappedToIPv6)
            {
                remoteIp = remoteIp.MapToIPv4();
            }
            _status.For(Protocol.Http).RecordConnection();

            string auth = request.Headers["Authorization"] ?? string.Empty;
            if (auth.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
            {
                string decoded = DecodeBasic(auth[6..].Trim());
                int colon = decoded.IndexOf(':');
                string user = colon >= 0 ? decoded[..colon] : decoded;
                string pass = colon >= 0 ? decoded[(colon + 1)..] : string.Empty;
                await _attempts.LogAsync(user, pass, remoteIp, Protocol.Http);
            }

            byte[] body = Encoding.UTF8.GetBytes(
                "<html><head><title>401 Authorization Required</title></head>" +
                "<body><h1>401 Authorization Required</h1></body></html>");
            response.StatusCode = 401;
            response.Headers["WWW-Authenticate"] = $"Basic realm=\"{Realm}\", charset=\"UTF-8\"";
            response.ContentType = "text/html; charset=utf-8";
            response.ContentLength64 = body.Length;
            await response.OutputStream.WriteAsync(body, cancellationToken);
            response.Close();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "HTTP honeypot request failed");
            try { context.Response.Abort(); } catch { /* already gone */ }
        }
    }

    private static string DecodeBasic(string b64)
    {
        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(b64));
        }
        catch (FormatException)
        {
            return string.Empty;
        }
    }
}
