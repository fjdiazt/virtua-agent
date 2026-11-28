# Settings Endpoint Model Loading Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Load the live model list when a user opens an endpoint in Settings.

**Architecture:** Settings distinguishes idle, create, and saved endpoint views. The shared models panel uses the same discovery request for automatic load and manual refresh, and cancels obsolete requests.

**Tech Stack:** React 19, TypeScript, Mantine, Vite, Playwright for an isolated browser check.

**Spec:** [Settings endpoint model loading](../specs/2026-11-28-settings-endpoint-model-loading-design.md)

## Global Constraints

- Settings opens with no endpoint selected, even when only Codex exists or an endpoint is marked default.
- Model lists live in the page. Settings starts with no selection after a reload.
- Use existing endpoints and dependencies. Global routing and pipeline configuration are outside this change.

## Review Focus

- A lone Codex endpoint or a saved default remains unselected on load and reload.
- React Strict Mode still makes one discovery request per selected endpoint.
- A slow response for the previous endpoint cannot populate the current panel.
- Disconnected Codex makes no discovery request. Switching from disconnected to connected enables discovery.
- A Codex discovery failure stays retryable without cycling through account refresh and discovery.

---

## File responsibilities

- `src/virtua-agent-app/src/App.tsx` owns Settings selection and the endpoint editor.
- `src/virtua-agent-app/src/EndpointModels.tsx` owns discovery, cancellation, and the refresh button.
- `src/virtua-agent-app/src/CodexAccountPanel.tsx` gates discovery on account status.
- `.superpowers/settings-models-smoke/settings.spec.cjs` holds the ignored browser regression check.

### Task 1 — Load models after endpoint selection

**Interfaces**

- `SettingsPage()` uses `undefined` for idle, `null` for a new draft, and a saved ID for selection.
- `EndpointModels({ endpointId, onError }: { endpointId?: string; onError?: () => void })` retains both existing props. Its internal `refresh(notifyAccountOnError: boolean): Promise<void>` handles both triggers.
- `listEndpointModels(endpointId: string, signal?: AbortSignal): Promise<string[]>` remains the discovery API.

- [ ] **Write the browser regression.** Use Playwright test fixtures and mock `/v1/**`. Serve `/v1/settings` with `{ built_in_pipeline_protocol: 'test' }`. Serve the endpoint list with built-in `builtin:codex` and an OpenAI-compatible `local` marked default. Record each endpoint-model request as a decoded endpoint ID in `discovery` and each account read in `accountReads`. Return `{ data: [{ id: 'codex-model' }] }` or `{ data: [{ id: 'local-model' }] }` from discovery. Intercept save and delete for draft tests. Implement each named case with these assertions after the listed actions.

  | Test | Action | Assertions |
  | --- | --- | --- |
  | Idle survives reload | Land on Settings with both endpoints, then reload with only Codex in the fixture. After each load, wait for the rows and idle prompt. | `expect(discovery).toEqual([])`, `expect(accountReads).toBe(0)`, `await expect(page.getByText('Select an endpoint to view its settings and models.')).toBeVisible()` |
  | Selection and manual refresh | Open `local` in the Strict Mode dev server. After the badge appears, click **Refresh models** and return a different model ID for that request. | Before refresh, `expect(discovery).toEqual(['local'])`. After refresh, `expect(discovery).toEqual(['local', 'local'])` and `await expect(page.getByText('local-model-updated', { exact: true })).toBeVisible()` |
  | Obsolete request | Hold the `local` discovery response. Select connected Codex, await its badge, then release the old response or observe its cancellation. | `expect(discovery).toEqual(['local', 'builtin:codex'])`, `await expect(page.getByText('codex-model', { exact: true })).toBeVisible()`, `await expect(page.getByText('local-model', { exact: true })).toHaveCount(0)` |
  | Codex connection gate | Select disconnected Codex. After its connect control appears, click **Connect ChatGPT** with a mocked login returning `{ status: 'connected' }`. | Before connection, `expect(discovery).toEqual([])`. After connection, `await expect(page.getByText('codex-model', { exact: true })).toBeVisible()` and `expect(discovery).toEqual(['builtin:codex'])` |
  | Codex failure and retry | Hold the first discovery response, record `initialAccountReads` once that request starts, then return HTTP 502 with `{ error: { message: 'Test discovery failure' } }`. Click **Refresh models** twice, returning 502 and then 200. Keep account status connected throughout. | After automatic failure, `expect(discovery).toEqual(['builtin:codex'])` and `expect(accountReads).toBe(initialAccountReads)`. After manual failure and account reread, `expect(accountReads).toBe(initialAccountReads + 1)` and `expect(discovery).toEqual(Array(2).fill('builtin:codex'))`. After the final retry, `expect(discovery).toEqual(Array(3).fill('builtin:codex'))` and `await expect(page.getByText('codex-model', { exact: true })).toBeVisible()`. |
  | New and delete | Click **New endpoint**, fill the form, and save as `created`. Wait for its model, then delete it. | Before save, `expect(discovery).toEqual([])`. After save and delete, `expect(discovery).toEqual(['created'])` and the idle prompt is visible. |

- [ ] **Verify red.** Use `superpowers:using-git-worktrees` to start from clean `main`. Copy this plan and its spec into the implementation worktree. Install the app with `npm ci --prefix src/virtua-agent-app`. Run `npm run dev --prefix src/virtua-agent-app -- --host 127.0.0.1 --port 5173 --strictPort` in a separate process. Install Playwright only under the ignored test folder.

  ```powershell
  npm install --prefix .superpowers/settings-models-smoke @playwright/test
  Push-Location .superpowers/settings-models-smoke
  npx playwright install chromium
  npx playwright test settings.spec.cjs
  Pop-Location
  ```

  Navigate to `http://127.0.0.1:5173/app/settings`. Expect the idle case to fail on the missing prompt and selection cases to fail on missing automatic results.

- [ ] **Implement the selection states in `App.tsx`.** Remove automatic selection from endpoint-list refresh. Render the idle prompt before the edit/create branch unless a saved endpoint resolves or the user explicitly opened a new draft. Keep save opening the saved endpoint. Set selection to `undefined` after delete. Preserve the default badge and its editor controls.

- [ ] **Implement automatic discovery in `EndpointModels.tsx`.** Schedule one auto-fetch in the endpoint-ID effect with a zero-delay timer. Cleanup clears the timer and aborts any active request, including the Strict Mode probe. Use an Effect Event to call `refresh(false)` from the timer. The button calls `refresh(true)`. Keep the existing abort checks, timeouts, notifications and manual account error callback. Show the empty copy only after loading finishes.

- [ ] **Keep Codex discovery stable during account status reads.** In `CodexAccountPanel.tsx`, expose the endpoint ID when connected except during switch or sign-out. A manual discovery failure may still trigger the existing account status read. If the account stays connected, that read keeps the same models-panel key. Disconnection still clears it. Switching or signing out clears the old account's list.

- [ ] **Verify green.** Rerun `npx playwright test settings.spec.cjs` from the smoke folder and expect six passes. Run `npm run build --prefix src/virtua-agent-app` and `git diff --check` and expect exit code 0. Execute with fixtures and leave live endpoint settings alone.

- [ ] **Commit the implementation.**

  ```powershell
  git add -- src/virtua-agent-app/src/App.tsx src/virtua-agent-app/src/EndpointModels.tsx src/virtua-agent-app/src/CodexAccountPanel.tsx docs/superpowers/plans/2026-11-28-settings-endpoint-model-loading.md docs/superpowers/specs/2026-11-28-settings-endpoint-model-loading-design.md
  git commit -m "feat: load models when opening an endpoint"
  ```
