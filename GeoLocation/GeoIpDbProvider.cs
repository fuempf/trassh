using System.Formats.Tar;
using System.IO.Compression;
using MaxMind.GeoIP2;

namespace GeoLocation;

/// <summary>
/// Owns the GeoLite2 City database. Loads the .mmdb from disk and hot-reloads it
/// whenever the file changes (swap the file, the next lookup picks it up).
/// Optionally downloads a fresh copy from MaxMind when the file is missing or stale.
/// </summary>
public class GeoIpDbProvider
{
    private readonly ILogger<GeoIpDbProvider> _logger;
    private readonly IHostEnvironment _environment;
    private readonly string _licenseKey;
    private readonly string _databasePath;
    private readonly int _refreshDays;
    private readonly SemaphoreSlim _loadLock = new(1, 1);

    private volatile DatabaseReader? _reader;
    private DateTime _loadedFileStamp;
    private DateTime _lastDownloadAttempt = DateTime.MinValue;

    public GeoIpDbProvider(ILogger<GeoIpDbProvider> logger, IHostEnvironment environment, IConfiguration configuration)
    {
        _logger = logger;
        _environment = environment;

        _licenseKey = configuration["GeoIp:LicenseKey"]
            ?? Environment.GetEnvironmentVariable("MAXMIND_LICENSE_KEY")
            ?? string.Empty;
        var configuredPath = configuration["GeoIp:DatabasePath"] ?? "App_Data/GeoLite2-City.mmdb";
        _databasePath = Path.IsPathRooted(configuredPath)
            ? configuredPath
            : Path.Combine(_environment.ContentRootPath, configuredPath);
        _refreshDays = configuration.GetValue("GeoIp:RefreshDays", 7);
        Enabled = configuration.GetValue("GeoIp:Enabled", true);
    }

    public bool Enabled { get; }

    /// <summary>
    /// Current reader, reloaded automatically when the database file was replaced.
    /// Null while no usable database is available.
    /// </summary>
    public async Task<DatabaseReader?> GetReaderAsync(CancellationToken cancellationToken)
    {
        if (!Enabled) return null;

        var stamp = GetFileStamp();
        if (_reader != null && stamp != null && stamp == _loadedFileStamp)
        {
            return _reader;
        }

        await _loadLock.WaitAsync(cancellationToken);
        try
        {
            // Re-check after taking the lock.
            stamp = GetFileStamp();
            if (_reader != null && stamp != null && stamp == _loadedFileStamp)
            {
                return _reader;
            }

            if (stamp == null)
            {
                await TryDownloadDatabaseAsync(cancellationToken);
                stamp = GetFileStamp();
            }
            else if (IsStale(stamp.Value))
            {
                await TryDownloadDatabaseAsync(cancellationToken);
                stamp = GetFileStamp();
            }

            if (stamp == null)
            {
                if (_reader != null)
                {
                    _logger.LogWarning("GeoIP database disappeared; lookups disabled until a file is present");
                    _reader.Dispose();
                    _reader = null;
                }
                return null;
            }

            var reader = new DatabaseReader(_databasePath);
            var old = _reader;
            _reader = reader;
            _loadedFileStamp = stamp.Value;
            old?.Dispose();
            _logger.LogInformation("GeoIP database loaded from {Path} (stamp {Stamp})", _databasePath, stamp);
            return _reader;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load GeoIP database from {Path}", _databasePath);
            return _reader;
        }
        finally
        {
            _loadLock.Release();
        }
    }

    private DateTime? GetFileStamp()
    {
        try
        {
            return File.Exists(_databasePath) ? File.GetLastWriteTimeUtc(_databasePath) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private bool IsStale(DateTime fileStampUtc)
        => _refreshDays > 0
            && fileStampUtc < DateTime.UtcNow.AddDays(-_refreshDays)
            && DateTime.UtcNow - _lastDownloadAttempt > TimeSpan.FromHours(1);

    private async Task TryDownloadDatabaseAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_licenseKey))
        {
            if (_lastDownloadAttempt == DateTime.MinValue)
            {
                _logger.LogWarning(
                    "GeoIP database missing at {Path} and no license key configured - " +
                    "set GeoIp:LicenseKey or MAXMIND_LICENSE_KEY to auto-download, or place a .mmdb file manually",
                    _databasePath);
            }
            return;
        }

        _lastDownloadAttempt = DateTime.UtcNow;
        var url = $"https://download.maxmind.com/app/geoip_download?edition_id=GeoLite2-City&license_key={Uri.EscapeDataString(_licenseKey)}&suffix=tar.gz";
        var tempArchive = _databasePath + ".download.gz";
        try
        {
            _logger.LogInformation("Downloading GeoLite2-City database to {Path}", _databasePath);
            using (var http = new HttpClient())
            {
                http.Timeout = TimeSpan.FromMinutes(5);
                using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                response.EnsureSuccessStatusCode();
                await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
                await using var file = File.Create(tempArchive);
                await source.CopyToAsync(file, cancellationToken);
            }

            ExtractMmdbFromTarGz(tempArchive, _databasePath);
            _logger.LogInformation("GeoLite2-City database downloaded to {Path}", _databasePath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "GeoLite2-City download failed; location lookups stay disabled until a database is available");
        }
        finally
        {
            try { File.Delete(tempArchive); } catch (IOException) { }
        }
    }

    private void ExtractMmdbFromTarGz(string tarGzPath, string targetPath)
    {
        // Write to a temp file first, then move atomically so a concurrent reader
        // never sees a half-written database.
        var tempDb = targetPath + ".tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);

        using (var fileStream = File.OpenRead(tarGzPath))
        using (var gzip = new GZipStream(fileStream, CompressionMode.Decompress))
        using (var reader = new TarReader(gzip))
        {
            TarEntry? entry;
            while ((entry = reader.GetNextEntry()) != null)
            {
                if (entry.DataStream != null
                    && entry.Name.EndsWith("GeoLite2-City.mmdb", StringComparison.OrdinalIgnoreCase))
                {
                    using var outStream = File.Create(tempDb);
                    entry.DataStream.CopyTo(outStream);
                    break;
                }
            }
        }

        if (!File.Exists(tempDb))
        {
            throw new InvalidDataException("GeoLite2-City.mmdb not found inside the downloaded archive");
        }

        File.Move(tempDb, targetPath, overwrite: true);
    }
}
