# Complaint Management System

An ASP.NET Core MVC (.NET 8) application for handling customer complaints end to end: intake, categorisation,
prioritisation, routing, resolution tracking, escalation and communication history, with **Qwen AI** helping
operators analyse complaints and draft replies - always behind a human review step.

* **Data access:** SQL Server, **stored procedures only**, plain ADO.NET (`Microsoft.Data.SqlClient`). No Entity Framework, no ORM, no SQL text in C#.
* **AI:** Qwen through its OpenAI-compatible HTTP API. Endpoint, model and API key come from configuration / environment variables.
* **Tests:** 115 xUnit tests (routing, workflow, AI parsing/handling with a fake Qwen client, services, HTTP client, password hashing).

## Contents
1. [Architecture](#1-architecture) 2. [Technology stack](#2-technology-stack) 3. [Assumptions](#3-assumptions)
4. [Setup](#4-setup-step-by-step) 5. [Run locally](#5-run-locally) 6. [Qwen configuration](#6-qwen-integration-guide)
7. [API endpoints](#7-api-endpoints) 8. [Usage examples](#8-usage-examples) 9. [Security](#9-security-notes) 10. [Tests](#10-tests) 11. [Troubleshooting](#11-troubleshooting)

---

## 1. Architecture

```
 Browser (operators)                         Browser / API client (customers)
        |  cookie auth + CSRF                          |  anonymous, rate-limited
        v                                              v
 +--------------------------------------------------------------------------------+
 |  Controllers (MVC + /api)       Views (Razor, shared layout + partials)        |
 |  Account | Home | Complaints | AiSuggestions | Users | Admin | Reports | Public |
 +------------------------------------+-------------------------------------------+
                                      v
 +--------------------------------------------------------------------------------+
 |  Services (business rules, no SQL, no HttpContext)                             |
 |  ComplaintService  WorkflowRules  RoutingEngine/RoutingService  AuthService    |
 |  AiService --> PromptBuilder, AiResponseParser, IQwenClient                    |
 |  AiJobQueue + AiJobWorker (background analysis)                                |
 +-------------------+--------------------------------------+---------------------+
                     v                                      v
 +-------------------------------------+      +--------------------------------+
 |  Repositories (1 method = 1 proc)   |      |  QwenClient (HttpClient)       |
 |  Complaint, Ai, User, Lookup,       |      |  retry, timeout, bearer key    |
 |  Audit, Report                      |      +---------------+----------------+
 +------------------+------------------+                      v
                    v                                  Qwen HTTPS API
 +-------------------------------------+
 |  SqlStoredProcedureExecutor         |  CommandType.StoredProcedure + SqlParameter only
 +------------------+------------------+
                    v
 +-------------------------------------+
 |  SQL Server: tables, constraints,   |  all rules re-enforced here (workflow edges,
 |  indexes, usp_* procedures          |  last-admin guard, lockout, audit)
 +-------------------------------------+
```

**Layers.** Controllers translate HTTP to service calls. Services hold the rules. Repositories map one method to one
stored procedure. `SqlStoredProcedureExecutor` is the only class that touches `SqlConnection`.

**The AI pipeline - nothing reaches production unreviewed**

```
 submit -> route by rules -> queue -> Qwen analysis -> validate -> log (AiRequestLog) -> PENDING suggestion
                                                                                           |
        supervisor/admin reviews: approve | edit & approve | reject  (AI review panel)     |
                                                                                           v
 approved analysis -> category/priority/sentiment applied -> re-routed -> reply draft queued (PENDING)
 approved reply    -> agent sends it from the complaint page (linked to the suggestion)
 complaint resolved -> usp_Complaint_Resolve records feedback per suggestion; customer rating completes it
 next draft in same category -> prompt includes past approved/edited replies that satisfied customers
```

**Workflow** (`dbo.WorkflowTransitions`, editable data; enforced in procedures, mirrored in `WorkflowRules` for UI/early errors)

```
 New -> Triaged -> Assigned -> InProgress -> PendingCustomer <-> InProgress
   \       \          \           \-> Resolved -> Closed          (Resolved -> InProgress = reopen, note required)
    \       \          \-> Escalated  <- any open state ----------> Assigned / InProgress / Resolved
     \-> Closed (note required: spam/duplicate)
```

**Routing.** `dbo.RoutingRules` (category or wildcard, "from priority", team, SLA hours). The winner is the rule with the
highest "from priority" the complaint reaches; a category-specific rule beats a wildcard at the same level; with no
match the default team gets it with a 72 h SLA. The seed rules send every **Critical** complaint to Escalations (4 h SLA).
`RoutingEngine.Decide` is a pure function, unit tested.

**Escalation.** Manual (reason required) or by the **SLA sweep** (dashboard button) which escalates open, overdue
complaints (not `PendingCustomer`), up to level 3, into the Escalations team.

---

## 2. Technology stack

| Concern | Choice | Why |
|---|---|---|
| Web | ASP.NET Core MVC, .NET 8, Razor | Server-rendered, small surface, easy CSP |
| Data | SQL Server + stored procedures, ADO.NET (`Microsoft.Data.SqlClient`) | Required; parameterised by construction; app login can be EXECUTE-only |
| Bulk | Table-valued parameter `dbo.IdList` | Set-based updates for up to 200 complaints per request |
| AI | Qwen via OpenAI-compatible `chat/completions` (Alibaba Cloud Model Studio / DashScope) | JSON mode, simple HTTP |
| Auth | Cookie authentication, PBKDF2-SHA256 (210k iterations), lockout | No external dependency |
| UI | Hand-written CSS + vanilla JS, no CDN | Works offline, strict Content-Security-Policy |
| Tests | xUnit with hand-written fakes | No mocking framework needed |

Only one NuGet package is needed at runtime (`Microsoft.Data.SqlClient`).

## 3. Assumptions

* **AI never self-applies.** Qwen output is stored as a *pending suggestion*; a Supervisor/Admin must approve it. Until then a new complaint is routed by the deterministic rules (default team if uncategorised). Agents can *request* AI analysis/drafts but only see *approved* AI output.
* **"Real-time"** = the dashboard polls the JSON API every 15 s (no WebSocket/SignalR).
* **Customers have no accounts.** They use *tracking number + email* (both must match) to view the timeline, reply and rate the outcome. Internal notes and workflow events are never shown to customers.
* **Replies are recorded, not e-mailed.** "Send reply" writes to the customer timeline; connecting an SMTP/e-mail gateway is out of scope.
* **Agents** act on unassigned complaints or their own; supervisors/admins on any. Only admins delete (soft delete).
* **Feedback loop scope:** resolution outcome + customer rating feed future *reply and resolution-path* prompts per category (edited replies rank first). Analysis acceptance/edit rates are reported but not fed back into prompts.
* Times are stored and shown in **UTC**. Background AI jobs are in-memory (lost on restart; re-trigger from the complaint page).
* SQL Server 2017+ is assumed (`CREATE OR ALTER`, `OPTION (RECOMPILE)`, sequences).
* The sandbox this was built in could not reach NuGet or a SQL Server, so the C# code was compiled and all 115 tests were run against a local stand-in for the SQL client; the **T-SQL scripts were not executed**. See [Troubleshooting](#11-troubleshooting) if a script reports an error.

---

## 4. Setup (step by step)

### Prerequisites
* [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
* SQL Server 2017+ (Developer/Express, LocalDB, or Docker) and `sqlcmd` or SSMS / Azure Data Studio
* A Qwen API key (optional - the app works without it, AI features are simply disabled)

### 4.1 SQL Server (Docker example)
```bash
docker run -e ACCEPT_EULA=Y -e MSSQL_SA_PASSWORD='YourStrong!Passw0rd' -p 1433:1433 --name cms-sql -d mcr.microsoft.com/mssql/server:2022-latest
```

### 4.2 Create the database
Run the scripts **in order** (each can be pasted into SSMS, or use `sqlcmd`):
```bash
cd database
sqlcmd -S localhost,1433 -U sa -P 'YourStrong!Passw0rd' -C -i 01_Schema.sql          # database, tables, constraints, indexes
sqlcmd -S localhost,1433 -U sa -P 'YourStrong!Passw0rd' -C -i 02_StoredProcedures.sql # all usp_* procedures
sqlcmd -S localhost,1433 -U sa -P 'YourStrong!Passw0rd' -C -i 03_ReferenceData.sql    # roles, workflow, teams, categories, routing rules
sqlcmd -S localhost,1433 -U sa -P 'YourStrong!Passw0rd' -C -i 04_SampleData.sql       # DEV ONLY: demo users + 14 complaints + AI items
sqlcmd -S localhost,1433 -U sa -P 'YourStrong!Passw0rd' -C -i 05_AppLogin.sql         # optional: EXECUTE-only login for the app (edit the password first!)
```
`03` is required in every environment; `04` is development only.

**Demo users** (password for all: `Passw0rd!Dev`): `admin`, `supervisor`, `agent.billing`, `agent.tech`, `agent.care`.
Change or disable them before any real use (Users page).

### 4.3 Environment variables
| Variable | Purpose |
|---|---|
| `ConnectionStrings__ComplaintDb` | SQL Server connection string (**required**) |
| `Qwen__ApiKey` | Qwen API key (optional; AI disabled without it) |
| `Qwen__Model` | Model name, default `qwen-plus` |
| `Qwen__Endpoint` | Chat-completions URL, default the DashScope international endpoint |

(ASP.NET maps a double underscore `__` to the `:` in `appsettings.json` keys.) Never commit real values.

Linux / macOS:
```bash
export ConnectionStrings__ComplaintDb='Server=localhost,1433;Database=ComplaintDb;User Id=complaint_app;Password=ChangeThis!Str0ngPassword;TrustServerCertificate=True;Encrypt=True'
export Qwen__ApiKey='sk-...'
```
Windows PowerShell:
```powershell
$env:ConnectionStrings__ComplaintDb = 'Server=(localdb)\MSSQLLocalDB;Database=ComplaintDb;Trusted_Connection=True;TrustServerCertificate=True'
$env:Qwen__ApiKey = 'sk-...'
```
Alternative for development: `dotnet user-secrets set "Qwen:ApiKey" "sk-..." --project src/ComplaintManagement.Web` (add `<UserSecretsId>` via `dotnet user-secrets init`).

## 5. Run locally
```bash
dotnet run --project src/ComplaintManagement.Web
```
Open **https://localhost:7080** (or http://localhost:5080). If the browser warns about the dev certificate run `dotnet dev-certs https --trust`.

* Staff: `/` -> sign in as `admin` / `Passw0rd!Dev`
* Customers: `/Public/Submit` and `/Public/Track`
* Health: `/health`

## 6. Qwen integration guide

1. Get a key from Alibaba Cloud **Model Studio** (DashScope). Keys are region-specific.
2. Choose the endpoint matching your key's region:
   * International (Singapore): `https://dashscope-intl.aliyuncs.com/compatible-mode/v1/chat/completions` (default)
   * China (Beijing): `https://dashscope.aliyuncs.com/compatible-mode/v1/chat/completions`
   * Any other OpenAI-compatible Qwen host (self-hosted vLLM, etc.) works if it accepts `response_format: json_object`.
3. Set `Qwen__ApiKey` (and optionally `Qwen__Model`, e.g. `qwen-plus`, `qwen-max`, `qwen-turbo`).

`appsettings.json` -> `Qwen` section:

| Key | Default | Meaning |
|---|---|---|
| `Endpoint` / `Model` / `ApiKey` | see above / `qwen-plus` / empty | connection |
| `TimeoutSeconds` | 45 | per attempt |
| `MaxRetries`, `RetryBaseDelayMs` | 2, 500 | exponential back-off on 429 / 5xx / network errors (not on 4xx) |
| `Temperature`, `MaxTokens` | 0.2, 1200 | generation |
| `FeedbackExamples` | 3 | past successful replies included in draft prompts (0 disables the loop) |
| `AutoAnalyzeOnSubmit` | true | queue analysis for each new complaint |
| `AutoDraftAfterAnalysisApproval` | true | queue a reply draft once an analysis is approved |

**Prompts** are versioned (`analysis-v1`, `response-v1` in `Domain/Enums.cs`) and the version is stored on every log row and
suggestion. Customer text is untrusted: it is fenced in `<complaint>` tags, delimiter-stripped, length-capped, and the model's
JSON is strictly validated (category must exist and be active, priority/sentiment must be known values, numbers are clamped).
Invalid output is logged as `InvalidResponse` and discarded.

**Audit trail.** Every call writes to `dbo.AiRequestLog`: model, prompt version, timestamp, user (NULL = background job), full
request and response, outcome (`Success` / `InvalidResponse` / `Failed`), duration, token counts. Browse it at *AI request log*.

**Review panel** (*AI review*, Supervisor/Admin): approve, edit-then-approve (category/priority/sentiment for analyses; free text for
replies and resolution paths) or reject. Reviewed suggestions cannot be re-reviewed.

## 7. API endpoints

JSON endpoints use the same cookie session as the UI. Unsafe methods need the anti-forgery header
`RequestVerificationToken` (the UI gets it from `<meta name="csrf-token">`), except the public endpoints.
Errors use RFC 7807 problem details (`400` business rule, `401` not signed in, `403` forbidden, `422` AI failure, `429` rate limited).

| Method & path | Role | Description |
|---|---|---|
| `GET /api/dashboard/summary?teamId=` | any staff | KPIs + counts by status / priority / sentiment |
| `GET /api/dashboard/trend?days=14` | any staff | received vs resolved per day |
| `GET /api/complaints?Search=&Status=&Priority=&CategoryId=&TeamId=&AssignedUserId=&Sentiment=&FromDate=&ToDate=&OpenOnly=&OnlyOverdue=&Unassigned=&SortBy=&SortDir=&Page=&PageSize=` | any staff | paged search |
| `GET /api/complaints/{id}` | any staff | one complaint |
| `GET /api/complaints/{id}/timeline` | any staff | events + messages + internal notes |
| `POST /api/complaints/{id}/analyze` | any staff | Qwen analysis -> pending suggestion `{suggestionIds}` |
| `POST /api/complaints/{id}/suggest-response` | any staff | Qwen reply + resolution path -> 2 pending suggestions |
| `POST /api/complaints/{id}/transition` body `{"to":"InProgress","note":"..."}` | owner/manager | workflow transition |
| `POST /api/public/complaints` body `{customerName, customerEmail, customerPhone?, subject, description, categoryId?}` | anonymous, 5/min/IP | submit; returns `{trackingNumber}` |
| `POST /api/public/complaints/track` body `{trackingNumber, email}` | anonymous, 5/min/IP | status + customer-visible messages |
| `GET /health` | anonymous | liveness |

MVC pages: `/Complaints` (list, filters, bulk, CSV export), `/Complaints/Details/{id}`, `/AiSuggestions`, `/Reports`, `/Users`,
`/Admin/AiLog`, `/Admin/Audit`, `/Admin/Routing`, `/Public/Submit`, `/Public/Track`.

```bash
# customer submits a complaint
curl -k -X POST https://localhost:7080/api/public/complaints -H 'Content-Type: application/json' \
  -d '{"customerName":"Ann","customerEmail":"ann@example.com","subject":"Late parcel","description":"My parcel is 10 days late."}'
# -> {"trackingNumber":"CMP-100015"}
```

## 8. Usage examples

**Customer:** open `/Public/Submit`, describe the problem, note the tracking number. Later open `/Public/Track`, enter
tracking number + email, read replies, send a message, and rate the outcome (1-5) once resolved.

**Agent:** *My complaints* -> open a complaint -> **Claim** -> *Change status* to InProgress -> reply to the customer
(optionally starting from an approved AI reply) -> **Resolve** with outcome and summary.

**Supervisor:**
1. *AI review* -> check pending analyses; fix category/priority if needed -> **Approve & apply** (complaint is re-routed, a reply draft is queued).
2. Review the reply draft, edit the wording, approve; the agent can now send it.
3. *All complaints* -> tick several -> **Bulk actions**: assign, change status, or queue AI analysis.
4. Dashboard -> **Run SLA sweep** to escalate overdue work. *Reports* shows category, agent and AI effectiveness metrics (CSV export on the list).

**Admin:** *Users* (create, change role/team, reset password, disable), *Categories & routing* (edit categories - their descriptions steer Qwen - and routing rules), *Audit log*, *AI request log*.

## 9. Security notes

* All SQL is in stored procedures called with `SqlParameter`; sorting is whitelisted inside the procedure. `05_AppLogin.sql` gives the app login **EXECUTE only** (no table access).
* Cookie auth (`HttpOnly`, `SameSite=Lax`, `Secure` outside Development, 8 h sliding), secure-by-default fallback policy (every endpoint needs sign-in unless `[AllowAnonymous]`), role checks on controllers *and* services.
* PBKDF2-SHA256 210k iterations, per-password salt, constant-time compare, 5 failures -> 15 min lockout, identical error for unknown user / wrong password, timing equalised.
* Global anti-forgery validation, `Url.IsLocalUrl` on redirects, per-IP rate limits (login, public endpoints), honeypot field, security headers incl. a strict CSP (no inline script/style).
* Razor HTML-encodes everything; the dashboard builds DOM with `textContent`; CSV export neutralises spreadsheet formula injection.
* Secrets only via environment variables / user-secrets. The API key is sent only in the `Authorization` header and is never logged.
* AI-specific: prompt-injection fencing, strict output validation, human approval before any effect, full audit log.
* The AI log stores complaint text (personal data): apply your retention policy to `AiRequestLog`/`AuditLog`.
* Production hardening still to do by you: HTTPS termination/HSTS, persisted Data-Protection keys, backups, log shipping, change the demo passwords.

## 10. Tests

```bash
dotnet test
```
Covers: routing decisions (specificity, priority levels, Critical override, inactive rules, default team), workflow edges and
note rules, service validation and permissions, bulk limits, search input sanitising, AI parsing (valid, fenced, clamped, 13 invalid
shapes), prompt-injection fencing, AI orchestration with a **fake Qwen client** (success, invalid, failure, not configured, logging of
model/prompt version/user/outcome, feedback examples in prompt, review approve/edit/reject, auto-draft), the HTTP client (headers, retry,
no-retry on 401, malformed bodies), password hashing, lockout/login behaviour.

## 11. Troubleshooting

| Symptom | Fix |
|---|---|
| App exits with "ConnectionStrings:ComplaintDb is not configured" | Set `ConnectionStrings__ComplaintDb` (the placeholder in `appsettings.json` is rejected on purpose). |
| `Login failed for user` / cannot open database | Run scripts `01`-`03` first; for `complaint_app` run `05_AppLogin.sql` and use the same password. |
| `A connection was successfully established ... certificate chain not trusted` | Add `TrustServerCertificate=True` for local dev, or install a trusted certificate. |
| `Could not find stored procedure 'dbo.usp_...'` | Re-run `02_StoredProcedures.sql` (it is idempotent). |
| `The EXECUTE permission was denied on type 'IdList'` | Re-run `05_AppLogin.sql` (grants `EXECUTE ON TYPE::dbo.IdList`). |
| Index "already exists" when re-running `01_Schema.sql` | It is meant to run once; drop the database to start clean. |
| Login says "Invalid username or password" for demo users | `04_SampleData.sql` was not run (or users existed already so it skipped). Password is `Passw0rd!Dev`. |
| "Account is temporarily locked" | 5 wrong passwords -> wait 15 min, or an admin resets the password in *Users* (also clears the lock). |
| AI buttons missing / "Qwen is not configured" | Set `Qwen__ApiKey` and restart. |
| AI log shows `Failed`: `Qwen returned HTTP 401` | Wrong key, or key and endpoint are from different regions. |
| `HTTP 429` / timeouts | Provider rate limit; client retries automatically. Lower traffic, raise `TimeoutSeconds`, or switch model. |
| Log outcome `InvalidResponse` | Model returned a non-allowed category/priority or broken JSON; it was discarded. Check the response in *AI request log*; ensure categories have clear descriptions. |
| New complaints show no AI suggestion | Worker is in-memory: check `AutoAnalyzeOnSubmit`, the key, and the AI log; use **Analyse** on the complaint to retry. |
| `429 Too Many Requests` on public forms | Per-IP limit (`Security:PublicSubmissionsPerMinute`). |
| Dashboard numbers do not update | Check the browser console / `/api/dashboard/summary` (401 = session expired, sign in again). |
| Browser blocks scripts or styles | The CSP forbids inline code. Keep scripts in `wwwroot/js` and use CSS classes. |
