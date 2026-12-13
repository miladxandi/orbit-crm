# Orbit CRM — API reference

Source of truth: `src/Orbit.Api/Controllers/*.cs`, `src/Orbit.Api/Filters/*`,
`src/Orbit.Infrastructure/Services/*.cs`, `src/Orbit.Application/Dtos/*.cs`.

- Base URL (development): `http://localhost:5080` (`src/Orbit.Api/Properties/launchSettings.json`,
  `https` profile adds `https://localhost:5081`).
- Serialisation: `JsonStringEnumConverter` is registered in `Program.cs`, so **enums travel as their
  member names** (`"status": "Qualified"`), and JSON bodies use camelCase property names.
- Liveness: `GET /health` → `{"status":"ok"}`, anonymous.
- OpenAPI UI: `/api-docs` (`SwaggerUI` `RoutePrefix` in `Program.cs`), document at
  `/swagger/v1/swagger.json`. The UI declares a `Bearer` security scheme.

## 1. Authentication

JWT access token plus a rotating refresh token. There is **no cookie**: the access token goes in the
`Authorization` header and the refresh token travels in the JSON body.

| Step | Endpoint | Body / header |
|---|---|---|
| Deployment | `GET /api/auth/info` | anonymous, no body — `{"demo":true,"demoNotice":"…"}` while `IS_DEMO=on`, `{"demo":false,"demoNotice":null}` otherwise (§1.2) |
| Sign in | `POST /api/auth/login` | `{"userNameOrEmail","password","client","demoRole"}` — `client` is a hint: `"web"` (default) keeps the full `Orbit:Auth:AccessTokenMinutes`, `"mobile"`, `"maui"` or `"app"` is capped at 60 minutes by `AuthService`; `demoRole` is read only in a demo (§1.2) |
| Rotate | `POST /api/auth/refresh` | `{"refreshToken"}` |
| Sign out | `POST /api/auth/logout` | `{"refreshToken"}`, requires a valid access token |
| Who am I | `GET /api/auth/me` | `Authorization: Bearer <token>` |
| Change password | `POST /api/auth/change-password` | `{"currentPassword","newPassword"}` — minimum 8 chars, must differ, revokes every live refresh token |

`POST /api/auth/login` and `/refresh` return `LoginResponseDto`:

```json
{
  "user": { "id": "...", "userName": "admin", "role": "Administrator", "scope": "All",
            "permissions": ["leads.view", "..."], "roleLabel": "مدیر سیستم", "timeZoneId": "Asia/Tehran", "language": "fa" },
  "accessToken": "<jwt>",
  "accessTokenExpiresAtUtc": "2026-12-06T12:00:00Z",
  "refreshToken": "<base64url, 64 random bytes>",
  "refreshTokenExpiresAtUtc": "2027-01-05T12:00:00Z"
}
```

Behaviour worth knowing (all in `AuthService`, `TokenService`):

- Sign-in accepts a user name **or** an email, case-insensitively; an unknown account is charged the
  same password-hash cost as a known one, and both answers are the same Persian message — accounts
  cannot be probed. A disabled account is only reported to somebody holding the real password.
- The access token carries `ClaimTypes.NameIdentifier`, name, role, `display_name`, `jti` and **one
  `perm` claim per permission code**, so authorization needs no database round trip. Signing is
  HMAC-SHA256 with the configured key; issuer, audience and lifetime are validated with 2 minutes of
  clock skew (`TokenService.ValidationParameters`, wired by `JwtBearerSetup`).
- Only the SHA-256 fingerprint of a refresh token is stored. Presenting an **already revoked** token
  revokes every live session of that user (family burn) and returns 401.
- The user row is re-read on every refresh, so a disabled account or a changed role stops working
  before the old access token expires.
- Client-side, `Orbit.ApiClient/Auth/AuthHandler` attaches `Authorization: Bearer`, refreshes once on
  401 (one refresh per token store, serialised by a semaphore) and replays the request.
- The Blazor Web host keeps the pair in `localStorage` under the key **`orbit.session`** as
  `{"a": <access>, "r": <refresh>}` (`src/Orbit.Ui/wwwroot/js/orbit-ui.js`, read by
  `orbitUi.tokens.read/write/clear`); the MAUI app stores it in the device keychain
  (`DeviceTokenStore`).

## 1.1 API key (`X-Orbit-Key`)

For a machine that must call the API without a desk session — a site sync, a script, an AI tool.
Issued in **Settings → کلیدهای API** (`settings.manage`), or over the API itself.

| Step | Endpoint | Notes |
|---|---|---|
| List | `GET /api/settings/api-keys` | safe to read: only the prefix, the owner and the usage stamp |
| Create | `POST /api/settings/api-keys` | `{"name","expiresInDays"}` — `expiresInDays` omitted or `null` keeps the key open-ended; the response is the **only** place the raw key appears |
| Revoke | `DELETE /api/settings/api-keys/{id}` | takes effect on the next request, not after the cache window — on **that** instance. The cache is in-process, so with several API nodes a revoked key keeps working on the others for up to 60 s (DEPLOYMENT §3.1) |

```bash
curl -sS -X POST http://localhost:5080/api/settings/api-keys \
  -H "Authorization: Bearer <access-token>" -H "Content-Type: application/json" \
  -d '{"name":"همگام‌سازی سایت","expiresInDays":90}'
# → { "key": { "id": "...", "prefix": "orbit_Kq3vZa", ... }, "rawKey": "orbit_Kq3vZa…43 more chars" }

curl -sS "http://localhost:5080/api/leads?pageSize=5" -H "X-Orbit-Key: orbit_Kq3vZa…"
```

`Authorization: Bearer orbit_…` is accepted on the same code path, for a client that can only set one
header. The key may also be used against `/api/mcp`.

How a key behaves (`ApiKeyAuthenticator`, `ApiKeyService`, `Program.cs`):

- A key authenticates **as the user who created it**. The principal carries the identical claim set an
  access token does (`ClaimTypes.NameIdentifier`, name, role, `display_name`, `orbit_key`, one `perm`
  per code), built from `Permissions.Merge(role, perUserOverrides)` — the same single source of truth
  the login path uses. So a key can never be wider than the person, and their data scope (own / team /
  all) applies to it unchanged.
- Only the SHA-256 fingerprint is stored, in a unique index; the raw value is shown once and never
  again. Losing it means making a new key.
- The lookup is cached for 60 s per key and `DELETE` drops that entry immediately, so revocation is
  prompt while the per-request cost stays one index hit.
- `LastUsedAtUtc` is written at most once a minute per key, with a direct `ExecuteUpdateAsync`, so
  authenticating does not add an audit row per request.
- The key scheme is a second authentication scheme on every policy and returns *no result* (never a
  failure) when the header is absent or unknown — a JWT request is untouched, and a wrong key simply
  falls through to the normal 401.

### Rate limiting

`app.UseRateLimiter()` runs after authentication (`OrbitRateLimiting.cs`) with a fixed 60-second window
partitioned per API key, per signed-in user, and per client IP:

| Setting | Default | Applies to |
|---|---|---|
| `Orbit:RateLimit:PermitPerMinute` | `600` | a signed-in user (web, desktop, mobile) and an anonymous client IP |
| `Orbit:RateLimit:ApiKeyPermitPerMinute` | `120` | a machine key |

Over budget answers **429** with a `Retry-After: 60` header and a Persian problem body. The limits are
deliberately far above normal use: they exist to stop a runaway integration, not to shape the product.

## 1.2 Demo mode (`IS_DEMO=on`)

A showroom deployment: every screen open, nothing saved. One variable turns it on — `IS_DEMO` in the
environment or `Orbit:Demo:Enabled` in configuration, read once per process by `DemoMode`. Anything that is
not `on` / `1` / `true` / `yes` / `y` / `da` / `بله` (spaces and case ignored) leaves a normal deployment, so a
typo cannot disable a real workspace's writes. [DEPLOYMENT.md](file:///D:/Projects/.NET/Orbit/docs/DEPLOYMENT.md)
§6.1 ships the compose stack.

| Situation | Answer |
|---|---|
| `GET /api/auth/info` | `{"demo":true,"demoNotice":"این نسخه نمایشی است؛ در نسخه دمو هیچ چیز تغییر نمی‌کند."}` — anonymous, and the only piece of server configuration a signed-out client may ask for. `{"demo":false,"demoNotice":null}` otherwise |
| any `POST` / `PUT` / `PATCH` / `DELETE` | **400** `{"status":400,"title":"نسخه نمایشی","detail":"این نسخه نمایشی است؛…","code":"demo_readonly","errors":null}` |
| `POST /api/auth/login`, `/refresh`, `/logout` | normal answers — signing in is the one write a demo performs |
| a write that reaches a service in process | the same sentence and the same code, with `"title":"قانون کسب‌وکار"` |
| an MCP write tool | `isError: true` whose text begins `demo_readonly:` |

Three independent doors enforce it, and they answer with one tag so a client never learns that one interface
behaves differently from another:

- `DemoReadOnlyFilter` (`IResourceFilter`) refuses the unsafe verbs **before model binding**, so no service is
  constructed, no provider is dialled and no record is half-written.
- `DemoWriteGuardInterceptor` (`SaveChangesInterceptor`) refuses any save that would change a row — which is
  what catches an in-process caller, a worker, or a write that arrives through a door the verb filter does not
  see. Only `RefreshToken` rows are exempt, for the session a visitor is handed.
- the MCP call filter refuses by **tool name**, because every tool call is one `POST /api/mcp` and a verb
  cannot tell `orbit_list_leads` from `orbit_create_lead`. The names come from `OrbitMcpSetup.WriteTools`,
  collected from each tool's own `ReadOnly` annotation rather than from a list that would drift.

Only persistence is refused. `GET`, `HEAD` and `OPTIONS` are untouched, and so are the forms, dialogs,
pickers, boards and exports a visitor is meant to click through. Endpoints that take a body and still change
nothing opt out with `[DemoWritesAllowed]`: the three auth commands, and `POST /api/messaging/preview`, which
counts billed SMS parts without writing a row.

A demo visitor needs no credential. While the switch is on, `AuthService.LoginAsync` skips the password
entirely: a name matching an active account opens **that** account — so typing `admin`, or a teammate's name,
still shows that person's workspace — and anything else opens the seat named by `demoRole`, where
`administrator` and `manager` are themselves and any other value is a sales representative. The three seeded
sales seats own different slices of the data, which is how a presenter shows the same screens under three data
scopes. An empty demo database is the one thing a visitor can be told about, and it is a deployment mistake:
«این پایگاه داده برای نسخه نمایشی آماده نشده است؛ با مدیر سیستم تماس بگیرید.»

Nothing else survives a demo: `AuditSaveChangesInterceptor` returns early while the switch is on, so a refused
write leaves no trace and the dataset carries only its own curated history; and the outbound workers — webhook
dispatcher, both messaging queues and their status poll, the exchange-rate timer, the telefonchy sync — do not
run, so a demo cannot spend SMS credit or push events at a real receiver.

Every demo database also ships one **published** API key, `orbit_DEMOreadonly4f8b2c1a9e7d6053b2c1d4e7f0a3b6c9`
(«کلید نمایشی — فقط خواندنی»), so an AI client can be aimed at `/api/mcp` in front of an audience. It is
read-only because the switch refuses every write, not because of its grants: a key is always as wide as the
account that owns it (§1.1), and this one belongs to the seeded administrator.

## 2. Error envelope

`ApiErrorFilter` (registered globally in `Program.cs`) turns exceptions into one shape:

```json
{ "status": 404, "title": "رکورد پیدا نشد", "detail": "Lead با کلید 3f1c… پیدا نشد.", "code": "not_found", "errors": null }
```

| Exception | HTTP | `title` (Persian) | `code` | Raised by |
|---|---|---|---|---|
| `ForbiddenException` | 403 | `دسترسی مجاز نیست` | `forbidden` | `ServiceBase.Require`, `RequireAccess`, failed login |
| `NotFoundException` | 404 | `رکورد پیدا نشد` | `not_found` | `ServiceBase.RequireVisible` — missing **or outside your data scope** |
| `DomainRuleException` | 400 | `قانون کسب‌وکار` | the code it was thrown with: `rule_violation`, `demo_readonly`, … | business rules (duplicate name, lost reason required, bad extension, …) |
| `BusinessRuleException` | 400 | `عملیات نامعتبر` | `invalid_operation` | a rule that refuses an action in the current state (derives from `InvalidOperationException`) |
| `ArgumentException` | 400 | `ورودی نامعتبر` | `bad_request` | bad arguments — answered with a fixed sentence, see below |
| anything else | 500 | `خطای غیرمنتظره` | `internal_error` | logged and reported to the error tracker; the stack trace never reaches the client |

A `detail` is always a sentence some code wrote for the person at the screen. Text a library wrote for a
developer — an EF execution-strategy instruction, a parameter name, a JSON reader's position — never leaves the
server: it goes to the log and to the error tracker (`Orbit__Sentry__Dsn`, see `docs/DEPLOYMENT.md`) instead,
and the caller gets the generic line for its status. That is why `ArgumentException` answers with a fixed
sentence while `BusinessRuleException` passes its own through.

The same rule holds one hop later, on the client side. When a request never reaches the API — a refused port, an
unresolvable host, a gateway replying with HTML — `OrbitHttpClient` raises its own `ApiException` carrying
`ارتباط با سرور برقرار نشد…` rather than the transport's English sentence, and the actual reason goes to the log.

The `title` and `detail` are prose a translator may reword; the `code` is the part a client branches on.
`Orbit.ApiClient` reads it back (§1.2, `ApiErrorMapper`) and puts it on the exception it re-throws, so a page
sees the same tag the service would have thrown in process.

Two paths are **not** this shape:

- Failed JWT validation (expired/unsigned token) is produced by the bearer handler before MVC, so it
  is a bare `401` with an empty body.
- Data-annotation failures on a request DTO (`[Required]`, `[StringLength]`, `[EmailAddress]`) are
  answered by the `[ApiController]` automatic model-validation filter with the default
  `ValidationProblemDetails` body, because the project does not override
  `ApiBehaviorOptions.InvalidModelStateResponseFactory`.

The deliberate asymmetry: **403 means "you lack a permission", 404 means "there is nothing here for
you"** — a row that exists but belongs to somebody else is reported as missing, so the API never
confirms another user's data.

## 3. List queries

Every list endpoint binds a filter class derived from `ListQuery`
(`src/Orbit.Application/Common.cs`) from the query string. ASP.NET Core query binding is
case-insensitive, so camelCase names below work as written.

| Parameter | Type | Default | Notes |
|---|---|---|---|
| `page` | int | 1 | clamped to ≥ 1 by `ToPagedAsync` |
| `pageSize` | int | 25 | clamped to 1 … `ListQuery.MaxPageSize` = 200 |
| `sort` | string | — | whitelist key per module (table below); an unknown key falls back to the default sort |
| `dir` | string | `desc` | `asc` \| `desc` only (`[RegularExpression]`), empty keeps the default |
| `q` | string | — | free-text search over the module's text fields (`ServiceBase.Search`) |
| `ownerId` | guid | — | list records owned by one user |
| `onlyMine` | bool | false | restrict to records owned by the caller |

The paged envelope is `PagedResult<T>`:

```json
{ "items": [], "page": 1, "pageSize": 25, "totalCount": 137, "totalPages": 6, "hasNext": true }
```

Sort keys (`SortMap` in each service):

| Module | `sort` values | Default sort |
|---|---|---|
| `GET /api/leads` | `name`, `company`, `value`, `status`, `followUp`, `created`, `priority` | `CreatedAtUtc` |
| accounts / contacts / opportunities / calls / tasks / activities / audit | same idea, per-service map (see the service's `SortMap`) | per-service |

Additional filter properties beyond `ListQuery`:

| Endpoint class | Extra query parameters |
|---|---|
| `LeadFilters` | `status`, `priority`, `leadSourceId`, `ownerIdEq`, `qualification`, `needsFollowUp`, `followUpFromUtc`, `followUpToUtc`, `includeCounts` |
| `AccountFilters` | `type`, `status`, `leadSourceId`, `includeCounts` |
| `ContactFilters` | `accountId`, `relationshipType`, `onlyKeyContacts`, `recentlyAdded`, `includeCounts` |
| `OpportunityFilters` | `stageId`, `status`, `priority`, `accountId`, `leadSourceId`, `closeFromUtc`, `closeToUtc`, `includeCounts` |
| `CallFilters` | `status`, `direction`, `outcome`, `bucket`, `accountId`, `contactId`, `leadId`, `opportunityId`, `fromUtc`, `toUtc`, `includeCounts` |
| `TaskFilters` | `status`, `priority`, `onlyOverdue`, `accountId`, `contactId`, `leadId`, `opportunityId`, `dueFromUtc`, `dueToUtc` |
| `ActivityFilters` | `type`, `leadId`, `accountId`, `contactId`, `opportunityId`, `fromUtc`, `toUtc`, `includeCounts` |
| `AuditLogFilters` | `entityType`, `entityId`, `userId`, `fromUtc`, `toUtc` |
| `ReportQuery` | `fromUtc`, `toUtc`, `period` (`ThisMonth` default, `LastMonth`, `ThisQuarter`, `ThisYear`, `Last30Days`, `Last90Days`, `Custom`), `ownerId` |

## 4. Endpoints

Legend for the permission column: `[attr]` = `[RequirePermission]` on the action, checked against the
token's `perm` claims; `[svc]` = the service calls `Require(...)`; `[attr+svc]` = both, which is the
normal case here and was verified method by method in `src/Orbit.Infrastructure/Services/`. Every
controller except `AuthController` is `[Authorize(Policy = Policies.SignIn)]`, i.e. "any signed-in
user". A bare code in the tables below (no marker) means the same code is demanded on the action and
inside the service.

### Auth — `/api/auth`

| Method | Path | Permission | Purpose |
|---|---|---|---|
| POST | `/api/auth/login` | anonymous | Exchange credentials for access + refresh tokens |
| POST | `/api/auth/refresh` | anonymous | Rotate the refresh token; reuse of a revoked one ends the session family |
| POST | `/api/auth/logout` | signed-in | Revoke the presented refresh token (unknown token is a successful no-op) |
| GET | `/api/auth/me` | signed-in | The user with effective permissions and data scope |
| POST | `/api/auth/change-password` | signed-in | Self-service password change; other devices are signed out |

### Leads — `/api/leads`

| Method | Path | Permission | Purpose |
|---|---|---|---|
| GET | `/api/leads` | `leads.view` [attr+svc] | Paged, sorted, filtered, searchable list |
| GET | `/api/leads/counts` | `leads.view` [attr+svc] | Tab counters (`all`, `mine`, `needsFollowUp`) over the same base filter |
| GET | `/api/leads/{id}` | `leads.view` [attr+svc] | Full lead, incl. conversion links and owner |
| POST | `/api/leads` | `leads.create` [attr+svc] | Create; 201 + `Location` |
| PUT | `/api/leads/{id}` | `leads.edit` [attr+svc] | Replace fields (`UpdateLeadRequest` also carries `status`) |
| DELETE | `/api/leads/{id}` | `leads.delete` [attr+svc] | Soft delete |
| POST | `/api/leads/{id}/assign` | `leads.assign` [attr+svc] | Hand the lead to another representative (`{"ownerId": "..."}`) |
| POST | `/api/leads/{id}/status` | `leads.edit` [attr+svc] | `{"status": "Qualified"}` |
| POST | `/api/leads/{id}/follow-up` | `leads.edit` [attr+svc] | `{"followUpAtUtc": "..."}` (null clears) |
| POST | `/api/leads/{id}/convert` | `leads.convert` [attr+svc] | `createCustomer` (default true) and `createOpportunity` (default true) pick what is built — customer + person + relationship + deal, customer only, or deal only (the customer can be made later from that deal); at least one must be true. Notes-calls-tasks follow the customer, or the deal when there is none, and the lead is closed |

### Accounts (customers) — `/api/accounts`

| Method | Path | Permission | Purpose |
|---|---|---|---|
| GET | `/api/accounts` | `accounts.view` | Paged list with rolled-up pipeline money |
| GET | `/api/accounts/counts` | `accounts.view` | Tab counters (all / corporate / individual / active) |
| GET | `/api/accounts/{id}` | `accounts.view` | Customer card: people, deals, money in the default currency |
| POST | `/api/accounts` | `accounts.create` | Create; a second record with the same name **and** type is refused |
| PUT | `/api/accounts/{id}` | `accounts.edit` | Replace profile; moving to `Active` stamps the customer date |
| DELETE | `/api/accounts/{id}` | `accounts.delete` | Soft delete; refused while open deals exist |
| POST | `/api/accounts/{id}/assign` | `accounts.edit` (both layers) | Move ownership together with people, deals and calls |
| GET | `/api/accounts/similar?name=&email=&nationalId=` | `accounts.view` | Duplicate warning before a save |

Note: `accounts.assign` does not exist — assignment is gated by `accounts.edit` in
`AccountsController.Assign`.

### Contacts (people) — `/api/contacts`

| Method | Path | Permission | Purpose |
|---|---|---|---|
| GET | `/api/contacts` | `contacts.view` | Paged list |
| GET | `/api/contacts/counts` | `contacts.view` | Tab counters |
| GET | `/api/contacts/{id}` | `contacts.view` | Person card with companies and deals |
| POST | `/api/contacts` | `contacts.create` | Create; an email another contact owns is refused; optional first company link in the same transaction |
| PUT | `/api/contacts/{id}` | `contacts.edit` | Replace details (company links go through `/api/relationships`) |
| DELETE | `/api/contacts/{id}` | `contacts.delete` | Soft delete; refused while they sit in an open deal; closes remaining links |
| GET | `/api/contacts/similar?email=&name=` | `contacts.view` | Duplicate warning |

### Relationships (account ↔ contact) — `/api/relationships`

| Method | Path | Permission | Purpose |
|---|---|---|---|
| POST | `/api/relationships` | `relationships.manage` | Link a person to a company with a role and budget authority; a second link with the same role is refused; one active primary contact per company is kept |
| PUT | `/api/relationships/{id}` | `relationships.manage` | Edit role/status/authority; changing the person or the company is refused |
| DELETE | `/api/relationships/{id}` | `relationships.manage` | End a link; refused while the person sits in a buying committee |
| GET | `/api/relationships/by-account/{accountId}` | `accounts.view` | People behind a company, primary first |
| GET | `/api/relationships/by-contact/{contactId}` | `contacts.view` | Companies a person is linked to |
| GET | `/api/relationships/map/account/{accountId}` | `accounts.view` | Two hops around a company: its people, then the other companies those people sit at |
| GET | `/api/relationships/map/contact/{contactId}` | `contacts.view` | Two hops around a person: their companies, then the other people linked to each of them |

The two `map` routes answer a question the flat lists cannot: *is there already a warm path here*. They return
`{ focusId, focusKind, nodes[], edges[], omitted }`, where every node carries `kind` (`account` or `contact`),
`role`, `status`, `isPrimary`, `canApproveBudget` and its `links` inside the returned graph, and every edge carries
the role and job title written on the relationship row. A record reached from two different nodes comes back as
**one** node with two edges — that crossing is the point of the response, and duplicating it would read as two
companies. Both routes stay inside the caller's data scope in the second hop as well: a company or a person the
caller cannot open is absent from the response entirely rather than marked invisible, since either would confirm
that the record exists. Rings are capped so the drawing stays legible (14 near rows, 4 far links per near node,
26 far nodes); `omitted` counts the rows a cap dropped, and an uncapped record returns `omitted: 0`.

### Opportunities (deals) — `/api/opportunities`

| Method | Path | Permission | Purpose |
|---|---|---|---|
| GET | `/api/opportunities` | `deals.view` | Paged list |
| GET | `/api/opportunities/counts` | `deals.view` | Tab counters + open pipeline, weighted forecast, closing this month |
| GET | `/api/opportunities/board` | `deals.view` | Kanban payload: every active stage with its open deals |
| GET | `/api/opportunities/{id}` | `deals.view` | Deal with buying committee and contacts |
| POST | `/api/opportunities` | `deals.create` | Open a deal in a stage; omitted probability adopts the stage default |
| PUT | `/api/opportunities/{id}` | `deals.edit` | Replace fields and linked contacts |
| DELETE | `/api/opportunities/{id}` | `deals.delete` | Soft delete; disappears from the board |
| POST | `/api/opportunities/{id}/stage` | `deals.edit` [attr] + `deals.close` [svc] when the target stage is won; a lost stage needs `lostReason` | Move the deal |
| POST | `/api/opportunities/{id}/next-step` | `deals.edit` | `{"nextAction","nextActionDateUtc"}`; rejected once closed |
| POST | `/api/opportunities/{id}/committee` | `deals.edit` | Overwrite the whole buying committee |
| POST | `/api/opportunities/{id}/convert` | `deals.edit` [attr+svc], plus `accounts.create`/`contacts.create` [svc] when it makes records | Gives a deal that has no customer one, in one transaction: creates the account from the deal's lead (or links the `accountId` you name), attaches the deal's people to it and re-points the deal's notes, calls, tasks and timeline. A deal that already has a customer is refused unless `accountId` names another one |

### Calls — `/api/calls`

| Method | Path | Permission | Purpose |
|---|---|---|---|
| GET | `/api/calls` | `calls.view` | Paged list, bucket tab honoured |
| GET | `/api/calls/counts` | `calls.view` | Bucket counters over the caller's whole scope |
| GET | `/api/calls/agenda?day=YYYY-MM-DD` | `calls.view` | Combined call + task agenda; `day` is read as a UTC day window, defaults to today |
| GET | `/api/calls/{id}` | `calls.view` | One call with outcome, reminder state and follow-up chain |
| POST | `/api/calls` | `calls.manage` | Plan a call + reminder; must link at least one lead/account/contact/deal |
| PUT | `/api/calls/{id}` | `calls.manage` | Rewrite/reschedule a planned call; a completed call can no longer be edited |
| POST | `/api/calls/{id}/complete` | `calls.manage` | Outcome, duration, notes and an optional follow-up call or task in one transaction; the follow-up must be after the call |
| POST | `/api/calls/{id}/cancel` | `calls.manage` | `{"reason"}`; drops pending reminders; a cancelled call cannot be completed |
| POST | `/api/calls/{id}/missed` | `calls.manage` | Mark missed, stays visible for follow-up |
| DELETE | `/api/calls/{id}` | `calls.manage` | Soft delete |

### Tasks — `/api/tasks`

| Method | Path | Permission | Purpose |
|---|---|---|---|
| GET | `/api/tasks` | `tasks.view` | Paged list with an overdue-only tab |
| GET | `/api/tasks/{id}` | `tasks.view` | Task with links and overdue flag |
| POST | `/api/tasks` | `tasks.manage` | Create; owner defaults to the caller, due date within five years |
| PUT | `/api/tasks/{id}` | `tasks.manage` | Replace fields and status; reminder follows the saved state |
| POST | `/api/tasks/{id}/complete` | `tasks.manage` | Close and dismiss the reminder (idempotent) |
| POST | `/api/tasks/{id}/reopen` | `tasks.manage` | Back to open, reminder rescheduled |
| DELETE | `/api/tasks/{id}` | `tasks.manage` | Soft delete |

### Activities & notes — `/api/activities`, `/api/notes`

| Method | Path | Permission | Purpose |
|---|---|---|---|
| GET | `/api/activities/feed` | `activities.view` | Combined stream, paged/sorted; counts only with `includeCounts` |
| GET | `/api/activities/timeline/{kind}/{id}?take=50` | `activities.view` | Newest entries touching one record; `kind` is `lead`, `account`, `customer`, `contact`, `opportunity` or `deal`; `take` capped at 200 |
| POST | `/api/activities` | `accounts.edit` [attr] + `activities.view` [svc] + the edit permission of **each** linked lead/account/contact/deal [svc] | Manual timeline entry |
| GET | `/api/notes` | `activities.view` [attr] + the view permission of each id passed [svc] | Note wall for `leadId`/`accountId`/`contactId`/`opportunityId` |
| POST | `/api/notes` | `accounts.edit` [attr] + `accounts.edit` of the linked record [svc] | Add a note (must attach to ≥1 record, ≤8000 chars) |
| PUT | `/api/notes/{id}` | `accounts.edit` [attr] + [svc] | Edit text/pin only; links stay. Editing somebody else's note also needs `team.manage` |
| DELETE | `/api/notes/{id}` | `accounts.edit` [attr] + [svc] | Delete note and its mirrored timeline entry; somebody else's note needs `team.manage` |

### Attachments — `/api/attachments`

No `[RequirePermission]` attributes on purpose: the target record may be a lead, account, contact or
deal, so `AttachmentService` demands the target's own view/edit permission and applies the visibility
rule (`RequireVisible` → 404 for out-of-scope rows).

| Method | Path | Permission (service) | Purpose |
|---|---|---|---|
| GET | `/api/attachments?leadId=&accountId=&contactId=&opportunityId=` | `<module>.view` of the target | List a record's files |
| POST | `/api/attachments?leadId=…` (multipart, field `file`) | `<module>.edit` of the target | Upload; 20 MB per file (`MaxBytes`), request limit 25 MB (`[RequestSizeLimit]`), extension allow-list, stored name is a Guid |
| GET | `/api/attachments/{id}/content` | `<module>.view` of the target | Original bytes with the original file name |
| DELETE | `/api/attachments/{id}` | `<module>.edit` of the target | Remove row and bytes |

### Dashboard & search — `/api/dashboard`, `/api/search`

| Method | Path | Permission | Purpose |
|---|---|---|---|
| GET | `/api/dashboard?from=&to=` | `reports.view` [svc only] | Home cards, charts and overdue counters for the caller's scope; omitting both falls back to the current UTC month |
| GET | `/api/search?q=&take=5` | signed-in; each section also needs its view permission [svc] | Global palette; sections the caller lacks are left out, empty term returns empty lists |

### Settings — `/api/settings`

| Method | Path | Permission | Purpose |
|---|---|---|---|
| GET | `/api/settings/workspace` | signed-in | Workspace row: name, time zone, default currency, week start, reminder timing |
| PUT | `/api/settings/workspace` | `settings.manage` | Replace it; the default currency must exist and be active |
| GET | `/api/settings/money` | signed-in | Currencies with rates + the stamp the formatter uses to refresh |
| GET | `/api/settings/stages` | `deals.view` (attr + svc) | Pipeline in board order with counts and values |
| POST | `/api/settings/stages` | `settings.manage` | New stage (unique name, 0–100 probability, won/lost flags) |
| PUT | `/api/settings/stages/{id}` | `settings.manage` | Edit a stage |
| DELETE | `/api/settings/stages/{id}` | `settings.manage` | Remove a stage |
| POST | `/api/settings/stages/reorder` | `settings.manage` | `{"stageIdsInOrder": ["..."]}` |
| GET | `/api/settings/sources` | `leads.view` (attr + svc) | Lead sources with lead counts |
| POST | `/api/settings/sources` | `settings.manage` | New source |
| PUT | `/api/settings/sources/{id}` | `settings.manage` | Edit source |
| DELETE | `/api/settings/sources/{id}` | `settings.manage` | Remove source |
| GET | `/api/settings/currencies` | `deals.view` (attr + svc) | Currency list with the default flagged |
| POST | `/api/settings/currencies` | `settings.manage` | Upsert a currency and its rate; a changed rate writes a `دستی` row into the rate history |
| DELETE | `/api/settings/currencies/{code}` | `settings.manage` | Remove a currency |
| GET | `/api/settings/money` | `deals.view` (attr + svc) | Currencies + the rate table + the stamp: `RatesUpdatedAtUtc`, `RatesSource` (what wrote the newest number, or `دستی`), `RatesAutoRefresh` and `RatesSourceConfigured` (the feed the next fetch will read) |
| PUT | `/api/settings/money` | `settings.manage` | Save the two rate knobs: `{"source": "er-api", "autoRefresh": true}`. An unknown source id, or an URL template without the `{0}` base-currency placeholder, is refused with a domain rule |
| POST | `/api/settings/money/refresh` | `settings.manage` | Read the feed and apply it now — «دریافت نرخ». A down feed answers a normal 200 with `ok: false`, because the stored rates are still good |

**Rates.** `source` is `er-api` (open.er-api.com, no key) or any URL template containing `{0}`, so a workspace can
be repointed at a feed its own server can reach without a build. `POST /api/settings/money/refresh` rebases the
feed onto the workspace default currency, writes **one history row per number that moved** (`CurrencyRate`:
`source`, `fetchedAtUtc`, `previousRate`, `SourceNote` with the provider's own quote time) and mirrors the result
onto `Currency.ToDefaultRate`, which is what the whole app already reads. Nothing is guessed: a currency the feed
does not price keeps its old number and comes back in `unpriced`, and the answer lists every change as
`{code, from, to, deltaPercent}`. A move of ≥15 % on any currency also sets `warning` — the operator is about to
see every revenue total shift. With `autoRefresh` on, `FxRateWorker` repeats this on a timer
(`Orbit:Integrations:Fx:RefreshMinutes`, default 60, floor 5).

### Team & audit — `/api/team`

| Method | Path | Permission | Purpose |
|---|---|---|---|
| GET | `/api/team?includeInactive=` | `team.manage` [attr] | Roster with open-deal counts and pipeline value; inactive members only for a holder of `team.manage` |
| POST | `/api/team` | `team.manage` | Create a login (password mandatory, min 8 chars) |
| PUT | `/api/team/{id}` | `team.manage` | Update profile; blank password keeps the current one; nobody under themselves |
| POST | `/api/team/{id}/role` | `team.manage` | `{"role": "SalesManager"}`; not on yourself, and the last active administrator cannot be demoted |
| DELETE | `/api/team/{id}` | `team.manage` | Remove the login; owned records stay where they are |
| GET | `/api/team/audit` | `audit.view` | Who changed what, newest first, by entity/user/text/window |

> `TeamService.ListAsync` deliberately lets any signed-in user read the roster (assignee pickers need
> it), but `GET /api/team` is decorated with `[RequirePermission(Permissions.TeamManage)]`, so over
> HTTP the attribute wins and a representative gets 403. See "Unverified" in the delivery notes.

### Reports — `/api/reports`

| Method | Path | Permission | Purpose |
|---|---|---|---|
| GET | `/api/reports/summary` | `reports.view` | Every report block in one call |
| GET | `/api/reports/leads-by-source` | `reports.view` | Volume, conversion and won value per source |
| GET | `/api/reports/opportunities-by-stage` | `reports.view` | Open pipeline per stage, weighted in the default currency |
| GET | `/api/reports/team-performance` | `reports.view` | One row per representative; `ownerId` narrows the whole report |
| GET | `/api/reports/call-activity` | `reports.view` | Outcomes plus daily and per-owner series |
| GET | `/api/reports/funnel` | `reports.view` | Lead → qualified → proposal → negotiation → won |
| GET | `/api/reports/won-lost` | `reports.view` | Won/lost counts, values, average deal size, cycle length, lost reasons |
| GET | `/api/reports/export` | `reports.export` [attr+svc] **and** `reports.view` [svc, re-running the read] | File download. `reportKind` ∈ `leads-by-source`, `opportunities-by-stage`, `team-performance`, `calls`, `funnel`, `won-lost` (anything else → 400); `format` = `Csv` (default when omitted/unknown) or `Excel` (SpreadsheetML 2.03) |

### Telefonchy (cloud phone) — `/api/integrations/telefonchy`

One seam for the phone system: the browser never reaches the provider and the `webservice-token` never
leaves the server. Everything here is `telefonchy.view` unless marked otherwise; the actions that also
need `calls.manage` are noted. Sort keys are the ones the screen sends, not a general grammar.

| Method | Path | Permission | Purpose |
|---|---|---|---|
| GET | `/api/integrations/telefonchy/overview` | `telefonchy.view` | Settings, counters, lines, extensions and operator state in one round trip |
| GET | `/api/integrations/telefonchy/status` | `telefonchy.view` | Connection settings. The token is write-only: only whether one is set and its last four characters come back |
| PUT | `/api/integrations/telefonchy/settings` | `telefonchy.manage` | Save the connection. Answer carries the webhook URLs. A blank `token` field means "keep the stored one"; `rotateWebhookSecret` mints a new key and invalidates the old URLs (the first save mints one whenever none exists) |
| POST | `/api/integrations/telefonchy/test` | `telefonchy.manage` | Probe the host and read `services`, `calls` and the clock, reporting what actually answered |
| POST | `/api/integrations/telefonchy/sync/calls` | `telefonchy.manage` | Pull call detail records (≤10 pages of 25 per pass) |
| POST | `/api/integrations/telefonchy/sync/directory` | `telefonchy.manage` | Refresh lines, extensions and live operator state |
| GET | `/api/integrations/telefonchy/calls` | `telefonchy.view` | Paged CDRs. Filters: `q`, `direction` (`incoming`/`outgoing`), `status`, `matchState`, `analysisState`, `hasRecording`, `contactId`, `accountId`, `leadId`, `exten`, `fromUtc`, `toUtc`; sort ∈ `received`, `started`, `ring`, `talk`, `wait`, `caller`, `callee`, `match`, `cuid` |
| GET | `/api/integrations/telefonchy/calls/{id}` | `telefonchy.view` | One call with its raw provider payload and the webhook traffic describing it |
| PUT | `/api/integrations/telefonchy/calls/{id}/link` | `telefonchy.view` | Correct or clear the CRM link (`leadId`, `accountId`, `contactId`, `opportunityId`, `ownerId`, `keepMatching`); a manual link is never overwritten by automatic matching |
| GET | `/api/integrations/telefonchy/calls/{id}/recording` | `telefonchy.view` | Stored call audio, range-enabled for seeking |
| POST | `/api/integrations/telefonchy/calls/{id}/recording` | `telefonchy.view` | Download the audio from the provider into Orbit (costs one provider quota unit) |
| POST | `/api/integrations/telefonchy/calls/{id}/analysis/request` | `telefonchy.view` | Ask for the conversation analysis by `cuid` |
| POST | `/api/integrations/telefonchy/calls/{id}/analysis/refresh` | `telefonchy.view` | Read the analysis again; the provider works asynchronously |
| GET | `/api/integrations/telefonchy/events` | `telefonchy.view` | Webhook log: what was pushed, whether it applied, and why not. Filters: `kind`, `state`, `fromUtc`, `toUtc` (no sort) |
| GET | `/api/integrations/telefonchy/voicemails` | `telefonchy.view` | Voicemails whose audio Orbit already holds — the provider exposes no voicemail **list** route, so this is what was fetched, not the mailbox |
| POST | `/api/integrations/telefonchy/voicemails/{fileId}/fetch` | `telefonchy.view` | Pull one voicemail by the file id the provider reported (CDR `file_id`) |
| GET | `/api/integrations/telefonchy/voicemails/{id}/content` | `telefonchy.view` | Voicemail audio, range-enabled |
| PUT | `/api/integrations/telefonchy/voicemails/{id}/heard` | `telefonchy.view` | Mark listened to |
| POST | `/api/integrations/telefonchy/click-to-call` | `telefonchy.view` **and** `calls.manage` | `{"to","fromExten"}`; dials the destination from the caller's extension. Refused while the integration is disabled, and a masked or partial number is rejected |
| GET | `/api/integrations/telefonchy/smart-calls` | `telefonchy.view` | Recent click-to-call requests with their provider-side status |
| POST | `/api/integrations/telefonchy/smart-calls/{id}/refresh` | `telefonchy.view` | Ask the provider where a request got to |
| GET | `/api/integrations/telefonchy/cities` | `telefonchy.view` | Province and city list |
| GET | `/api/integrations/telefonchy/server-time` | `telefonchy.view` | The provider's clock, so Jalali credit expiry dates read correctly |
| PUT | `/api/integrations/telefonchy/extensions/{number}/assign` | `telefonchy.manage` | `{"userId"}`; binds an extension to a user so imported calls land on them. `null` unassigns |

Data scope applies to the CDR list and detail: a representative sees the calls they own or that matched
their records, a manager sees the team's, an administrator sees everything.

### Telefonchy webhooks — `/api/integrations/telefonchy/hooks/{kind}/{secret}`

The provider signs nothing and puts no secret in the CDR or IVR body, so the random URL segment is the
only credential these routes have. It is compared in constant time and a wrong one answers 403 with a
generic message. Both routes are anonymous (no bearer token) and answer 404 while `Enabled` is off or no
settings row exists yet.

| Method | Path | Auth | Purpose |
|---|---|---|---|
| POST | `/api/integrations/telefonchy/hooks/event/{secret}` | URL secret (+ `webservice_token` body field when a token is stored) | Ringing / hangup events. Two events for one `cuid` update one call row |
| POST | `/api/integrations/telefonchy/hooks/cdr/{secret}` | URL secret | Call detail record: durations, status and the recording `file_id`. outranks a row a ring event started |
| POST | `/api/integrations/telefonchy/hooks/ivr/{secret}` | URL secret | DTMF digits from the voice menu. Answers **204** and never does anything slow, because the provider wants a 2xx within two seconds |

Bodies are stored verbatim in `telefonchy_events` (that table is the evidence when the provider changes
its shape) and collapse on a dedupe key — `cdr:{call_id}`, `event:{cuid}:{name}:{hash}`,
`ivr:{unique_id}:{hash}` — because the provider documents no retry policy. A redelivery returns
`duplicate: true` and changes nothing. Anything over 64 KB is refused with 413, and a payload over 40 000
characters is rejected by the ingestor.

The `secret` is generated per workspace (`telefonchy_settings.WebhookSecret`). Set
`Orbit:Integrations:PublicBaseUrl` to the HTTPS address Telefonchy can reach, or the status endpoint
returns the hook paths without a host.

### Messaging (sms.ir + Resend) — `/api/messaging`

SMS leaves through **sms.ir**, email through **Resend** (`src/Orbit.Infrastructure/Messaging/*`). The two
providers are opposite in kind and the design follows that: sms.ir offers no status webhook, so a worker
polls the operator once a minute; Resend offers no status endpoint, so an email row moves **only** when its
signed webhook arrives. Nothing about delivery is ever inferred from a successful POST.

| Method | Path | Permission | Purpose |
|---|---|---|---|
| GET | `/api/messaging/status` | `settings.manage` | Both providers: enabled flags, base URLs, sending line, from/reply-to, webhook id + url, last provider error. Keys are **write-only** — a response carries a `••••last4` hint, never a secret |
| PUT | `/api/messaging/settings` | `settings.manage` | Save the configuration. A blank `smsApiKey` / `emailApiKey` keeps the stored key and a value replaces it; `syncEmailWebhook` asks for the receiver to be (re)created in the same call |
| POST | `/api/messaging/test/sms` | `settings.manage` | `GET /v1/line` with the stored key and confirm it owns the configured line. Sends nothing |
| POST | `/api/messaging/test/email` | `settings.manage` | `GET /domains` with the stored key and list what is verified for sending |
| POST | `/api/messaging/settings/webhook` | `settings.manage` | `POST /webhooks` on Resend for `<public>/api/messaging/resend/webhook` and store the `whsec_` secret it mints. That response is the only place the secret exists |
| GET | `/api/messaging/webhook-route` | `settings.manage` | The path the provider must reach, for pasting into the Resend panel |
| GET | `/api/messaging/availability` | `messages.view` | What a composer may offer: which channels work, the sender in use, what is missing. No credential material |
| POST | `/api/messaging/preview` | `messages.view` | Recipients, characters and billed SMS parts for a draft. Writes nothing; an empty target is fine, segmenting is a property of the text |
| POST | `/api/messaging/send` | `messages.send` | One message to one record (`leadId` / `accountId` / `contactId` / `opportunityId`), or to `to` when an address is typed. One recipient in a `POST /v1/send/bulk`, or `POST /emails` |
| POST | `/api/messaging/send/bulk` | `messages.send` | A campaign: one body, up to 100 recipients. Bare `recipients` are read only when no record id is sent (a campaign either belongs to the CRM or it does not). Every addressed recipient still becomes its own row |
| GET | `/api/messaging` | `messages.view` | Paged history, newest first. Filters: `channel`, `state`, `onlyFinal`, `onlyOpen`, `batchId`, `leadId`, `accountId`, `contactId`, `opportunityId`, `fromUtc`, `toUtc`, plus `q` over address, name, subject and body; sort ∈ `createdAt`, `state`, `channel`, `recipient`, `deliveredAt`, `cost` |
| GET | `/api/messaging/counters` | `messages.view` | The same filter reduced to per-state totals and cost. Not paged — which is why a card can state how many messages exist rather than how many rows fit on screen |
| GET | `/api/messaging/{id}` | `messages.view` | One message: the whole body and HTML, then every provider report in order |
| POST | `/api/messaging/{id}/refresh` | `messages.view` | `GET /v1/send/{messageId}` now instead of waiting for the next worker pass. For an email there is nothing to ask, so it re-reads what the webhook already delivered |
| POST | `/api/messaging/{id}/cancel` | `messages.send` | Withdraw a send that has not gone out: a queued pack is deleted with `DELETE /v1/send/scheduled/{packId}` and the credit returns. An email already handed to Resend is refused, as is anything final |

States run `Queued → Scheduled | Submitted → Pending → Delivered → Opened`, or end in `Undeliverable`,
`Failed`, `Cancelled`. `MessageStates.IsFinal` is what tells the UI to stop offering a refresh, and every row
also keeps the provider's own vocabulary (`providerStateCode`, `providerStateName`) so a report can be read
without guessing what Orbit made of it.

**Paragraphs are content.** The text is normalized once, on the way in: three or more blank lines collapse to
one break, but a single blank line survives into the stored body *and* into the string the provider is
handed — there is no second version. sms.ir bills UCS-2 (70 characters a part, 67 once a message splits),
which is what Persian costs.

**One message, one card entry.** Each row owns exactly one `Activity` (`ActivityType.Sms` / `ActivityType.Email`)
on every record it was addressed to, rewritten as the state advances. A timeline reads «پیامک نگین — تحویل
شد», not four lines about the same SMS. A send to a lead also lands on the customer and the person behind it,
so the history is there whichever card is opened.

`messages.view` and `messages.send` are separate because a team is usually allowed to read what colleagues
sent well before it is allowed to send; both ship in the seeded representative and manager roles. Data scope
applies to reads and to the owner a send is filed under.

### Resend webhook — `POST /api/messaging/resend/webhook`

Anonymous by necessity — the provider has no Orbit token — and authenticated instead by the Svix signature:
`svix-id`, `svix-timestamp` and `svix-signature` are verified over the raw bytes with the stored `whsec_` key
before a single field is read. That is also why the body is streamed rather than model-bound: a binder
re-serializes the JSON and the signature stops matching.

| Method | Path | Auth | Purpose |
|---|---|---|---|
| POST | `/api/messaging/resend/webhook` | Svix signature | `email.sent`, `email.delivered`, `email.delivery_delayed`, `email.bounced`, `email.complained`, `email.failed`, `email.opened`, `email.clicked` — the eight events Orbit subscribes to, matched to their row by `email_id` |

Every answer is 200 — accepted, duplicate, unverified or unknown — because a receiver that 4xxs on a bad
signature tells an attacker which headers parsed, and makes Resend retry a forged delivery forever. Pushes
dedupe on `resend:{svix-id}`, and a body over 128 KB is refused with 413.

### Outbound webhooks — `/api/settings/webhooks`

Orbit POSTs CRM changes to an HTTPS address you register on **Settings → وب‌هوک‌ها**
(`src/Orbit.Infrastructure/Webhooks/*`). Every route below is `settings.manage`; the events themselves are
produced by the same save that writes the record, so a rolled-back write queues nothing.

| Method | Path | Permission | Purpose |
|---|---|---|---|
| GET | `/api/settings/webhooks/events` | `settings.manage` | The event allow-list with Persian captions and hints — what a v1 receiver can subscribe to |
| GET | `/api/settings/webhooks` | `settings.manage` | Endpoints with per-status queue counts. The secret never comes back: only a 9-character hint (`abcd…wxyz`) |
| POST | `/api/settings/webhooks` | `settings.manage` | Create. The response carries the full `secret` **once**; later reads only show the hint |
| PUT | `/api/settings/webhooks/{id}` | `settings.manage` | Edit URL, description, event list, active flag |
| POST | `/api/settings/webhooks/{id}/rotate` | `settings.manage` | New secret, returned once. Deliveries already queued keep the signature they were queued with |
| DELETE | `/api/settings/webhooks/{id}` | `settings.manage` | Soft-remove; queued rows dead-letter with «آدرس وب‌هوک این رویداد حذف شده است.» |
| POST | `/api/settings/webhooks/{id}/test` | `settings.manage` | Enqueue a `ping` and send it immediately, returning the live delivery row (response code included) |
| GET | `/api/settings/webhooks/{id}/deliveries?take=` | `settings.manage` | Delivery log, newest first (default 50, clamped to 1–200; the settings screen asks for 20) |
| POST | `/api/settings/webhooks/deliveries/{deliveryId}/resend` | `settings.manage` | Replay the stored body byte-for-byte, same signature, attempt counter reset |

**Events.** `lead.created`, `lead.qualified`, `customer.created`, `contact.created`, `deal.stage_moved`
(carries `previousStageId`), `deal.won`, `deal.lost`, `call.completed`, `task.completed`, plus `ping` for the test
button. Only these are emitted; nothing Orbit adds later can surprise a receiver unless the allow-list grows.

**Body.** camelCase JSON, same field names the REST API uses for that record:

```json
{
  "id": "8d1f…",                  // the delivery, not the record
  "event": "lead.created",
  "entityType": "Lead",
  "entityId": "3bb7…",
  "occurredAtUtc": "2026-12-08T09:12:04.512316Z",
  "actor": { "id": "6c2a…", "name": "سمیرا" },
  "data": { "id": "3bb7…", "fullName": "…", "phone": "…", "status": "New", "estimatedValue": 500000000, "currencyCode": "IRR", "ownerId": "…", "createdAtUtc": "…" }
}
```

**Headers.**

| Header | Value |
|---|---|
| `Content-Type` | `application/json; charset=utf-8` |
| `User-Agent` | `Orbit-CRM-Webhooks/1.0` |
| `X-Orbit-Event` | the event name |
| `X-Orbit-Delivery` | delivery id (stable across retries of this row) |
| `X-Orbit-Dedup` | `event:Entity:recordId:digest12` — identical for the same change, so a doubled POST collapses |
| `X-Orbit-Signature` | `sha256=<hex HMAC-SHA256 of the raw body, keyed with the endpoint secret>` |

The signature covers the exact bytes written to the socket, so the receiver must HMAC the **raw request body**,
never a re-serialised object. Compare in constant time:

```csharp
var expected = "sha256=" + Convert.ToHexString(
    HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), rawBody)).ToLowerInvariant();
if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(expected[7..]), Convert.FromHexString(got[7..])))
    return Unauthorized();
```

A `2xx` within **5 s** is the only accepted answer. Anything else retries at **1, 5, 30 and 120 minutes** and after
**5** attempts the row is `Dead` and stays visible in the delivery log with the receiver's error line. Batch per
worker tick is 25 rows; a receiver that is down for an hour costs nothing but a delay.

**Address rules.** `https` only, and loopback, `.localhost`/`.local`, link-local (169.254.0.0/16 — cloud metadata)
and multicast/bind-any targets are refused at save time and re-checked before every send. Set
`Orbit:Integrations:Webhooks:Enabled=false` to pause delivery, or `…:AllowInsecure=true` on a box that legitimately
posts to itself on plain HTTP.

### OS event record — read a change without calling the API

Every event the outbox sees is written a second time into the **operating system's own event record**, as one
complete JSON object (`src/Orbit.Infrastructure/Webhooks/SystemEventLog.cs` + `SystemEventSinks.cs`). This is the
hook for external synchroniser middleware on the same machine: it needs no Orbit account, no API key and no network
call, and it still gets every change when **no webhook endpoint exists at all** — that is the point of the file sink
below the allow-list. Written after the save returns, so a rolled-back write leaves no line behind.

```json
{
  "record": "orbit.event", "version": 1,
  "kind": "queued",                       // queued | sent | failed | dead | refused
  "operation": "lead.created",            // the event name from the allow-list
  "occurredAtUtc": "2026-12-08T09:12:04.512Z",
  "entity": { "type": "Lead", "id": "3bb7…" },
  "receiver": { "subsystem": "crm.webhook.outbox", "url": "https://hooks.example/orbit", "method": "POST", "signed": true },
  "delivery": { "id": "8d1f…", "dedup": "lead.created:Lead:3bb7…:9f2c1a4b7e03", "attempt": null, "statusCode": null, "error": null },
  "actor": { "id": "6c2a…", "name": "سمیرا" },
  "host": { "machine": "ADMETRIX-SRV", "os": "Unix 5.15.0.1", "platform": "linux", "app": "Orbit.Api",
            "pid": 4128, "startedAtUtc": "…", "directory": "/www/wwwroot/orbit-api/", "instanceId": "ADMETRIX-SRV:4128" },
  "payload": { "id": "8d1f…", "event": "lead.created", "entityType": "Lead", "entityId": "3bb7…", "data": { "fullName": "…", "city": "تهران", "…": "…" } },
  "changed": { "FullName": "…", "City": "تهران" }
}
```

| Field | What a reader branches on |
|---|---|
| `kind` | `queued` comes from the save itself (`subsystem: crm.webhook.outbox`) — the change is committed and waiting. `sent` / `failed` / `dead` / `refused` come from the drainer (`subsystem: crm.webhook.dispatch`) and carry what the receiver answered. |
| `operation` | the full operation type (`lead.qualified`, `deal.stage_moved`, …). A `queued` line exists for **every** record the allow-list below maps, subscribed or not; a change to a table outside the allow-list (a currency row, a note) is audited in the database but not mirrored here. |
| `receiver.method` | the web method the body is handed with. The event bus only ever POSTs, so it is `POST` in every record; `receiver.url` is the endpoint, or `"none"` when nothing subscribes. |
| `payload` | the **object** the receiver gets (never an escaped string), so the new values are read, not unescaped. |
| `changed` | field-level values: an insert lists the new value per field, an update lists `{"from": …, "to": …}`. Bookkeeping columns (`Id`, `Created*/Updated*/Deleted*`, `PasswordHash`, `TokenHash`, `Secret`) never appear. |
| `delivery.id` | the `WebhookDelivery` row for a subscribed event, so the queued line joins to its later outcome. With no subscriber it is a correlation id only — no row was created. |
| `host` | which process wrote it, so two Orbit instances on one box stay tellable apart (and a synchroniser can ignore its own echo). |

**Where to read it.** Three sinks, all fed the same line, each failing on its own without ever losing the others:

| Sink | Read path | Notes |
|---|---|---|
| JSONL file (**always on**) | `tail -F /var/lib/orbit/events/orbit-events-2026-12-08.jsonl` | one JSON object per line, named by UTC date in the **invariant** calendar, pruned after `RetainDays` (14). This is the record to point a middleware at when nothing may be missed: both OS logs rotate and cap a message. |
| Windows Event Log | `Get-WinEvent -FilterHashtable @{LogName='Application'; ProviderName='Orbit CRM'}`, or eventvwr.msc | source `Orbit CRM`; the numeric event id is the kind — **1001** queued, **1002** sent, **1003** failed, **1004** dead, **1005** refused. |
| systemd journal | `journalctl -t orbit-crm -o json` | syslog facility `local0`, priority `info`, written to `/dev/log`. A container with no socket warns once and keeps using the file. |

Config block `Orbit:Integrations:EventLog:*` — `Enabled` (default true), `Directory`, `RetainDays` (14),
`File`/`Windows`/`Journal` (each true), `MaxRecordChars` (30000), `LogName` (`Application`), `Source`
(`Orbit CRM`), `JournalSocket` (`/dev/log`), `Ident` (`orbit-crm`). A record longer than `MaxRecordChars` is kept
as its head inside a still-valid JSON object (`{"truncated":true,"eventId":…,"chars":…,"head":"…"}`) so a parser
never meets a syntax error. Values are Persian-readable: the record uses the relaxed JSON encoder, so
`"city":"تهران"` is written as it reads; the webhook body itself keeps its own serialisation.

On Windows, creating the event source needs elevation. An API hosted as a service (LocalSystem) registers it on the
first write; an unprivileged `dotnet Orbit.Api.dll` cannot and falls back to the file after one warning
(`New-EventLog -LogName Application -Source 'Orbit CRM'` in an elevated shell fixes it once — see
[DEPLOYMENT.md](file:///D:/Projects/.NET/Orbit/docs/DEPLOYMENT.md)).

**Measured on a real Windows box (2026-12-08, 12:10 UTC).** A fresh scratch instance started from the current build
wrote a lead through `POST /api/leads` with **no webhook endpoint configured**: the line appeared in
`<AppContext.BaseDirectory>/logs/orbit-events-2026-12-08.jsonl` (that is the default when `Directory` is unset) with
`kind:"queued"`, `operation:"lead.created"`, `receiver.url:"none"`, the full `payload`, `actor`, and the `host` block
(`machine`, `os`, `pid`, `directory`, `instanceId`). The Windows sink threw the documented
`System.Security.SecurityException` (`api5099.log:5583`) and was skipped — the file kept the record, which is the
behaviour the fallback exists for. The same run confirms the scope boundary: six currency writes and two lead
deletes produced **no** queued line, because those changes are not in the allow-list.

### MCP server — `/api/mcp`

Not a REST controller: one POST route speaking JSON-RPC 2.0 (MCP Streamable HTTP) that exposes the same
application services the controllers call, as 69 model-facing tools. Same bearer token, same permission
codes, same data scope — see §6 for the tools, the request shape and the client configuration.

| Method | Path | Auth | Purpose |
|---|---|---|---|
| POST | `/api/mcp` | `Authorization: Bearer <accessToken>` | `initialize`, `tools/list`, `tools/call`, notifications |

## 5. curl examples

Base `http://localhost:5080`. Sign in once, keep the tokens in shell variables.

```bash
# 1) Log in as the seeded administrator and split the two tokens apart
export LOGIN=$(curl -s -X POST http://localhost:5080/api/auth/login \
  -H 'Content-Type: application/json' \
  -d '{"userNameOrEmail":"admin","password":"Orbit@2026","client":"web"}')
export ACCESS=$(printf '%s' "$LOGIN" | sed -n 's/.*"accessToken":"\([^"]*\)".*/\1/p')
export REFRESH=$(printf '%s' "$LOGIN" | sed -n 's/.*"refreshToken":"\([^"]*\)".*/\1/p')
export ME=$(printf '%s' "$LOGIN" | sed -n 's/.*"id":"\([^"]*\)".*/\1/p')   # the user's own id

# 2) Rotate the session (the old refresh value is now revoked)
curl -s -X POST http://localhost:5080/api/auth/refresh \
  -H 'Content-Type: application/json' \
  -d "{\"refreshToken\":\"$REFRESH\"}"
```

```bash
# 3) List hot or un-followed leads, newest value first, 10 per page
curl -s -G http://localhost:5080/api/leads \
  -H "Authorization: Bearer $ACCESS" \
  --data-urlencode 'status=New' \
  --data-urlencode 'qualification=Hot' \
  --data-urlencode 'needsFollowUp=true' \
  --data-urlencode 'sort=value' \
  --data-urlencode 'dir=desc' \
  --data-urlencode 'page=1' \
  --data-urlencode 'pageSize=10' \
  --data-urlencode 'q=پارس'
```

```bash
# 4) Create a lead (ownerId is required; enums are sent as names)
export LEAD=$(curl -s -X POST http://localhost:5080/api/leads \
  -H "Authorization: Bearer $ACCESS" -H 'Content-Type: application/json' \
  -d "{\"fullName\":\"لیلا رضوی\",\"type\":\"Individual\",\"companyName\":\"پارس فولاد\",\"email\":\"lila@example.test\",\"phone\":\"09120000000\",\"city\":\"تهران\",\"priority\":\"High\",\"qualification\":\"Hot\",\"estimatedValue\":450000000,\"currencyCode\":\"IRR\",\"ownerId\":\"$ME\",\"notes\":\"نمایشگاه صنعتی\",\"followUpAtUtc\":\"2026-12-10T06:00:00Z\"}")
export LEAD_ID=$(printf '%s' "$LEAD" | sed -n 's/.*"id":"\([^"]*\)".*/\1/p')
```

```bash
# 5) Convert the lead: reuse nothing, create the deal in the first open stage
export STAGE=$(curl -s http://localhost:5080/api/settings/stages -H "Authorization: Bearer $ACCESS" \
  | sed -n 's/.*"id":"\([^"]*\)".*/\1/p' | head -1)
curl -s -X POST "http://localhost:5080/api/leads/$LEAD_ID/convert" \
  -H "Authorization: Bearer $ACCESS" -H 'Content-Type: application/json' \
  -d "{\"createOpportunity\":true,\"stageId\":\"$STAGE\",\"opportunityTitle\":\"پارس فولاد — اتوماسیون\",\"relationshipType\":\"PrimaryContact\",\"jobTitle\":\"مدیر خرید\",\"expectedCloseDateUtc\":\"2027-01-31T00:00:00Z\"}"
```

```bash
# 6) Move a deal on the board (a won stage additionally needs deals.close,
#    a lost stage requires lostReason)
export DEAL=$(curl -s -G http://localhost:5080/api/opportunities -H "Authorization: Bearer $ACCESS" \
  --data-urlencode 'pageSize=1' | sed -n 's/.*"id":"\([^"]*\)".*/\1/p' | head -1)
curl -s -X POST "http://localhost:5080/api/opportunities/$DEAL/stage" \
  -H "Authorization: Bearer $ACCESS" -H 'Content-Type: application/json' \
  -d "{\"stageId\":\"$STAGE\",\"keepProbability\":false}"
```

```bash
# 7) Export the won/lost report as an Excel file for this month
curl -s -G -o won-lost.xls http://localhost:5080/api/reports/export \
  -H "Authorization: Bearer $ACCESS" \
  --data-urlencode 'reportKind=won-lost' \
  --data-urlencode 'format=Excel' \
  --data-urlencode 'period=ThisMonth'
```

```bash
# 8) Telefonchy: read the hook URLs, then push a CDR the way the provider does. Useful in development,
#    where the panel cannot reach localhost — the same ingestor runs either way.
export STATUS=$(curl -s http://localhost:5080/api/integrations/telefonchy/status \
  -H "Authorization: Bearer $ACCESS")
export CDR_HOOK=$(printf '%s' "$STATUS" | sed -n 's/.*"cdrHookUrl":"\([^"]*\)".*/\1/p')
curl -s -X POST "http://localhost:5080$CDR_HOOK" -H 'Content-Type: application/json' \
  -d '{"route":"cdr","data":{"call_id":"48123","cuid":"curl-demo-1","type":"incoming","status":"ANSWERED","call_source":"09120000000","call_dest":"02112345678","exten":"101","created_at":"1404-09-14 10:35:16","ended_at":"1404-09-14 10:38:15","time_wait":"5","time_talk":"124","file_id":"98765"}}'
```

```bash
# 9) Messaging: what a composer may offer, then a preview and a send. The \n\n in body are real paragraph
#    breaks — they reach the provider exactly as typed, and the preview counts the billed SMS parts.
curl -s http://localhost:5080/api/messaging/availability -H "Authorization: Bearer $ACCESS"
curl -s -X POST http://localhost:5080/api/messaging/preview \
  -H "Authorization: Bearer $ACCESS" -H 'Content-Type: application/json' \
  -d "{\"channel\":\"Sms\",\"leadId\":\"$LEAD_ID\",\"body\":\"سلام لیلا\n\nپیشنهاد ما فعال است.\n\nبا احترام، تیم اوربیت\"}"
curl -s -X POST http://localhost:5080/api/messaging/send \
  -H "Authorization: Bearer $ACCESS" -H 'Content-Type: application/json' \
  -d "{\"channel\":\"Sms\",\"leadId\":\"$LEAD_ID\",\"body\":\"سلام لیلا\n\nپیشنهاد ما فعال است.\"}"

#    An email takes subject + html next to the plain text; markup outside the allowed tag set is dropped.
curl -s -X POST http://localhost:5080/api/messaging/send \
  -H "Authorization: Bearer $ACCESS" -H 'Content-Type: application/json' \
  -d "{\"channel\":\"Email\",\"leadId\":\"$LEAD_ID\",\"subject\":\"گزارش ماهانه\",\"body\":\"سلام لیلا\n\nگزارش پیوست است.\",\"html\":\"<p>سلام لیلا</p><p>گزارش <strong>پیوست</strong> است.</p>\"}"

# 10) The delivery log of one person, and the counters a card subtitle is built from.
curl -s -G http://localhost:5080/api/messaging -H "Authorization: Bearer $ACCESS" \
  --data-urlencode "leadId=$LEAD_ID" --data-urlencode 'sort=createdAt' --data-urlencode 'dir=desc'
curl -s -G http://localhost:5080/api/messaging/counters -H "Authorization: Bearer $ACCESS" \
  --data-urlencode "leadId=$LEAD_ID"
```

The `sed` extractions above assume one field per line: a pretty-printed or reordered body needs `jq`
instead. The REST examples in this section were written from the controllers, not replayed — see
`docs/TESTING.md` for what the automated suite covers. The MCP calls in §6 are the exception: both
scripts named there were run against the development host.

## 6. MCP server

`src/Orbit.Api/Mcp/*` mounts a Model Context Protocol server **inside the API process** at `/api/mcp`, so
it starts and stops with `Orbit.Api` and needs no extra service, port, or reverse-proxy rule. Tools call the
same `I*Service` methods the controllers call — there is no second implementation of any business rule.

**Package:** `ModelContextProtocol.AspNetCore` 2.4.1 (`Orbit.Api.csproj`), transport
`.WithHttpTransport()`, tools registered by class in `OrbitMcpSetup.AddOrbitMcp`.

### Turn it off

`Orbit:Mcp:Enabled` (`appsettings.json`, dev default `true`). Set `Orbit__Mcp__Enabled=false` in the
environment to remove both the route and the tool registration before the app builds its pipeline — the
rest of the API is unaffected.

### Authentication and authorization

`app.MapMcp("/api/mcp").RequireAuthorization(Policies.SignIn)`, so a request without a bearer token gets
`401` + `WWW-Authenticate: Bearer`. The token comes from `POST /api/auth/login` like any other API call, and
`options.ScopeRequests = true` gives each request its own DI scope — that matters because `HttpCurrentUser`
reads the `HttpContext` user in its constructor, so every tool runs as the logged-in user.

There is **no permission check inside the tools.** Every service method in
`src/Orbit.Infrastructure/Services` opens with `Require(<code>)` and narrows rows through the caller's data
scope, so an MCP caller can do exactly what the same user can do in the web UI. Two consequences worth
knowing:

- A record outside the caller's scope answers `not_found`, not `forbidden` — the MCP path repeats the REST
  behaviour instead of leaking existence.
- `orbit_whoami` is the honest way for a model to find out what it may touch; it lists the permission codes
  carried in the token claims.

### Request shape

Stateless Streamable HTTP: the responses carry no `mcp-session-id` header, so any worker can answer the next
call and a load balancer needs no stickiness. Each request is one JSON-RPC message; the body arrives as
`text/event-stream` (`X-Accel-Buffering: no` and `Cache-Control: no-cache, no-transform` are set by
`MapOrbitMcp` so nginx/Arvan forward the SSE chunks instead of buffering them).

```bash
ACCESS=$(curl -s -X POST http://localhost:5080/api/auth/login -H 'Content-Type: application/json' \
  -d '{"userNameOrEmail":"admin","password":"Orbit@2026","client":"web"}' | jq -r .accessToken)

curl -s -X POST http://localhost:5080/api/mcp \
  -H "Authorization: Bearer $ACCESS" -H 'Content-Type: application/json' \
  -H 'Accept: application/json, text/event-stream' \
  -d '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"curl","version":"1"}}}'
```

`initialize` returns `serverInfo {name: "orbit-crm", title: "Orbit CRM", version: "1.0.0"}`, capabilities
`{logging, tools}`, and an `instructions` string the server hands to the model: GUID ids, UTC ISO-8601 dates
(the screens are Jalali, the API is not), the `*InDefault` currency pairs, the 50-row cap, and that a
record outside the scope reads as missing. A client that skips `initialize` gets a protocol error, so send it
before `tools/list`.

`tools/call` arguments are a JSON object; results come back as structured content plus the same text. Enums
travel as their **names** (`"status": "Qualified"`) and Persian is not escaped
(`OrbitMcpJson.Options`: `JsonStringEnumConverter` over `McpJsonUtilities.DefaultOptions`, so the SDK's type
resolver stays attached, plus `JavaScriptEncoder.UnsafeRelaxedJsonEscaping` and
`JsonIgnoreCondition.WhenWritingNull`).

### Tools (69)

| Group | Tools | Source |
|---|---|---|
| Session | `orbit_whoami`, `orbit_search` | `SessionTools.cs` |
| Leads | `orbit_list_leads`, `orbit_get_lead`, `orbit_create_lead`, `orbit_update_lead`, `orbit_set_lead_status`, `orbit_assign_lead`, `orbit_set_lead_followup`, `orbit_convert_lead` (`createCustomer` / `createOpportunity` pick customer + deal, customer only, or deal only) | `LeadTools.cs` |
| Customers & people | `orbit_list_customers`, `orbit_get_customer`, `orbit_find_similar_customers`, `orbit_create_customer`, `orbit_update_customer`, `orbit_assign_customer`, `orbit_list_people`, `orbit_get_person`, `orbit_create_person`, `orbit_update_person` | `AccountTools.cs` |
| Deals | `orbit_list_deals`, `orbit_get_deal`, `orbit_pipeline_board`, `orbit_create_deal`, `orbit_update_deal`, `orbit_move_deal_stage`, `orbit_set_deal_next_step`, `orbit_convert_deal_to_customer` | `DealTools.cs` |
| Calls, tasks, notes | `orbit_call_agenda`, `orbit_list_calls`, `orbit_schedule_call`, `orbit_complete_call`, `orbit_cancel_call`, `orbit_list_tasks`, `orbit_create_task`, `orbit_complete_task`, `orbit_list_notes`, `orbit_add_note`, `orbit_timeline`, `orbit_activity_feed` | `ActivityTools.cs` |
| Reports | `orbit_dashboard`, `orbit_report_summary`, `orbit_report_leads_by_source`, `orbit_report_deals_by_stage`, `orbit_report_team_performance`, `orbit_report_call_activity`, `orbit_report_funnel`, `orbit_report_won_lost` | `InsightTools.cs` |
| Team & reference | `orbit_team_members`, `orbit_audit_log`, `orbit_list_stages`, `orbit_list_sources`, `orbit_money_context`, `orbit_workspace_settings` | `TeamTools.cs` |
| Cloud phone (read-only) | `orbit_phone_status`, `orbit_phone_overview`, `orbit_phone_calls`, `orbit_phone_voicemails`, `orbit_phone_sync` | `TelefonchyTools.cs` |
| Messaging | `orbit_messaging_availability`, `orbit_preview_message`, `orbit_send_message`, `orbit_send_campaign`, `orbit_list_messages`, `orbit_message_counters`, `orbit_get_message`, `orbit_refresh_message`, `orbit_cancel_message`, `orbit_messaging_status` | `MessagingTools.cs` |

42 are annotated `readOnlyHint: true`; 27 write. Deliberately absent: **no delete tool** of any kind, no user
management, no attachments, no click-to-dial or on-demand transcript — a model gets the phone data but
cannot place a call or spend provider credit on analysis. There is also **no tool that writes a provider
credential**: `orbit_messaging_status` reads the configuration with masked keys, and the sms.ir / Resend keys
are entered on Settings by a human.

**Argument handling** (`OrbitMcpTools`): list tools default to 10 rows and clamp at 50; enum, GUID and
date-time arguments are parsed by name with an explicit error listing the allowed values
(`bad_argument: status must be one of: New, Contacted, Qualified, Unqualified, Converted.`);
`NormalizeStrings` turns `""` into `null` so an omitted field cannot write an empty cell; `Validate` runs the
DataAnnotations the form DTOs already carry, so a blank required field reports as the same Persian message the
web form shows (`validation_failed: FullName: The FullName field is required.`).

`orbit_update_*` are **PATCH**: the tool reads the record, copies only the fields the caller sent, and writes
the merged object back, so a partial update cannot blank a phone number or a stage.

### Errors

`AddCallToolFilter` in `OrbitMcpSetup` catches the three exceptions the application layer throws and returns
them as `isError: true` text — `DomainRuleException` as `"<code>: <message>"`,
`ForbiddenException` as `forbidden: …`, `NotFoundException` as `not_found: …`. Anything unexpected keeps
going to the API logger and the SDK's generic message, so a real bug stays visible in the log rather than
becoming a tool result.

### Evidence

```
python builds/mcp-smoke.py      # login → initialize → tools/list → reads → bad enum → not found → no token
python builds/mcp-write-test.py # schema, create, PATCH merge, status, note, call, task, search, funnel, cleanup
```

Both run against `http://localhost:5080` with the seeded development administrator, and
`mcp-write-test.py` deletes the leads it creates through the REST API before exiting.

### Client configuration

The server needs the bearer token of an Orbit user, and a token expires after
`Orbit:Auth:AccessTokenMinutes` (480 by default), so this works as a static header until the token is
rotated — a client that cannot refresh should re-login or use a dedicated service account:

```json
{
  "mcpServers": {
    "orbit-crm": {
      "url": "https://orbit.admetrix.ir/api/mcp",
      "headers": { "Authorization": "Bearer <accessToken>" }
    }
  }
}
```

For local work, point the same block at `http://localhost:5080/api/mcp`.
