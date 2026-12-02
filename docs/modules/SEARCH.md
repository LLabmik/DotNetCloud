# DotNetCloud Search (core capability)

> **Type:** Core capability (`DotNetCloud.Core.Search` + the required `dotnetcloud.extraction` worker)
> **Status:** Implemented (Phase 8)
> **License:** AGPL-3.0

---

## Overview

Search is a **core capability**, not a module: it has no user-owned domain and only aggregates other modules' content. The query and indexing code lives in `src/Core/DotNetCloud.Core.Search` and runs in the core process; document extraction runs in the separate, required `dotnetcloud.extraction` worker.

Users type a query and get results from Files, Notes, Chat, Contacts, Calendar, Photos, Music, Video, and Tracks — with visibility scoping so users only see content they are allowed to see.

The capability supports PostgreSQL and SQL Server with provider-specific query optimization, advanced query syntax (phrases, filters, exclusions), and a background indexing pipeline driven by domain events.

## Key Features

| Feature | Description |
| --- | --- |
| **Cross-Module Search** | One query searches Files, Notes, Chat, Contacts, Calendar, Photos, Music, Video and Tracks |
| **Multi-Database Support** | PostgreSQL (`tsvector`/`tsquery`) and SQL Server (`FREETEXT`) |
| **Advanced Query Syntax** | Quoted phrases, `in:module` filter, `type:value` filter, `-exclusion` negation |
| **Visibility Scoping** | Results are filtered by owner and the caller's groups (`SearchVisibilityFilterBuilder`) |
| **Event-Driven Indexing** | Modules publish `SearchIndexRequestEvent`; the core indexes incrementally |
| **Scheduled Reindex** | `SearchReindexHostedService` runs a periodic full reindex |
| **Content Extraction** | Out-of-process worker extracts text from PDF, Office, ODF, RTF, HTML, Markdown and plain text |
| **Snippet Generation** | Context-aware snippets with `<mark>` highlighting (XSS-safe) |
| **Faceted Results** | Result counts per module for sidebar filtering |
| **REST API** | `GET /api/v1/search` and `/api/v1/search/suggest` |
| **Blazor UI** | Global search bar (Ctrl+K), results page with facets |

## Architecture

```
src/Core/
├── DotNetCloud.Core.Search/                 # Query, parser, providers, snippets, visibility
│   ├── SearchQueryService.cs
│   ├── SearchQueryParser.cs
│   ├── SearchVisibilityFilterBuilder.cs
│   ├── PostgreSqlSearchProvider.cs
│   ├── SqlServerSearchProvider.cs
│   └── SnippetGenerator.cs
├── DotNetCloud.Core.Search.Extraction/      # Content extractors + ContentExtractionService
├── DotNetCloud.Core.Search.Extraction.Contracts/  # Extraction gRPC contract
└── DotNetCloud.Core.Search.Extraction.Host/ # Required worker process (dotnetcloud.extraction)

src/Core/DotNetCloud.Core.Server/Services/
├── SearchIndexingService.cs                 # Bounded channel + provider calls
├── SearchEventSubscriber.cs                 # Subscribes to SearchIndexRequestEvent
└── SearchReindexHostedService.cs            # Periodic full reindex
```

### Process Isolation

Querying and indexing run in the core process. The **document extraction worker**
(`dotnetcloud.extraction`) is a required module and runs as a child process launched by
`ProcessSupervisor`, reached over the same Unix-socket/Named-Pipe transport as other modules.

### Indexing Pipeline

```
Module publishes SearchIndexRequestEvent (ModuleId, EntityId, Action)
        │
        ▼
SearchEventSubscriber → SearchIndexingService.EnqueueAsync()
        │
        ▼
Bounded Channel<SearchIndexRequestEvent> (capacity 1000)
        │
        ├── Action == Remove → ISearchProvider.RemoveDocumentAsync()
        │
        └── Action == Index  → resolve IModuleSearchDocumentClient for the module (gRPC)
                              → GetSearchableDocumentAsync(entityId)
                              → optional extraction via IExtractionService
                              → ISearchProvider.IndexDocumentAsync()
```

### Query Pipeline

```
User submits query string (e.g., "quarterly report in:notes -draft")
        │
        ▼
SearchQueryParser.Parse() → ParsedSearchQuery
  • Terms: ["quarterly", "report"]
  • Phrases: []
  • ModuleFilter: "notes"
  • Exclusions: ["draft"]
        │
        ▼
ParsedSearchQuery → Provider-specific query string
  • PostgreSQL: to_tsquery('quarterly & report & !draft')
  • SQL Server: CONTAINS(*, '"quarterly" AND "report" AND NOT "draft"')

        │
        ▼
ISearchProvider.SearchAsync() → SearchResultDto
  • Visibility-scoped (owner + caller's groups)
  • Faceted counts per module
  • SnippetGenerator adds <mark> highlights
```

## Core Abstractions

### Capability Interfaces

| Interface | Tier | Purpose |
| --- | --- | --- |
| `ISearchProvider` | Restricted | Core search operations: index, remove, search, reindex, stats |
| `IContentExtractor` | Restricted | Extract plain text from file/document streams |

Modules expose indexable documents over the `IModuleSearchDocumentClient` gRPC contract; there is no
`ISearchableModule` capability.

### DTOs (`DotNetCloud.Core.DTOs.Search`)

| Type               | Purpose                                                                                       |
| ------------------ | --------------------------------------------------------------------------------------------- |
| `SearchDocument`   | Single indexable item (ModuleId, EntityId, EntityType, Title, Content, OwnerId, Metadata)     |
| `SearchQuery`      | Search request (QueryText, ModuleFilter, EntityTypeFilter, UserId, Page, PageSize, SortOrder) |
| `SearchResultDto`  | Search response (Items, TotalCount, Page, PageSize, FacetCounts)                              |
| `SearchResultItem` | Individual result (ModuleId, EntityId, Title, Snippet, RelevanceScore, Metadata)              |
| `SearchIndexStats` | Index health (TotalDocuments, DocumentsPerModule, LastFullReindexAt)                          |
| `ExtractedContent` | Extraction result (Text, Metadata dictionary)                                                 |

### Events

| Event | Payload | Published When |
| --- | --- | --- |
| `SearchIndexRequestEvent` | ModuleId, EntityId, Action (Index/Remove) | Any module creates/updates/deletes searchable content |

There is no `SearchIndexCompletedEvent`; reindex progress is tracked by `IndexingJob` rows and
`GET api/v1/search/admin/status`.

### Search Sort Order

| Value       | Description                         |
| ----------- | ----------------------------------- |
| `Relevance` | Full-text relevance score (default) |
| `DateDesc`  | Newest first by UpdatedAt           |
| `DateAsc`   | Oldest first by UpdatedAt           |

## Services

### SearchQueryService

Orchestrates query parsing, provider delegation, and result formatting.

- Parses raw query text via `SearchQueryParser`
- Extracts `in:module` and `type:value` filters from parsed query
- Short-circuits on empty or filter-only queries (returns empty result)
- Delegates to `ISearchProvider.SearchAsync()` with constructed `SearchQuery`

### SearchIndexingService

Background queue for processing indexing requests with backpressure.

- Uses `Channel<SearchIndexRequestEvent>` with bounded capacity of 1000
- Fetches `SearchDocument` from the module's `IModuleSearchDocumentClient` (gRPC)
- Runs optional content extraction via `IExtractionService`
- Calls `ISearchProvider.IndexDocumentAsync()`
- Removes entries immediately when the entity no longer exists

### SearchReindexHostedService

Background service for scheduled and on-demand full reindex.

- Reindex interval: 24 hours
- Batch size: 200 documents (`DefaultBatchSize`)
- Per-run timeout: 1 hour
- Records each run as an `IndexingJob` and exposes live progress through `GET api/v1/search/admin/status`

### ContentExtractionService

Orchestrates content extraction from file streams.

- Routes to the appropriate `IContentExtractor` by MIME type
- Truncates extracted content to 100KB max
- Returns `ExtractedContent` with text and metadata

### SearchQueryParser

Parses user input into a structured `ParsedSearchQuery`.

| Syntax        | Example                             | Effect                                       |
| ------------- | ----------------------------------- | -------------------------------------------- |
| Keywords      | `quarterly report`                  | Matches documents containing both terms      |
| Quoted phrase | `"quarterly report"`                | Matches exact phrase                         |
| Module filter | `in:notes`                          | Restricts to Notes module                    |
| Type filter   | `type:pdf`                          | Restricts to entity type                     |
| Exclusion     | `-draft`                            | Excludes documents containing "draft"        |
| Combined      | `"project plan" in:files -template` | Phrase search in Files, excluding "template" |

### SnippetGenerator

Generates context-aware text snippets with search term highlighting.

- Extracts ~60 characters of context around matched terms
- Default max snippet length: 200 characters
- Uses `<mark>` tags for highlighting
- XSS-safe: HTML-encodes content before inserting mark tags

## Content Extractors

| Extractor | Formats |
| --- | --- |
| `PlainTextExtractor` | Plain text, CSV |
| `MarkdownContentExtractor` | Markdown |
| `HtmlContentExtractor` | HTML |
| `RtfContentExtractor` | RTF |
| `PdfContentExtractor` | PDF (PdfPig) |
| `DocxContentExtractor` | DOCX |
| `XlsxContentExtractor` | XLSX |
| `XlsContentExtractor` | XLS |
| `PptxContentExtractor` | PPTX |
| `OdfContentExtractor` | ODT/ODS/ODP |

## Database Providers

### PostgreSQL (`PostgreSqlSearchProvider`)

- Full-text: `tsvector`/`tsquery` with `ts_rank()` for relevance
- Fallback: `ILIKE` for keyword matching
- Phrase search: `<->` (follow-by) operator
- Exclusion: `!` operator in tsquery

### SQL Server (`SqlServerSearchProvider`)

- Full-text: `FREETEXT` / `FREETEXTTABLE` with `RANK` for relevance
- Fallback: `Contains()` with LINQ
- Phrase search: quoted terms in `CONTAINS`
- Exclusion: `AND NOT` in `CONTAINS`

### Database Schema

#### `SearchIndexEntry`

| Column           | Type             | Constraints                            |
| ---------------- | ---------------- | -------------------------------------- |
| `Id`             | `long`           | PK, auto-increment                     |
| `ModuleId`       | `string(50)`     | Required, indexed                      |
| `EntityId`       | `string(64)`     | Required, unique with ModuleId         |
| `EntityType`     | `string(100)`    | Required, indexed                      |
| `Title`          | `string(500)`    | Required                               |
| `Content`        | `string(102400)` | Max 100KB                              |
| `Summary`        | `string(1000)`   | Optional                               |
| `OwnerId`        | `Guid`           | Required, indexed (permission scoping) |
| `OrganizationId` | `Guid?`          | Optional, indexed                      |
| `CreatedAt`      | `DateTimeOffset` |                                        |
| `UpdatedAt`      | `DateTimeOffset` | Indexed                                |
| `IndexedAt`      | `DateTimeOffset` |                                        |
| `MetadataJson`   | `string(4000)`   | Optional, serialized JSON              |

#### `IndexingJob`

| Column               | Type              | Constraints                            |
| -------------------- | ----------------- | -------------------------------------- |
| `Id`                 | `Guid`            | PK                                     |
| `ModuleId`           | `string?`         | Null = global reindex                  |
| `Type`               | `IndexJobType`    | Full / Incremental                     |
| `Status`             | `IndexJobStatus`  | Pending / Running / Completed / Failed |
| `StartedAt`          | `DateTimeOffset?` |                                        |
| `CompletedAt`        | `DateTimeOffset?` |                                        |
| `DocumentsProcessed` | `int`             |                                        |
| `DocumentsTotal`     | `int`             |                                        |
| `ErrorMessage`       | `string?`         |                                        |

## Searchable Modules

Each module publishes `SearchIndexRequestEvent` on CRUD operations and exposes its documents over the `IModuleSearchDocumentClient` gRPC contract:

| Module       | Entity Types         | CRUD Events                                         |
| ------------ | -------------------- | --------------------------------------------------- |
| **Files**    | FileNode             | CreateFolder, Rename, Move → Index; Delete → Remove |
| **Notes**    | Note                 | Create, Update → Index; Delete → Remove             |
| **Chat**     | Message              | Send, Edit → Index; Delete → Remove                 |
| **Contacts** | Contact              | Create, Update → Index; Delete → Remove             |
| **Calendar** | CalendarEvent        | Create, Update → Index; Delete → Remove             |
| **Photos**   | Photo                | Create → Index; Delete → Remove                     |
| **Music**    | Track, Artist, Album | IndexFile → Index; Delete → Remove                  |
| **Video**    | Video                | Create → Index; Delete → Remove                     |
| **Tracks**   | WorkItem, Product    | Create, Update, Move → Index; Delete → Remove       |

## Configuration

### Registration

Search is registered by the core (`SearchServiceRegistration`); there is no search-module address or
`SearchFtsClient` to configure. The provider (`PostgreSqlSearchProvider` or `SqlServerSearchProvider`)
is selected from the configured database provider. Modules integrate by publishing
`SearchIndexRequestEvent` and implementing the `IModuleSearchDocumentClient` gRPC contract.

## Blazor UI Components

### Global Search Bar (`GlobalSearchBar.razor`)

- Activated with **Ctrl+K** / **Cmd+K** keyboard shortcut
- Modal overlay with debounced input (300ms)
- Live suggestions from `/api/v1/search/suggest`
- Keyboard navigation: ↑↓ to select, Enter to open, Esc to close
- Recent searches stored in `localStorage`
- Per-module icons and badges in suggestion results

### Search Results Page (`SearchResults.razor`)

- Route: `/search?q=...`
- Left sidebar with faceted module filters and counts
- Sort toggle: Relevance or Date
- Pagination with URL state management
- Loading, empty, and error states

### Search Result Card (`SearchResultCard.razor`)

- Per-module result rendering with rich metadata display
- XSS-safe highlight sanitizer (only allows `<mark>` tags)
- Deep-link URL generation for all 10 modules
- Module-specific metadata: file size, MIME type, contact details, event dates, etc.

## API Reference

See [docs/api/search.md](../api/search.md) for the complete API reference.

## Admin Operations

### Triggering a Reindex

**Full reindex (all modules):**

```bash
curl -X POST https://your-instance/api/v1/search/admin/reindex \
  -H "Authorization: Bearer <admin-token>"
```

**Module-specific reindex:**

```bash
curl -X POST https://your-instance/api/v1/search/admin/reindex/files \
  -H "Authorization: Bearer <admin-token>"
```

### Monitoring Index Health

```bash
curl https://your-instance/api/v1/search/stats \
  -H "Authorization: Bearer <admin-token>"
```

Returns:

```json
{
  "success": true,
  "data": {
    "totalDocuments": 12345,
    "documentsPerModule": {
      "files": 8000,
      "notes": 2500,
      "chat": 1200,
      "contacts": 450,
      "calendar": 195
    },
    "lastFullReindexAt": "2026-01-15T03:00:00Z",
    "lastIncrementalIndexAt": "2026-01-15T14:32:00Z"
  }
}
```

## Tests

| Test File                      | Phase | Tests | Coverage                                                              |
| ------------------------------ | ----- | ----- | --------------------------------------------------------------------- |
| `SqlServerSearchProviderTests` | 2     | 32    | Index, upsert, remove, search, pagination, facets, permission scoping |

| `SearchQueryServiceTests` | 2 | 5 | Empty query, delegation, stats, reindex |
| `ContentExtractionServiceTests` | 2 | 10 | MIME routing, truncation, error handling |
| `PlainTextExtractorTests` | 2 | 9 | text/plain, text/csv, Unicode, empty |
| `MarkdownContentExtractorTests` | 2 | 17 | Syntax stripping, metadata |
| `SearchIndexingServiceTests` | 2 | 8 | Queue, process, lifecycle |
| `SearchIndexRequestEventHandlerTests` | 2 | 3 | Remove, index, null provider |
| `SearchModuleTests` | 2 | 10 | Lifecycle, manifest, events |
| `SearchModuleManifestTests` | 2 | 9 | All manifest properties |
| `SearchDbContextTests` | 2 | 9 | CRUD for both entities |
| Phase 4 tests (5 files) | 4 | 43 | Indexing pipeline, reindex, event handler, content extraction |
| `SearchQueryParserTests` | 5 | 28 | Keyword, phrase, filter, exclusion parsing |
| `ParsedSearchQueryTests` | 5 | 20 | Provider-specific query builders |
| `SnippetGeneratorTests` | 5 | 18 | Highlighting, XSS, edge cases |
| Phase 5 integration tests (3 files) | 5 | 59 | Query engine, cross-module aggregation |
| Phase 6 tests (7 files) | 6 | 89 | REST controller, gRPC, FTS client, module integration |
| Phase 7 tests (6 files) | 7 | 159 | URL generation, sanitizer, display format, metadata, sort |
| Phase 8 tests (4 files) | 8 | 40 | Permission scoping, E2E integration, multi-DB, performance |
| **Total** | | **631** | |

## Documentation

| Document             | Audience   | Path                                                                                       |
| -------------------- | ---------- | ------------------------------------------------------------------------------------------ |
| Module Documentation | Developers | [docs/modules/SEARCH.md](SEARCH.md) (this file)                                            |
| User Guide           | End users  | [docs/user/SEARCH.md](../user/SEARCH.md)                                                   |
| API Reference        | Developers | [docs/api/search.md](../api/search.md)                                                     |
| Architecture         | Developers | [docs/architecture/ARCHITECTURE.md](../architecture/ARCHITECTURE.md) (Section 25)          |
| Implementation Plan  | Developers | [docs/FULL_TEXT_SEARCH_IMPLEMENTATION_PLAN.md](../FULL_TEXT_SEARCH_IMPLEMENTATION_PLAN.md) |
