# Settings endpoint model loading

- Settings opens with no endpoint selected, even when only Codex exists or an endpoint is marked default.
- The endpoint list and **New endpoint** button remain available. The detail panel says **Select an endpoint to view its settings and models.**
- Selecting a saved endpoint loads its live model list once. Codex loads models after its account reports **Connected**.
- **Refresh models** fetches an updated list. A failed automatic fetch leaves manual retry available.
- Model lists live in the page. Settings starts with no selection after a reload.
- A new unsaved endpoint makes no discovery request. Saving opens the saved endpoint. Deleting returns the panel to the unselected state.
- Use existing endpoints and dependencies. Global routing and pipeline configuration are outside this change.
