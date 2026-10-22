# MiniChat Hub

A group chat application built with ASP.NET Core, PostgreSQL, SignalR and React.
Messages are saved through REST, delivered live through SignalR, and recovered from
the database after a connection drops. The project focuses on permissions, retries,
concurrent writes and reconnects.

The interface is currently in Vietnamese. This README and the demo/interview guides
are in English; detailed implementation notes are mostly in Vietnamese.

## Implemented features

- Register and sign in with ASP.NET Core Identity and JWT.
- Create public/private rooms, browse and join public rooms, and list your rooms.
- Add users to a private room as its owner; list members and leave as a non-owner.
- Send plain-text messages, load older history, and retry without duplicate messages.
- Receive live messages and recover missed messages across multiple pages after reconnect.
- Mention a member with `@username`; receive persistent notifications, mark them read
  and synchronize read state across tabs.
- See room-scoped presence and typing indicators, including users with multiple tabs.
- Persist message/notification events in a transactional outbox and retry publication.
- Use a dark blue/purple interface with mobile drawers, a collapsible member panel,
  grouped messages, loading/error states and visible connection status.

![Two members chatting in a real room](docs/images/chat-desktop.png)

Screenshots use dedicated demo accounts against the real Docker backend and PostgreSQL.
They are not mockups. See the [3–5 minute demo](docs/demo-script.md).
The [interface notes](docs/ui-design.md) describe components, contrast checks,
responsive behavior and how to reproduce the browser verification.

## Tech stack

| Area | Technology |
| --- | --- |
| Backend | ASP.NET Core Web API, .NET 10, SignalR |
| Authentication | ASP.NET Core Identity, JWT bearer tokens |
| Persistence | PostgreSQL 18, EF Core 10, Npgsql |
| Frontend | React, TypeScript, Vite, Tailwind CSS, React Router |
| Backend tests | xUnit, WebApplicationFactory, PostgreSQL Testcontainers, real SignalR client/Kestrel |
| Frontend tests | Vitest, React Testing Library, Playwright |
| Delivery | GitHub Actions, multi-stage Docker builds, Docker Compose, Nginx |

SDK **10.0.402**, Node **24.21.0** and npm **11.19.0** are pinned.
NuGet uses central package management and lock files; npm uses `package-lock.json`.

## Architecture

```mermaid
flowchart LR
    Browser["React client"] -->|"REST /api"| Api["MiniChat.Api: Controllers, Hub, publishers"]
    Browser <-->|"SignalR /hubs/chat"| Api
    Api --> Application["MiniChat.Application: Use cases and interfaces"]
    Api --> Infrastructure["MiniChat.Infrastructure: EF Core, Identity, JWT"]
    Infrastructure --> Application
    Application --> Domain["MiniChat.Domain: Entities, MessageContent"]
    Infrastructure --> Domain
    Infrastructure --> DB[("PostgreSQL")]
```

Arrows between projects show compile-time dependencies. Domain and Application do
not depend on ASP.NET Core or SignalR. Controllers and the Hub delegate work;
Infrastructure implements persistence and Identity. The API implements event
publishing with `IHubContext`. There is no generic repository or extra unit-of-work
layer around EF Core.

```text
backend/src/             Four application projects
backend/tests/           Unit and PostgreSQL/HTTP/SignalR integration tests
frontend/src/            React application and component/unit tests
frontend/tests/browser/  Browser E2E tests
docs/                    Contracts, design notes and demo material
.github/workflows/       Backend, frontend and E2E CI jobs
```

### Sending a message

```mermaid
sequenceDiagram
    participant C as Client
    participant A as REST / Application
    participant D as PostgreSQL
    participant S as SignalR publisher
    C->>A: POST content + clientMessageId
    A->>D: Check membership, lock, allocate room sequence
    A->>D: Save message, mention notifications and outbox events
    D-->>A: Commit
    S->>D: Worker claims committed event; closes transaction
    S-->>C: Live event
    S->>D: Acknowledge or schedule retry
    A-->>C: Saved MessageDto
    Note over C: Merge by ID; reconcile pending clientMessageId
```

The server sets the sender, timestamp, ID and sequence. A database constraint on
`(SenderId, ClientMessageId)` protects retries, including concurrent requests.
Reusing a key with different content or a different room returns `409`.
There is no `Hub.SendMessage`. REST and live events may arrive in either order.
Failure to broadcast after commit does not turn a saved message into a failed save.
The outbox worker retries publication; events carry `eventId` and `version`.
Clients deduplicate because a send can succeed before its acknowledgement is saved.
See [transactional outbox](docs/transactional-outbox.md).

### Reconnecting and catching up

```mermaid
sequenceDiagram
    participant C as Client
    participant H as Hub
    participant A as REST history
    C->>H: Reconnect with a valid token
    C->>H: SubscribeRoom(currentRoom)
    H-->>C: Membership checked; subscription acknowledged
    Note over C: Keep merging live events during synchronization
    C->>A: afterSequence=verifiedWatermark
    A-->>C: Page + highWatermarkSequence H
    loop More pages within H
        C->>A: afterSequence=next; throughSequence=H
        A-->>C: Next page
    end
    Note over C: Deduplicate, sort, then advance verified watermark
```

Initial connection retries and automatic reconnect are bounded; the UI offers a
manual retry after they stop. A new connection subscribes again. The first room
load also subscribes before fetching history to avoid a subscription/snapshot gap.
An out-of-order event cannot advance the verified cursor past missing messages.
Switching rooms cancels previous synchronization. See [synchronization details](docs/frontend-signalr.md).

## Run with Docker (recommended)

The demo runs on your own computer; no paid cloud account, VPS or domain is required.
It is available on localhost while Docker and your computer are running, not at a
public HTTPS URL. See [local demo deployment](docs/demo-deployment.md) for checks,
restart recovery and application rollback. There is no automatic cloud deployment.

Requires Docker Desktop/Engine with Linux containers and Docker Compose v2.
No host .NET or Node installation is needed. Commands below use **PowerShell 7**.

```powershell
git clone https://github.com/slowbut-sure/MiniChat-Hub.git
cd MiniChat-Hub
if (Test-Path .env) { throw 'Keep your existing .env; add missing settings manually.' }
$password = [Convert]::ToHexString([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$key = [Convert]::ToBase64String([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
(Get-Content .env.example) -replace '^POSTGRES_PASSWORD=$', "POSTGRES_PASSWORD=$password" `
    -replace '^JWT_SIGNING_KEY_BASE64=$', "JWT_SIGNING_KEY_BASE64=$key" |
    Set-Content -Encoding utf8 .env
Remove-Variable password, key
docker compose config --quiet
docker compose up -d --wait postgres
docker compose build
docker compose up --no-deps --abort-on-container-exit --exit-code-from migrations migrations
# Continue only if migration exits with code 0.
docker compose up -d --wait backend frontend
```

Open **http://localhost:8080**. Register two accounts in separate browser profiles
or normal/incognito windows. Create a public room with one account and join it
with the other. No account or password is seeded.

Only Nginx is published to the host, on loopback. It serves the production frontend
and proxies `/api` and `/hubs`, including negotiate and WebSocket upgrades.
Backend runs non-root; PostgreSQL uses a persistent volume. Migrations run as a
separate job before the API. `docker compose down` keeps the database volume.
Do not use `down --volumes` for data you want to keep.

See [Docker setup](docs/docker-compose.md) for the six-step guide, migration reruns,
custom origins and deployment caveats.

## Run locally for development

Install the pinned .NET SDK, Node and npm versions above, plus Docker for PostgreSQL.
Create `.env` using the Docker instructions, but run the API and Vite on the host:

```powershell
docker compose -f compose.yaml -f compose.dev.yaml up -d --wait postgres
# Load the simple KEY=value file generated above into this terminal.
Get-Content .env | ForEach-Object {
    if ($_ -match '^([A-Z_][A-Z0-9_]*)=(.*)$') {
        [Environment]::SetEnvironmentVariable($Matches[1], $Matches[2], 'Process')
    }
}
$env:Jwt__SigningKeyBase64 = $env:JWT_SIGNING_KEY_BASE64
dotnet tool restore
dotnet restore backend/MiniChat.slnx --locked-mode
dotnet ef database update --project backend/src/MiniChat.Infrastructure --startup-project backend/src/MiniChat.Infrastructure
dotnet run --project backend/src/MiniChat.Api --launch-profile http
```

In another terminal:

```sh
cd frontend
npm ci
npm run dev
```

Open **http://localhost:5173**. Vite proxies API and Hub requests to port 5080.
Development exposes [OpenAPI JSON](http://localhost:5080/openapi/v1.json),
[liveness](http://localhost:5080/health/live) and
[database readiness](http://localhost:5080/health/ready).
The development Compose override publishes PostgreSQL on loopback; do not use it
for deployment. Stop the Docker application first if sharing its database.

## Configuration

Never commit secrets. `.env` is ignored and excluded from Docker builds. Compose
reads it; host-run .NET does not automatically read it.

| Setting | Purpose / default |
| --- | --- |
| `POSTGRES_DB`, `POSTGRES_USER`, `POSTGRES_PASSWORD` | Database credentials; password must be supplied |
| `POSTGRES_HOST`, `POSTGRES_PORT` | Host: `localhost:5432`; Compose overrides to `postgres:5432` |
| `JWT_SIGNING_KEY_BASE64` | Compose input: Base64 of at least 32 random bytes |
| `Jwt__SigningKeyBase64` | API setting; mapped by Compose or exported for host development |
| `Jwt__Issuer`, `Jwt__Audience`, `Jwt__LifetimeMinutes` | API defaults: `MiniChatHub`, `MiniChatHub.Client`, `30` |
| `APP_BIND_ADDRESS`, `APP_PORT`, `APP_ORIGIN` | Compose: `127.0.0.1`, `8080`, `http://localhost:8080` |
| `Cors__AllowedOrigins__0` | Exact browser origin; Compose maps APP_ORIGIN; Development allows `http://localhost:5173` |
| `ConnectionStrings__MiniChat` | Optional secret-bearing alternative to POSTGRES_*; takes precedence |
| `VITE_API_BASE_URL` | Frontend build setting, empty for same-origin REST/Hub URLs; never put secrets here |
| `API_PROXY_TARGET` | Vite proxy override; default `http://localhost:5080` |
| `TrafficLimits__*` | HTTP/Hub quotas; see [review findings](docs/review-findings.md) |

Keep APP_ORIGIN consistent with the browser URL, including scheme and port.
Changing a password in `.env` does not change an existing database volume's password.

## Tests

Run from the repository root with Docker available:

```sh
dotnet restore backend/MiniChat.slnx --locked-mode
dotnet build backend/MiniChat.slnx -c Release --no-restore
dotnet test backend/MiniChat.slnx -c Release --no-build --no-restore
cd frontend
npm ci
npm run lint
npm run typecheck
npm run build
npm test
npm exec playwright -- install chromium
cd ..
```

Backend integration tests create isolated PostgreSQL containers and apply migrations.
Real-time tests host Kestrel on a dynamic port and use the real .NET SignalR client.
They cover permissions, duplicate/concurrent sends, revocation and recipient isolation.
Frontend tests cover auth expiry, message reconciliation, catch-up and notifications.

For isolated browser E2E on Windows, run `./frontend/tests/run-live.ps1 -Browser`
from PowerShell. On Linux/macOS, use `bash frontend/tests/run-e2e.sh`.
To test an already-running Docker stack:

```powershell
cd frontend
$env:E2E_BASE_URL = 'http://localhost:8080'
npm exec playwright -- test
Remove-Item Env:E2E_BASE_URL
```

Use a dedicated test database: browser tests create accounts, rooms and messages.
Tests use independent browser contexts and bounded condition waits. Failure traces
and screenshots are retained; they may contain test credentials, so never use real accounts.
[GitHub Actions](.github/workflows/ci.yml) runs backend, frontend and E2E jobs on
push/PR with artifacts and no deployment job. Local results do not certify a
GitHub-hosted run. See [test infrastructure](docs/end-to-end-tests.md).

## Contracts and engineering notes

- [REST API contract](docs/api-contracts.md) and [real-time contract](docs/realtime-contracts.md)
- [Architecture](docs/architecture.md), [permissions](docs/permissions.md), [message transactions](docs/messages.md)
- [Connection lifecycle](docs/connection-lifecycle.md), [notifications](docs/notifications.md), [presence](docs/presence.md)
- [Review findings and risks](docs/review-findings.md)
- [Demo script](docs/demo-script.md) and [technical interview notes](docs/interview-notes.md)

## Current limitations

- **One backend instance.** Registry, presence, typing and Hub quotas are in memory.
  Restart reconstructs presence from new connections. Network loss is detected by
  connection timeout, not instantly.
- **Outbox is not offline delivery.** Durable publication attempts can repeat;
  SignalR success does not acknowledge client receipt. History/catch-up remain
  necessary. There is no automatic outbox retention cleanup or backlog alerting yet.
- **No refresh tokens.** JWT expiry requires signing in again. Access tokens are
  memory-only; reloading the page also requires sign-in. Client logout does not
  revoke an already-issued JWT on the server.
- **Limited room administration.** Owners cannot leave, remove members or transfer
  ownership. No direct messages, voice/video, file uploads, OAuth, bots or payments.
- **Local deployment defaults.** Public hosting needs TLS, trusted-proxy setup and
  operational secret/backup management. With the included Nginx proxy, users share
  IP-based quotas; user-based message limits remain separate.
- No measured concurrent-user capacity or latency target is claimed.

## Short roadmap

Potential next steps, **not implemented**: outbox retention/alerting, deployment-specific TLS
and trusted-proxy configuration, measured load tests, and an English UI.
Multi-instance operation needs coordinated event delivery, revocation and presence;
adding replicas alone is not supported.

## License

Licensed under the [MIT License](LICENSE), as confirmed by the repository owner.
Third-party dependencies retain their own licenses.
