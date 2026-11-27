# Built-in Codex Endpoint and Windows Sidecar Implementation Plan

> For agentic workers. Use `superpowers:executing-plans` for inline execution or `superpowers:subagent-driven-development` if the user chooses delegation. Track steps below.

**Goal**

Offer one permanent Codex entry in Settings and connect its sidecar when running natively at `http://localhost:5020`.

**Architecture**

Reuse endpoint storage and dispatch. Give the frontend one canonical Codex entry while preserving saved endpoint IDs. Add an authenticated Windows loopback WebSocket alongside the existing private Docker Unix socket.

**Tech stack**

.NET 10, SQLite, React, Mantine, PowerShell, Codex app-server.

**Spec**

[Approved scope](#approved-scope) and the [Codex account design](../specs/2026-08-10-codex-account-ui-design.md) for device login and Docker.

## Approved scope

- **Model endpoints** always lists **Codex**. Its detail shows account status, sign-in actions, and model refresh. Move the standalone account card into that detail.
- **New endpoint** opens the OpenAI-compatible form. Codex has no editable URL, API key, or delete action.
- Saved pipeline defaults and stages keep their Codex IDs. New selections use the built-in entry.
- Native Windows startup runs the sidecar and API together. Verify Settings at `http://localhost:5020/app/settings`. Preserve the Docker Unix socket.

## Global constraints

- Branch `feat/builtin-codex-endpoint` starts from `39661a6` in the attached worktree. Primary `main` contains overlapping uncommitted work. Reconcile it before integration.
- Keep Codex credentials in a dedicated Codex home outside Git. Keep the separate loopback capability token out of logs, command-line values and config files.
- Use separate databases, ports and Docker volumes for validation. Preserve existing local data. No public Codex listener.

## Review focus

1. Legacy default and stage IDs both survive editor round-trips and runtime dispatch.
2. A saved HTTP endpoint may already own `builtin:codex`. Preserve it and allocate a stable alternative.
3. Missing listener, rejected token, and stalled protocol initialization all fail within the connection deadline.
4. An occupied API or sidecar port must never cause the launcher to stop another process.
5. A late model response must never populate a different endpoint's detail.

## Task 1 — Provision and protect Codex

**Files**

`src/virtua-agent-api/VirtuaAgent.Api/ModelEndpoints/{SqliteModelEndpointStore,ModelEndpointModels,ModelEndpointsEndpoint}.cs` and `src/virtua-agent-api/VirtuaAgent.Tests/{SqliteModelEndpointStoreTests,ModelEndpointsEndpointTests}.cs`.

**Interface**

Existing list/get methods plus `ModelEndpointDto.BuiltIn` serialized as `built_in`.

- [x] Add `InitializeProvisionsCodexWithoutOverwritingHttpEndpoint`. Assert one row on a fresh database after repeated initialization, including two store instances. Seed two legacy Codex rows and verify both IDs resolve. Seed an HTTP `builtin:codex` row in a separate database and verify its settings plus a distinct, stable Codex ID.
- [x] Replace the existing Codex POST success test. Assert GET returns exactly one `built_in: true` Codex descriptor named `Codex`, plus unchanged legacy descriptors. Assert new Codex aliases, overwriting a saved Codex ID, and deleting one return 409 with `managed_codex_endpoint`. Verify model lookup works through both canonical and legacy IDs and HTTP CRUD still works.
- [x] Run the focused tests. Confirm the new expectations fail before implementing.
- [x] In `SqliteModelEndpointStore.InitializeAsync`, provision a Codex row in the existing transaction only if none exists. Prefer `builtin:codex` and use the existing generated ID format on collision. In `ModelEndpointsEndpoint.ListAsync`, identify the ordinal-lowest Codex ID as the canonical entry and set its display name and `built_in` marker. Keep all existing rows readable and guard Codex writes at the HTTP boundary. Keep the dispatcher and ID lookup paths.
- [x] Run `dotnet test src/virtua-agent-api/VirtuaAgent.slnx -p:UseAppHost=false --filter 'FullyQualifiedName~ModelEndpointsEndpointTests|FullyQualifiedName~SqliteModelEndpointStoreTests|FullyQualifiedName~PipelineExecutorTests'`. Expect zero failures. Commit as `feat: provision built-in Codex endpoint`.

## Task 2 — Combine account controls and models

**Files**

`src/virtua-agent-app/src/{App,CodexAccountPanel}.tsx` and `src/virtua-agent-app/src/types.ts`.

**Interface**

`ModelEndpoint.built_in` and `endpointSelectData(endpoints: ModelEndpoint[], currentEndpointId?: string | null)`.

- [x] In `SettingsPage()`, list the canonical Codex entry and HTTP endpoints. When Codex is selected, show the existing account actions and model refresh in one detail panel. Enable refresh when connected. Invalidate model results when account or selection changes, and discard late responses. Keep **Retry** and explain the native startup failure on the unavailable state. Remove the type picker and Codex edit fields from the HTTP form.
- [x] In pipeline selectors, list the canonical entry and HTTP endpoints. Include a legacy ID as **Codex (saved)** only if already selected by that specific default or stage. Preserve the ID value, inherited selection, and reasoning effort. Keep the full endpoint collection for lookup.
- [x] Run `npm ci --prefix src/virtua-agent-app` and `npm run build --prefix src/virtua-agent-app`. In a browser with a temporary upgraded database, check one Codex row, HTTP create/edit, legacy default and stage ID round-trips, and switching selection during a delayed model refresh. Repeat the Codex detail check when connected. Commit as `feat: combine Codex account and endpoint settings`.

## Task 3 — Connect the native Windows sidecar

**Files**

`src/virtua-agent-api/VirtuaAgent.Api/Codex/{CodexOptions,CodexAppServerConnection,CodexAccountManager}.cs` and `src/virtua-agent-api/VirtuaAgent.Tests/CodexAccountEndpointTests.cs`.

**Observed**

The Windows API returned `unavailable` at port 5020. It was started by `dotnet run` alone and used the Compose socket default `/run/codex/app-server.sock`. Docker CLI was absent from PATH. Native Codex CLI `0.172.0` rejected a temporary Unix socket directory as non-private. Its authenticated loopback WebSocket accepted the upgrade and `initialize`. The CLI listen argument takes `ws://127.0.0.1:PORT` without a trailing slash.

**Interface**

Nullable `CodexOptions.WebSocketUrl` and `CodexOptions.WebSocketTokenFile`. Existing Unix configuration remains the default.

- [x] Add a loopback test server. Assert a valid Bearer token permits upgrade, initialization and `account/read`, producing `disconnected` for a null account. Wrong or missing token, stopped listener, and stalled initialization must return bounded `unavailable` responses. Reject non-loopback configuration before dialing and assert tokens stay out of responses and diagnostics. Keep the Unix fixture.
- [x] Run `dotnet test src/virtua-agent-api/VirtuaAgent.slnx -p:UseAppHost=false --filter 'FullyQualifiedName~Codex'`. Confirm the new transport tests fail.
- [x] In `OpenInitializedAsync(CodexOptions, CancellationToken)`, allow an explicit `ws` URL on numeric loopback only, with no userinfo, query, fragment, or custom path. Read a nonblank token from the configured file, send it in the Authorization header, and use `SocketsHttpHandler.UseProxy = false`. Retain the existing Unix callback when the URL is absent. Apply the linked timeout through the upgrade and `initialized` notification. Pass sanitized failure categories to the account diagnostics for configuration, refused connection, rejected upgrade and initialization failures.
- [x] Rerun the Codex tests. Expect zero failures. Commit as `fix: connect to authenticated Windows Codex sidecar`.

## Task 4 — Launch and troubleshoot both processes

**Files**

Create `scripts/Start-Local.ps1`. Update the **Run** and **Codex Subscription Endpoints** sections in `README.md`.

- [x] Implement `Start-Local.ps1 -Port 5020 -CodexPort 5021` with those defaults. Resolve the Windows executable or npm-installed CLI, and verify its help exposes capability-token flags. Check both ports and report a conflicting PID before starting anything. Create a per-launch random token file under an ACL-protected user-private directory in `%LOCALAPPDATA%\VirtuaAgent`. Keep the dedicated `CODEX_HOME` across starts.
- [x] Start `codex app-server --listen ws://127.0.0.1:<CodexPort> --ws-auth capability-token --ws-token-file <path>`. Launch `dotnet run --no-launch-profile --urls http://localhost:<Port>` from the API project directory so the relative SQLite path resolves as before. Scope `ASPNETCORE_ENVIRONMENT=Development`, `Codex__WebSocketUrl`, `Codex__WebSocketTokenFile`, and absolute `Codex__WorkingDirectory` to the API child. Check for a built UI and print the existing build command if missing. Poll account readiness with a deadline. On failure or shutdown, remove the temporary token and stop only this launcher's child process trees.
- [x] Document startup and troubleshooting for missing CLI, port collision, unreadable token, rejected handshake, and stalled initialization. Explain that `disconnected` means the sidecar is reachable and ready for login. For Docker use `docker compose ps`, `docker compose logs --tail 50 codex api`, and `docker compose exec api test -S /run/codex/app-server.sock`. Remove manual Codex endpoint creation from the README.
- [x] Verify that occupied ports leave unrelated listeners alive and failed startup cleans up owned children and its token. Stop the owned test sidecar while the API is up, verify Settings reports unavailable, then restart with the same test token and confirm **Retry** recovers. Run at port 5020, open Settings in the Windows default browser, and verify HTTP 200 plus `disconnected` or `connected` from `/v1/codex/account`. With user-completed device login, verify `connected` and model refresh. If Docker is available, smoke-test its Unix path using a separate Compose project, port and volumes. Report runtime checks that could not run.
- [x] Run `dotnet test src/virtua-agent-api/VirtuaAgent.slnx -p:UseAppHost=false`, `npm run build --prefix src/virtua-agent-app`, and `git diff --check`. Commit as `feat: add native Windows startup for Codex sidecar`.

## Verification record

- Endpoint tests failed before provisioning and marking the canonical row. Coverage includes competing store initializers, the reserved ID collision, and protected Codex aliases.
- Chrome automation used an upgraded test database. It verified one Codex row, HTTP endpoint create/edit, late refresh isolation, and preservation of both legacy IDs. The connected layout used a scripted account response.
- Windows Codex CLI `0.172.0` served authenticated WebSocket traffic on 127.0.0.1. An unauthenticated upgrade returned HTTP 401. Port collision, sidecar stop and restart, and launcher cleanup after API startup failure passed.
- The worktree app was opened in Windows Chrome at port 5020 with its own database. Settings returned HTTP 200 and the live account returned `disconnected`. Device sign-in and live model discovery require the user's sign-in. Docker runtime verification requires Docker CLI and engine.
- The final suite uses a separate .NET artifact directory because the running Windows API locks its normal output files.
