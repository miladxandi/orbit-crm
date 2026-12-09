# Orbit CRM — testing

Two halves: an automated xUnit suite that runs the real services against a real MySQL server, and a
manual responsive pass over the Persian RTL interface. Everything below is read from
`tests/Orbit.Tests/*.cs`, `src/Orbit.Ui/wwwroot/css/orbit-ui.css` and the project files.

## 1. Running the suite

**Prerequisite: a running MySQL server.** The suite is deliberately not using an in-memory provider —
soft-delete query filters, unique indexes, decimal money columns and generated keys are part of the
behaviour under test, and `UseInMemoryDatabase` would quietly pass on all of them. The account must be
allowed to `CREATE DATABASE`, `DROP DATABASE` and create the schema.

```bash
# from the repository root
dotnet test
# or just the CRM suite
dotnet test tests/Orbit.Tests/Orbit.Tests.csproj
```

Current size: **160 tests, all in `Orbit.Tests.dll`** (`[Fact]` count: 13 + 13 + 10 + 14 + 1 + 16 + 16 + 11 + 10 +
25 + 15 + 16; no `[Theory]`, so the attribute count is the run count).
The latest recorded **full** run is `Failed: 0, Passed: 160, Total: 160, Duration: 18 m 13 s`
(measured 2026-12-08, after the webhook, OS-event-record and FX suites landed). The API-key wiring is proven
out of process (§4) — last run `15/15 PASS`. The wall time is dominated by one MySQL schema
create/seed/drop per test, so keep the server local.

### `ORBIT_TEST_CONNECTION`

`CrmHarness.ConnectionString` reads one environment variable:

```bash
export ORBIT_TEST_CONNECTION="server=127.0.0.1;port=3306;uid=orbit_test;pwd=…;charset=utf8mb4;database=orbit_crm;"
```

- Default when unset: `server=127.0.0.1;port=3306;uid=root;pwd=;charset=utf8mb4;database=orbit_crm;`
- Only the `database=` part is rewritten (`CrmHarness.SwapDatabase`), so credentials, host, port and
  charset stay exactly as given. If the string has no `database=` key, one is appended.
- The variable is read by the test process only; no production code touches it.

### MCP smoke scripts (not part of `dotnet test`)

The `/api/mcp` surface is exercised by two Python scripts that talk to a **running** API, because WebApplicationFactory
would start a second Kestrel and the point of the check is the real route, the real bearer authentication and the
real Streamable HTTP framing:

```bash
dotnet run --project src/Orbit.Api --launch-profile http     # http://localhost:5080
python builds/mcp-smoke.py          # initialize, tools/list, reads, bad enum, missing record, no token
python builds/mcp-write-test.py     # writes: create, PATCH merge, status, note, call, task, search, reports
```

`mcp-write-test.py` deletes the leads it creates through `DELETE /api/leads/{id}` before exiting, so a run
leaves the development database as it found it. Both expect the seeded development administrator
(`admin` / `Orbit@2026`) and print what they received rather than asserting silently — the visible output is the
evidence. Last run: 2026-12-08 against `1.0.0` of the server, 58 tools listed, every step green.

## 2. What the harness does per test

`CrmHarness : IAsyncLifetime` — one private schema per test, never shared:

1. Schema name `orbit_crm_test_<n>` from a static counter (so parallel/sequential runs get distinct
   names).
2. `new DbContextOptionsBuilder<OrbitDbContext>().UseMySQL(...)` plus the real
   `AuditSaveChangesInterceptor`.
3. `await context.Database.EnsureCreatedAsync()` — the schema comes from the **EF model**, not from
   `Data/Migrations`. (Consequence: a model change with no new migration still tests green;
   `docs/DEPLOYMENT.md` §3 covers that risk.)
4. `new DbSeeder(context).RunAsync(seedDemo: false, …)` — the production baseline only: workspace
   settings, 6 currencies, 8 pipeline stages, 8 lead sources, 6 logins. No demo rows.
5. Ids are resolved by name, not hardcoded: `AdminId`, `ManagerId` (`alex.morgan`), `RepId`
   (`jamie.rivera`), `OtherRepId` (`sam.wilson`), plus `Stages["سرنخ جدید" | "برده" | "باخته" | "مذاکره"]`
   and `NewAccountSourceId`.
6. `DisposeAsync` → `EnsureDeletedAsync()` drops the schema, then the context and memory cache are
   disposed.

Identity and execution:

- `As(userName)` rebuilds an actor exactly like the API does: role from the user row,
  `DataScope.For(role)`, and `TeamOwnerIds` from `ManagerId == user.Id`.
- `Acting(userId, role, params permissions)` stands in for a JWT with explicit permission codes — the
  way per-user overrides behave.
- `Leads(user)`, `Accounts(user)`, … construct the real `Orbit.Infrastructure.Services.*` classes over
  the shared context; each call also *points the context's identity* at that user (`Using`), so the
  audit rows the interceptor stamps belong to the same actor that enforced the rule — one request scope.
- `RawLead/RawAccount/RawOpportunity/RawCall/RawTask` use `IgnoreQueryFilters()` to read past the
  soft-delete filter and prove what was actually persisted.
- One shared `MemoryCache` feeds every `MoneyConverter`, mirroring how the rate table is cached per
  consumer in the API. `Keys()` builds the real `ApiKeyAuthenticator` over that same cache, so a
  revocation inside a test behaves exactly as it does per request scope.
- `SeedKeyAsync(ownerId, raw, expiresAtUtc, revokedAtUtc)` inserts a key whose raw value the test chose —
  the only way to reach states the service will not hand out (already expired, ownerless, short).

## 3. What each suite asserts

| Class | Tests | Behaviours |
|---|---:|---|
| `LeadConversionTests` | 14 | An individual lead becomes one contact rather than a duplicate person; a corporate lead keeps company and person apart; an existing `accountId` is reused and keeps its own status; the same company name is matched instead of creating a second customer; a second relationship for the same pair is not added again; the opportunity inherits the lead value and links back to it; `createOpportunity: false` leaves the pipeline empty; notes, calls and tasks are re-owned by the new customer; the lead is closed and carries every new id; converting twice is refused and changes nothing; the timeline records the conversion and the new deal; a never-touched lead still converts cleanly; without `leads.convert` nothing is written; a lead outside the caller's scope reads as missing (`NotFoundException`) when converting |
| `OpportunityLifecycleTests` | 16 | State machine: a new deal starts open with the stage probability; moving forward adopts the target stage probability; `keepProbability` leaves the estimate alone; a won deal locks at 100 % and stamps the close date; winning needs `deals.close` and a representative does not have it while a sales manager may close; a lost deal requires a reason, zeroes the probability and keeps the reason; reopening a closed deal clears the outcome; weighted pipeline = value × probability; a deal in another currency converts to the default rial; a closed deal refuses a next step; an open deal records the next action and its date; every stage change lands in the timeline; deleting is a soft delete and the board hides it; a deal beyond the caller's scope reads as missing |
| `PermissionScopeTests` | 16 | The seeded roles have the documented default grants; each role maps to the expected `DataScope`; a representative only lists their own leads; a manager sees the team but not another team; an administrator sees everything; editing another representative's lead **reads as missing** (404 rule) ; a representative cannot delete a lead; assigning needs `leads.assign` (also when creating for another user); an explicit permission override beats the role default and a revoked grant hides records the role would otherwise see; notes follow the same scope rule; soft-deleted rows stay in the table and leave every query; every write leaves an audit trail; a representative may list the team but not change it; only an administrator reads the audit log |
| `CallFollowUpTests` | 13 | Scheduling a call plans it and creates the reminder; the reminder lead time is clamped to a day; completing stores outcome and duration; completing with a follow-up chains a second call; a follow-up earlier than the call is rejected; the follow-up can be a task instead of a call; a completed call cannot be edited; cancelling dismisses its reminder; a missed call is marked and stays visible for follow-up; a cancelled call cannot be completed; completing without a write permission is refused; tasks are completed once and their reminders are dismissed; an overdue task is flagged from its due date |
| `RelationshipTests` | 11 | A person is linked to a company with a job title; the decision maker and the day-to-day contact are two different people; one person can hold several roles in the same company; the same person + role in one company is rejected; making somebody the primary contact demotes the previous one; a blank job title is refused; an ended relationship keeps its dates and can be marked inactive; a relationship used in a buying committee cannot be deleted; deleting hides the row without losing it; moving a relationship to another company is refused; a representative cannot link a company outside their scope |
| `TelefonchyWebhookTests` | 25 | A CDR webhook creates the call row, matches the contact by normalised number, picks the CRM owner and writes one auto-logged call whose minutes round up; a Jalali `created_at` lands on the right instant and the answer time is the ring plus the queue wait while the CDR's own end time wins over arithmetic; a redelivered CDR is reported as a duplicate and changes no row; a `NO ANSWER` status is not counted as answered; an unmatched call keeps an owner but stays out of the CRM timeline; an extension mapping wins over the configured default owner; a masked `09*****5674` caller is stored and never matched; ringing + hangup for one `cuid` fill a single call row and two event rows; a CDR outranks and upgrades the row a ring event started; a payload that matches no route is archived as ignored with its body kept; a body that does not fit its declared route is marked failed and raises `settings.lastError`; a call nobody maps to falls back to the seeded administrator; IVR digits keep their leading zero (`"03"`) and link to the call; empty IVR digits fail instead of meaning "no input"; a pulled row and a later CDR for the same call share one row, and a second sync pass updates rather than duplicates; a directory refresh rewrites the line credit but never drops the extension-to-user mapping Orbit created; a call pulled **before** the number was filed stays unmatched and a later pass backfills it onto the card with no new rows fetched and never a second time; a call matched to a person only reaches the customer once that contact is linked to the company, and the timeline activity is re-owned with it; turning `AutoLogCalls` off is honoured by that reconciliation pass too (`Backfilled == 0`, no call row); a sync pass asks the provider to analyse an answered call that crosses the auto-analysis threshold and never asks for the same row twice while a short call stays unanalysed; with `AutoAnalysis` off the provider is asked for nothing; a finished report is written once into the call notes and once as a note on the customer with its activity row, and a rewritten summary replaces the section instead of stacking copies; the call DTO carries the analysis to its owner through both `GetAsync` and `ListAsync`; the provider's server-clock objects (`jalali`/`gregorian`) flatten to printable text with no brace reaching the card; a provider value is read as its scalar (`full`, then a plain string/number/bool) while a digit list stays raw JSON so IVR menu codes still compare |
| `ApiKeyAuthTests` | 13 | A key signs in as the user who created it, with the identical claim set an access token carries and the key id alongside it; per-user permission overrides follow the key and a representative's key gets no administrator grant and keeps `DataScope.Own`; only the SHA-256 fingerprint and a 12-character prefix are stored, never the secret; the list reads safely; revoking works on the very next request while the resolver cache is still warm; an expired or revoked key is refused and an open one is not; a key whose owner was deactivated is refused; empty, short, uppercase, JWT-shaped and never-issued values answer with no identity rather than an error; both transports (`X-Orbit-Key` and `Bearer orbit_…`) are read and a session JWT is left to its own scheme; making, listing or revoking a key needs `settings.manage`; the name is required and the lifetime is clamped to 1–3650 days; revoking twice is harmless and an unknown id is 404; the usage stamp moves on first use and not again inside its minute |
| `WebhookOutboxTests` | 16 | Collecting happens inside the save: a new lead queues `lead.created` only for endpoints that asked for it, and nothing outside the allow-list is queued; qualifying a lead queues `lead.qualified` once; a stage move and a win are two events and the move names where it came from; a lost deal queues `deal.lost` with the reason; completing a call and completing a task each queue their own event; a soft delete queues nothing; a save with no listening endpoint makes no rows; **a rolled-back write queues no event**; disabling an endpoint stops new events without touching the history; the envelope carries the documented fields in camelCase; one event shared by two endpoints keeps a single dedup key but two delivery rows; two different records produce two dedup keys; a plain-http or loopback URL is refused while the CRM write itself survives; unknown event names are dropped and an empty subscription is refused; the list never carries the secret but create and rotate do |
| `WebhookDeliveryTests` | 15 | A delivery is posted exactly as it was queued (byte-for-byte body); the signature is HMAC-SHA256 over the exact bytes sent; one pass drains at most 25 rows and the rest wait for the next tick; a refused delivery waits the documented backoff between attempts; the fifth failure dead-letters the row and it is never picked up again; a row is left alone until its `NextAttemptAtUtc`; a receiver that never answering keeps its own error line rather than a generic one; a deleted endpoint dead-letters its queued rows without sending; an endpoint switched off after queueing is refused without a send; an event removed from the subscription refuses the queued row; an illegal URL is refused before the socket opens; nothing is sent while `Orbit:Integrations:Webhooks:Enabled` is off; «تست ارسال» pings an endpoint and reports the live answer; a resend replays the stored body byte for byte; the delivery log reads newest-first and is limited |
| `SystemEventLogTests` | 10 | The OS event record (§3a of the plan) fires for a change even when nothing is subscribed; a subscribed endpoint is named in the record together with the delivery it became; every event of one save is recorded; a save that threw leaves no event behind; nothing is recorded while the log is off; an attempt is recorded with what the receiver answered; a refused delivery is recorded as `refused`; the file sink holds one JSON object per line and prunes days past `RetainDays`; a broken sink never reaches the caller; the whole façade is inert when the switch says off |
| `FxRateSyncTests` | 10 | A refresh rebases every currency the feed prices through the feed base; a `|Δ| >= 15 %` move comes back as a warning; a second refresh with the same numbers changes nothing; a small move updates without the warning (drift is measured against the live table, so the workspace is put on the standard feed first); a down feed changes nothing and says so out loud; a currency the feed lacks is reported in `Unpriced` and keeps its old number rather than being guessed; an unknown source id/URL is refused; the money context names the feed that actually wrote the numbers; a representative cannot move the rate table (`settings.manage`); a refresh invalidates the cached rate table `MoneyConverter` reads |
| `MigrationLockTests` | 1 | `AddOrbitData` resolves the MariaDB-safe `IHistoryRepository`, so a startup migration cannot crash on the provider's infinite `GET_LOCK` |

`CrmHarness.cs` holds no tests.

## 4. Coverage gaps to know about

- `tests/Orbit.Tests/Orbit.Tests.csproj` references `Orbit.Domain`, `Orbit.Application` and
  `Orbit.Infrastructure` **only**. There is no `WebApplicationFactory`, no `Microsoft.AspNetCore.Mvc.Testing`
  package and no HTTP-level test in the repo, so controllers, `[RequirePermission]` policies, the JWT
  bearer pipeline, `ApiErrorFilter`, DTO/query-string binding and Swagger are **not** covered
  automatically — only the service layer behind them is. `Program.cs` does expose
  `public partial class Program;` for integration tests, but nothing currently consumes it.
- The UI (`Orbit.Ui`, `Orbit.Web`, `Orbit.Maui`) and `Orbit.ApiClient` (token refresh, replay) have no
  automated tests at all. The responsive checklist below is the only verification for that layer.
- No CI workflow exists in the repository, so the suite is run by hand.
- For Telefonchy, the ingestor and the pull mapping are covered against real MySQL, but the gateway is a
  stub in those tests: no test speaks HTTP to `panel.telefonchy.com`, so the envelope handling, the
  60 req/min limit and the recording download are exercised only by hand. `TelefonchyHooksController`
  (constant-time secret compare, 404 while disabled, the 413 body cap, the 204 on the IVR route) sits
  behind the same "no HTTP-level tests" gap as every other controller.
- Same gap for the two web-host pieces added with API keys: `ApiKeyHandler` (the scheme that reads the
  header) and `OrbitRateLimiting` (the 429 partition) live in `Orbit.Api` and cannot be constructed
  without `Microsoft.AspNetCore.App`. Their decision-making half — `ApiKeyAuthenticator` and
  `ApiKeyService` — is covered by `ApiKeyAuthTests`; the wiring half runs out of process against a live API:

```bash
dotnet build src/Orbit.Api -c Debug -o builds/.scratch/apibin    # a second instance, never the dev host
(cd builds/.scratch/apibin && ASPNETCORE_ENVIRONMENT=Development \
  Orbit__Integrations__Telefonchy__AutoSync=false dotnet Orbit.Api.dll --urls http://127.0.0.1:5099)
ORBIT_PROOF_PORT=5099 node builds/apikey-http-proof.mjs           # 15 checks, one PASS/FAIL line each
```

It logs in, creates a key, reads `/api/leads` through `X-Orbit-Key` and through `Bearer orbit_…`, checks that the
list never returns the secret, that the usage stamp moved, that revoking takes effect on the very next request,
that a garbage value and a JWT-in-the-key-header both answer 401, and that 140 rapid requests on one key exhaust
its 120-request window. Last run: **15/15 PASS** (2026-12-08), throttled at request #121 with `Retry-After: 60`.
That run is also what found two wiring defects, invisible to `dotnet test`: `HttpCurrentUser` used to capture
`HttpContext.User` in its constructor, so a key-authenticated request saw an empty principal and every scoped
read died inside a LINQ parameter expression; and `UseRateLimiter()` must run **after** `UseAuthorization()`,
because on a multi-scheme policy the key identity is only published there. Re-run the script if either moves.

- The same scratch-instance pattern proves the two things `dotnet test` cannot see in Phase 4 and §3a — a **live feed**
  and a **real OS event record**. Run on 2026-12-08 at 12:08-12:10 UTC against the dev database, from
  `dotnet publish src/Orbit.Api -c Release -o builds/.scratch/apibin` started with `ASPNETCORE_ENVIRONMENT=Development`
  on `http://localhost:5099`:
  `POST /api/settings/money/refresh` answered **200 in 0.74 s** with `source: "open.er-api.com (USD)"`,
  `unpriced: []` and five changes (USD 1,150,000 → 1,855,090.79, i.e. +61.31 %, plus EUR/AED/GBP/CNY between
  +61.38 % and +73.58 %) and the Persian loud-delta `warning`, which also proves the `CurrencyRate` migration landed
  (its `Source`/`SourceNote` columns appear in the EF SQL of the same run). `GET /api/settings/money` then returned
  `ratesUpdatedAtUtc` + `ratesSource`. The six seeded placeholder rates were written back afterwards through
  `POST /api/settings/currencies`, which is also how the manual path was observed: the stamp became `ratesSource:
  «دستی»` with `rateSource: «دستی»` per currency. **The dev host on 5080 still answers 404 for
  `/api/settings/money/refresh`** — it is the pre-Phase-4 process, so the button only works after
  [DEPLOYMENT.md](file:///D:/Projects/.NET/Orbit/docs/DEPLOYMENT.md)'s restart.
- And a `POST /api/leads` with **no webhook endpoint registered** produced exactly one line in
  `builds/.scratch/apibin/logs/orbit-events-2026-12-08.jsonl` (`kind: queued`, `operation: lead.created`,
  `receiver.url: "none"`, full `payload` + `actor` + `host`), while the Windows sink threw the documented
  `SecurityException` and was skipped — see the measured paragraph in `docs/API.md §OS event record`. Deletes and
  currency writes emitted nothing, which is the allow-list boundary working, not a lost record.

## 5. Manual responsive RTL checklist

### The real breakpoints

`src/Orbit.Ui/wwwroot/css/orbit-ui.css` contains four media blocks, three distinct widths (the phone
width is written twice: layout first, tables after). Measured against the CSS, not the design mock-ups
(`design/text.txt` states the design intent as desktop 1440 / tablet 834 / mobile 390):

| Media query | Mode | What the CSS actually does |
|---|---|---|
| `@media (max-width: 1180px)` | tablet | App grid switches to the compact rail (`--sidebar-w-compact: 76px`, base is 216px); nav items centre and hide `.label`, `.count`, group labels and the brand name; `.grid-kpi` → 2 columns; `.grid-sidebar` → 1 column |
| `@media (max-width: 833px)` (layout block) | phone | Side nav hidden; single-column app grid; page padding `--sp-4` with `padding-bottom: calc(var(--bottomnav-h) + var(--sp-6))` so content clears the bar; `.hide-mobile` / `.desktop-only` forced off, `.show-mobile` on; KPI and `.grid-2`/`.grid-3` → 1 column; filter bar fields and actions go full width and the selects flex; `.table-wrap` overflow removed; **`.orbit-bottomnav` becomes a fixed 4-column bar** (`--bottomnav-h: 64px`, `padding-bottom: env(safe-area-inset-bottom)`, z-index 60) with icon + 10 px label and `min-height: var(--tap)` = 44 px; modals turn into bottom sheets (`align-items: flex-end`, full width, `max-height: 92vh`, radius on the top corners only); Kanban columns get `flex-basis: 82vw` so one column per screen with horizontal swipe; toasts move above the bottom bar; buttons, inputs, selects and nav items all get the 44 px minimum |
| `@media (max-width: 833px)` (table block) | phone | `.table--cards` (emitted by `Components/DataGrid.razor`) stops being a table: `thead` hidden, `table/tbody/tr/td` become blocks; each `tr` is a bordered card; every `td` is a `label ⇄ value` row using `td::before { content: attr(data-label) }`, i.e. the column title becomes the Persian label on the right; an unlabelled `td` is the card title (full width, first) and `td[data-primary]` renders as the bold card heading with its label suppressed |
| `@media (min-width: 1680px)` | wide desktop | `--sidebar-w: 240px`, page padding `--sp-8`, `.grid-kpi` → 6 columns |
| `@media (prefers-reduced-motion: reduce)` | any | All animation and transition durations forced to 0.01 ms |

### Pass to run

Set RTL-aware viewport sizes with DevTools device emulation, and once on a real Android device (the
MAUI app renders the same `Orbit.Ui` pages through `BlazorWebView`).

- [ ] **Mirror check at every size**: `html dir="rtl"` — icons, chevrons, sort marks (▲/▼), the
      timeline rail, the funnel, badges, `padding-inline`/`margin-inline` spacing and the Kanban column
      order all read right-to-left; nothing is mirrored *inside* the Persian digits.
- [ ] **Digits and dates everywhere**: Persian numerals, thousands separators and Jalali dates from
      `OrbitFormat`; currency amounts keep the right symbol (`MoneyText`, `JalaliDateField`).
- [ ] **≥1680 px**: 6-up KPI row, 240 px labelled side nav, tables with all columns, no clipped
      `<select>` text.
- [ ] **~1180–1679 px**: full labelled rail at 216 px, tables intact, KPI 3–4 up.
- [ ] **834–1180 px**: icon rail only (no labels or counters), KPI 2 up, sidebar blocks stacked, tables
      still horizontal with the sort header clickable.
- [ ] **≤833 px, navigation**: side nav gone; the bottom bar shows the four permission-filtered items
      from `OrbitNav.Bottom` (`IsVisible` drops any the signed-in role lacks, so a representative and an
      administrator may see different counts); the active item is highlighted; nothing hides behind it
      thanks to the extra page bottom padding; `safe-area-inset-bottom` respected on a notched phone.
- [ ] **≤833 px, lists**: leads / customers / contacts / deals / calls / tasks tables render as stacked
      cards with the Persian column titles as inline labels, the primary cell as the card heading, and
      the pager (`.pager` wraps) still reachable.
- [ ] **≤833 px, filters**: filter bar fields full width, selects flex without truncation, tab counters
      visible, `q` search still submits.
- [ ] **≤833 px, Kanban**: one stage column per screen at 82 vw, horizontal scroll keeps the drag
      targets reachable; deal cards show value, currency symbol and stage colour.
- [ ] **≤833 px, dialogs**: modals rise as bottom sheets with top-only radius, keyboard does not cover
      the submit button, `Escape` still closes via the `orbitUi.openDialog` stack, background scroll is
      locked.
- [ ] **≤833 px, detail pages** (`LeadDetail`, `CustomerDetail`, `ContactDetail`, `DealDetail`): timeline
      markers align, buying-committee rows and attachments (upload + download) work, and the
      `<input type="file">` path still hits the 20 MB/allow-list rules.
- [ ] **Touch targets**: every button, input, select and nav item is ≥44 px (`--tap`) at ≤833 px.
- [ ] **Font loading**: Vazirmatn `woff2` arrives from `/_content/Orbit.Ui/fonts/…` (preloaded), no
      fallback Latin face shows through the Persian body text; Ctrl/Cmd+K opens the palette and Alt+1…9
      switch sections where the desktop layout has them.
- [ ] **Motion**: enabling "reduce motion" in the OS removes transitions (chart growth, card hovers).
- [ ] **Login screen on a phone**: `.auth` fills `100dvh`, the form is reachable without horizontal
      scroll, and a failed sign-in shows the Persian error text in full.
- [ ] **Roles**: repeat the ≤833 px pass as `admin` and as `jamie.rivera` — out-of-scope records must
      simply be absent (the API answers 404), not shown and then refused.
