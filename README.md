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
