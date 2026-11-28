# UI-Managed Default Upstream Implementation Plan

> For agentic workers. Use `superpowers:executing-plans` for inline execution or `superpowers:subagent-driven-development` if the user chooses delegation. Track steps with the checkboxes below.

**Goal**

Let users choose and change the global OpenAI-compatible upstream when saving an endpoint in Settings, with changes effective immediately.

**Architecture**

Store one saved endpoint ID under `default_upstream_endpoint_id` in SQLite `app_settings`. The endpoint store saves the endpoint and setting in one transaction and resolves the current endpoint record for runtime use. Model discovery, direct chat, and pipeline stages use that selection when their request or pipeline supplies no endpoint.

**Tech stack**

C# and .NET 10, SQLite, xUnit, React, TypeScript, Mantine, Docker Compose, Gitea Actions.

**Spec**

[Approved behavior](#approved-behavior), based on the revised Settings mockup and its save semantics.

## Approved behavior

- In **Settings → Model endpoints**, put **Use as default upstream** next to **Save endpoint** on the OpenAI-compatible create/edit form. Show a **Default upstream** badge on the active endpoint row.
- Checking the box and saving selects that endpoint. Unchecking and saving the current default clears it. Choosing a new default replaces the single saved ID. The endpoint records and model records contain no stored default flags.
- Direct chat uses its explicit request endpoint first. Pipelines use the stage endpoint, then the pipeline endpoint, then the global default. Each pipeline still chooses its own model.
- `GET /v1/models` combines models from the current global default with saved pipelines. Without a selection it succeeds with local pipeline models. Chat and stages that need an upstream return clear setup guidance.
- Settings owns the global endpoint. Production and development startup have no URL default or fallback.

## Global constraints

- Work on `feat/ui-default-upstream` from `0f3a71e`. Reconcile overlapping local work before merging into the primary checkout.
- Keep the contract for explicit endpoint IDs and Codex pipeline stages. Only `openai_compatible` endpoints are eligible for the global default.
- Preserve stored endpoint IDs, API keys, pipelines and existing app settings. Use temporary SQLite files, mock upstreams and separate Compose state for verification.
- Keep request and model discovery timeouts independent of the upstream selection. Apply the same endpoint credentials and URL rules to default and explicit calls.

## Review focus

1. Old clients or editor forms that leave the checkbox untouched must preserve another client's new default. Cover omitted values and conditional clear in Task 1.
2. Competing saves, a failed settings write, and deletion of the default must preserve a valid singleton selection. Cover SQLite write ordering and rollback in Task 1.
3. Deployment upgrade starts with no selected upstream. Local models and explicit routes still work. Cover fresh and upgraded stores and no-default routing in Tasks 1–2.
4. Streaming chat and pipelines need a clear error and terminal trace when a route requires an unset default. Cover JSON and SSE in Task 2.
5. Switching defaults and changing the default URL must refresh routing immediately without a stale badge or credential mix-up. Cover backend requests and browser readback in Tasks 2–3.

## Task 1 — Persist the endpoint selection atomically

**Files**

`src/virtua-agent-api/VirtuaAgent.Api/ModelEndpoints/{IModelEndpointStore,ModelEndpointModels,SqliteModelEndpointStore,ModelEndpointsEndpoint}.cs`, `src/virtua-agent-api/VirtuaAgent.Api/Settings/SqlitePipelineSettingsStore.cs`, and a shared app settings schema constant in `src/virtua-agent-api/VirtuaAgent.Api/Storage/SqliteAppSettingsSchema.cs`. Test in `src/virtua-agent-api/VirtuaAgent.Tests/{SqliteModelEndpointStoreTests,ModelEndpointsEndpointTests}.cs`.

**Interfaces**

`IModelEndpointStore.GetDefaultUpstreamAsync(CancellationToken cancellationToken = default): Task<ModelEndpointDefinition?>`. Existing `SaveAsync(SaveModelEndpointRequest, CancellationToken)` gains nullable `UseAsDefaultUpstream` under JSON `use_as_default_upstream`. `ModelEndpointDto.IsDefaultUpstream` uses `is_default_upstream` and is derived for list/save responses.

- [x] Add `SaveDefaultUpstreamSupportsGeneratedIdsAndPreservesOtherSettings`. Open a legacy on-disk fixture, assert no inferred default, create an HTTP endpoint with the flag true, and reopen the DB. Assert its generated ID is selected and the old pipeline protocol, endpoint rows and other settings remain.
- [x] Add `DefaultUpstreamChangesAreAtomicAndConditional`. Promote A then B, edit or clear A and assert B stays selected, omit the flag when editing B and assert it stays selected, then uncheck B and assert no selection. Repeat promotion from two store instances and assert one selected row. Delete the selected endpoint and assert the setting clears. Inject a SQLite trigger that fails the settings upsert and assert the endpoint edit and previous default are both preserved.
- [x] Add `EndpointResponsesDeriveTheDefaultBadge`. Assert POST/GET report a single default and neither returns the API key. Assert the managed Codex POST still returns HTTP 409 `managed_codex_endpoint` when asked to become default. Legacy POST without the field preserves the selection.
- [x] Run `dotnet test src/virtua-agent-api/VirtuaAgent.slnx -p:UseAppHost=false --filter 'FullyQualifiedName~SqliteModelEndpointStoreTests|FullyQualifiedName~ModelEndpointsEndpointTests'`. Confirm the new contract fails.
- [x] Initialize `app_settings` idempotently from either store using the shared schema. Have `GetDefaultUpstreamAsync` join the setting to the latest `openai_compatible` endpoint row in one query. In the save transaction, true upserts the generated or existing ID, false deletes only if the current value equals that ID, and null leaves the setting untouched. Clear the setting in the delete transaction only if it points at the deleted endpoint. Consider a missing or ineligible saved target unset.
- [x] Project the badge from the selected ID in `ModelEndpointsEndpoint.ListAsync` and `SaveAsync`. Continue returning existing endpoint DTO fields. Update any test doubles that implement `IModelEndpointStore`.
- [x] Rerun the focused tests. Expect zero failures. Commit as `feat: persist default upstream selection with endpoint saves`.

## Task 2 — Route model discovery and chat through Settings

**Files**

`src/virtua-agent-api/VirtuaAgent.Api/Endpoints/{ModelsEndpoint,ChatCompletionsEndpoint}.cs`, `src/virtua-agent-api/VirtuaAgent.Api/Orchestration/PipelineExecutor.cs`, `src/virtua-agent-api/VirtuaAgent.Api/Upstream/{IOpenAiCompatibleUpstreamClient,OpenAiCompatibleUpstreamClient,UpstreamOptions}.cs`, `src/virtua-agent-api/VirtuaAgent.Api/{Program.cs,appsettings.json}`. Extend the corresponding `ModelsEndpointTests`, `ChatCompletionsEndpointTests`, `PipelineExecutorTests` and `OpenAiCompatibleUpstreamClientTests` in `src/virtua-agent-api/VirtuaAgent.Tests`.

**Interfaces**

Consume `GetDefaultUpstreamAsync` from Task 1. Use the existing upstream client overloads that take `ModelEndpointDefinition` and the existing `ModelEndpointDispatcher` for pipeline stages. No-default chat error code is `default_upstream_not_configured` with message `Set a default upstream endpoint in Settings or specify an endpoint.`

- [x] Add `ModelDiscoveryWorksWithoutADefaultAndTracksEndpointEdits`. Assert HTTP 200 and local model IDs with no upstream request when unset. Select A and see its live IDs plus local models. Edit A's URL and key, then promote B, using the same running server. Assert requests visit the expected URL with the correct endpoint's credentials each time. Keep existing upstream failure status for a configured endpoint that fails.
- [x] Add `DirectChatUsesCurrentDefaultUnlessExplicit` and `PipelineUsesStageThenPipelineThenGlobalEndpoint`. Cover streaming and ordinary requests, explicit unknown IDs failing without fallback, and an explicit Codex stage working with no global default. Assert the resolved default endpoint ID appears in the stage trace. Promote a different endpoint between two fallback stages and assert the current run keeps its snapshot while the next run picks up the change.
- [x] Add `MissingDefaultReturnsSetupErrorAndTerminatesRun`. Assert direct chat without an endpoint returns HTTP 400 even when `stream: true`. For a stage that requires the default, assert a JSON error for ordinary chat, the same code in an SSE error frame plus `[DONE]` for a started stream, and a failed trace in both cases.
- [x] Run the focused endpoint/executor/transport test classes with `dotnet test src/virtua-agent-api/VirtuaAgent.slnx -p:UseAppHost=false --filter 'FullyQualifiedName~ModelsEndpointTests|FullyQualifiedName~ChatCompletionsEndpointTests|FullyQualifiedName~PipelineExecutorTests|FullyQualifiedName~OpenAiCompatibleUpstreamClientTests'`. Confirm red.
- [x] Have `ModelsEndpoint.ListAsync` use the saved global endpoint or pass an empty `ModelListResponse` to `PipelinePresetCatalog.AddToAsync`. Direct chat resolves the global endpoint when the request has none, before starting SSE. Snapshot the global endpoint at the first pipeline stage that needs it and reuse it for the rest of the run. Keep stage then pipeline precedence. Extend the existing validation error path to preserve code and failed trace after SSE starts.
- [x] Remove the deployment-address transport path. Drop `UpstreamOptions.BaseUrl`, the HttpClient base address and the default appsettings URL. Remove obsolete no-endpoint client overloads and adapt affected fixtures to provide explicit or saved default endpoints. Keep existing endpoint URL, auth and timeout handling.
- [x] Rerun the focused suite. Expect zero failures. Commit as `feat: route default requests through the saved upstream`.

## Task 3 — Put the default checkbox in the endpoint editor

**Files**

`src/virtua-agent-app/src/{App.tsx,types.ts}`. Reuse the JSON helpers in `src/virtua-agent-app/src/api.ts`.

**Interfaces**

`ModelEndpoint.is_default_upstream: boolean` and `SaveModelEndpointRequest.use_as_default_upstream?: boolean`.

- [x] Add **Use as default upstream** beside **Save endpoint** in the existing OpenAI-compatible form. Start unchecked for new endpoints and derive the initial edit state from the response badge. Submit true or false only when changed, and omit the field on ordinary edits. Keep Codex's account/model pane. After save or delete, reread endpoints and show the badge on the active row.
- [x] Run `npm ci --prefix src/virtua-agent-app` and `npm run build --prefix src/virtua-agent-app`. In a browser against a temporary database, create with the box checked, promote another saved endpoint, save an unrelated edit without moving the badge, clear the current selection, and reload after each change. Verify no checkbox on Codex, no duplicate badge, and the model editor sees the updated catalog after refresh. Commit as `feat: set default upstream from the endpoint editor`.

## Task 4 — Remove the deployment URL and verify the upgrade

**Files**

`.gitea/workflows/deploy.yaml`, `docker-compose.yml`, and `README.md`.

- [x] Remove `UPSTREAM_BASE_URL` from workflow-generated `.env` and `Upstream__BaseUrl` from Compose. Keep the deployment timeout setting. Document using **Use as default upstream** when creating or editing the first endpoint. An upgraded DB starts with no default and keeps its saved endpoints, including `vewlix-llamacpp`.
- [x] Run `dotnet test src/virtua-agent-api/VirtuaAgent.slnx -p:UseAppHost=false`, `npm run build --prefix src/virtua-agent-app`, and `git diff --check`. Run `docker compose config` on a host with Compose and confirm the API service has no upstream URL setting.
- [x] Use a separate Compose project, test ports and temporary volumes to verify old DB behavior. With a stale `UPSTREAM_BASE_URL` present in the shell, confirm no-default `GET /v1/models` returns saved models. Select and change a test endpoint through Settings and verify `/v1/models` switches without a container restart. Confirm existing Codex discovery still uses the explicit endpoint. Commit as `chore: remove the deployment default upstream URL`.
- [ ] During an authorized production rollout, verify the saved endpoints and pipeline count. Select the intended default from the app with operator approval, then verify live `/v1/models` responds within the UI's 8-second discovery timeout. Report any remaining unset default or unverified live route.
