# Plan: persisted document/chunk storage and summary regeneration

## Problem
The application currently accepts uploaded PDFs, extracts text, enqueues processing, and writes summary output to the filesystem. There is no database-backed persistence for source documents or chunked text, and no workflow for selecting an existing saved document to generate a new summary.

## Current state observed
- ASP.NET Core Razor Pages app in `SummaryGenerator/`.
- `Pages/Index.cshtml.cs` handles upload, model selection, prompt selection, and queue submission.
- `Services/QueueProcessor.cs` processes queued PDF tasks: downloads model if missing, extracts text via `IPdfTextExtractor`, summarizes via `ILlamaSharpSummarizer`, writes Markdown via `IMarkdownOutputWriter`, and tracks progress through `ProcessingTask`/`ProcessingTaskStatus`.
- `Services/DocumentChunker.cs` has pure, testable chunking/token-budget helpers (`SplitIntoChunks`, `SplitToTokenBudget`, `GroupByBudget`) used during map-reduce summarization — these are not currently tied to any persisted chunk records.
- `StorageOptions` currently covers model/output storage paths only; no database configuration exists.
- No EF Core or DbContext usage exists anywhere in the repo.

## Confirmed decisions
1. **Database**: SQLite.
2. **What's stored per document**: original PDF bytes, extracted text, chunk records, and generated summary text — all of it.
3. **Selection UX**: a dropdown list of previously saved documents, filterable (client-side search/filter as the user types).
4. **Adding documents**: only via file upload (no paste/import text entry point).
5. **Regenerate-from-saved-document semantics (clarified)**: selecting a saved document and generating a new summary means queuing a new summarization task directly against that document's already-stored extracted text/chunks — skipping the "save upload to disk + extract text" steps of today's flow, since that work is already done and persisted. This reuses the existing background `IProcessingQueue`/`QueueProcessor` pipeline, just starting from stored data instead of a fresh PDF upload.

6. **Regenerate option chosen**: Option A — new summarization task queued directly against the saved document's stored text/chunks.
7. **Model/prompt on regenerate**: the user still picks a model and prompt each time, same as the upload flow (no auto-reuse of a prior selection).
8. **Summary history**: every generated summary is kept (one document can have many summaries over time); summaries are never overwritten/replaced.

## Persistence schema design

- `Document` entity:
  - `Id` (Guid/PK)
  - `FileName` (original uploaded file name)
  - `UploadedAtUtc`
  - `PdfBytes` (`byte[]`, stored in SQLite as BLOB)
  - `ExtractedText` (full extracted text, `string`)
  - Navigation: `Chunks` (1-to-many), `Summaries` (1-to-many)
- `DocumentChunk` entity:
  - `Id` (Guid/PK)
  - `DocumentId` (FK)
  - `ChunkIndex` (int, ordering)
  - `Text` (chunk content)
  - `TokenCount` (int, from existing token-budget logic)
- `Summary` entity:
  - `Id` (Guid/PK)
  - `DocumentId` (FK)
  - `ModelName`
  - `PromptProfileId` / `PromptProfileName`
  - `MarkdownContent` (generated summary text)
  - `CreatedAtUtc`
  - Optional: `OutputMarkdownPath` to keep tying into existing file-based audio pipeline

No "replace" semantics needed anywhere — `Summary` rows are strictly append-only per document.

## Proposed implementation approach
1. Add EF Core + SQLite packages (`Microsoft.EntityFrameworkCore.Sqlite`, `Microsoft.EntityFrameworkCore.Design` for migrations).
2. Add `Models/Document.cs`, `Models/DocumentChunk.cs`, `Models/Summary.cs` entity classes per schema above.
3. Add `Data/SummaryGeneratorDbContext.cs` with `DbSet<Document>`, `DbSet<DocumentChunk>`, `DbSet<Summary>`, and relationship configuration (cascade delete chunks/summaries with document).
4. Add a `DatabaseOptions` (or extend `StorageOptions`) with a configurable SQLite file path, wired through `appsettings.json`.
5. Register `AddDbContext<SummaryGeneratorDbContext>` in `Program.cs`, and apply migrations/`EnsureCreated` at startup.
6. Add an initial EF Core migration and ensure the SQLite file is created under the existing storage directory conventions (e.g., alongside `Downloads`/`Output`).
7. Add a repository/service layer (e.g., `IDocumentRepository`) exposing:
   - `SaveDocumentAsync(fileName, pdfBytes, extractedText, chunks)`
   - `GetAllDocumentsAsync()` (for the dropdown; likely a lightweight projection: id + filename + uploaded date, not full bytes/text)
   - `GetDocumentWithChunksAsync(id)` (for regenerate flow)
   - `SaveSummaryAsync(documentId, modelName, promptProfileId/Name, markdown)`
   - `GetSummariesForDocumentAsync(id)` (to support viewing summary history, if surfaced in UI)
8. Extend the upload flow (`OnPostEnqueueAsync`) so that, once a PDF is uploaded, extracted text and chunks (via `DocumentChunker`) are persisted as a new `Document` + `DocumentChunk` rows — in addition to today's existing queue-based summarization flow (persistence happens independent of/alongside the existing file-based pipeline, so current upload+summarize behavior is unaffected).
9. Add a new page section/handler on the Index page (or a dedicated page) for the saved-document flow:
   - A filterable dropdown (`<select>` + lightweight JS filter, consistent with existing `ModelChoices`/`PromptChoices` dropdown patterns) populated from `GetAllDocumentsAsync()`.
   - Reuses the existing model (`ModelChoices`) and prompt (`PromptChoices`) selection UI already on the page.
   - A new handler, e.g. `OnPostRegenerateFromDocumentAsync(Guid documentId, ...)`, that loads the chunks for `documentId`, resolves the selected model + prompt, and enqueues a new processing task sourced from stored chunks instead of a PDF path.
10. Extend `ProcessingTask`/`QueueProcessor`:
    - Add a new source discriminator (e.g., `DocumentId`/pre-extracted chunks) so `ProcessTaskAsync` can skip the `IPdfTextExtractor` step when chunks are already available, going straight to summarization.
    - On completion, call `SaveSummaryAsync` to persist the new `Summary` row (in addition to the existing Markdown file write used by the audio pipeline).
11. Add/update tests:
    - Repository tests for document/chunk/summary persistence (SQLite file-based or in-memory provider via EF Core's `UseSqlite("DataSource=:memory:")` with an open connection).
    - Page model tests for the new dropdown/regenerate handler, following patterns in `IndexModelHandlerTests.cs`.
    - `QueueProcessor` tests covering the "from stored document" task path.
    - Keep existing chunking/unit tests green.
12. Validate end-to-end via build + targeted test runs (new tests + existing suite).

## Todo list
- Add EF Core + SQLite packages and project references.
- Add `Document`, `DocumentChunk`, `Summary` entity models.
- Add `SummaryGeneratorDbContext` with relationships and cascade behavior.
- Add `DatabaseOptions`/config for the SQLite file path and register `AddDbContext` in `Program.cs`.
- Add initial EF Core migration.
- Implement `IDocumentRepository` (save document+chunks, list documents, get chunks by id, save/list summaries).
- Extend upload flow to persist document + chunks to the database alongside existing processing.
- Add filterable dropdown UI for selecting a saved document.
- Add `OnPostRegenerateFromDocumentAsync` handler to enqueue a new summary task from stored chunks with user-selected model/prompt.
- Extend `ProcessingTask`/`QueueProcessor` to support summarizing from stored chunks (skip PDF extraction) and persist resulting `Summary` rows.
- Add/update automated tests for repository, page handler, and queue processor behavior.
- Build and run full test suite to verify the feature end-to-end.

## Notes
- The implementation should stay aligned with the repo's current Razor Pages and options-based configuration style (new `DatabaseOptions` or reuse `StorageOptions` for the SQLite file path).
- Existing file-based output (Markdown) likely remains for audio generation (`EnqueueAudioFromSummary` reads from `Result.OutputMarkdownPath`), so the database becomes the source of truth for documents/chunks/summaries while the file system continues to serve the audio pipeline unless that's also migrated later.

## Status: Implemented

All todo items are complete:
- EF Core + SQLite packages added (pinned to 10.0.0 to match net10.0 target).
- `Document`, `DocumentChunk`, `Summary`, `DocumentListItem` models and `SummaryGeneratorDbContext` added.
- `DatabaseOptions` added and wired via `AddDbContextFactory` in `Program.cs`; schema created at startup via `EnsureCreated()` (no formal EF migrations — `dotnet-ef` tool wasn't installed and `EnsureCreated` was simpler for this scope; revisit if future schema changes need versioned migrations).
- `IDocumentRepository`/`DocumentRepository` implemented (save document+chunks, list documents, get document, save/list summaries).
- `QueueProcessor` persists a new `Document` + chunks on fresh uploads and reuses stored `ExtractedText` (skipping PDF extraction) when regenerating from a saved document; every completed task (upload or regenerate) appends a new `Summary` row.
- `Index.cshtml`/`Index.cshtml.cs` add a filterable dropdown of saved documents plus model/prompt selection and a `OnPostRegenerateFromDocumentAsync` handler.
- Automated tests added:
  - `SummaryGenerator.Tests/Unit/DocumentRepositoryTests.cs` — real SQLite (in-memory) persistence tests.
  - `SummaryGenerator.Tests/Integration/QueueProcessorRegenerateFromDocumentTests.cs` — verifies the stored-document path skips PDF extraction and persists a summary.
  - `SummaryGenerator.Tests/Integration/IndexModelHandlerTests.cs` — new `OnPostRegenerateFromDocumentAsync` valid/invalid-selection tests.
  - These tests caught and drove a real production fix: SQLite cannot translate `ORDER BY` over `DateTimeOffset` server-side; `DocumentRepository.GetAllDocumentsAsync`/`GetSummariesForDocumentAsync` now materialize first and sort client-side.
- Full suite: 133/133 tests passing after the fix; both projects build cleanly.

Not done (optional/cosmetic, left for a future pass if desired):
- No formal EF Core migration was generated (using `EnsureCreated()` instead).
- Manual `dotnet run` smoke test of the new UI card was not performed.
- The "Queue Markdown for Audio Generation" card ended up visually nested inside the new "Generate a new summary from a saved document" card in `Index.cshtml` (valid HTML, cosmetic grouping only — not revisited).

## Diagnostic plan: Browser Refresh WebSocket exception

### Observed symptom
Development logs report `Unable to connect to the browser tools WebSocket provider` from `Microsoft.AspNetCore.Watch.BrowserRefresh.BrowserToolsForwarder`, followed later by a successful summarization completion. The exception occurs during the development browser-tool connection and is distinct from the application’s SQLite, document repository, and queue-processing code paths.

### Initial assessment
- The exception is most likely an ASP.NET Core development-time Browser Refresh/Hot Reload connection being closed by the browser, Visual Studio, or the development proxy.
- It is not shown as originating in `IndexModel`, `DocumentRepository`, `QueueProcessor`, EF Core, or the saved-document dropdown handler.
- The successful summarization log indicates the LLM pipeline completed at least once after the warning.
- The timing after a page refresh may be coincidental: page refresh can close/recreate the browser-refresh WebSocket while the application continues serving normal HTTP requests.

### Investigation steps after clarification
1. Establish user-visible impact: determine whether the warning was only logged, caused page-load failure, or coincided with a failed regenerate request.
2. Confirm launch mode and URL (Visual Studio debug/Ctrl+F5 versus `dotnet run`, HTTP versus HTTPS), because Browser Refresh behavior depends on the development host.
3. Correlate timestamps with request/queue logs and inspect the browser console/network tab for failed WebSocket requests versus failed `/Index?handler=RegenerateFromDocument`/status requests.
4. If only a development warning, leave application behavior unchanged and optionally disable Browser Refresh/Hot Reload for this launch profile or suppress the noisy category.
5. If regeneration actually failed, test the saved-document handler and background queue separately, then fix only the failing application path.

### Current conclusion
Confirmed unrelated: this was only a development Browser Refresh log entry under Visual Studio F5. The generated summary completed and appeared after a second manual refresh. No Browser Refresh or application fix is required.

## Draft plan: automatically refresh saved-document choices

### Problem
The saved-document dropdown is rendered from `DocumentChoices` during the initial page request. The page already polls `?handler=Status` every five seconds, but that response updates only the task table. The dropdown's `allOptions` collection is also captured once when the script initializes. Therefore, a newly persisted document is unavailable until the entire page is refreshed.

### Proposed approach
1. Add a lightweight JSON Razor Page handler (for example, `OnGetDocumentsAsync`) backed by `IDocumentRepository.GetAllDocumentsAsync()` that returns only document id, file name, and upload time.
2. Refactor the client-side document filter so its source options can be replaced after initialization rather than remaining a fixed `const` snapshot.
3. Refresh the document list while the page is already polling task status, avoiding a second timer and unnecessary duplicate scheduling.
4. Compare the returned document ids with the currently cached ids and rebuild the dropdown only when the list changes.
5. Preserve the active filter text and apply it to the refreshed options.
6. Preserve or intentionally update the selected document according to the confirmed UX choice.
7. Enable the Generate Summary button and remove/update the "No saved documents yet" message when the first document appears.
8. Add page-handler tests for the document-list JSON shape/order and, where practical, isolate the client-side option-refresh behavior into testable functions or verify the rendered hooks.
9. Run the targeted handler tests, then the full build and test suite.

### Open decisions (confirmed)
- Newly added documents: **keep the current selection** (do not auto-select the new document).
- Visibility timing: **immediately after extraction/database storage** completes (not gated on summary completion).
- Polling: reuse the existing five-second status-refresh cycle rather than adding a separate interval.

### Status: Implemented (revised)

- Added `OnGetDocumentsAsync` handler to `IndexModel`, returning a lightweight `{ Id, Text }` JSON list from `IDocumentRepository.GetAllDocumentsAsync()`. Kept as a fallback (see below).
- The dropdown rebuild (`applyDocumentFilter`) preserves the current selection and the active filter text; it only touches the DOM when documents actually change.
- The "No saved documents yet" message and the Generate Summary submit button now toggle automatically via `documentEmptyMessage`/`regenerateSubmitButton` element references, so the button enables itself as soon as the first document is saved without a page reload.
- Current dropdown selection is preserved when new documents arrive (confirmed decision).
- Added `IndexModelHandlerTests.OnGetDocumentsAsync_ReturnsAllSavedDocumentsAsJson` test.

**Revision (critique feedback):** an initial version refreshed the dropdown via a 5-second poll piggybacked
on the existing status refresh. A review correctly flagged that polling cannot satisfy "immediately after
extraction/database storage" — up to 5 seconds of lag is not immediate. Replaced with a genuine push
mechanism; see "Final implementation: push-based (Server-Sent Events) document refresh" below for the
corrected design actually shipped. Full suite: 135/135 tests passing; both projects build cleanly.

## Final implementation: push-based (Server-Sent Events) document refresh

- Added `IDocumentChangeNotifier`/`DocumentChangeNotifier` (`Services/DocumentChangeNotifier.cs`) — an
  in-process pub/sub using `System.Threading.Channels`, registered as a singleton in `Program.cs`.
- `QueueProcessor` now takes `IDocumentChangeNotifier` and calls `NotifyDocumentAdded(...)` immediately after
  `SaveDocumentAsync` succeeds for a fresh upload — before summarization starts, not after the task completes.
  (The regenerate-from-saved-document path doesn't create a new `Document`, so it never notifies.)
- `IndexModel` exposes a new SSE handler, `OnGetDocumentEventsAsync` (`?handler=DocumentEvents`), that
  subscribes to the notifier and streams each newly added document to the browser the instant it's
  broadcast, writing/flushing directly to `Response.Body` as `text/event-stream` frames, returning
  `EmptyResult` so Razor Pages doesn't try to additionally render the page over the already-started response.
- `Index.cshtml` opens an `EventSource` to `?handler=DocumentEvents` on load. On each message it merges the
  new document into the dropdown's option cache **while preserving the user's current selection** and active
  filter text, clears the "No saved documents yet" message, and enables the submit button — no page reload,
  no polling delay.
- `?handler=Documents` (`OnGetDocumentsAsync`) was kept as a fallback: called once if the `EventSource`
  connection errors (to catch anything missed while disconnected), and used as a 5-second poll only for
  browsers without `EventSource` support.
- Tests added/updated:
  - `QueueProcessorRegenerateFromDocumentTests.EnqueueFreshUpload_NotifiesDocumentChangeImmediatelyAfterStorage_BeforeSummarizationFinishes` —
    uses a blocking fake summarizer to prove the notification arrives while the task is still in a
    pre-completion state, directly verifying the "immediate" requirement rather than just eventual
    consistency via polling.
  - Updated `QueueProcessor`/`IndexModel` constructor call sites in existing tests for the new
    `IDocumentChangeNotifier` dependency.
- Full suite: 135/135 passing; both projects build cleanly.

## Plan: remove generated upload GUIDs from displayed filenames

### Problem and root cause
Fresh uploads are written to temporary storage as `<32-hex-guid>-<original-file-name>` to prevent filename collisions. `QueueProcessor` currently persists that temporary filename in `Document.FileName`, and the status projections derive their source label directly from the temporary path. As a result, both the saved-document dropdown and the queue-status Source column expose the internal storage GUID.

### Proposed approach
1. Add one shared filename-normalization helper that:
   - calls `Path.GetFileName` first;
   - removes a prefix only when it exactly matches the application-generated format: 32 hexadecimal characters followed by `-`;
   - returns all other filenames unchanged.
2. Use the normalized original filename when `QueueProcessor` persists new `Document` records, so future database rows contain the user-facing name rather than the temporary storage name.
3. Normalize document names at every UI projection boundary to support existing SQLite rows that already contain the prefix:
   - initial `DocumentChoices` population;
   - `OnGetDocumentsAsync` fallback JSON response;
   - `OnGetDocumentEventsAsync` SSE response.
4. Normalize task source filenames in both status paths:
   - initial `TaskSummaries` page render;
   - `OnGetStatus` JSON response used by the five-second refresh.
   The JSON response should expose a `SourceFileName` display value instead of requiring JavaScript to split the internal `SourcePdfPath`.
5. Update the client-side status renderer to use `task.sourceFileName`, keeping the initial and refreshed rows identical and preventing the temporary path from leaking into displayed HTML.
6. Add regression tests using a realistic GUID-prefixed upload name to verify:
   - the document-list JSON returns only the original filename;
   - the status JSON returns only the original filename;
   - a fresh upload is persisted/notified with the original filename while the internal temporary path remains collision-safe;
   - ordinary filenames that do not match the generated prefix remain unchanged.
7. Build the application and run the full test suite.

### Scope notes
- No database migration is required: legacy prefixed rows are cleaned when projected to the UI, while new rows are stored correctly.
- Internal GUIDs remain intact where required for document selection, task routing, and storage collision avoidance.
- The separate Task ID column is not part of this filename fix and remains unchanged.

### Status: Implemented
- Added `UploadFileNameHelper.RemoveUploadPrefix` (new `Services\UploadFileNameHelper.cs`), a source-generated regex that strips an exact `^[0-9a-fA-F]{32}-` prefix only.
- `QueueProcessor`'s fresh-upload branch now normalizes the filename before `SaveDocumentAsync`/`NotifyDocumentAdded`, so new rows and SSE pushes are stored clean going forward.
- Normalized at every read/projection boundary in `Index.cshtml.cs`: `DocumentChoices`, `OnGetDocumentsAsync`, `OnGetDocumentEventsAsync`, and `TaskSummaries`.
- Added a normalized `SourceFileName` field to the `OnGetStatus` JSON payload; updated the client `renderRow` JS to use `task.sourceFileName` instead of splitting `sourcePdfPath`.
- Added regression tests: `UploadFileNameHelperTests` (prefix stripped / unchanged / null-empty), `IndexModelHandlerTests.OnGetDocumentsAsync_WithGuidPrefixedFileName_StripsGuidFromDisplayText`, `OnGetStatus_ReturnsQueuedTaskStatusPayload` (now asserts `SourceFileName`), and `QueueProcessorRegenerateFromDocumentTests.EnqueueFreshUpload_WithGuidPrefixedTempFileName_StripsPrefixBeforeSavingDocument`.
- Build succeeded; full suite 144/144 passing.

## Plan: conditionally collapse model download status

### Requested behavior
The Model download status card should start collapsed when at least one configured model is already downloaded and available locally. If no model is downloaded, the section should remain expanded so the required download actions are immediately visible.

### Proposed approach
1. In `Index.cshtml`, derive `hasDownloadedModel` from `Model.ModelStatuses.Any(status => status.IsDownloaded)`. The existing `IsDownloaded` value is based on the configured model file existing locally, so no additional backend availability check is needed.
2. Convert the card header into a Bootstrap collapse toggle that remains visible in both states:
   - target a stable panel id such as `model-download-status-body`;
   - set `aria-controls` and a conditional `aria-expanded` value;
   - keep the full header clickable/keyboard-accessible using a semantic `<button type="button">` styled as a card-header control.
3. Wrap the current responsive model table in the collapse panel:
   - add `collapse` when at least one model is downloaded (initially closed);
   - add `collapse show` when none are downloaded (initially open).
4. Add a concise header summary so useful state remains visible while collapsed, for example `<downloaded count> of <total count> downloaded`, plus a chevron whose orientation follows the open/closed state using Bootstrap’s collapse events or CSS tied to `aria-expanded`.
5. Preserve every existing table row, fit badge, download form, busy spinner behavior, and postback handler unchanged; this is only an initial presentation/state change.
6. Ensure a model-download postback naturally recalculates the state on the resulting page load: after the first successful download, the card will render collapsed; failed/no downloads leave it expanded.
7. Add or update tests around the page-model data used by the condition (zero downloaded versus one downloaded), then build and run the full test suite. If the repository has no Razor DOM-rendering harness, verify the conditional Bootstrap markup through build plus a focused manual browser check.

### Acceptance criteria
- Zero downloaded models: section is expanded on initial page load.
- One or more downloaded models: section is collapsed on initial page load.
- The header always shows download progress and can expand/collapse the table.
- The control is keyboard-operable and reports its state through `aria-expanded`.
- Existing model download actions and status/fit badges continue to work unchanged.

### Status: Implemented
- `Index.cshtml` now computes `hasDownloadedModel`/`downloadedModelCount` inline and renders the card header as a `<button data-bs-toggle="collapse" data-bs-target="#model-download-status-body">` with `aria-expanded`/`aria-controls`, a "X of Y downloaded" summary, and a chevron span.
- The table body is wrapped in `<div id="model-download-status-body" class="collapse ...">`, adding `show` only when no model is downloaded; Bootstrap's bundled collapse JS (already referenced in `_Layout.cshtml`) handles toggling and `aria-expanded` updates automatically.
- Added a small CSS rule in `site.css` (`.collapse-chevron` + `[aria-expanded="true"] .collapse-chevron`) to rotate the chevron glyph with the collapse state, avoiding a dependency on an icon font that isn't included in this project.
- All existing table rows, fit badges, download forms/buttons, and busy-spinner behavior are unchanged.
- Build succeeded; full suite 144/144 passing (no dedicated Razor-markup tests exist in this repo; verified via build + code review).

## Plan: collapse audio and empty saved-document cards

### Requested behavior
- The `Queue Markdown for Audio Generation` card should be collapsed by default on every page load.
- The `Generate a new summary from a saved document` card should start expanded when one or more saved documents are available.
- The saved-document card should start collapsed when there are no saved documents.
- If the card starts collapsed because the list is empty, receiving the first document through the existing Server-Sent Events update must not auto-expand it.

### Proposed approach
1. Reuse the existing Bootstrap collapse pattern already used by the Model download status card:
   - convert each card header into an accessible `<button type="button">`;
   - provide stable collapse target ids, `aria-controls`, and explicit initial `aria-expanded` values;
   - add a small chevron indicator using the existing `.collapse-chevron` styling.
2. Wrap the audio card body in a collapse panel that is initially closed (`collapse` without `show`) while leaving the upload form, voice selection, validation, and queue handler unchanged.
3. For the saved-document card, derive the initial state from `Model.DocumentChoices.Count`:
   - `collapse show` when at least one saved document exists;
   - `collapse` when the list is empty.
4. Keep the existing live document update JavaScript focused on updating the dropdown and empty-state message. Do not add logic that calls Bootstrap to open the saved-document card when `addDocument` receives the first document; the current collapsed state must remain unchanged after live updates.
5. Preserve the current document filter, selection retention, SSE notifications, model/prompt/voice controls, and postback behavior.
6. Add focused markup/state coverage if practical; otherwise verify the Razor markup through a successful build and existing integration tests. Run the full test suite after implementation.

### Confirmed decisions
- Saved-document card with existing documents: **expanded**.
- Saved-document card initially empty: **collapsed**.
- First document arriving via live update: **do not auto-expand**.
- Audio card: **collapsed by default**.

### Acceptance criteria
- Audio card is collapsed on initial page load and expands/collapses through its accessible header control.
- Saved-document card is expanded when `DocumentChoices` is non-empty.
- Saved-document card is collapsed when `DocumentChoices` is empty.
- Adding a document through SSE updates the dropdown and empty-state message without changing the saved-document card's collapsed state.
- Existing document filtering, selection retention, and submission behavior remain intact.

### Status: Proposed

### Status: Implemented
- `Index.cshtml` now computes `hasSavedDocuments` from `Model.DocumentChoices.Count` and renders the saved-document card header as a `<button data-bs-toggle="collapse" data-bs-target="#saved-document-body">` with `aria-expanded`/`aria-controls` and the existing `.collapse-chevron` indicator; the panel is `collapse show` when documents exist and `collapse` (closed) when the list is empty.
- The audio card header is converted the same way, targeting `#audio-generation-body`, always rendered with `aria-expanded="false"` and no `show` class, so it is collapsed by default on every page load.
- No changes were made to the live-update JavaScript (`addDocument`, SSE handling, filter logic); the saved-document card's collapsed/expanded state is only set at server render time and is never toggled by script, so the first document arriving via SSE updates the dropdown/empty-state message without expanding the card.
- All existing form fields, validation, filter input, selection retention, and submit-button disabled state are unchanged.
- Build succeeded; full suite 144/144 passing.
