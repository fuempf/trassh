# Trassh

**Trassh** (trap ssh) is a multi-protocol credential honeypot with a live web dashboard.
It listens on several common authentication ports, captures every login attempt
(username / password / source IP / protocol) into PostgreSQL, and always denies the login.

> ⚠️ Run this only on machines/networks you are allowed to operate. Check your local laws
> before exposing honeypots to the public internet.

## Protocols

| Protocol | Default port | Behaviour |
|----------|-------------:|-----------|
| SSH      | 2222 | Accepts any credential (password, keyboard-interactive, pubkey), logs it, denies access |
| HTTP     | 8080 | Always answers `401 Unauthorized` with `WWW-Authenticate: Basic realm="Restricted area"`, logs Basic credentials |
| FTP      | 2121 | Fake banner, `USER`/`PASS` are logged, login always fails with `530` |
| Telnet   | 2323 | Fake `Ubuntu login:` / `Password:` prompts, `Login incorrect` |
| POP3     | 1110 | Fake banner, `USER`/`PASS` logged, `Authorization failed` |
| SMTP     | 1025 | Fake Postfix banner, `AUTH LOGIN`/`AUTH PLAIN` (base64) logged, `535` |
| IMAP     | 1143 | Fake IMAP4rev1 banner, tagged `LOGIN` logged, `NO AUTHENTICATIONFAILED` |
| MQTT     | 1883 | Parses MQTT 3.1/3.1.1/5 `CONNECT`, logs embedded username/password, `CONNACK` not authorized |

## Projects

| Project | Description |
|---------|-------------|
| `Web`   | ASP.NET Core MVC dashboard (AdminLTE-style dark theme): live status, timeline, attempts-by-country world map, top usernames/passwords/IPs, per-protocol filtering, paging |
| `Honeypots` | Class library with all honeypot services (`BackgroundService`s), the shared TCP listener base, attempt logging and status tracking |
| `GeoLocation` | Class library for async IP geolocation: in-memory IP2Location DB5 CSV database (loaded at startup) and the background lookup worker |
| `DB`    | Entity Framework Core data layer (`LoginAttempt` entity, PostgreSQL via Npgsql, migrations) |

## Requirements

- .NET SDK 11
- PostgreSQL (tested with PG 10)
- IP2Location LITE DB5 CSV export for IP geolocation (see *IP geolocation*)
- Optional: `node` + `gulp` for frontend asset pipeline (`Web/gulpfile.js`)

## Getting started

1. **Database** — create a PostgreSQL database (default name `trassh`) and configure the
   connection string in `Web/appsettings.Development.json`:

   ```json
   {
     "ConnectionStrings": {
       "DefaultConnection": "Server=localhost:5432;Database=trassh;Username=postgres;Password=changeme"
     }
   }
   ```

   Migrations are applied automatically at startup. To apply them manually:

   ```powershell
   dotnet ef database update --project DB --startup-project Web
   ```

2. **Run**

   ```powershell
   dotnet run --project Web --launch-profile http
   ```

   Dashboard: <http://localhost:5004>

3. **Try it**

   ```powershell
   ssh -p 2222 anyone@localhost            # enter any password
   curl -u user:pass http://localhost:8080 # expect 401
   curl ftp://localhost:2121 -u user:pass
   ```

## Docker

A `docker-compose.yml` runs Trassh together with its own PostgreSQL:

```powershell
docker compose up -d --build
```

Dashboard: <http://localhost:5004>. The compose file maps all honeypot ports and keeps
the database and `App_Data` (SSH host key) in named volumes.
Change the PostgreSQL password in the file before exposing it to a network. Settings can
be overridden via environment variables, e.g. `GeoIp__DatabasePath` or
`Honeypots__Telnet__Enabled=false`.

## Configuration

All honeypot settings live in `Web/appsettings.json` under the `Honeypots` section.
`Enabled: false` disables a honeypot (it still shows grayed-out in the dashboard status
bar). Port changes require an app restart.

```jsonc
{
  "Urls": "http://localhost:5004",   // dashboard listen URL
  "Honeypots": {
    "Ssh":    { "Enabled": true, "Port": 2222 },
    "Http":   { "Enabled": true, "Port": 8080 },
    "Ftp":    { "Enabled": true, "Port": 2121 },
    "Telnet": { "Enabled": true, "Port": 2323 },
    "Pop3":   { "Enabled": true, "Port": 1110 },
    "Smtp":   { "Enabled": true, "Port": 1025 },
    "Imap":   { "Enabled": true, "Port": 1143 },
    "Mqtt":   { "Enabled": true, "Port": 1883 }
  }
}
```

Ports below 1024 need root/admin. The HTTP honeypot tries to bind all interfaces
(`http://+:port/`) and falls back to `localhost` if it lacks permission (on Windows this
needs a URL ACL, e.g. `netsh http add urlacl url=http://+:8080/ user=Everyone`).

The SSH host key is generated on first run and stored in `Web/App_Data/` (git-ignored).

## IP geolocation

Each captured attempt is enriched with **country, city and latitude/longitude** in the
background (the credential capture itself never waits for the lookup). Resolution uses the
offline [IP2Location LITE DB5](https://lite.ip2location.com/) CSV export — no runtime
external calls.

```jsonc
"GeoIp": {
  "Enabled": true,
  "DatabasePath": "App_Data/IP2LOCATION-LITE-DB5.CSV"   // relative paths resolve against the app directory
}
```

- **Setup:** download the *IP2Location LITE DB5* CSV export (`IP2LOCATION-LITE-DB5.CSV`)
  from <https://lite.ip2location.com/> (free, requires an account) and place it at
  `Web/App_Data/IP2LOCATION-LITE-DB5.CSV`. A `.csv.gz` file is also accepted.
- **Loaded at startup:** the ~2.9M ranges are parsed into memory once (~3 s, ~150 MB RSS);
  lookups are a binary search taking about a microsecond. **Replacing the file requires a
  restart** — there is no hot-reload and no automatic download.
- Without a database everything still works; locations show as `—`.
  Loopback/private IPs are labeled `Local`, IPv6 addresses cannot be resolved by the
  IPv4-only DB5 export and show as `Unknown`.
- On Docker the CSV is mounted read-only from `./data` on the host into `/app/data`
  (see `docker-compose.yml`); put the file there and restart the container to update it.
- The dashboard links each location to an OpenStreetMap view of the stored coordinates.
- IP2Location LITE data is available under
  [CC-BY-4.0](https://lite.ip2location.com/license-agreement); attribution required.
- The dashboard world map (`wwwroot/img/world.svg`) is the
  [@svg-maps/world](https://github.com/vincentclaes/svg-maps) SVG, also CC-BY-4.0.

## Notes & limitations

- All listeners are dual-stack (IPv4 + IPv6) so `localhost` works on both.
- The dashboard status bar polls `/Dashboard/Status` every 5 s and shows one indicator
  per protocol: green = listening, red = down, gray = disabled.
- Captured credentials are stored in plaintext — that is the point of a honeypot.
  Treat the database accordingly.
