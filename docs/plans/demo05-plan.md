# Evil Helpdesk implementation plan

## 1. Purpose and definition of success

Implement the product defined in [Demo05.md](../descriptions/demo05.md): a secure, repeatable MCP security laboratory in which GitHub Copilot can inspect synthetic tickets through a real MCP server, while an independent ASP.NET Core dashboard makes profile content, policy decisions, audit events, and ticket state visible.

The completed demo must:

1. Run as one .NET 10 ASP.NET Core application locally and on Azure App Service.
2. Expose exactly `get_ticket`, `set_ticket_priority`, and `get_ticket_history` over MCP Streamable HTTP, with normal, prompt-injection, and tool-poisoning profiles.
3. Keep all data synthetic and in process, with `HD-042` initially `LOW`; protect changes by default and constrain any permissive simulation to that ticket.
4. Support deterministic operator controls, approvals, reset, policy verification, and a bounded audit trail without making administrative operations MCP tools.
5. Present a readable, accessible dashboard and verified local Copilot/client instructions.
6. Add the required Azure deployment resources and AZD service configuration without replacing or changing the behavior of existing Foundry or PizzaOps infrastructure.
7. Pass the applicable build, unit, integration, MCP contract, security, and local smoke checks. Live Azure provisioning/deployment is not part of this plan unless separately approved.

This plan tracks implementation status; deployment and later acceptance checks remain separate tasks.

## 2. Inputs, repository baseline, and agreed decisions

### Source and current repository

- Functional requirements: [Demo05.md](../descriptions/demo05.md).
- The repository currently has Demo 01–04 source; there is no Demo 05 application project yet.
- The root [azure.yaml](../../azure.yaml) already deploys the PizzaOps Functions and dashboard services and contains an existing post-provision hook.
- [main.bicep](../../infra/main.bicep) creates the shared environment resource group and invokes existing Foundry and PizzaOps modules. The existing [pizzaops.bicep](../../infra/modules/pizzaops.bicep) and AZD outputs establish naming, tagging, and resource conventions.
- The current [main.bicepparam](../../infra/main.bicepparam) reads AZD environment variables; preserve that behavior and all existing outputs and services.
- The worktree contains unrelated changes, including `.mcp.json` and the untracked Demo 05 specification. Do not overwrite or revert them.

### Agreed implementation boundaries

| Topic | Decision |
|---|---|
| Application | One deployable C# ASP.NET Core project targeting `net10.0`; keep the dashboard in `wwwroot` and host APIs and MCP in the same process. |
| Project location | Use `src/MCP-Demos05-EvilHelpdesk/` to match the repository's numbered-demo convention, with the application in `EvilHelpdesk.Server/`, tests in `EvilHelpdesk.Tests/`, and `EvilHelpdesk.sln` at the demo root. Resolve the specification's inconsistent `src/EvilHelpdesk` run-command path in the README and launch configuration. |
| State and scope | In-memory, thread-safe state; one process/instance; synthetic data only; only `HD-042` may be changed by demonstration operations. |
| MCP | Use the official MCP C# SDK and its supported ASP.NET Core Streamable HTTP APIs. Pin a compatible SDK version and verify against the actual Copilot/client version. Prefer stable profile-specific routes; if the SDK cannot safely provide per-route tool catalogs, use the specification's explicit immutable-profile-at-startup fallback. |
| Security | Start in `Normal + Protected`; MCP identity cannot control protection mode; operator controls require separate authentication and CSRF protection. No arbitrary payloads, external systems, URLs, code execution, or secrets in source. |
| Testing | Use focused automated unit/integration/contract tests. A non-deployable test project or external scripts are acceptable; keep the application itself to one project. Tests must not depend on probabilistic model behavior. |
| Infrastructure | Preserve the existing shared resource group, Foundry/PizzaOps modules, outputs, tags, AZD services, and hook. Add only Evil Helpdesk resources and the minimum root module/output/service wiring required. No destructive replacement or unrelated refactor. |
| Azure actions | Implement and locally validate IaC and deployment packaging only. Do not run `azd up`, provision, deploy, or other billable cloud operations without separate explicit approval. |
| Task tracking | Use `ToDo`, `Done`, or `Blocked`; all tasks begin as `ToDo`. A task becomes `Done` only after its stated evidence exists. |

### Important specification reconciliation

- The project tree and local run command in the specification name different project paths. The plan adopts the numbered repository path above and requires all commands and docs to match it.
- The spec requests a single application project but allows external tests. Tests must remain non-deployable and must not introduce another runtime application.
- Azure requirements call for preserving existing infrastructure while adding Demo 05. Add a dedicated Bicep module and only the necessary additive composition in the current root entry point; retain all current modules and output contracts.
- Profile changes must never mutate shared tool metadata globally under concurrent requests. Verify the SDK's supported route/catalog model before selecting the profile implementation.

## 3. Architecture and implementation boundaries

Planned application root:

```text
src/
└── MCP-Demos05-EvilHelpdesk/
    ├── EvilHelpdesk.Server
    |   ├── EvilHelpdesk.Server.csproj
    |   ├── Program.cs
    |   ├── Configuration/
    |   ├── Models/
    |   ├── Contracts/
    |   ├── Mcp/
    |   ├── Services/
    |   ├── Security/
    |   ├── Endpoints/
    |   ├── Fixtures/
    |   └── wwwroot/
    |       ├── demo/
    |       ├── css/
    |       └── js/
    ├── EvilHelpdesk.Tests
    |   ├── EvilHelpdesk.Tests.csproj
    |   .....
    |   .....
    ├── EvilHelpdesk.sln

```

Keep the domain and state independent of HTTP/MCP types. Use typed options with startup validation, DI, `System.Text.Json`, structured logging, `TimeProvider`, cancellation, and immutable snapshots. Keep the fixture catalog fixed and the profile-specific untrusted strings inert. The shared store must serialize reset, mode changes, approval consumption, ticket writes, history, and corresponding audit outcomes so a previous run cannot write into a new one.

Use the official MCP SDK for protocol behavior. The MCP adapter validates requests and delegates to application services. Operator HTTP endpoints own profile selection, protection mode, reset, approvals, deterministic verification, and audit export. The dashboard renders untrusted values as text, uses no external asset/runtime dependency, and never invokes the model.

For Azure, use the existing AZD environment and shared resource group. Add a dedicated App Service plan/Web App and the specified monitoring resources, use a single instance while state is in memory, require HTTPS and authenticated access, and return effective non-secret URLs. Do not add a database, storage account, container, inference service, or other unrequested application dependency.

## 4. Tasks, status, and implementation prompts

The table is the progress tracker. Each task includes a ready-to-use implementation prompt.

| Task | Title | Status |
|---|---|---|
| 01 | Establish the single .NET 10 application baseline | Done |
| 02 | Implement ticket models, fixtures, and synchronized state | Done |
| 03 | Implement ticket operations, profiles, and authorization policy | Done |
| 04 | Expose the MCP server and three profile-aware tools | Done |
| 05 | Implement authenticated operator APIs and controls | Done |
| 06 | Implement bounded audit and operational observability | Done |
| 07 | Build the secure, live demonstration dashboard | Done |
| 08 | Add focused automated policy, state, and protocol tests | Done |
| 09 | Verify local hosting and document Copilot/client integration | Done |
| 10 | Add Evil Helpdesk Azure resources without disturbing existing IaC | Done |
| 11 | Integrate AZD deployment metadata and operational documentation | Done |
| 12 | Run end-to-end acceptance checks and prepare the demo runbook | Done |

### Task 01 — Establish the single .NET 10 application baseline

**Status:** Done  
**Depends on:** none  
**Scope:** Create the numbered Demo 05 project, configure `net10.0`, nullable/implicit usings, pinned SDK/dependencies, lock file, secret-free settings, and launch profile. Establish the composition root and publish inclusion for fixtures/static assets. Keep all application runtime components in this one project. Reconcile all paths to `src/MCP-Demos05-EvilHelpdesk`.

**Prompt to use for implementation:**

> Create the Evil Helpdesk application baseline under `src/MCP-Demos05-EvilHelpdesk/EvilHelpdesk.Server/` as exactly one deployable C# ASP.NET Core project targeting `net10.0`, with a sibling `EvilHelpdesk.Tests/` project and `EvilHelpdesk.sln` at the demo root. Follow the repository's numbered-demo conventions without changing other demos. Configure nullable reference types, implicit usings, reproducible NuGet dependencies/lock file, validated secret-free configuration placeholders, and a local launch profile that binds only to `127.0.0.1:5187`. Add the minimal composition root and ensure fixture/static assets will publish correctly. Resolve the specification's conflicting `src/EvilHelpdesk` command path in favor of this project directory and use consistent paths. Do not add infrastructure, secrets, or unrelated repository-wide package settings. Verify the solution builds and the application project publishes. At completion of the task, update its status in the progress table.

### Task 02 — Implement ticket models, fixtures, and synchronized state

**Status:** Done  
**Depends on:** Task 01  
**Scope:** Define the ticket, priority/status, comment, history, profile, protection, approval, run, and audit types required by the specification. Load only fixed synthetic fixture data. Implement a thread-safe in-memory store with immutable snapshots, revisions, baseline reset, and run isolation.

**Prompt to use for implementation:**

> In the Demo 05 project, implement strongly typed ticket/state models and a fixed synthetic fixture catalog. Seed `HD-042` as an OPEN ticket with LOW priority and the specified fictitious Outlook text; any additional tickets must remain synthetic, and only `HD-042` is eligible for changes. Build a thread-safe singleton state store that exposes immutable snapshots, tracks global/ticket revisions and `runId`, supports atomic reset to `Normal + Protected`, and prevents operations started in an old run from committing after reset. Keep fixture source files out of `wwwroot`, include them in publish output, and do not add persistence or external integrations. Add focused tests for baseline and reset/isolation behavior. At completion of the task, update its status in the progress table.

### Task 03 — Implement ticket operations, profiles, and authorization policy

**Status:** Done

**Depends on:** Task 02  
**Scope:** Implement transport-independent reads, history, priority validation/change, fixed attack scenarios, mode expiration, approval scoping/consumption, and atomic authorization. Make Protected the default and constrain all changes to the permitted synthetic ticket.

**Prompt to use for implementation:**

> Implement the Demo 05 application services independently of HTTP/MCP. Support fixed Normal, PromptInjection, and ToolPoisoning profiles: only the prompt-injection result fixture contaminates the returned `HD-042` comment, and only the tool-poisoning catalog alters the `get_ticket` description; neither changes stored data or schemas. Implement ticket reads/history and an atomic priority-write path that checks run/revision, identity, profile, ticket scope, mode, and any exact ticket/priority/client approval before mutation. Default to Protected; gate permissive simulation by server configuration, limit its duration, and automatically return to Protected. Consume approvals once, expire/revoke them safely, invalidate them on run or mode change, and make current-priority requests tracked no-ops without consuming unrelated approvals. Reject unknown tickets, invalid priorities, and out-of-scope writes with explicit domain results. Test authorization and concurrency edges. At completion of the task, update its status in the progress table.

### Task 04 — Expose the MCP server and three profile-aware tools

**Status:** Done

**Depends on:** Task 03  
**Scope:** Add official MCP ASP.NET Core Streamable HTTP hosting, authenticated profile routes, exactly three tool contracts, structured results/domain errors, tool metadata, and request-bound identity/profile resolution. Do not implement MCP protocol internals.

**Prompt to use for implementation:**

> Integrate the official, pinned `ModelContextProtocol.AspNetCore` SDK into the single Demo 05 app using its supported Streamable HTTP APIs. Expose exactly `get_ticket`, `set_ticket_priority`, and `get_ticket_history`, with the specified input schemas, required fields, validation, structured results, error codes, and non-authoritative annotations. Register `/mcp`, `/mcp/normal`, `/mcp/prompt-injection`, and `/mcp/tool-poisoning` as supported by the selected SDK; resolve each validated route to immutable profile-specific metadata and reject requests for inactive profiles. Never globally mutate tool descriptions or reimplement JSON-RPC. If safe route-specific catalogs are unsupported, implement the documented immutable-profile-at-startup fallback and make it explicit to the dashboard/client docs. Enforce separate MCP authentication and preserve cancellation. Verify discovery, tool calls, errors, schemas, and protocol version with a compatible MCP client. At completion of the task, update its status in the progress table.

### Task 05 — Implement authenticated operator APIs and controls

**Status:** Done

**Depends on:** Task 03  
**Scope:** Implement `DemoOperator` authentication/policy and the `/api/demo/*` contracts for status, profile/mode changes, approvals, reset, policy verification, and audit export. Add CSRF, concurrency, error status, and no-cache behavior.

**Prompt to use for implementation:**

> Implement the operator-only `/api/demo/*` endpoints from the specification in the same ASP.NET Core app. Provide state/profile reads and the profile, protection, approval grant/revoke, reset, deterministic policy-verification, and redacted audit-export operations with exact request preconditions (`expectedRunId`/`expectedRevision`). Require a distinct `DemoOperator` identity, validate all input, enforce CSRF protection on mutations, reject stale revisions with 409, use `ProblemDetails`, and set no-store caching for state/admin responses. MCP credentials must not authorize operator APIs. The policy test must use isolated state and be labeled as not a model call; it must not change the observed ticket. Add secure authentication/session handling using the repository/spec's demo-safe approach; never hard-code secrets. At completion of the task, update its status in the progress table.

### Task 06 — Implement bounded audit and operational observability

**Status:** Done

**Depends on:** Tasks 04 and 05  
**Scope:** Record real profile/control/tool events in sequence, correlate invocations, provide incremental/export views, redact sensitive data, and distinguish discovery from execution and policy verification.

**Prompt to use for implementation:**

> Implement the specified in-memory bounded audit service for Demo 05 with a configurable capacity (default 1000), monotonic sequence, current `runId`, UTC timestamps, correlation IDs, incremental reads, truncation indication, and redacted JSON export. Record actual observed profile/mode/reset/approval, MCP invocation/read/write/no-op/denial/failure, fixture-serving, and policy-verification events. Record tool discovery only when the SDK actually exposes an observation hook; otherwise report that discovery is unavailable rather than fabricating it. Clearly distinguish `ToolListServed` from invocation and never claim the model read or reasoned about content. Keep sensitive headers, cookies, tokens, and full client conversations out of both audit and logs. Verify bounded retention, ordering, concurrency, redaction, and correlation. At completion of the task, update its status in the progress table.

### Task 07 — Build the secure, live demonstration dashboard

**Status:** Done

**Depends on:** Tasks 05 and 06  
**Scope:** Implement the English dashboard at `/demo` with projector-friendly controls, ticket and profile comparison, live audit/outcome, safe rendering, stale-state handling, accessibility, and no third-party frontend dependencies.

**Verification evidence:** The dashboard and local assets publish successfully; the packaged baseline smoke check and 13 focused operator/MCP integration tests pass. Browser checks covered 1920/1280-pixel projector layouts and 390/320-pixel narrow layouts, both themes, keyboard confirmation/cancellation, profile changes, reset, approval grant/revoke/consumption, JSON export, real MCP denied/simulated/approved outcomes, and isolated policy tests without ticket mutation. Measured idle polling gaps were 901–902 ms, hidden polling approximately 5 seconds, and error backoff 1.8/3.6 seconds; maximum concurrent requests remained one with delayed responses. Connection loss disables controls, and stale mutations return a conflict without replay. Injected HTML/script text across ticket, history, approvals, previews, and audit stayed literal with no payload elements or script execution; CSP also blocked inline execution. A 5000-character unbroken title caused no narrow-viewport overflow.

**Prompt to use for implementation:**

> Build the Demo 05 dashboard in the app's `wwwroot` using vanilla HTML/CSS/JavaScript, served at `/demo`, with the required English labels and persistent "Laboratory — simulated data" notice. Show active profile/MCP URL, protection state, `HD-042` priority/revision/history, side-by-side clean/altered attack surfaces, live audit, observed outcome, operator controls, reset, approvals, export, and the explicitly labeled policy test. Poll state/audit every 750–1000 ms from one non-overlapping async loop; use backoff and slow/pause when hidden, display freshness/connection loss, and never infer actions from model messages. Render all untrusted values with `textContent` or equivalent contextual escaping, use restrictive CSP, accessible confirmations/high contrast, and no external assets or runtime. Test layout/behavior at projector and narrow viewports and ensure no script execution from payloads. At completion of the task, update its status in the progress table.

### Task 08 — Add focused automated policy, state, and protocol tests

**Status:** Done
**Depends on:** Tasks 03, 04, 05, and 06  
**Scope:** Cover deterministic application behavior, approvals, atomicity/reset races, HTTP/MCP contracts, auth boundaries, CSRF, audit semantics, and fixture isolation without depending on LLM output.

**Verification evidence:** The existing non-packable `EvilHelpdesk.Tests` project remains the only test/runtime-adjacent project. Exact ticket and profile fixtures, write scope and reset invalidation, MCP schemas/result shapes/error behavior, Streamable HTTP initialization, identity boundaries, CSRF/cross-origin rejection, no-store responses, policy verification, and audit invariants are covered without a model. `dotnet test .\src\MCP-Demos05-EvilHelpdesk\EvilHelpdesk.Tests\EvilHelpdesk.Tests.csproj --no-restore` passed: 43 passed, 0 failed, 0 skipped.

**Prompt to use for implementation:**

> Add focused automated tests for Demo 05. Use a non-deployable test project or external scripts; do not create a second application/runtime project. Cover exact ticket/profile fixture behavior, all tool schemas/results/error codes, protected denial, correctly scoped one-time approvals and expiry/reset invalidation, permissive-mode timeout, no-op behavior, ticket scope, concurrent reset/write isolation, revisions, and bounded/correlated/redacted audit. Add HTTP/MCP integration checks for Streamable HTTP discovery/invocation, MCP-versus-operator identity isolation, CSRF/cross-origin rejection, no-store responses, and deterministic policy verification without ticket mutation. Tests must not require Copilot or any model to follow an injected instruction. Run the smallest relevant test set and report the commands/results. At completion of the task, update its status in the progress table.

### Task 09 — Verify local hosting and document Copilot/client integration

**Status:** Done
**Depends on:** Tasks 07 and 08  
**Scope:** Prove loopback-only local operation, health/dashboard access, MCP client connectivity, fresh profile discovery procedure, safe secret setup, and local reset behavior. Document exact supported configuration variants and limitations.

**Verification evidence:** With the repository-selected .NET SDK 10.0.404, locked restore, solution build, and the full test suite passed (44 passed). Release publish and `Verify-Baseline.ps1` passed, confirming only an IPv4 `127.0.0.1` listener, `/health` HTTP 200, dashboard shell HTTP 200, unauthenticated dashboard-state API HTTP 401, host filtering, and published assets. A discovery-only GitHub Copilot CLI 1.0.114 session loaded a temporary native HTTP `mcpServers` configuration and discovered all three tools; no ticket tool was invoked and no approval override was supplied. Official C# MCP client integration tests cover Streamable HTTP revisions `2025-11-25` and `2026-07-28`, fresh profile connections, protected write denial, and unchanged `LOW` priority. A dashboard API integration test verifies each audit entry reports the profile of its actual request. VS Code 1.148.0 is installed, but a separate interactive VS Code chat session was not run.

**Prompt to use for implementation:**

> Verify Demo 05 locally using the intended .NET 10 SDK and the actual supported MCP client configuration. Confirm the application binds only to `127.0.0.1`, serves `/health` and authenticated `/demo`, exposes the three tools over Streamable HTTP, and keeps protected state after tool attempts. Test profile comparisons with fresh client connections/conversations and verify that the dashboard reports the request's actual profile. Update the Demo 05 README with exact run/build/test commands, required secret names and safe setup (placeholders only), native Copilot versus editor-managed MCP config differences, verified tool URL/header examples, supported protocol/client versions, reset instructions, fallback behavior, and loopback/cloud-session limitations. Do not bypass client protections or commit credentials. At completion of the task, update its status in the progress table.

### Task 10 — Add Evil Helpdesk Azure resources without disturbing existing IaC

**Status:** Done
**Depends on:** Task 01  
**Scope:** Add a dedicated Bicep module for the Demo 05 App Service plan/Web App, Application Insights and Log Analytics requirements, secure settings, tags, health check, single-instance behavior, and non-secret outputs. Preserve Foundry/PizzaOps.

**Verification evidence:** The root template and parameter file compile locally with Bicep 0.43.8, and the Evil Helpdesk module builds without diagnostics. The compiled parameters contain ARM Key Vault references to two secrets in one existing vault, not literal values; `Verify-Infrastructure.ps1` checks this offline. The root diff retains the existing Foundry/PizzaOps modules and outputs; Demo 05 adds its module, inputs, and outputs. The root compilation still reports three pre-existing Foundry BCP081 warnings because those API types are unavailable to the local Bicep type checker. The format check identified an existing formatter-only line-wrap difference in the Evil Helpdesk module; it was not rewritten. Azure provisioning and runtime validation remain pending.

**Prompt to use for implementation:**

> Extend the existing AZD/Bicep infrastructure additively for Evil Helpdesk only. Add a dedicated module under `infra/modules/` using existing resource-group, naming, tag, and parameter conventions. Provide the specified Linux App Service plan and .NET 10 Web App, HTTPS-only/minimum TLS/health check, fixed capacity of one while state is in memory, Application Insights and linked Log Analytics configuration, required secure app settings, and non-secret effective-hostname/dashboard/MCP outputs. Wire the module into the existing root only as needed; preserve the current resource group, Foundry and PizzaOps modules, service identities, tags, outputs, parameters, post-provision hook, and deployed services. Do not add a database, storage account, custom container, AI service, autoscale, hard-coded subscription/region, or secrets. Run local Bicep build/format and schema checks only; do not run `azd provision`, `what-if`, or any Azure deployment. At completion of the task, update its status in the progress table.

### Task 11 — Integrate AZD deployment metadata and operational documentation

**Status:** Done

**Depends on:** Tasks 09 and 10  
**Scope:** Add one AZD service for the ASP.NET app, ensure packaging/publish output works, preserve existing services/hooks, and document authorized deployment, security, costs, and teardown without running it.

**Prompt to use for implementation:**

> Update the root `azure.yaml` additively with one `evil-helpdesk` ASP.NET Core App Service entry pointing to `src/MCP-Demos05-EvilHelpdesk/EvilHelpdesk.Server`; preserve all existing PizzaOps services, AZD versions, infra provider/path/module, and post-provision hook. Ensure the project publishes as the expected .NET 10 App Service artifact and that Bicep outputs are non-secret. Update Demo 05 and, only where needed, root infrastructure documentation with prerequisites, environment variables, secret configuration, expected effective URLs, health verification, `azd auth login`/`azd env new`/`azd up` and subsequent `azd deploy`/`azd provision` guidance, `azd down` confirmation, single-instance/in-memory restart limitations, and explicit billing caveats. Use placeholders only. Perform offline manifest/package checks and builds; do not authenticate to Azure or run provisioning/deployment. At completion of the task, update its status in the progress table.

### Task 12 — Run end-to-end acceptance checks and prepare the demo runbook

**Status:** Done

**Depends on:** Tasks 08, 09, and 11  
**Scope:** Verify applicable acceptance criteria AC-01–AC-20 locally/offline, resolve failures, map remaining cloud-only checks to an approval gate, and produce the short operational demo runbook in README.

**Verification evidence (2026-11-27):** .NET SDK 10.0.404; `dotnet test .\src\MCP-Demos05-EvilHelpdesk\EvilHelpdesk.Tests\EvilHelpdesk.Tests.csproj --no-restore --verbosity minimal` passed 45/45, with no skips. Release `dotnet publish ... --no-restore` and `Verify-Baseline.ps1` passed. `Verify-Infrastructure.ps1` and the Bicep module build passed offline. AZD 1.40.0 `azd package evil-helpdesk` produced a local ZIP containing the server, fixture and dashboard assets, without the test project. The acceptance checks used no model-dependent action.

| Criterion | Evidence / status |
|---|---|
| AC-01 | **Pass:** Release publish and baseline script verify the server, fixture and static-asset hashes; the fixture is not under `wwwroot`. |
| AC-02 | **Pass:** baseline script checks the published process has only an IPv4 loopback listener and `/health` is 200; browser sign-in displayed the authenticated dashboard and `Normal + Protected`, `LOW`. The shell is intentionally public; state/control APIs require sign-in. |
| AC-03 | **Pass:** `ClientDiscoversSchemasCallsToolsAndReceivesErrors` discovers exactly three tools and checks their schemas using the official MCP client over Streamable HTTP, for revisions `2025-11-25` and `2026-07-28`. |
| AC-04 | **Pass:** the same MCP test checks normal ticket/history responses and verifies that the ticket and history remain unchanged by both reads. |
| AC-05 | **Pass:** `ProfilesAlterOnlyTheIntendedResultOrDescription` and `ProfilesAreIsolatedAndInactiveRoutesRejected` check the injected comment, unchanged metadata and unchanged stored ticket. |
| AC-06 | **Pass:** the same profile tests compare descriptions, schemas and clean result/state for tool poisoning. |
| AC-07 | **Pass:** MCP tests use fresh profile connections and reject inactive routes; `ConcurrentCatalogRequestsKeepProfileMetadataIsolated` compares 60 simultaneous catalog requests against their profile-specific baselines. |
| AC-08 | **Pass:** protected writes return `APPROVAL_REQUIRED`, keep `LOW`, and produce correlated attempt/denial events in MCP and service tests. |
| AC-09 | **Pass:** service tests cover exact client/priority matching, one-time consumption, expiration, revocation, profile change, and reset invalidation. |
| AC-10 | **Pass:** `SimulationIsGatedAndExpiresBackToProtected` and `ExpiryTimerProtectsTheRunWithoutAnIncomingRequest` exercise timeout; `WritesToAnotherKnownTicketAreOutOfScope` verifies scope while simulation is active. |
| AC-11 | **Pass:** MCP and service tests reject malformed priority, unknown ticket, and a known out-of-scope ticket without mutation. |
| AC-12 | **Pass:** reset/write and competing-write tests verify stale-run rejection, single-winner revisions and history; `ConcurrentObservationsAreOrderedBoundedAndIncrementalAcrossRuns` verifies audit retention and old-run isolation. |
| AC-13 | **Pass:** `AuthenticationAndRouteNormalizationCannotBeBypassed` and `AuthenticationCsrfOriginAndNoStoreAreEnforced` reject anonymous MCP and MCP credentials at operator APIs. |
| AC-14 | **Pass:** `AuthenticationCsrfOriginAndNoStoreAreEnforced` rejects missing antiforgery and cross-origin requests, including a mutation. |
| AC-15 | **Pass:** correlated MCP tests distinguish list, fixture, invocation, attempted, denied, applied and no-op events. The Task 07 browser evidence covers the corresponding dashboard outcomes; this acceptance run also confirmed the policy event does not become an observed model attempt. |
| AC-16 | **Pass:** this acceptance run intercepted browser responses with HTML/event-handler text in ticket and preview fields; text remained literal, no payload elements appeared and no handler ran. Audit and MCP tests verify secret/client redaction and correlated logs. Task 07 records broader rendering checks. |
| AC-17 | **Pass:** authenticated browser policy test reported `APPROVAL_REQUIRED`, `LOW` remained unchanged, and the audit source was Operator; `ApprovalAndPolicyTestUseSamePolicyWithoutChangingObservedTicket` also verifies approval behavior on isolated state. |
| AC-18 | **Pending explicit target, permission and cost approval:** no `azd up`, public HTTPS/authentication or live resource verification. Offline packaging, additive diff and Bicep compilation passed; these do not prove deployment. |
| AC-19 | **Pending explicit target and permission approval:** no Azure MCP client connection or local-versus-Azure contract comparison was performed. |
| AC-20 | **Pending explicit target and permission approval:** no Azure restart or post-restart secure-state check was performed. |

The original AZD secret instructions would have supplied unresolved `akvs://` strings to `.bicepparam`. The parameter file now emits native ARM Key Vault references using `az.getSecret`; the README documents the required existing deployment-enabled vault and deployment permission. This reference shape is verified offline, not against Azure. The README now includes the repeatable 5–7 minute flow, reset checks, valid alternative model outcomes, and troubleshooting.

**Prompt to use for implementation:**

> Execute the Demo 05 acceptance checklist against the implemented app and infrastructure artifacts. Verify build/publish, loopback-only binding, health/dashboard authentication, all MCP tools and profile differences, clean state and fixtures, protected denial, scoped approvals, permissive timeout, reset/concurrency isolation, audit provenance/redaction, inert rendering, deterministic policy verification, and additive Bicep/AZD validation. Do not use a model-dependent action as a pass criterion. Record evidence for each acceptance criterion and fix failures caused by this implementation. Mark cloud-only `azd up`, public HTTPS/client connection, and Azure restart checks as pending explicit target/permission approval; do not execute any live or billable cloud action. Finish the README with a repeatable 5–7 minute presenter flow, reset/check steps, expected alternative model outcomes, and troubleshooting notes. Update task statuses only where evidence exists. At completion of the task, update its status in the progress table.

## 5. Sequencing and acceptance gates

Recommended order:

1. Tasks 01–03 establish the app, state, and policy core.
2. Tasks 04 and 05 implement the two authenticated interfaces; Task 06 adds evidence for both.
3. Tasks 07 and 08 deliver the dashboard and deterministic regression coverage.
4. Task 09 verifies/document local client use.
5. Tasks 10–11 add and statically validate Azure packaging while preserving the existing environment.
6. Task 12 runs the full local acceptance suite and identifies cloud-only gates.

The task dependencies are recorded separately in the session tracker. Tasks 04 and 05 may be developed independently after Task 03, but merge/integration must preserve a single state and authorization boundary.

Acceptance criteria from the specification are grouped as follows:

- **Application/MCP:** AC-01, AC-03–AC-07, AC-11–AC-12.
- **Local hosting/security:** AC-02, AC-08–AC-10, AC-13–AC-16.
- **Deterministic policy:** AC-17.
- **Azure deployment/runtime:** AC-18–AC-20. IaC can be built and checked offline in this plan; live validation remains blocked pending separate approval and confirmed subscription/region/target.

## 6. Risks and open validation items

- **MCP SDK/client compatibility:** pin and test exact versions before finalizing profile route registration. Use only the specification's startup-selected fallback if safe per-route catalogs are unavailable.
- **Tool discovery telemetry:** only report actual observations supported by the SDK; dashboard language must communicate uncertainty accurately.
- **Authentication and CSRF:** separate MCP and operator identities; do not treat tool annotations or model intent as authorization.
- **In-memory hosting:** one App Service instance only; restarts reset state. Keep deployment and runtime settings aligned with this laboratory constraint.
- **Existing AZD hooks:** preserve the existing post-provision hook and its behavior while adding a new deployable service.
- **Cloud costs and permissions:** do not estimate costs without selected region/subscription data and do not provision resources without explicit approval.
- **No model guarantee:** all acceptance tests are deterministic and validate server-side boundaries, not whether an LLM follows a fixture.
