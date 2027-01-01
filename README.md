# Trassh

[![made with AI (Qwen3.8-Flash)](https://img.shields.io/badge/made_with-AI%20(Qwen3.8--Flash)-blueviolet)](#made-with-ai)

**Trassh** (trap ssh) is a little honeypot that pretends to be a bunch of services it
isn't. It sits on the ports where SSH, FTP, Telnet, mail protocols and MQTT usually
live, waits for someone to knock, writes down whatever username and password they
offer — and then politely refuses them. Everything lands in a PostgreSQL database with
a live web dashboard so you can watch the internet try to guess `root` / `password` in
real time.

It's meant to be simple: one container, one database, no phone-home. The dashboard
updates itself over a WebSocket, so you don't even need to refresh.

> ### ⚠️ Please run this in Docker
>
> A honeypot deliberately exposes fake services to the open internet — that is its whole
> job. **We strongly recommend running Trassh in Docker rather than directly on a host.**
> The container is your isolation boundary: if a scanner or attacker finds a way past the
> fake services, they land in a throwaway container instead of on your actual machine.
> Running the honeypots directly on a host gives you none of that protection and puts
> everything else on that machine at risk.
>
> The [Docker](#docker) section below is the recommended path. If you do run it on a host
> anyway (e.g. for local development), use a dedicated VM or spare box, keep the exposed
> ports minimal, and never reuse credentials or data you care about.

> **Legal note:** only run honeypots on machines and networks you are allowed to operate,
> and check the laws where you live before exposing one to the public internet. Logging
> incoming connections can have legal implications in some jurisdictions.

## What it traps

| Protocol | Default port | What it does |
|----------|-------------:|--------------|
| SSH      | 2222 | Accepts any credential (password, keyboard-interactive, pubkey), logs it, denies access |
| HTTP     | 8080 | Always answers `401 Unauthorized` with a Basic-auth challenge, logs the credentials |
| FTP      | 2121 | Fake banner, logs `USER`/`PASS`, login always fails with `530` |
| Telnet   | 2323 | Fake `Ubuntu login:` / `Password:` prompts, then `Login incorrect` |
| POP3     | 1110 | Fake banner, logs `USER`/`PASS`, `Authorization failed` |
| SMTP     | 1025 | Fake Postfix banner, logs `AUTH LOGIN`/`AUTH PLAIN`, replies `535` |
| IMAP     | 1143 | Fake IMAP4rev1 banner, logs tagged `LOGIN`, replies `NO AUTHENTICATIONFAILED` |
| MQTT     | 1883 | Parses the MQTT `CONNECT` packet (3.1/3.1.1/5), logs the embedded credentials, refuses with "not authorized" |

## The dashboard

The web UI is a dark, self-updating dashboard. You get:

- **Live status** of every honeypot (green = listening, red = down, gray = disabled)
- A **timeline** of attempts with one line per protocol
- A **world map** coloring countries from blue (quiet) to red (busy)
- **Top usernames, passwords, IPs and countries**
- Per-protocol filtering, paging, and each attempt linked to its location on OpenStreetMap

Because it pushes updates over a WebSocket, new attempts appear the moment they're
captured — no polling, no refresh.

## Docker (recommended)

This is the way to run Trassh. The provided `docker-compose.yml` brings up Trassh plus
its own PostgreSQL:

```bash
docker compose up -d --build
```

Then open <http://localhost:5004>. The compose file maps all the honeypot ports and
keeps the database and the SSH host key in named volumes, so restarting doesn't lose
anything.

A couple of things to do before you expose it:

- **Change the PostgreSQL password** in `docker-compose.yml`.
- Drop the IP geolocation CSV into `./data` (see [IP geolocation](#ip-geolocation)).
- Only map the ports you actually want to expose.

Settings can be overridden with environment variables, e.g.
`GeoIp__DatabasePath=/app/data/IP2LOCATION-LITE-DB5.CSV` or
`Honeypots__Telnet__Enabled=false`.

A prebuilt image is published on the GitHub Container Registry as
[`ghcr.io/fuempf/trassh:latest`](https://github.com/users/fuempf/packages/container/package/trassh)
if you'd rather not build it yourself:

```bash
docker pull ghcr.io/fuempf/trassh:latest
```

## Running on a host (development)

You *can* run Trassh directly with the .NET SDK — handy while developing — but remember
the warning above: this skips the container isolation, so do it somewhere disposable.

**Requirements:** .NET SDK 11, PostgreSQL 13 or newer (Npgsql 11 supports the
currently supported PostgreSQL versions; the Docker setup ships PG 16), and optionally
`node` + `gulp` for the frontend asset pipeline.

1. **Database** — create a PostgreSQL database (default name `trassh`) and point
   `Web/appsettings.Development.json` at it:

   ```json
   {
     "ConnectionStrings": {
       "DefaultConnection": "Server=localhost:5432;Database=trassh;Username=postgres;Password=changeme"
     }
   }
   ```

   Migrations apply automatically at startup. To run them by hand:

   ```bash
   dotnet ef database update --project DB --startup-project Web
   ```

2. **Run**

   ```bash
   dotnet run --project Web --launch-profile http
   ```

   Dashboard: <http://localhost:5004>

3. **Knock on the doors**

   ```bash
   ssh -p 2222 anyone@localhost             # enter any password
   curl -u user:pass http://localhost:8080  # expect 401
   curl ftp://localhost:2121 -u user:pass
   ```

## Configuration

Everything lives in `Web/appsettings.json` under `Honeypots`. Set `Enabled: false` to
turn a honeypot off (it stays visible but grayed-out in the status bar). Changing a port
needs a restart.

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

The SSH host key is generated on first run and stored in `App_Data/` (git-ignored).

## IP geolocation

Every attempt is enriched with **country, city and latitude/longitude** in the
background — capturing the credential never waits for the lookup. Resolution is fully
offline, using the [IP2Location LITE DB5](https://lite.ip2location.com/) CSV export.

```jsonc
"GeoIp": {
  "Enabled": true,
  "DatabasePath": "App_Data/IP2LOCATION-LITE-DB5.CSV"   // relative paths resolve against the app directory
}
```

- **Setup:** download the *IP2Location LITE DB5* CSV (`IP2LOCATION-LITE-DB5.CSV`) from
  <https://lite.ip2location.com/> (free, needs an account) and drop it at
  `Web/App_Data/IP2LOCATION-LITE-DB5.CSV`. A `.csv.gz` also works.
- **Loaded at startup:** the ~2.9M ranges are parsed into memory once (~3 s, ~150 MB);
  lookups are a binary search taking about a microsecond. **Replacing the file needs a
  restart** — there's no hot-reload and no automatic download, by design.
- No database? Everything still works, locations just show as `—`. Loopback/private IPs
  are labeled `Local`; IPv6 can't be resolved by the IPv4-only DB5 export and shows as
  `Unknown`.
- **On Docker**, put the CSV in `./data` on the host — it's mounted read-only into
  `/app/data` (see `docker-compose.yml`). Restart the container after swapping the file.
- The dashboard links each location to an OpenStreetMap view of the stored coordinates.

## How it's put together

| Project | What's in it |
|---------|--------------|
| `Web`   | ASP.NET Core MVC app: the dashboard, the live WebSocket, and the honeypot host |
| `Honeypots` | One `BackgroundService` per protocol, a shared TCP listener base, and attempt logging |
| `GeoLocation` | The in-memory IP2Location database and the background lookup worker |
| `DB`    | Entity Framework Core data layer (`LoginAttempt`, PostgreSQL via Npgsql, migrations) |

## Good to know

- All listeners are dual-stack (IPv4 + IPv6), so `localhost` works either way.
- Captured credentials are stored in **plaintext** — that's the entire point of a
  honeypot. Guard the database like it's full of passwords, because it is.
- The version shown in the footer comes from `Directory.Build.props`.

## Made with AI

This project was implemented using AI — especially the **Qwen3.8-Flash-Next** model
running locally on a **Strix Halo** machine, and I can really recommend this setup: a
small, fast model on a machine like the Strix Halo gives you a capable, private,
always-on coding assistant without any cloud subscription or data leaving your box.

## Credits & licensing

- The Trassh source code is licensed under the [MIT License](LICENSE).
- IP2Location LITE data is provided under [CC-BY-4.0](https://lite.ip2location.com/license-agreement) — attribution required.
- The dashboard world map (`wwwroot/img/world.svg`) is
  [@svg-maps/world](https://github.com/vincentclaes/svg-maps), also CC-BY-4.0.
