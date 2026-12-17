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
