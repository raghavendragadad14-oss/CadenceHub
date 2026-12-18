# CadenceHub

Sales engagement app (cadences, work queue, email, calling, LinkedIn steps) built on ASP.NET Core MVC, .NET 10.

## Projects

| Project | Purpose |
|---|---|
| `src/CadenceHub.Web` | MVC controllers, Razor views, blue theme, sign-in |
| `src/CadenceHub.Core` | Business entities, interfaces, roles (no framework dependencies) |
| `src/CadenceHub.Infrastructure` | EF Core `AppDbContext`, migrations, ASP.NET Core Identity, services |
| `tests/CadenceHub.Tests` | xUnit tests (runs the app in memory with an in-memory database) |

## Requirements

- .NET 10 SDK
- SQL Server LocalDB (comes with Visual Studio) or any SQL Server; change `ConnectionStrings:DefaultConnection` in `src/CadenceHub.Web/appsettings.json`
- `dotnet-ef` tool for migrations: `dotnet tool install -g dotnet-ef`

## Run locally

```powershell
dotnet run --project src/CadenceHub.Web --launch-profile https
```

On first start the app creates the database, the roles (Admin, CadenceCreator, Rep) and a
local admin account. The admin email and password are under `Seed:Admin` in
`src/CadenceHub.Web/appsettings.Development.json`. They are for local development only:
change them, and never use that file's values on a shared or production server.

## Common commands

```powershell
dotnet build
dotnet test
dotnet ef migrations add <Name> -p src/CadenceHub.Infrastructure -s src/CadenceHub.Web -o Data/Migrations
```

Logs are written to the console and to `src/CadenceHub.Web/logs/`. Health check: `/health`.

## Outlook email (phase 2)

Reps connect their own Microsoft 365 mailbox under **My email** (avatar menu). Emails are sent
as the rep through Microsoft Graph, land in their Sent Items, and replies are checked every
2 minutes. A reply ends the prospect's cadence and creates a follow-up task; a bounce pauses it.

Until Outlook is set up you can demo everything with **Use a test mailbox** (development only,
`Email:AllowTestMailbox`). Test emails never leave the app; the Test outbox page simulates replies
and bounces.

### One-time setup (needs a Microsoft 365 admin)

1. In the [Microsoft Entra admin center](https://entra.microsoft.com), go to
   **App registrations → New registration**.
   - Name: `CadenceHub`
   - Supported account types: *Accounts in this organizational directory only*
   - Redirect URI (Web): `https://<your-host>/Mailbox/Callback`
     (for local testing: `http://localhost:5204/Mailbox/Callback`)
2. **API permissions → Add → Microsoft Graph → Delegated**: `User.Read`, `Mail.ReadWrite`,
   `Mail.Send`, `Calendars.ReadWrite`, `offline_access`, `openid`, `email`.
   Then **Grant admin consent** so reps aren't each asked to approve.
3. **Certificates & secrets → New client secret**. Copy the value now; it is shown once.
4. Give the app the IDs. Keep the secret out of `appsettings.json`:

   ```powershell
   dotnet user-secrets --project src/CadenceHub.Web set "Microsoft:TenantId" "<directory (tenant) id>"
   dotnet user-secrets --project src/CadenceHub.Web set "Microsoft:ClientId" "<application (client) id>"
   dotnet user-secrets --project src/CadenceHub.Web set "Microsoft:ClientSecret" "<client secret value>"
   ```

   On a server, set the environment variables `Microsoft__TenantId`, `Microsoft__ClientId` and
   `Microsoft__ClientSecret` instead.

Refresh tokens are encrypted with ASP.NET Core Data Protection; its keys are stored in the
`DataProtectionKeys` table. Background jobs (auto-send every minute, reply check every 2 minutes)
are visible to admins at `/jobs`.

## Calling (phase 3)

Reps press **Call** on a lead, a contact or a call step in the work queue. CadenceHub rings the
rep's own phone first (set under **My calls** in the avatar menu); when they answer, it dials the
prospect from the company number. The call bar shows the status and a timer; afterwards the rep
picks an outcome and adds notes. A call step then moves on to the next step.

- Calls are tracked by asking the provider for their status, so no public webhook URL is needed.
- People marked **Do not call** can't be called. From a record, only the prospect's own numbers can be dialled.
- The **dialer pad** (phone button in the header) calls any typed number. It says whose number it is
  before you call; the call is logged on that lead or contact, or under My calls as "Unknown number".
- `Telephony:AllowedCountryCodes` limits which countries can be called, e.g. `["91"]`. Empty allows any.
- Ended one-off calls nobody logged are added to the timeline after 15 minutes (job `call-status-sync`).
- In development, `Telephony:Provider` is `Test`: calls are simulated and no phone rings.
  Numbers ending in 0000 don't answer, 1111 are busy, 9999 are invalid.

### Connect Twilio

1. Create a Twilio account and buy (or, on a trial, use) a voice-capable number.
   Trial accounts can only call **verified** numbers: add the rep's phone and your test prospects
   under *Phone Numbers → Verified Caller IDs*.
2. To call Indian numbers, turn on India under *Voice → Settings → Geo permissions*.
3. Give the app the settings. Keep the auth token out of `appsettings.json`:

   ```powershell
   dotnet user-secrets --project src/CadenceHub.Web set "Telephony:Provider" "Twilio"
   dotnet user-secrets --project src/CadenceHub.Web set "Twilio:AccountSid" "<ACxxxxxxxx>"
   dotnet user-secrets --project src/CadenceHub.Web set "Twilio:AuthToken" "<auth token>"
   dotnet user-secrets --project src/CadenceHub.Web set "Twilio:FromNumber" "+1xxxxxxxxxx"
   ```

   On a server use environment variables (`Telephony__Provider`, `Twilio__AccountSid`, ...).

**Recording** is off by default. `Telephony:RecordCalls` turns it on; recordings are streamed
through the app so the Twilio credentials never reach the browser. Check consent rules first:
prospects aren't told automatically, so reps should say the call is recorded.

**India later:** Twilio can't give Indian caller IDs. Exotel and Plivo support the same
"ring the agent, then bridge" flow, so each is one more `ITelephonyProvider` class
(`src/CadenceHub.Infrastructure/Calls`).

## Admin (phase 6)

**Settings** (admins only) is the starting point:

- **Users**:
  - Add people and pick their roles: Rep, Cadence creator or Admin.
  - New users get a temporary password, shown once, and choose their own when they first sign in.
  - Reset a password the same way.
  - Deactivate leavers, optionally handing their open steps, cadence prospects, records and assignment rules to someone else.
  - Deactivating someone or changing their roles takes effect on their open sessions within a minute.
- **Assignment rules** and **API access**.
- **Integrations**: whether Outlook, calling and background jobs are set up.

Everyone can change their name, time zone and password under **My profile** in the account menu.

## API (phase 6)

Other systems, such as a website form or a CRM, can use the REST API at `/api/v1`.

- **Keys.** An admin creates a key under **Settings → API access**. The key is shown once; only its SHA-256 hash is stored. Keys can be read-only or read and write, can expire, and can be revoked at any time.
- **Authentication.** Send `Authorization: Bearer chk_...` (or `X-Api-Key: chk_...`) with each request.
- **Limits.** 120 requests a minute per key (`Api:RequestsPerMinute`).
- **Endpoints:**
  - leads: list, get, create (optionally assigned by the rules and added to a cadence) and update
  - contacts: list, get, create and update
  - cadences, and adding prospects to a cadence
  - activities: read a timeline, or log a note, call, task or meeting
  - users
- **Description.** The OpenAPI file is at `/api/v1/openapi.json`; you need to be signed in, or to send a key. It imports into Postman.

## Deploying (phase 6)

CadenceHub runs as a container. The `Dockerfile` builds it, and `deploy/` has the Azure Container Apps template (`main.bicep`) and a step-by-step guide: [deploy/README-azure.md](deploy/README-azure.md). `.github/workflows/deploy-azure.yml` tests every push and deploys `main`.

In production, all settings come from environment variables, for example `ConnectionStrings__DefaultConnection`, `Microsoft__ClientSecret` and `Twilio__AuthToken`.
