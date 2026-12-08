# Architecture

## System context and dependency boundaries

PhotoArchive is a desktop modular monolith with one local catalogue per workspace. The desktop process owns the UI and coordinates workers. Archive roots remain under user control and can disappear independently. Optional local model runners may be separate processes. External network providers require explicit opt-in and are outside the default trust boundary.

```mermaid
flowchart LR
    Person[Archive owner] --> Desktop[PhotoArchive desktop]
    Desktop -->|Read discovery and analysis| Archives[Archive roots]
    Desktop -->|Approved writes after Phase 7 gates| Archives
    Desktop --> Catalogue[(Local SQLite catalogue)]
    Desktop --> Data[Private workspace cache and model data]
    Desktop -.->|Optional local inference| Runner[Local model runner]
    Desktop -.->|Explicit opt-in only| External[External service]
```

```mermaid
flowchart TD
    UI[Avalonia views and view models] --> App[Application use cases and domain rules]
    Root[Desktop composition root] --> UI
    Root --> App
    Root -.-> Adapters[Infrastructure adapters]
    Adapters -.->|Implement application-owned contracts| App
    Adapters -.-> SQLite[(SQLite and FTS5)]
    Adapters -.-> Tools[File system and optional tools]
```

Solid project dependencies in Phase 0 are Desktop → Application. The application assembly reserves the policy and use-case boundary and starts with no external dependencies. Infrastructure begins in Phase 1 with real source and inventory adapters. Future Desktop references Infrastructure solely for composition. Architecture tests use the declared project files and the verification pass also checks the evaluated graph. Feature modules remain namespaces until independent ownership or dependencies justify a new project.

| Module | Owns | Boundary |
| --- | --- | --- |
| Sources and inventory | Source IDs, mount observations, file occurrences, scan sessions | Archive access only through the read path |
| Metadata | Evidence snapshots, canonical assertions, standards projections | Reading and writing are separate ports, with writes behind approval and recovery |
| Understanding | Capability routing, schema validation, model run provenance and visual features | Adapter receives only approved input and returns candidates |
| Geography and people | Gazetteer matches and spatial observations, private face store and reviewed identities | Separate privacy policy and retention; only approved portable assertions flow to Metadata |
| Search and relationships | FTS, spatial/vector retrieval, duplicate and event candidate generation | Read models and candidate output; review owns promotion |
| Jobs and operations | Durable work, leases, attempts, progress and file-operation journals | UI observes summaries; adapters own storage and format capabilities |

## Storage sources and incremental discovery

Register an explicit stable source ID with root path, platform capabilities and an optional volume/share hint. A mount path is a location, so replacing a drive or remapping a share requires source reconciliation. Preserve observed path spelling and use source-specific comparison semantics. Avoid descending reparse points or symlinked directories initially and protect against overlapping roots and path escape. Distinguish offline sources, access denial, partial enumeration and genuinely missing files. Only a successful traversal of a still-identifiable source can mark previously seen entries missing in the traversed scope. Missing and offline records remain visible. Use size and modification time as scheduling hints and re-check changed or suspicious observations before deriving identity.

## Background jobs

A future .NET hosted coordinator starts with the desktop lifetime. SQLite owns job state (kind, scope, input revision, parameters, priority, state, cursor, attempt count, lease owner/expiry and next retry). Workers use bounded concurrency per source and compute class. Use a unique semantic key per work item and input revision. Claim work atomically and fence checkpoints and completion with the current lease token. Commit each output and checkpoint together when both share the catalogue transaction. Expired claims are eligible for recovery after inspecting any file-operation journal. Avoid duplicate effects on retry. Respect cancellation between bounded units and expose recoverable progress to the UI. Persist terminal errors with redacted context. Pause holds the cursor. Cancel preserves previously committed observations. Retry transient I/O with bounded backoff and place unavailable sources in a waiting state.

```mermaid
stateDiagram-v2
    [*] --> Queued
    Queued --> Running: claim lease
    Running --> Paused: checkpoint
    Paused --> Queued: resume
    Running --> Waiting: source unavailable or retry due
    Waiting --> Queued: source online or due
    Running --> Queued: expired lease reconciled
    Running --> Completed: output committed
    Running --> Failed: terminal error
    Running --> Cancelled: cancellation checkpoint
    Queued --> Cancelled
    Paused --> Cancelled
    Waiting --> Cancelled
```

## Metadata and provider lifecycle

Read file and sidecar bytes through bounded adapters and retain source evidence. Normalise assertions, project effective searchable fields, enqueue optional analysis and store validated suggestions alongside imported values. UI review promotes, rejects or explicitly replaces assertions. The publisher merges only eligible approved projections against the current file revision and reindexes the verified outcome. See the [canonical contract](metadata.md) for precedence and standard mappings.

Define small capability-driven provider contracts when the first adapter is built. Each request carries an allowed input representation, capability set, schema version, limits and cancellation. Each response supplies a typed partial result, per-field evidence, model revision and preprocessing identity. Validate outputs and isolate timeouts, retries and incompatible model results. Version the vector space by model and preprocessing. Cache only when source revision and options match. Keep cloud fallback disabled. Prefer provider adapters to a vendor-shaped domain model.

## Catalogue and search

Use SQLite transactions, SQLite FTS5 for human text, B-tree indexes for source/date/status/person/event data, and evaluate R*Tree as spatial indexing is introduced. Keep a local database even when sources use SMB. Use controlled writes, busy timeouts and short reader snapshots. Prefer WAL after platform and backup/restore checks; checkpoint explicitly and use a consistent snapshot API when backing up a live catalogue. Version migrations, indexes and extraction runs independently.

Carry invariant IDs across filtering and scoring. Filter by structured predicates and spatial bounds, then rank lexical and optional vector results under those predicates. Evaluate retrieval by known queries and benchmark recall, latency and catalogue size. Use deterministically ordered pagination for exact results. Visual similarity and text-to-image search compare only compatible vector spaces. Rebuild search projections from evidence without overwriting private state. Maintain independent backups for journals, source bindings, private review decisions and any data unavailable in portable metadata.

## Geography and people

Reverse geocoding maps original GPS to a versioned offline gazetteer and records method, precision and dataset attribution. Manual places and related-photo suggestions get distinct assertions. Spatial filtering uses WGS84 coordinates with exact checking after candidate bounding boxes, including antimeridian cases. Treat map basemaps as an independent privacy and licensing decision. Avoid sending coordinates or map viewports by default.

Face processing is an optional local pipeline with its own storage and retention controls. Normalise region coordinates after orientation, keep model-versioned embeddings private, cluster candidates for review and support manual tagging and correction. Confirmed name and reviewed region can be published through an explicit metadata write. Cluster membership never confirms identity. Keep private biometric state out of portable backups and exports unless the user separately selects a capable private backup.

## File integrity and crash recovery

Separate source occurrence identity, whole-file digest and versioned visual-content fingerprint. Treat near-duplicate similarity as candidate evidence. Approved operations lock the target at the application level and revalidate external changes before publication. A per-format adapter must prove that the encoded media payload, orientation and colour properties are preserved. A decoded comparison can supplement the payload check.

1. Record plan, expected source revision and approved field edits durably. Establish a verified backup of any existing target and record its digest and location.
2. Stage on the target filesystem, apply metadata only, reread the staged result and verify both intended changes and preservation of unmodified metadata and image content.
3. Persist a prepared journal entry including pre-image and staged digests before replacement. Recheck the pre-image and use a replacement primitive qualified for that file system. Flush file and directory state where supported. Reopen the target, verify the result, and record completion and updated catalogue revision.
4. On restart, compare target, stage and backup against recorded states. A verified post-image can complete the operation. An unchanged pre-image can leave the operation pending or cancelled. An ambiguous or externally modified target pauses recovery for user review. Restore only against a known safe current state, and verify the backup and restoration. Unsupported storage stays on the sidecar path when sidecar safety is established, otherwise read-only.

Sidecars use the same precondition and staged-publication pattern, including verified backup for an existing companion. Identify sidecars by path and explicit binding evidence. Any naming collision or competing external edit needs reconciliation. Do not infer atomic replace semantics from a filesystem label or a tool's write support.

## Deployment

Start on Windows x64 with the .NET desktop shell and a writable, per-user local workspace outside indexed roots. Validate Linux and macOS, installer/upgrades and native asset distribution separately. Keep ExifTool, optional models and map/geographic packs out of Phase 0. Distribute later native components only after compatibility and notice review. Log operational events locally when diagnostics are configured and keep sensitive inputs out of them. Workspace ownership, backup/restore, accessibility and clear opt-in controls are release criteria.
