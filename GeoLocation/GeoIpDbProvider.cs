using System.IO.Compression;

namespace GeoLocation;

/// <summary>
/// Owns the in-memory IP2Location database. The CSV export is parsed once during startup;
/// replacing the file on disk therefore only takes effect after a restart. Nothing is ever
/// downloaded - the file has to be provided manually.
/// </summary>
public sealed class GeoIpDbProvider
{
    private readonly ILogger<GeoIpDbProvider> _logger;
    private readonly string _databasePath;

    private volatile GeoIpDatabase? _database;

    public GeoIpDbProvider(ILogger<GeoIpDbProvider> logger, IHostEnvironment environment, IConfiguration configuration)
    {
        _logger = logger;
        Enabled = configuration.GetValue("GeoIp:Enabled", true);

        var configuredPath = configuration["GeoIp:DatabasePath"] ?? "App_Data/IP2LOCATION-LITE-DB5.CSV";
        _databasePath = Path.IsPathRooted(configuredPath)
            ? configuredPath
            : Path.Combine(environment.ContentRootPath, configuredPath);
    }

    public bool Enabled { get; }

    /// <summary>Path the database is read from; shown in the logs and error messages.</summary>
    public string DatabasePath => _databasePath;

    /// <summary>Loaded database, or null when disabled or unavailable.</summary>
    public GeoIpDatabase? Database => _database;

    /// <summary>
    /// Parses the CSV into memory. Called once at startup; a missing or broken file only
    /// disables geolocation, it never takes the honeypots down.
    /// </summary>
    public void Load(CancellationToken cancellationToken = default)
    {
        if (!Enabled)
        {
            _logger.LogInformation("GeoIP lookups disabled (GeoIp:Enabled = false)");
            return;
        }

        if (!File.Exists(_databasePath))
        {
            _logger.LogWarning(
                "GeoIP database not found at {Path} - locations stay empty. " +
                "Download the IP2Location LITE DB5 CSV export and place it there, then restart.",
                _databasePath);
            return;
        }

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var file = File.OpenRead(_databasePath);
            using var decompressed = _databasePath.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)
                ? (Stream)new GZipStream(file, CompressionMode.Decompress)
                : file;
            using var reader = new StreamReader(decompressed, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

            var database = GeoIpDatabase.Load(reader);
            if (database.IsEmpty)
            {
                _logger.LogError(
                    "GeoIP database at {Path} contained no usable rows; expected an IP2Location DB5 CSV export",
                    _databasePath);
                return;
            }

            _database = database;
            _logger.LogInformation(
                "GeoIP database loaded from {Path}: {Ranges} ranges, {Locations} locations in {Elapsed:0.0}s",
                _databasePath, database.RangeCount, database.LocationCount, stopwatch.Elapsed.TotalSeconds);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load GeoIP database from {Path}; locations stay empty", _databasePath);
        }
    }
}
