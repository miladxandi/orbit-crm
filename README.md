# Orbit CRM

A professional sales CRM built on .NET 10: ASP.NET Core Web API, EF Core on MySQL, Blazor front ends,
and a .NET MAUI Blazor Hybrid app for Windows, Android and iOS.

**The product UI is Persian and right-to-left** (`<html lang="fa" dir="rtl">` in
`src/Orbit.Web/Components/App.razor`, Vazirmatn fonts bundled in `src/Orbit.Ui/wwwroot/fonts`, Jalali
dates and Persian digits in `Orbit.Ui/Services/OrbitFormat.cs`). All API messages, error titles and
business-rule text are Persian as well. This documentation is in English for developers.

---

## Modules

| Module | What it does | Where |
|---|---|---|
| Dashboard | KPI cards, charts, overdue counters and the conversion funnel for the caller's data scope; defaults to the current UTC month | `DashboardController`, `DashboardService`, `Pages/Home.razor`, `Components/FunnelChart.razor` |
| Leads | Capture, qualification, status, follow-up date, assignment, duplicate check | `LeadsController`, `LeadService`, `Pages/Leads.razor`, `LeadDetail.razor` |
| Lead conversion | Turns a lead into a customer (+ person) and optionally a deal, re-owns notes/calls/tasks, closes the lead | `POST /api/leads/{id}/convert`, `LeadService.ConvertAsync` |
| Customers (accounts) | Corporate or individual book of customers, status, industry, national/tax id, assignment | `AccountsController`, `AccountService`, `Pages/Customers.razor` |
| Contacts (people) | People, unique email, preferred channel, time zone | `ContactsController`, `ContactService`, `Pages/Contacts.razor` |
| Account–contact relationships | Role inside one company, primary-contact rule, budget authority, start/end dates | `RelationshipsController`, `RelationshipService`, `Orbit.Domain/Crm/Accounts.cs` |
| Opportunities (deals) | Value, currency, probability, expected close, next action, buying committee | `OpportunitiesController`, `OpportunityService`, `Pages/Deals.razor`, `DealDetail.razor` |
| Configurable pipeline / Kanban | Stages with colour, probability and won/lost flags; board payload; reorder | `GET /api/opportunities/board`, `api/settings/stages`, `Pages/Pipeline.razor`, `Components/KanbanBoard.razor` |
| Calls & follow-ups | Plan, complete with outcome and duration, chain a follow-up call or task, cancel, mark missed; reminders | `CallsController`, `CallService`, `Pages/Calls.razor` |
| Tasks & reminders | Due date, priority, links to any record, complete/reopen, overdue tab | `TasksController`, `TaskService`, `Pages/Tasks.razor` |
| Activities & timeline | Combined feed and per-record timeline; every entry links the records it touched | `ActivitiesController`, `ActivityService`, `Pages/Activities.razor`, `Components/Timeline.razor` |
| Notes | Pinned note wall per record, capped at 8000 characters | `NotesController`, `NoteService` |
| Attachments | Upload/download per lead, account, contact or deal; 20 MB per file, extension allow-list, Guid file names | `AttachmentsController`, `AttachmentService` |
| Reports | Summary, leads by source, deals by stage, team performance, call activity, funnel, won/lost | `ReportsController`, `ReportService`, `Pages/Reports.razor`, `Components/FunnelChart.razor` |
| Export | CSV or Excel (SpreadsheetML 2.03) for six report kinds | `GET /api/reports/export` |
| Team & permissions | Logins, roles, manager tree, per-user permission overrides | `TeamController`, `TeamService`, `Orbit.Domain/Identity/User.cs` |
| Audit log | One row per changed entity with a field-level diff, actor, IP and time | `AuditSaveChangesInterceptor`, `GET /api/team/audit` |
| Global search | Cross-record palette search, sections the caller lacks permission for are omitted | `SearchController`, `GlobalSearchService` |
| Cloud phone (Telefonchy) | CDR ingestion, recordings, voicemail, click-to-call, directory sync, and automatic call analysis written back onto the call and the customer | `TelefonchyController`, `TelefonchyService`, `TelefonchySync`, `Pages/Telefonchy.razor` |
| MCP server | Model Context Protocol surface for AI clients, mounted inside the API on the same bearer auth, permissions and data scope | `src/Orbit.Api/Mcp`, `POST /api/mcp` |
| API keys | Machine credentials that sign in as their creator: one-time reveal, prefix-only listing, instant revocation | `ApiKeysController`, `ApiKeyService`, `ApiKeyAuthenticator` |
| Rate limiting | Fixed 60-second windows per user, per API key and per IP; 429 with `Retry-After` | `src/Orbit.Api/Auth/OrbitRateLimiting.cs` |
| Outbound webhooks | Nine CRM events POSTed as HMAC-SHA256-signed JSON, queued inside the same transaction that wrote the record; backoff, dead-letter log, test ping and per-endpoint secrets | `WebhooksController`, `WebhookService`, `WebhookOutbox`, `WebhookDispatch`, Settings → وب‌هوک‌ها |
| OS event record | The same changes as one complete JSON object in the Windows Event Log, the systemd journal and a JSONL file — operation, receiver, web method, delivery id, actor and full body — so external synchronisers read them without an API call, even with no webhook configured | `SystemEventLog`, `SystemEventSinks`, `AuditSaveChangesInterceptor` |
| Multi-currency money | Per-record currency, a rate history table, and live rates rebased onto the workspace default from `er-api` or any URL template, on a timer or by hand | `MoneyConverter`, `FxRateSync`, `FxRateWorker`, `GET/PUT /api/settings/money` |
| Product landing page | Standalone Persian RTL marketing page with the logo letterform extruded in WebGL (vendored `three`, no CDN), four pricing tiers, and «به‌زودی» badges on everything the build does not ship yet | `marketing/index.html`, `marketing/hero.js`, `marketing/styles.css` |

---

## Architecture and project layout

```
Orbit.sln
├── src/Orbit.Domain          Entities, enums and invariants. No infrastructure dependencies.
├── src/Orbit.Application     Service contracts, DTOs, permission codes, data-scope rules, ListQuery.
├── src/Orbit.Infrastructure  EF Core mapping for MySQL, the CRM service implementations, JWT issuing,
│                             seeding, audit interceptor, money conversion.
├── src/Orbit.Api             ASP.NET Core Web API: controllers, JWT bearer auth, Swagger, error filter.
├── src/Orbit.ApiClient       HTTP implementation of every Orbit.Application contract, with a bearer
│                             token handler that refreshes once on 401 and replays the request.
├── src/Orbit.Ui              Razor Class Library: all pages, components, layout, Persian RTL CSS and JS.
├── src/Orbit.Web             Blazor Web App (interactive server) host for Orbit.Ui.
├── src/Orbit.Maui            .NET MAUI Blazor Hybrid host (Windows + Android + iOS) for the same Orbit.Ui pages.
├── marketing/                Standalone product landing page: static HTML/CSS/JS with a vendored three.js,
│                             no build step and no CDN — serve the folder as-is.
├── .github/workflows         iOS Ad-Hoc pipeline (macOS runner): sign the .ipa, verify the bundle identifier
│                             against the Android package, and build the OTA install bundle.
├── ipa-serve/                The two files that ship beside the .ipa for over-the-air install: the manifest
│                             and its Persian Safari install page (versions are rewritten by the workflow).
└── tests/Orbit.Tests         xUnit integration suite running the real services against a real MySQL schema.
```

Two rules hold the design together:

- The UI layer (`Orbit.Ui`) only knows `Orbit.Application` contracts. `Orbit.Web` and `Orbit.Maui`
  wire those contracts to `Orbit.ApiClient` (HTTP), while `Orbit.Api` wires them to
  `Orbit.Infrastructure` (in-process). The same page code runs in all three hosts.
- Authorization is applied twice and must agree: `[RequirePermission]` on the action (answered from
  the permission claims inside the access token, no database round trip) and `Require(...)` /
  `RequireVisible(...)` inside the service.

One thing the hybrid shell does have that the web host does not: Android paints its status bar *over* the
web view, and `env(safe-area-inset-top)` stays 0 there unless the device reports a cutout. So
`Platforms/Android/MainActivity.cs` measures the bars, `Services/NativeInsets.cs` holds them, and
`Components/SafeArea.razor` hands them to `orbitUi.setSafeArea` — which sizes the sticky, empty band the
layout pins above the header (`--orbit-safe-top` in `orbit-ui.css`). The header therefore never sits half
under the clock, on any device, while the same markup collapses to zero height in a browser.

Two things keep that band from being 0 on the day it matters. Under edge-to-edge the legacy
`RootWindowInsets.StableInsetTop` answers 0 on API 30+, so `ReportInsets` reads `WindowInsetsCompat`
(status bars ∪ display cutout) first and falls back to the legacy fields, and floors the result at a stock
24 dp status bar — this activity always draws behind one, so 0 is a missing measurement, never an absent
bar. And because Blazor cannot publish a number before the first paint, `src/Orbit.Maui/wwwroot/index.html`
seeds `--orbit-safe-native-top: 24px` synchronously for an Android user agent; the measured value replaces
it as soon as the circuit renders `SafeArea`. Every top-anchored control then pays the same tax: the drawer is fixed to `inset-block: 0`, so `.drawer-close` sits at `calc(var(--orbit-safe-top) + var(--sp-1))` instead
of the 4 px that put it under the clock.

The inset reservation must live **outside the scroll container**, which is why `SideNav.razor` renders two
boxes: `.orbit-sidenav-shell` (fixed chrome, paints `--orbit-safe-top` / `--orbit-safe-bottom` and the surface)
around `.orbit-sidenav` (the scroller). Measured on the 5300 web host in a 360×800 viewport with a 34 px band:
13 nav rows make the list 850 px tall inside a 766 px scrollport, so the drawer *is* scrollable — with the band
as padding on the nav, one flick of 56 px put `.orbit-brand` at `top: -6px`, over the clock, while the ✕
(anchored to `.drawer`, outside that scroll) stayed correct at 38 px. That is the shape of the bug this rule
prevents, and it was the second one: the same padding on the desktop rail leaked `a.orbit-nav-item` into the
band at scroll 112 (`elementFromPoint`, 1400×700). With the shell, the band holds only shell surface at scroll 0
*and* at max scroll in both boxes, and `.orbit-sidenav .orbit-brand` is sticky at `top: 0`, so the identity row
survives a scroll to the end of the list. `::after` on that row covers the `--sp-4` flex gap beneath it; without
the strip a nav row shows through it.

The palette is the other half of that contract. `wwwroot/js/orbit-theme-boot.js` runs synchronously in
`<head>` and resolves the stored preference (`system` | `light` | `dark`, in localStorage) into a single
`html[data-theme]` attribute plus the `theme-color` meta, before the first paint — so there is exactly one
dark token block in `orbit-ui.css` and no light-then-dark flash. `ThemeService` mirrors that state into the
circuit and back (`orbitUi.theme.*`), which is how the switcher in the header menu and on `/profile` works,
and how a device flipping to dark while the app is open reaches .NET through the bound
`DotNetObjectReference`. On Android `MainActivity` listens to the same signal and sets
`LightStatusBars`/`LightNavigationBars` accordingly: light theme means dark icons over the light band, dark
theme means white icons over the dark one, so the sticky band and the clock can never disagree. The last
resolved palette is kept in `SharedPreferences` so a cold start in dark mode does not begin with dark icons.

Flipping the palette must not hide anything, so contrast is a token contract rather than a per-screen guess: a
fill that carries a white label has its own `--*-fill` (kept deep) next to the brighter accent, a pale chip that
needs dark text has a `--*-ink`, and `Avatar` measures whatever record colour it is handed and picks white or the
dark ink by WCAG luminance — a light record colour can never render white-on-white initials.

A form field never speaks for itself. `SelectField` builds its option label from `TextField`, and the fallback
refuses a record: only a `string` or a `ValueType` gets its `ToString()`, anything else renders `(بدون برچسب)` and
is keyed by position — because a `TeamMemberDto` left to `ToString()` printed its entire body (email, phone, colour)
as the visible option text and as a DOM attribute on `/team`. `StatusBadge` applies the same rule to its
`object?` value: an unlisted enum keeps its name, a record does not get a badge. And a `Placeholder` is grey
example text, so it never carries a real value shape (`name@example.com`, `https://`, `#5546DE` all read as
content the user has to delete); the convention is a Persian cue — «مثلاً رضایی», «نشانی ایمیل» — with the format
explained in the field's `Hint` instead.

## Stack

| Concern | Pinned in the repo |
|---|---|
| SDK | `global.json` → version `10.0.400`, `rollForward: latestFeature` (resolves `10.0.404` here). The android/maui/ios workloads are installed for this band — `dotnet workload list` reports `Workload version: 10.0.400-manifests.d8d39377` with `android 36.1.135`, `ios 27.2.10029`, `maui 10.0.110` — and both MAUI clients build under `10.0.404` (`docs/DEPLOYMENT.md` §1.1, §1.4) |
| Target framework | `net10.0` for every project except `Orbit.Maui` (`net10.0-android`, `net10.0-ios`, `net10.0-windows10.0.19041.0`) |
| Build strictness | `Directory.Build.props`: `Nullable=enable`, `WarningsAsErrors=nullable`, `ImplicitUsings=enable`, `InvariantGlobalization=false` (needed for `fa-IR`) |
| Runtime band shipped | `Directory.Build.props` `$(OrbitLibsSdk)` = 10.0.16, handed to the linux server publishes as `-p:RuntimeFrameworkVersion` (the only place it is both honoured and load-bearing — a self-contained bundle embeds the runtime *inside* the binary, so the SDK on the build box decides nothing). MAUI ignores it: the clients ship in-box 10.0.15 while `Microsoft.Extensions.Validation` there is 10.0.16 (§1.0.1 and §1.1 of `docs/DEPLOYMENT.md`) |
| API host | `Microsoft.AspNetCore.Authentication.JwtBearer` 10.0.16, `Swashbuckle.AspNetCore` 9.0.6 |
| Persistence | EF Core `$(EFCoresdk)` = 10.0.16, `MySql.EntityFrameworkCore` 10.0.12 |
| Tokens | `Microsoft.IdentityModel.JsonWebTokens` 8.25.0 |
| Web UI | Blazor Web App, `Microsoft.AspNetCore.Components.Web` 10.0.16, interactive server render mode with prerender disabled |
| Installed web app | the same `Orbit.Web` host ships a PWA: `manifest.webmanifest`, a network-first `sw.js` shell cache and `offline.html`, with the install card on `/profile` (§1.3 of `docs/DEPLOYMENT.md`) |
| Mobile/desktop | `Microsoft.Maui.Controls` + `Microsoft.AspNetCore.Components.WebView.Maui` (`$(MauiVersion)`), bundle id `ir.admetrix.orbit` on Android/Windows and `com.anardonii.orbit` on iPhone, title `اوربیت` |
| Tests | xunit 2.9.2, `Microsoft.NET.Test.Sdk` 17.12.0, `xunit.runner.visualstudio` 2.8.2 |

---

## Prerequisites

- .NET 10 SDK satisfying `global.json` (`10.0.400` with `latestFeature`; `10.0.404` resolves here). The
  `10.0.400-manifests.d8d39377` workload set is installed for this band, so no `NETSDK1147` and no elevation are
  needed to build the MAUI targets — measured by building `1.0-15` and `1.0.15` with it on 2026-12-13.
- A MySQL server the app user can create/alter databases on (EF Core migrations run at boot).
- For `Orbit.Maui` only: the MAUI workloads. `net10.0-windows10.0.19041.0` builds with the workloads
  Visual Studio already registers; the Android and iOS targets additionally need the `android` and `ios`
  workloads for the SDK band in `global.json`, which install into `C:\Program Files\dotnet` and therefore ask
  for elevation:

  ```powershell
  dotnet workload restore src/Orbit.Maui/Orbit.Maui.csproj   # elevated terminal
  ```

  JDK 17+ and an Android SDK (`ANDROID_HOME`) must also be reachable; this machine uses
  `D:\Android\vs-sdk` with Temurin JDK 21.

## Run it locally

1. **Create the database** (user and rights are up to your server; the name must match
   `ConnectionStrings__Orbit`).

   ```bash
   mysql -u root -p -e "CREATE DATABASE IF NOT EXISTS orbit_crm CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;"
   ```

2. **Give the API its configuration.** `appsettings.json` carries a placeholder password and no signing
   key; the development file `src/Orbit.Api/appsettings.Development.json` (git-ignored) is where local
   values belong, or export the variables from `.env.example`:

   ```bash
   export ConnectionStrings__Orbit="server=127.0.0.1;port=3306;database=orbit_crm;uid=root;pwd=;charset=utf8mb4;"
   export Orbit__Auth__SigningKey="$(openssl rand -hex 32)"
   ```

3. **Start the API** — listens on `http://localhost:5080` (and `https://localhost:5081` with the
   `https` profile). On boot it applies migrations and seeds, because
   `Orbit:Database:MigrateOnStartup`, `SeedOnStartup` and `SeedDemoData` are all `true` in
   `src/Orbit.Api/appsettings.json`.

   ```bash
   dotnet run --project src/Orbit.Api --launch-profile http
   ```

4. **Start the Web host** — listens on `http://localhost:5180` and calls the API at
   `Orbit:ApiClient:BaseUrl`, which `src/Orbit.Web/appsettings.json` sets to `http://localhost:5080`.

   ```bash
   dotnet run --project src/Orbit.Web --launch-profile http
   ```

5. **Sign in** at `http://localhost:5180`. Swagger UI for the API is at
   `http://localhost:5080/api-docs`.

6. **Optional — the MAUI hybrid**: after the workloads above, build one target at a time:

   ```bash
   dotnet build src/Orbit.Maui/Orbit.Maui.csproj -f net10.0-windows10.0.19041.0
   dotnet build src/Orbit.Maui/Orbit.Maui.csproj -f net10.0-android
   ```

   The Windows build was run here (Debug and Release) and the unpackaged app starts
   (`bin/Release/net10.0-windows10.0.19041.0/win-x64/Orbit.Maui.exe`). The Android target publishes a signed
   `ir.admetrix.orbit` app bundle from this machine — `dotnet publish src/Orbit.Maui/Orbit.Maui.csproj
   -f net10.0-android -c Release` — and the iOS target carries the same release-signing settings but needs macOS to
   build: `.github/workflows/ios-adhoc.yml` produces the signed Ad-Hoc `.ipa` plus its OTA install bundle on a macOS
   runner, and asserts the bundle identifier inside the built app is `com.anardonii.orbit` (the iPhone id, set by
   `<ApplicationId>` in the iOS target — the Android package stays `ir.admetrix.orbit`; the iPhone id must sit under
   the only App ID wildcard registered for team `A6DYFKCNMF`, `com.anardonii.*`).
   Both are written up in [`docs/DEPLOYMENT.md` §1.1](docs/DEPLOYMENT.md). No build has been run on a
   physical phone or iPhone.

   For a Windows deliverable, one command turns the current source into a versioned, Orbit-branded installer:

   ```powershell
   pwsh -File builds\windows\make-installer.ps1
   ```

   It picks the next version, stamps it into the project, publishes self-contained, checks the runtime DLLs and
   the exe's own `FileVersion`, redraws the wizard artwork from the app icon, compiles with Inno Setup and prints
   size + sha256 ([`docs/DEPLOYMENT.md` §1.4](docs/DEPLOYMENT.md)).

   The phone and desktop app read their API address from device preferences, and the built-in default is the
   published site, **`https://orbit.admetrix.ir`** (`src/Orbit.Maui/Services/DeviceSettings.cs`) — the nginx vhost
   proxies `/api` to the API process and every client path already starts with `api/`, so the base is the bare
   origin. A LAN or development address (`http://192.168.1.20:5080`, or `http://10.0.2.2:5080` on the Android
   emulator) is typed on the in-app `/device` screen and wins from then on.

### Seeded logins

All six seeded accounts share the development password **`Orbit@2026`**
(`DbSeeder.DevPassword`). **Change it immediately on any machine that is not your own** —
`POST /api/auth/change-password` or the Profile page. Sign-in accepts either the user name or the
email, case-insensitively.

| Login | Role | Team |
|---|---|---|
| `admin` | Administrator | — |
| `alex.morgan` | Sales Manager | `admin` |
| `jordan.ellis` | Sales Manager | `admin` |
| `jamie.rivera` | Sales Representative | `alex.morgan` |
| `taylor.brooks` | Sales Representative | `alex.morgan` |
| `sam.wilson` | Sales Representative | `jordan.ellis` |

The baseline also seeds the workspace (`فضای کاری اوربیت`, time zone `Asia/Tehran`, default currency
`IRR`, week starting Saturday), 6 currencies, 8 pipeline stages and 8 lead sources. With
`SeedDemoData=true` the seeder additionally writes the fictional CRM dataset the design screens show —
arranged as scenario threads rather than a pile of random rows: a campaign with its delivery reports, a phone
day with its raw webhook traffic, the outbound webhook queue with three API keys, and the access rules plus
the exchange-rate history behind them, so every screen has a story in it instead of an empty table.

## Demo mode (`IS_DEMO=on`)

The same build can be a showroom. Set `IS_DEMO=on` (or `Orbit:Demo:Enabled=true`) and the deployment:

- lets **anybody** in — the password is not checked, and the role picker on the login screen decides which of
  the three seeded seats the visitor takes. A name that matches a real account opens that account instead,
  which is how the same page is shown under three data scopes.
- refuses **every** create, update and delete with «این نسخه نمایشی است؛ در نسخه دمو هیچ چیز تغییر
  نمی‌کند.» — over REST, from the web and mobile apps, and from MCP tools alike, all carrying the
  `demo_readonly` tag ([`docs/API.md` §1.2](docs/API.md)).
- changes nothing else: forms, dialogs, pickers, boards and exports stay exactly as they are in production,
  because a demo is meant to be clicked through. Only persistence is refused — and it is refused before a
  controller is built, so nothing is half-written or left in the audit trail.
- stays home: the webhook dispatcher, both messaging queues, the exchange-rate timer and the phone sync
  worker do not run, so a demo cannot spend SMS credit or push events at somebody's receiver.

`IS_DEMO=on` turns `SeedDemoData` on by itself — a showroom with empty screens shows nothing. The separate
stack in [`deploy/docker-compose.demo.yml`](deploy/docker-compose.demo.yml) runs it against its own database
and its own port, 1422 ([`docs/DEPLOYMENT.md` §6.1](docs/DEPLOYMENT.md)).

## Multi-currency

`IRR` (Iranian Rial) is the workspace default (`Orbit.Domain/Crm/Leads.cs` → `Currencies.Default`) and
every total is also reported in it (`...InDefault` fields on the DTOs). The seeded set is **IRR, USD,
EUR, AED, GBP, CNY**. Rates are the `ToDefaultRate` column, editable under Settings, and the seeded
values are static placeholders the seeder explicitly marks as *not* market data — never use them for
invoicing. `MoneyConverter` (server) and `ClientMoneyConverter` (UI) cache one rate table per consumer.

## Authorization model

| Role | Permission set (`Permissions.For`) | `DataScope` |
|---|---|---|
| `Administrator` | all 32 codes | `All` |
| `SalesManager` | representative set **plus** `leads.delete`, `leads.assign`, `leads.import`, `accounts.delete`, `contacts.delete`, `deals.delete`, `deals.close`, `pipeline.manage`, `reports.export`, `team.manage` | `Team` |
| `SalesRepresentative` | view/create/edit on leads, accounts, contacts, deals; `relationships.manage`; `calls.view/manage`; `tasks.view/manage`; `activities.view`; `reports.view` | `Own` |

- Codes are stable strings because they are persisted as per-user overrides
  (`UserPermission`: `Granted = true` adds, `false` subtracts, unknown codes are dropped on merge).
- The codes ride in the access token as `perm` claims, so a revoked permission takes effect when the
  token is next refreshed.
- Scope is applied by `ServiceBase.Scoped`: `Own` = `OwnerId == caller`, `Team` = caller plus their
  direct reports, `All` = no filter.
- **A record outside your data scope answers 404, not 403.** `ServiceBase.RequireVisible` throws
  `NotFoundException` for a row you may not see, so the API never confirms that another user's record
  exists. A *missing permission* is still 403 (`Require`), as is aiming an assignment at a user you
  are not allowed to use (`RequireAccess`). `ForbiddenException` → 403, `NotFoundException` → 404.
- **Soft deletes.** `EntityBase` carries `IsDeleted`/`DeletedAtUtc`/`DeletedById`, and
  `OrbitDbContext.ApplySoftDeleteFilters` adds `AND NOT IsDeleted` to every query of every entity, so a
  delete leaves history in the database and vanishes from the product.

---

## Where to look next

| Topic | Document |
|---|---|
| Endpoints, auth flow, error envelope, list query parameters, curl examples | [`docs/API.md`](docs/API.md) |
| Publish commands, systemd/nginx/IIS, Docker Compose reference, MySQL, backups | [`docs/DEPLOYMENT.md`](docs/DEPLOYMENT.md) |
| Automated suite, MySQL test harness, responsive RTL checklist | [`docs/TESTING.md`](docs/TESTING.md) |
| Live, browsable API (OpenAPI UI, JWT auth button included) | `http://localhost:5080/api-docs` — JSON at `/swagger/v1/swagger.json` |
| Unauthenticated liveness probe | `GET http://localhost:5080/health` → `{"status":"ok"}` |
| Page designs the UI was built against | `design/pages/p01.png` … `p28.png`, `design/text.txt` |
