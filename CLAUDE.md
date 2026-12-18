# CadenceHub: guide for Claude

Read this first. It explains what CadenceHub is, how it's built, how the owner likes to work, and where things stand. The [README](README.md) has the full setup steps for each feature. This file doesn't repeat them.

## What it is

CadenceHub is a sales engagement app modelled on **Salesforce Sales Engagement** (formerly High Velocity Sales). The owner's team builds it to demo to and use with their sales team.

Reps work leads and contacts through **cadences**: timed sequences of email, call, LinkedIn and task steps. A **work queue** shows what's due today.

- **Look and feel:** Salesforce-like, but blue. The Activity panel sits on the right of record pages (leads, contacts).
- **Theme colours:**

  | Use | Colour |
  |---|---|
  | header | `#0C447C` |
  | nav / primary | `#185FA5` |
  | accent | `#378ADD` |
  | light | `#E6F1FB` |
  | page background | `#F3F6FA` |

## Stack

- ASP.NET Core MVC on **.NET 10**, with Razor views and Bootstrap. Packages are pinned to 10.0.x; don't move to 11.
- EF Core on SQL Server (LocalDB locally), with migrations. Enums are stored as strings.
- ASP.NET Core Identity with Guid keys.
- Other building blocks:
  - Hangfire for background jobs (admins see them at `/jobs`)
  - Serilog for logging
  - Data Protection keys stored in the database
- Integrations:
  - Microsoft Graph for Outlook mail and calendar
  - Twilio for calls
  - an Office.js Outlook add-in
- Tests: xUnit with `WebApplicationFactory` and the EF in-memory provider.
- Deploy: a Docker image to **Azure Container Apps** (`deploy/main.bicep`, `.github/workflows/deploy-azure.yml`).

## Layout

| Path | What's there |
|---|---|
| `src/CadenceHub.Core` | entities, enums, interfaces, roles, merge fields; no framework dependencies |
| `src/CadenceHub.Infrastructure` | `AppDbContext`, migrations (`Data/Migrations`), services: Cadences (engine), Email, Calls, Booking, Imports, Reports, Identity |
| `src/CadenceHub.Web` | MVC controllers, `Api/` (REST API v1), Razor views, `wwwroot` (including `addin/` for the Outlook panel) |
| `tests/CadenceHub.Tests` | unit and full-flow tests |
| `deploy/` | Azure guide (`README-azure.md`), Bicep template, example parameters |
| `mockups/` | screenshots per phase, for the owner's team |

## Commands (run from the repo root)

```powershell
dotnet build
dotnet test
dotnet run --project src/CadenceHub.Web --launch-profile https
dotnet ef migrations add <Name> -p src/CadenceHub.Infrastructure -s src/CadenceHub.Web -o Data/Migrations
```

- **Local addresses:** `https://localhost:7211`; plain http on `http://localhost:5204`.
- **Preview config:** `.claude/launch.json` has a config named `cadencehub-web` (the http profile, port 5204).
- **Stop the app before building or running tests.** A running `CadenceHub.Web.exe` locks the build output.
- **First start:** on its own, the app migrates the database and creates the roles (Admin, CadenceCreator, Rep) and the local admin.
  - The admin email and password are under `Seed:Admin` in `src/CadenceHub.Web/appsettings.Development.json`.
  - **Never repeat that password in chat.** Point to the file instead.

## Features (all phases done)

| Phase | Commit | What |
|---|---|---|
| 0 | 197c9cc | solution, database, sign-in, blue layout |
| 1 | cdaffad | leads, contacts, accounts, CSV import, templates (email, call script, LinkedIn note), linear cadences, work queue |
| 2 | 8b03d23 | Outlook email via Graph: send as the rep, reply detection every 2 minutes ends the cadence, bounces pause it. Test mailbox for demos |
| 3 | e03d6e6 | click-to-call through Twilio: ring the rep's phone, then bridge to the prospect. Call outcomes and notes |
| — | d7cdbe7 | dialer pad in the header for any number. **No in-call keypad (DTMF).** |
| 4 | e9c6749 | cadence branching on step outcomes, lead assignment rules |
| 5 | ff42c50 | reports |
| 6 | 566f9a0 | users and roles admin, settings, REST API with API keys, Azure Container Apps deploy |
| 7 | 1874e69 | public meeting booking pages (`/book/{slug}`, Outlook calendar free/busy, merge field `{Sender.BookingLink}`), Outlook add-in (`/addin`) |
| — | 1928eb5 | Outlook sign-in errors now show Microsoft's reason (AADSTS code) |

**LinkedIn** has no public API, so LinkedIn steps are manual:
- CadenceHub opens the profile and gives the rep a note to copy.
- The rep records the result: Done, Already connected or Not on LinkedIn.
- Sales Navigator integration was deliberately left out.

## Current state (2026-12-18)

- **Code:** all phases committed and pushed to `https://github.com/raghavendragadad14-oss/CadenceHub` (private), branch `master`. All 136 tests pass.
- **Outlook:** the owner registered an Entra app named "CadenceHub", for any organization **and personal accounts**. Its Application (client) ID is `ac9d729f-e951-466c-a802-853be273855d`; the ID is not secret.
  - `Microsoft:TenantId` is `common` by default, because the test mailbox is a personal outlook.com account.
  - Redirect URIs: `https://localhost:7211/Mailbox/Callback` and `http://localhost:5204/Mailbox/Callback`.
  - Outlook email, the calendar and the add-in all worked for the owner.
- **Calls:** `Telephony:Provider` is `Test` in development, so calls are simulated.
  - In test mode, numbers ending 0000 don't answer, 1111 are busy, 9999 are invalid.
  - **Never tested against a real Twilio account.**
- **Local database:** reset on 2026-12-18, so it holds only the owner's test data.
  - A backup of the earlier data is in `backups/` (git-ignored).
  - Current contents: an admin, one Rep user, 3 email templates, a call script, a LinkedIn note, an active cadence "Outbound: email, call and LinkedIn (7 business days)" (intro email → follow-up → call → last follow-up → LinkedIn), and one lead.
- **The owner is testing** the email, call and LinkedIn flow end to end with one lead and the Rep user.

## Setting up on a new machine

1. Install the .NET 10 SDK, SQL Server LocalDB and `dotnet-ef`. Clone the repository.
2. **User-secrets don't come with the code.** The owner re-enters them themselves:

   ```powershell
   dotnet user-secrets --project src/CadenceHub.Web set "Microsoft:ClientId" "ac9d729f-e951-466c-a802-853be273855d"
   dotnet user-secrets --project src/CadenceHub.Web set "Microsoft:ClientSecret" "<secret value>"
   ```

   For Twilio, the README's "Connect Twilio" section has the keys.
3. Trust the dev certificate: `dotnet dev-certs https --trust`. Outlook only loads the add-in over https.
4. Start the app. The database starts empty, apart from the admin.
5. The local data and the backup are not in git. To bring them across, copy `backups/*.bak` and restore it into LocalDB.

## How the owner likes to work

- **Plain language.** The owner and their team aren't all developers. Explain what something does for a sales rep, not how it's coded.
- **They often review on a phone.** Send screenshots as image files, not a design canvas, which doesn't work on phones. Earlier sets are in `mockups/phaseN/`.
- **Git:**
  - Commit or push **only when asked**. Before committing, ask, for example "Commit phase X locally?". Run `dotnet test` first.
  - Commits use this machine's git identity.
  - This PC has several GitHub accounts saved. The remote URL includes `raghavendragadad14-oss@` so pushes use the right one.
- **Secrets:**
  - They never go in `appsettings.json` or git. Use user-secrets locally, and environment variables or Azure secrets on servers.
  - Don't ask the owner to paste secrets into chat; give them the command to run themselves. If one is pasted anyway, suggest replacing it.
- **Ask before destructive steps,** such as deleting data or resetting the database. Say exactly what will be lost and offer a backup.
- **Work in phases.** List the plan, build, check in the browser, send screenshots, then ask to commit.

## Code conventions and gotchas

- **Controllers:**
  - Controllers inherit `AppController`, which gives `UserId`, `Success()` / `Error()` flash messages and `TryRunAsync`.
  - Sign-in is required everywhere by a fallback policy. Public pages use `[AllowAnonymous]`: booking pages, the add-in manifest and the add-in panel.
  - `AutoValidateAntiforgeryToken` is global. **A form with a hand-written `action="..."` gets no antiforgery token unless it has `asp-antiforgery="true"`.**
- **Razor and binding:**
  - Razor HTML-encodes apostrophes (`You're` becomes `You&#x27;re`). Tests that match page text must account for that.
  - Bool query values must be `true`/`false`; `?new=1` doesn't bind.
- **Layout and time zones:**
  - Pages set `ViewData["ActiveNav"]` to highlight the menu.
  - A visually hidden label inside an overflow container needs the container to be `position: relative`.
  - Time zones: `TimeZones.Canonical(id)` maps aliases such as `Asia/Calcutta` to `Asia/Kolkata`.
- **Email:**
  - Mail goes through `IMailProvider`: `GraphMailProvider` for real mail, `TestMailProvider` for demos.
  - Merge fields are in `Core/Templates/MergeFields.cs`.
  - Auto-send skips a step whose template has a merge field without a value.
- **Calls** go through `ITelephonyProvider`: Twilio, or the test provider.
- **Tests:**
  - `TestDb.Monday` is 2026-12-14 09:00 UTC.
  - `Phase1FlowTests` is a partial class with helpers: `SignedInClientAsync`, `PostAsync`, `WithDbAsync`, `AdminIdAsync`.
  - `EmailServiceTests` has `FakeOutlook`.
  - A test that connects a mailbox must disconnect it in `finally`, or other tests break.

## Known gaps and ideas not built

- **No "Convert lead" or "Mark as positive" action.** Today a rep logs the call as Connected, sets the lead's status to Qualified or Converted, and removes the lead from the cadence.
  - The owner was offered a Salesforce-style **Convert** action: lead → contact + account (+ opportunity), recorded as positive in Reports. **They haven't decided yet.**
- **Small UI issue:** the new LinkedIn note page title reads "New linkedin note" (lowercase "linkedin").
- **Build warning CS0108:** `ApiKey.CreatedById` hides `BaseEntity.CreatedById` (`src/CadenceHub.Core/Entities/ApiKeys.cs`).
- **Not built:** in-call keypad (DTMF), browser (WebRTC) calling, AI features, Sales Navigator.
- **Not tried yet:** real Twilio calls, and the Azure deployment, which needs the owner's Azure subscription (see `deploy/README-azure.md`).
- **Only on the owner's laptop:** CadenceHub runs on `localhost`, so other people can't reach it yet. Deploying to Azure fixes that. Then add the Azure address as another redirect URI in the Entra app registration, and install the add-in manifest from the Azure address.
