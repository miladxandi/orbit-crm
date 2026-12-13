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

Current size: **249 test cases, all in `Orbit.Tests.dll`** — `dotnet test --list-tests` counts, per class:
ApiClientError 3, ApiKeyAuth 13, CallFollowUp 13, **DemoMode 15, DemoSwitch 35**, EndpointSwitch 2,
FunnelReport 3, FxRateSync 10, LeadConversion 16, Messaging 14, MigrationLock 1, OpportunityConversion 8,
OpportunityLifecycle 16, PermissionScope 16, Relationship 18, SystemEventLog 10, TelefonchyWebhook 25,
WebhookDelivery 15, WebhookOutbox 16. The two demo classes carry `[Theory]` rows, so a class's run count is
higher than its `[Fact]`/`[Theory]` attribute count; every other class is still plain facts.
The latest recorded **full** run is `Total tests: 249, Passed: 249, Failed: 0`, `22 m 1 s`
(measured 2026-12-13, after the funnel card joined the dashboard and the client-side error sentence got its
own tests).
The API-key wiring is proven out of process (§4) — last run `15/15 PASS`. The wall time is dominated by one
MySQL schema create/seed/drop per test, so keep the server local.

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

The same surface is checked a third time, from the demo side, by `builds/demo-http-proof.mjs` (§4): it counts the
tools again and calls a write tool by name.

> **Why the tool count is worth a line here.** `McpServerBuilderExtensions` has two `WithTools` overloads that a
> `Type[]` argument fits: `WithTools(IEnumerable<Type>, JsonSerializerOptions)`, and `WithTools<TToolType>(TToolType
> instance, JsonSerializerOptions)`, which reads `[McpServerTool]` methods off the *object it was handed*. An array
> literal has no natural type, so it can only bind to the first; a variable typed `Type[]` is an exact match for the
> second and wins the tie. The server still starts, still answers `initialize`, and simply has no tools handler —
> `tools/list` replies `-32601` and nothing is logged as an error. That happened for real when the inline literal
> moved into a field. The call site now casts to `IEnumerable<Type>` and says why, and
> `Registering_the_mcp_server_actually_hands_it_the_tools` (`DemoSwitchTests`) asks the container what it was
> handed: the `McpServerTool` registrations have to equal `OrbitMcpSetup.ToolNames`, which is 69 names taken from
> the tool annotations. Remove the cast and that one test goes red before any script has to.

## 2. What the harness does per test

`CrmHarness : IAsyncLifetime` — one private schema per test, never shared:

1. Schema name `orbit_crm_test_<pid>_<n>` — a static counter plus the process id, so two runs alive at the same
   moment (a full suite and a focused one, or a host that never finished dying) never hold the same database.
2. `new DbContextOptionsBuilder<OrbitDbContext>().UseMySQL(…, mysql => mysql.EnableRetryOnFailure(3))` plus the
   real `AuditSaveChangesInterceptor`. The retry is not decoration: it installs the same
   `MySQLRetryingExecutionStrategy` the deployment runs on, and that strategy refuses a transaction nobody handed
   to it — so a service which opens its own fails here rather than only in production. `InitializeAsync` throws
   when the strategy is absent, because a harness that silently stopped matching the server is how this bug
   reached a user's screen in the first place.
3. `EnsureDeletedAsync()` then `await context.Database.EnsureCreatedAsync()` — the schema comes from the **EF
   model**, not from `Data/Migrations`, and the drop first means a run cannot inherit a half-populated schema
   left behind by an interrupted one. (Consequence: a model change with no new migration still tests green;
   `docs/DEPLOYMENT.md` §3 covers that risk.)
4. `new DbSeeder(context).RunAsync(seedDemo: false, …)` — the production baseline only: workspace
   settings, 6 currencies, 8 pipeline stages, 8 lead sources, 6 logins. No demo rows. A harness built as
   `new CrmHarness(demoData: true)` gets the fictional showroom dataset on top, which is the only way a test
   can see the rows a demo ships with; `DemoDb(demo)` then hands out a second context over the **same**
   schema with `DemoWriteGuardInterceptor` attached ahead of the audit interceptor, in the order
   `OrbitServices` registers them, and disposes it before the schema is dropped.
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
- `Messaging(user, sms, email, publicBaseUrl)` builds the real `MessagingService` over the shared context
  together with the dispatch worker, the status poll and the webhook ingestor, wired to two fakes:
  `FakeSms` records every pack it was handed (text, mobiles, send time) and lets a test report a delivery
  state for one mobile, `FakeEmail` records each send and answers the signature check with a switch.
  The network is therefore absent on purpose — what is under test is the row, the state and the card entry
  Orbit produced, not whether a handset rang.
- `RawMessage(id)` / `RawMessageEvents(id)` read the persisted message and its whole delivery log.

## 3. What each suite asserts

| Class | Tests | Behaviours |
|---|---:|---|
| `LeadConversionTests` | 16 | An individual lead becomes one contact rather than a duplicate person; a corporate lead keeps company and person apart; an existing `accountId` is reused and keeps its own status; the same company name is matched instead of creating a second customer; a second relationship for the same pair is not added again; the opportunity inherits the lead value and links back to it; `createOpportunity: false` leaves the pipeline empty; notes, calls and tasks are re-owned by the new customer; the lead is closed and carries every new id; converting twice is refused and changes nothing; the timeline records the conversion and the new deal; a never-touched lead still converts cleanly; without `leads.convert` nothing is written; a lead outside the caller's scope reads as missing (`NotFoundException`) when converting; `createCustomer: false` builds no customer at all and moves the lead's notes, calls and tasks onto the new deal instead; both switches off is refused and writes nothing |
| `OpportunityConversionTests` | 8 | A deal with no customer gets one built from its lead, with the person, the primary link and a committee seat; the history sitting on the deal **and** on its lead both land on the new customer without being counted twice; an `accountId` links the existing customer instead of creating a second one and keeps its own status; the buying committee is attached to the new customer and every seat points at the company link it came from; a deal that already has a customer is refused and writes no conversion row; the timeline records the conversion on the customer and the deal; without `deals.edit` nothing is written; a deal outside the caller's scope reads as missing |
| `OpportunityLifecycleTests` | 16 | State machine: a new deal starts open with the stage probability; moving forward adopts the target stage probability; `keepProbability` leaves the estimate alone; a won deal locks at 100 % and stamps the close date; winning needs `deals.close` and a representative does not have it while a sales manager may close; a lost deal requires a reason, zeroes the probability and keeps the reason; reopening a closed deal clears the outcome; weighted pipeline = value × probability; a deal in another currency converts to the default rial; a closed deal refuses a next step; an open deal records the next action and its date; every stage change lands in the timeline; deleting is a soft delete and the board hides it; a deal beyond the caller's scope reads as missing |
| `FunnelReportTests` | 3 | The funnel the home page now shows: a lead that reaches the win is counted in every stage it passed, with the five Persian stage labels in order and no stage wider than the one before it; a lead backdated two years leaves the month window and comes back only when the query carries explicit bounds (the shape the dashboard tabs send); and a caller without `reports.view` is refused, so the card cannot leak team numbers onto a representative's dashboard |
| `PermissionScopeTests` | 16 | The seeded roles have the documented default grants; each role maps to the expected `DataScope`; a representative only lists their own leads; a manager sees the team but not another team; an administrator sees everything; editing another representative's lead **reads as missing** (404 rule) ; a representative cannot delete a lead; assigning needs `leads.assign` (also when creating for another user); an explicit permission override beats the role default and a revoked grant hides records the role would otherwise see; notes follow the same scope rule; soft-deleted rows stay in the table and leave every query; every write leaves an audit trail; a representative may list the team but not change it; only an administrator reads the audit log |
| `CallFollowUpTests` | 13 | Scheduling a call plans it and creates the reminder; the reminder lead time is clamped to a day; completing stores outcome and duration; completing with a follow-up chains a second call; a follow-up earlier than the call is rejected; the follow-up can be a task instead of a call; a completed call cannot be edited; cancelling dismisses its reminder; a missed call is marked and stays visible for follow-up; a cancelled call cannot be completed; completing without a write permission is refused; tasks are completed once and their reminders are dismissed; an overdue task is flagged from its due date |
| `RelationshipTests` | 18 | A person is linked to a company with a job title; the decision maker and the day-to-day contact are two different people; one person can hold several roles in the same company; the same person + role in one company is rejected; making somebody the primary contact demotes the previous one; a blank job title is refused; an ended relationship keeps its dates and can be marked inactive; a relationship used in a buying committee cannot be deleted; deleting hides the row without losing it; moving a relationship to another company is refused; a representative cannot link a company outside their scope |
| `TelefonchyWebhookTests` | 25 | A CDR webhook creates the call row, matches the contact by normalised number, picks the CRM owner and writes one auto-logged call whose minutes round up; a Jalali `created_at` lands on the right instant and the answer time is the ring plus the queue wait while the CDR's own end time wins over arithmetic; a redelivered CDR is reported as a duplicate and changes no row; a `NO ANSWER` status is not counted as answered; an unmatched call keeps an owner but stays out of the CRM timeline; an extension mapping wins over the configured default owner; a masked `09*****5674` caller is stored and never matched; ringing + hangup for one `cuid` fill a single call row and two event rows; a CDR outranks and upgrades the row a ring event started; a payload that matches no route is archived as ignored with its body kept; a body that does not fit its declared route is marked failed and raises `settings.lastError`; a call nobody maps to falls back to the seeded administrator; IVR digits keep their leading zero (`"03"`) and link to the call; empty IVR digits fail instead of meaning "no input"; a pulled row and a later CDR for the same call share one row, and a second sync pass updates rather than duplicates; a directory refresh rewrites the line credit but never drops the extension-to-user mapping Orbit created; a call pulled **before** the number was filed stays unmatched and a later pass backfills it onto the card with no new rows fetched and never a second time; a call matched to a person only reaches the customer once that contact is linked to the company, and the timeline activity is re-owned with it; turning `AutoLogCalls` off is honoured by that reconciliation pass too (`Backfilled == 0`, no call row); a sync pass asks the provider to analyse an answered call that crosses the auto-analysis threshold and never asks for the same row twice while a short call stays unanalysed; with `AutoAnalysis` off the provider is asked for nothing; a finished report is written once into the call notes and once as a note on the customer with its activity row, and a rewritten summary replaces the section instead of stacking copies; the call DTO carries the analysis to its owner through both `GetAsync` and `ListAsync`; the provider's server-clock objects (`jalali`/`gregorian`) flatten to printable text with no brace reaching the card; a provider value is read as its scalar (`full`, then a plain string/number/bool) while a digit list stays raw JSON so IVR menu codes still compare |
| `ApiKeyAuthTests` | 13 | A key signs in as the user who created it, with the identical claim set an access token carries and the key id alongside it; per-user permission overrides follow the key and a representative's key gets no administrator grant and keeps `DataScope.Own`; only the SHA-256 fingerprint and a 12-character prefix are stored, never the secret; the list reads safely; revoking works on the very next request while the resolver cache is still warm; an expired or revoked key is refused and an open one is not; a key whose owner was deactivated is refused; empty, short, uppercase, JWT-shaped and never-issued values answer with no identity rather than an error; both transports (`X-Orbit-Key` and `Bearer orbit_…`) are read and a session JWT is left to its own scheme; making, listing or revoking a key needs `settings.manage`; the name is required and the lifetime is clamped to 1–3650 days; revoking twice is harmless and an unknown id is 404; the usage stamp moves on first use and not again inside its minute |
| `WebhookOutboxTests` | 16 | Collecting happens inside the save: a new lead queues `lead.created` only for endpoints that asked for it, and nothing outside the allow-list is queued; qualifying a lead queues `lead.qualified` once; a stage move and a win are two events and the move names where it came from; a lost deal queues `deal.lost` with the reason; completing a call and completing a task each queue their own event; a soft delete queues nothing; a save with no listening endpoint makes no rows; **a rolled-back write queues no event**; disabling an endpoint stops new events without touching the history; the envelope carries the documented fields in camelCase; one event shared by two endpoints keeps a single dedup key but two delivery rows; two different records produce two dedup keys; a plain-http or loopback URL is refused while the CRM write itself survives; unknown event names are dropped and an empty subscription is refused; the list never carries the secret but create and rotate do |
| `WebhookDeliveryTests` | 15 | A delivery is posted exactly as it was queued (byte-for-byte body); the signature is HMAC-SHA256 over the exact bytes sent; one pass drains at most 25 rows and the rest wait for the next tick; a refused delivery waits the documented backoff between attempts; the fifth failure dead-letters the row and it is never picked up again; a row is left alone until its `NextAttemptAtUtc`; a receiver that never answering keeps its own error line rather than a generic one; a deleted endpoint dead-letters its queued rows without sending; an endpoint switched off after queueing is refused without a send; an event removed from the subscription refuses the queued row; an illegal URL is refused before the socket opens; nothing is sent while `Orbit:Integrations:Webhooks:Enabled` is off; «تست ارسال» pings an endpoint and reports the live answer; a resend replays the stored body byte for byte; the delivery log reads newest-first and is limited |
| `SystemEventLogTests` | 10 | The OS event record (§3a of the plan) fires for a change even when nothing is subscribed; a subscribed endpoint is named in the record together with the delivery it became; every event of one save is recorded; a save that threw leaves no event behind; nothing is recorded while the log is off; an attempt is recorded with what the receiver answered; a refused delivery is recorded as `refused`; the file sink holds one JSON object per line and prunes days past `RetainDays`; a broken sink never reaches the caller; the whole façade is inert when the switch says off |
| `FxRateSyncTests` | 10 | A refresh rebases every currency the feed prices through the feed base; a `|Δ| >= 15 %` move comes back as a warning; a second refresh with the same numbers changes nothing; a small move updates without the warning (drift is measured against the live table, so the workspace is put on the standard feed first); a down feed changes nothing and says so out loud; a currency the feed lacks is reported in `Unpriced` and keeps its old number rather than being guessed; an unknown source id/URL is refused; the money context names the feed that actually wrote the numbers; a representative cannot move the rate table (`settings.manage`); a refresh invalidates the cached rate table `MoneyConverter` reads |
| `MessagingTests` | 14 | The blank lines between paragraphs reach sms.ir exactly as the operator typed them and the stored body is that same text; one SMS appears on every card of the person it reached with **one** timeline entry; an operator report arrives through the poll and **rewrites that entry** rather than adding another, carrying the cost it named; a campaign gives every addressed recipient its own row and names the addressless in `rejected` instead of dropping them; a repeated number inside one campaign is billed once and the duplicate is named back to the operator; an email carries the HTML typed next to the plain text; a `<script>` in the HTML field never reaches the mailbox; an email moves only on a **signed** webhook — a replay is a duplicate and a forged signature changes nothing, not even a note; a scheduled SMS is withdrawn from the operator queue and the credit return is logged; both keys are write-only and saving one channel leaves the other configured; a representative may read history while sending is refused (`ForbiddenException` naming `messages.send`); nothing is sent and no row exists while no channel is configured; the webhook address a deployment gets is built from its own public host, falling back to `Orbit:Integrations:PublicBaseUrl` when the settings row has none; a host-less deployment **saves** its keys and reports the missing public address in `lastError` instead of failing, and no webhook is deleted on the way |
| `DemoSwitchTests` | 34 | The switch with no database in the way: nine spellings (`on`, `ON`, `" on "`, `1`, `true`, `yes`, `y`, `da`, `بله`) make a process a showroom and eight more (nothing, empty, `off`, `0`, `false`, `one`, the typo `ture`, `true1`) leave a normal deployment rather than crashing on startup; `Orbit:Demo:Enabled` is the twin of `IS_DEMO`; a system-write scope closes back to refused and nesting is not a ratchet; disposing one scope twice does not unlock the layer below; a non-demo writes even inside a scope; the Persian sentence, the banner label and `demo_readonly` are the exact ones the clients and the docs match on; `POST`/`PUT`/`PATCH`/`DELETE` are answered **before the controller is reached**, with 400 and the banner label as the title; a save refused by the other guard carries the **same** tag as a verb refused by this one; `GET`/`HEAD`/`OPTIONS` still pass so forms, dialogs and exports keep working; sign-in is the command a demo lets through; with the switch off no verb is refused at all; and the MCP guard refuses every write tool by name while leaving the readable ones alone |
| `DemoModeTests` | 15 | The showroom against real MySQL, seeded with the demo dataset: a new record is refused with the Persian sentence and nothing lands in the table; an update and a delete are refused alike (a soft delete arrives as `Modified`, so the guard has to see that); a refused change leaves no audit row and no outbox row behind; the whole dataset stays readable behind the switch — users, accounts, contacts, leads, deals, calls, tasks, messages, rates and the won/lost funnel; signing in is the one write a demo persists; the role on the login screen decides the seat (`administrator`, `manager`, anything else a representative) and typing a real name takes that account instead; the info endpoint tells the login screen so it can drop the password field; a demo login leaves no audit row, because a demo has no trail to fill; the operator's own seed write gets through and the guard closes after it; the seeder re-runs behind the switch on a database it already filled and changes nothing; and the same database with the switch off writes normally, stamps an audit row, and refuses a wrong password |
| `ApiClientErrorTests` | 3 | Also needs no database. A server that never answers arrives as the one Persian sentence the login form shows, with the host and the socket detail kept out of it and the request URI still attached for the log; a body nobody can read (`<html>` from a proxy) stays a sentence and carries the status exactly once; a call somebody cancelled is still an `OperationCanceledException` rather than a failure re-worded |
| `EndpointSwitchTests` | 2 | Neither needs MySQL or a harness. A request follows the server that was chosen **after** the process started rather than the address the pooled `HttpClient` was created with, and a base carrying a subpath keeps that subpath instead of having it overwritten by `api/`. This is what makes the login-card server switch on a phone and on Windows real rather than half-applied |
| `MigrationLockTests` | 1 | `AddOrbitData` resolves the MariaDB-safe `IHistoryRepository`, so a startup migration cannot crash on the provider's infinite `GET_LOCK` |

`CrmHarness.cs` holds no tests.

## 4. Coverage gaps to know about

- `tests/Orbit.Tests/Orbit.Tests.csproj` references `Orbit.Domain`, `Orbit.Application`,
  `Orbit.Infrastructure`, `Orbit.ApiClient` and `Orbit.Api` — the last one only so the two host-level guards can
  be held as objects: `DemoReadOnlyFilter`, `ApiErrorFilter` and `OrbitMcpSetup` (`WriteTools`, `ToolNames`).
  There is no `WebApplicationFactory`, no `Microsoft.AspNetCore.Mvc.Testing`
  package and no test that listens on a socket, so controllers, `[RequirePermission]` policies, the JWT
  bearer pipeline, DTO/query-string binding and Swagger are **not** covered
  automatically — only the service layer behind them is. `Program.cs` does expose
  `public partial class Program;` for integration tests, but nothing currently consumes it.
- Which also means the demo switch is proven in pieces, not as a pipeline: `DemoSwitchTests` builds a
  `ResourceExecutingContext` and an `ExceptionContext` by hand, so nothing asserts that `Program.cs` registered
  `DemoReadOnlyFilter` globally or that `[DemoWritesAllowed]` sits on the three auth actions and the message
  preview. That proof is a live server, and `builds/demo-http-proof.mjs` runs it end to end:

```bash
dotnet build src/Orbit.Api -c Debug -o builds/.scratch/apidemo
pwsh -File builds/.scratch/start-demo-api.ps1        # IS_DEMO=on, port 5097, database orbit_demo_proof
node builds/demo-http-proof.mjs                      # 24 checks, one PASS/FAIL line each
```

  The script signs in through each of the three guest seats — a named manager, an unrecognised name, and the
  seeded `admin` with a smaller seat picked, which is what proves a seat never outranks a real account. It then
  reads lists, a report, an audit trail and the opted-out message preview (all 200), and attempts eight writes: a
  lead create, `PUT`, a status change, a `DELETE`, a teammate, a workspace setting, an attachment upload and an
  MCP write tool. Every answer is compared against the same envelope — HTTP 400, `"code":"demo_readonly"`, the
  Persian notice as `detail`, `نسخه نمایشی` as `title` (the MCP door answering `demo_readonly:` inside `isError`
  instead). Afterwards it re-reads the lead total, the audit trail and the record it attacked, so a refusal that
  silently wrote something cannot pass.
  Last run: **24/24 PASS** (2026-12-12, `1.0.0`, 69 tools listed). The banner, the login notice and the role
  picker are UI and have no automated coverage at all (§5 is the pass for them), and
  `deploy/docker-compose.demo.yml` is `docker compose config`-verified only — see
  `docs/DEPLOYMENT.md` §6.1.
- The UI (`Orbit.Ui`, `Orbit.Web`, `Orbit.Maui`) has no automated tests at all, and `Orbit.ApiClient` has the two
  URL-resolution facts of `EndpointSwitchTests` and nothing else: token refresh, the replay-after-refresh path and
  `AuthEvents` are still exercised only by hand. The responsive checklist below is the only verification for that layer.
- No CI workflow exists in the repository, so the suite is run by hand.
- For Telefonchy, the ingestor and the pull mapping are covered against real MySQL, but the gateway is a
  stub in those tests: no test speaks HTTP to `panel.telefonchy.com`, so the envelope handling, the
  60 req/min limit and the recording download are exercised only by hand. `TelefonchyHooksController`
  (constant-time secret compare, 404 while disabled, the 413 body cap, the 204 on the IVR route) sits
  behind the same "no HTTP-level tests" gap as every other controller.
- Messaging follows the same split. `MessagingTests` replaces both **gateways**, so the sms.ir envelope (the
  `X-API-KEY` header, the `{status, message, data}` wrapper, a `status: 112` "pack already gone" answer), the
  Resend request bodies with their `Idempotency-Key`, and the Svix HMAC over a real `whsec_` secret are
  exercised only by hand. Everything the tests do cover is what Orbit decides *after* a provider answers: the
  state, the delivery log, the single card entry and the credit note. `MessagingHooksController` (anonymous
  route, streamed body instead of a bound model, the 128 KB cap) sits behind the same "no HTTP-level tests"
  gap as every other controller.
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

### Demo pass (`IS_DEMO=on`)

Same shell, one extra state. Against a scratch database (never the development one):

- [ ] **Login card**: the notice under the form («در نسخه دمو هیچ چیز تغییر نمی‌کند»), no password required,
      and the seat picker offering the three roles. A name that exists (`admin`, `negin`) opens **that**
      account regardless of the picked seat.
- [ ] **Banner**: `نسخه نمایشی` is visible on every screen and covers nothing — at 390 px it must not push the
      top bar or the bottom nav off screen.
- [ ] **Every door stays open**: a lead form, a deal dialog, the stage picker, a filter popup, the Kanban drag,
      an export and a report all open and behave normally. Nothing is hidden or disabled because this is a demo;
      the refusal belongs to the save, not to the screen.
- [ ] **Every save is refused**: create, edit, delete, convert, a message send, a settings change, uploading a
      file — each answers the Persian sentence where the error would have appeared, and reloading shows the
      record exactly as it was. A failure that leaves a half-written form or a stuck spinner is a bug even
      though the row never landed.
- [ ] **Nothing left the box**: no sms.ir or Resend call, no webhook delivery, no rate-feed hit — and no new
      audit row for the attempts, so **Settings → ثبت رویدادها** shows only the seeded story.
- [ ] **AI client**: `orbit_DEMOreadonly4f8b2c1a9e7d6053b2c1d4e7f0a3b6c9` against `/api/mcp` lists leads and
      refuses a write with a tool error whose text starts `demo_readonly:`.
- [ ] **Production did not get the variable**: a real deployment shows no banner, no notice, and saves —
      `docs/DEPLOYMENT.md` §7 item 2.
