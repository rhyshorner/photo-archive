# Architecture

## System context and dependency boundaries

Scoped processing counts use the worker's durable catalogue cursor and current source binding. Format-specific stages restrict the denominator to their supported file extensions. Targeted retries also restrict it to the prior stage's affected occurrence revisions. A cursor records how far a worker reached. Revision-linked attempt records supply the individual outcomes. Discovery and group-level operations report their own units.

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
    Root --> Adapters[Infrastructure adapters]
    Adapters -->|Implement application-owned contracts| App
    Adapters --> SQLite[(SQLite)]
    Adapters --> Tools[Windows filesystem]
```

Desktop references Application and Infrastructure. Infrastructure references Application and implements its filesystem and catalogue contracts. Application depends only on the runtime. Desktop references Infrastructure at composition. Architecture tests use the declared project files and verification also checks the evaluated graph. Feature modules remain namespaces until independent ownership or dependencies justify a new project.

| Module | Owns | Boundary |
| --- | --- | --- |
| Sources and inventory | Source IDs, mount observations, file occurrences, scan sessions | Archive access only through the read path |
| Metadata | Evidence snapshots, canonical assertions, standards projections | Reading and writing are separate ports, with writes behind approval and recovery |
| Binary identity | Streamed hashes, revision-bound results, exact groups and coverage | Reads only file bytes. Occurrences and their metadata stay independent. |
| Understanding | Capability routing, schema validation, model run provenance and visual features | Adapter receives only approved input and returns candidates |
| Geography and people | Gazetteer matches and spatial observations, private face store and reviewed identities | Separate privacy policy and retention; only approved portable assertions flow to Metadata |
| Search and relationships | FTS, spatial/vector retrieval, duplicate and event candidate generation | Read models and candidate output; review owns promotion |
| Jobs and operations | Durable work, leases, attempts, progress and file-operation journals | UI observes summaries; adapters own storage and format capabilities |

## Storage sources and incremental discovery

Register an explicit stable source ID with root path, platform capabilities and an optional volume/share hint. A mount path is a location, so replacing a drive or remapping a share requires source reconciliation. Preserve observed path spelling and use source-specific comparison semantics. Avoid descending reparse points or symlinked directories initially and protect against overlapping roots and path escape. Distinguish offline sources, access denial, partial enumeration and genuinely missing files. Only a successful traversal of a still-identifiable source can mark previously seen entries missing in the traversed scope. Missing and offline records remain visible. Use size and modification time as scheduling hints and re-check changed or suspicious observations before deriving identity.

## Background jobs

The desktop lifetime starts one worker per instance. SQLite owns inventory, metadata and binary jobs, checkpoints, attempts, retry schedules and fenced leases. Inventory replays incomplete directories. Metadata and binary jobs use an occurrence cursor and revision-scoped observations. SHA-256 uses a separate bounded streaming adapter, and only one hashing lease can run per catalogue. Work commits outputs with checkpoints. Pausing and cancelling revoke leases and preserve committed observations. [Inventory](phase-1-inventory.md), [Metadata](phase-2-metadata.md), [Binary identity](phase-3a-binary-identity.md)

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

Phase 3B adds application-owned decoding, canonical pixel and perceptual contracts, a SkiaSharp infrastructure adapter and SQLite visual projections. The shared job queue fences processing by source binding and observation revision. Digest groups and radius-bounded pairwise candidate retrieval have separate queries and desktop views. No decoded raster or pair list is persisted. [Visual identity architecture](phase-3b-visual-identity.md)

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

## Experimental local inference

The Phase 4A console composes the existing Skia decoder and a local Ollama adapter through application-owned description contracts. It uses explicitly selected built-in fixtures and ignored run outputs. The desktop hosts production catalogue and queue workflows. Future integration should verify a source revision and lease before storing unreviewed evidence. [Phase 4A design](phase-4a-ai-infrastructure.md)

## Deployment

Start on Windows x64 with the .NET desktop shell and a writable, per-user local workspace outside indexed roots. Validate Linux and macOS, installer/upgrades and native asset distribution separately. Keep ExifTool, optional models and map/geographic packs out of Phase 0. Distribute later native components only after compatibility and notice review. Log operational events locally when diagnostics are configured and keep sensitive inputs out of them. Workspace ownership, backup/restore, accessibility and clear opt-in controls are release criteria.

## Phase 4B folder-scoped descriptions

The owner accepted Phase 4A and authorised Phase 4B. Desktop composes a description worker into the existing leased ScanWorker queue (kind 4). Catalogue schema 6 persists source binding, relative folder, recursion, force flag, full model identity and settings, upper occurrence bound, cursor and revision-linked suggestion history. The worker checks the source and safe directory ancestry before opening a read-only image handle, prepares a bounded model input, reuses exact compatible inputs and checkpoints under the lease and revision fence. Missing services, model changes and bounded provider failures use the existing retry/wait policy. Historical suggestions survive and stale revisions are marked in the inspector. Suspicious outputs remain held and are excluded from assertion projection and reuse.

Validated JSON is private suggested evidence with field-level MetadataAssertion projection and status suggested. Observed assertions keep status observed. The description projection does not change imported or confirmed values or publish portable metadata. Prompt v2 explicitly rejects depicted instructions as authority. A small suspicious-phrase check provides a review hold and is incomplete by design. Model responses have no action or tool interface. User-managed loopback Ollama must have cloud disabled. Production does not manage firewall rules or require elevation.

## Phase 4B.1 unified processing

Process folder coordinates the existing persistent job kinds. Catalogue schema 7 links each stage to a workflow and a relative folder/recursion scope. One transaction creates all selected stages. Claiming a stage requires all preceding stages to have completed. Workflow-level pause, resume and cancellation update all unfinished stages in one transaction. Completed stages and their results survive restart, failure and cancellation. Reopening the catalogue recovers the next stage through the existing lease mechanism. Overlapping active requests for the same source are rejected with a retry instruction.

Discovery starts at the explicit folder and omits descendant directories for non-recursive requests. Metadata, binary and visual target queries use the same persisted folder boundary; descriptions retain their existing scope checks. Scoped discovery conservatively retains the source-wide absence marker, preserving records outside the traversal. Scoped absence reconciliation is deferred, so a removed image can remain inventoried until a complete source scan establishes its absence. Discovery is disclosed as a prerequisite when no eligible inventory is known. Existing inventory allows independent operation selection. The Jobs screen groups stages into a folder workflow and shows individual stage outcomes in its details. Counts summed across stages represent operations, not distinct photographs.

## Phase 4D private OCR evidence

The desktop composition root wires the existing application OCR ports to the catalogue worker and the local Tesseract adapter. The same executable runs an isolated `--ocr-host` mode before UI/catalogue startup; only bounded prepared PNG input and validated JSON evidence cross redirected streams. Native failures, cancellation and a 30-second deadline terminate the child, with no recognised content in diagnostics. English data hashes and exact engine/settings/preprocessing identities fence reuse. OCR is independent of description and embedding providers, remains private revision-scoped evidence and supports literal phrase search. Recognised instructions, URLs and names are inert text. No portable publication or inferred people/events are introduced. See [qualification and remaining acceptance](development.md#phase-4d-ocr-implementation-and-owner-acceptance).

## Phase 4C semantic embeddings and retrieval

Application owns semantic provider, embedding-space and vector contracts. Infrastructure uses an in-process CPU ONNX Runtime adapter with telemetry explicitly disabled and pinned, checksum-verified local CLIP files. The adapter has no acquisition or network interface. One shared serial inference gate bounds image and query concurrency. Native runs receive cancellation through RunOptions.Terminate. Desktop composes the adapter only when PHOTOARCHIVE_CLIP_MODEL is configured. Missing models leave the rest of the desktop usable.

Schema 8 adds a semantic job kind to the existing queue and folder workflow. Semantic processing is independent of descriptions. Its job persists scope, model-space identity and cursor. The worker uses existing source checks, safe read-only handles, decode bounds, final file-binding checks and transactional lease/revision fencing. Successful inputs are stored once per exact tensor identity and compatible model space. Revision-linked run history and current pointers preserve provenance, while failures retain per-image categories. Force processing bypasses reuse. Embedding bytes remain private in SQLite.

Vectors are 512-dimensional float32 little-endian, L2-normalised. The space identity includes the model revision, both weight hashes, tokenizer hashes, runtime configuration, input transform and normalisation. Query vectors must match that exact space. SQLite streams current compatible vectors through an exhaustive cosine scan and bounded top-K heap. A semantic preview reads only the selected result, using the existing source checks and bounded image decoder. Scores are uncalibrated similarities. No external vector service or approximate index is introduced.

## Phase 5A geographic foundation

Application owns geographic observations, projection states, datum classification, search contracts and spherical distance calculations. The geographic projector reads existing metadata evidence; no extraction engine, model or external provider is added. Infrastructure maintains schema-10 `geographic_current` records and `geographic_spatial` R*Tree points atomically with metadata checkpoints. Revisions, metadata runs, bindings, presence and projection versions fence authoritative results. Cached rebuilding uses bounded, restart-safe batches and no archive reads or competing queue. Search starts from spatial candidates, checks stored double coordinates and current metadata, then applies source/folder scope and keyset pagination. The desktop composes technical coverage, filters, search, preview and inspector access. All coordinates and place text remain private; Phase 5A introduced no geocoding or portable publication. [Qualification and owner acceptance](development.md#phase-5a-geographic-data-foundation).

## Phase 5B offline derived geography

The application owns reverse-geocoding result and provenance contracts. Infrastructure implements local SQLite R*Tree candidate selection and prepared NTS polygon predicates; no network client is present in the lookup adapter. Independently versioned reference packs remain outside the photograph catalogue. The separate developer acquisition utility accepts only the approved public dataset URLs, records source hashes/licences, and imports bounded archives into staging. Validation precedes atomic `active.json` replacement; immutable content-addressed SQLite files keep an existing reader safe. Missing/corrupt packs disable enrichment without preventing unrelated work. Pack validation runs off the desktop UI thread.

Catalogue schema 11 adds optional job kind 7 to the existing folder workflow and lease/cursor mechanism. It consumes only current, explicit-WGS84 cached projections. Private derived runs preserve occurrence/revision, metadata-run reference, exact observed projection snapshot, projection/lookup version, pack identity, feature identifiers, methods, distances, uncertainty and timestamp. Snapshot comparisons also catch metadata replacement within the same run ID. Compatible coordinate/accuracy/datum/pack/implementation keys support reuse; force bypasses it. Save checkpoints fence lease, revision, binding, presence and input snapshot; pack changes stop the old job and require a new request. Search checks current installed pack identity and source/folder scope before pagination. Original metadata, portable descriptions and future human confirmation remain separate. [Qualification and limitations](development.md#phase-5b-worldwide-offline-reverse-geocoding).

Phase 5B.2 composes an optional independently activated Australian pack with the worldwide adapter. Both use the same SQLite/R*Tree validation and geometry predicates; the Australian importer retains only the approved Geoscape themes and supplied GDA2020 coordinates. Explicit EPSG:8450 approximation and an accuracy-sensitive boundary guard qualify regional results. ACT districts are separate from gazetted localities; unincorporated areas are not local government bodies. Qualified detailed state evidence takes precedence while worldwide evidence/conflicts remain inspectable. The composite pack/policy identity invalidates incompatible derived runs using the same job kind and schema-11 snapshot fences. Optional JSON fields preserve worldwide-only catalogue compatibility; absent/corrupt regional packs retain worldwide operation. No runtime adapter performs network acquisition. [Australian qualification and acceptance](development.md#phase-5b2-australian-geographic-detail).

## Phase 5C private saved places

Application owns saved-place/association contracts and circular matching/temporal policy without new external dependencies. Schema 12 adds private definitions, indexed aliases/categories/parents, conservative per-place R*Tree bounds (split at the date line), independent human decisions, revision-linked derived evidence and bounded occurrence-level reuse marks. Definition revision changes only for geographic/validity edits; identity and human decisions survive renaming, archiving and recalculation. Parent relationships are organisational, never inferred containment.

Infrastructure selects spatial candidates rather than materialising occurrence-by-place products. Saved-place job kind 8 reuses ScanWorker leases, workflow dependencies and atomic result/cursor checkpoints. Snapshot/generation fences reject changed inputs; query-time checks expose stale evidence and human decisions requiring review. The desktop composes this private catalogue and existing safe preview/inspector controls. No reference-pack table, external model, original image or XMP publication path is involved. Missing accuracy uses the versioned WGS84 25 m envelope, independently of Australian reference-datum guards. Polygon editing is deferred; Phase 5D/contextual inference and the Phase 12 UI redesign remain gated. [Behaviour and qualification](development.md#phase-5c-named-and-saved-places).

## Phase 5D.1 temporal location suggestions

Application owns deterministic temporal eligibility, timestamp compatibility, evidence strength and suggestion contracts. Infrastructure adds catalogue schema 13: source-generation-fenced capture indexes, cursor/job state, immutable derived runs/current pointers and independent manual decisions. Indexed queries bound references by source, selected folder, camera clock and capture-time interval; dense windows over the reference cap produce insufficient evidence. The optional ninth processing operation uses existing workflow dependencies, leases, cancellation and recovery. No new project, package, model or data acquisition is required.

Only current reliable observed GPS can support suggestions; temporal suggestions and their human decisions never become reference coordinates or saved-place associations. Snapshot keys preserve metadata/revision, observed projection, compatible confirmed reference places, optional enrichment identity and algorithm/policy provenance. Source-wide generations and active policy conservatively mark results stale after relevant changes; unchanged evidence can be reused on rerun. Inspector reads and review writes check freshness, including the optional active geographic pack. No original or portable metadata mutation occurs. [Qualification and limits](development.md#phase-5d1-temporal-location-inference).

Phase 5D.2 extends the same operation under `contextual-observed-location-v2`. Schema 14 indexes candidate keys by job and token, over only scoped observed references. Exact fingerprint, bounded perceptual bands and approximate deterministic semantic buckets avoid archive-wide scans; full compatible normalised vectors are checked only for capped candidates. Application combines one correlated visual family, one untrusted text family and qualified temporal evidence without inventing independent corroboration or target coordinates. Cache writes invalidate private snapshots; migrations preserve queued scope and separate review decisions. No provider, model, portable schema or dependency boundary changes. [Rules, verification and limitations](development.md#phase-5d2-visual-and-contextual-location-inference).

Phase 5D.3-5D.4 consolidates saved-place resolution in the application policy, reusing saved-place civil-date evaluation. Results retain each qualified stable identity/definition, supporting confirmations and target validity; overlapping alternatives are explicit, while disjoint/historical contradictions remain conflicts. Organisational parents confer no membership. Visual/untrusted-text-only evidence is capped at Limited. Schema 15 upgrades algorithm/policy identities to `contextual-observed-location-v3`, invalidates derived snapshots and preserves queued scopes and independent decisions. Retrieval and existing job/review boundaries are unchanged. [Integrated qualification and limits](development.md#phase-5d3-5d4-contextual-inference-completion).

## Phase 5E offline geographic browsing

Application defines map view/projection, cluster and evidence-list contracts without UI/storage dependencies. Infrastructure extends the existing R*Tree geographic query with optional civil-date/name/current-confirmed-place filters and SQL viewport grid aggregation; bounded derived-candidate lists never assign inferred points. Existing schema 15, source/revision/projection freshness and saved-place review boundaries remain. A separate read-only basemap capability streams only installed worldwide country parts, simplifies display outlines and caches one bounded result; regional detail is not materialised. Avalonia renders a single interactive surface with asynchronous debounced viewport reads, separate boundary updates, bounded thumbnail decoding/cache, and existing explicit saved-place editors/metadata review. No online tile/client, new GIS service, dataset or dependency is introduced. [Qualification and limits](development.md#phase-5e-offline-maps-and-geographic-browsing).

## Phase 6A local face detection

Application owns normalised detections, optional five-point landmarks, preprocessing/profile identity, statuses and display transforms. Infrastructure supplies the hash-pinned CPU ONNX adapter and a face worker using the existing scope/lease/target-validation workflow. Schema 16 adds private face run/current/detection rows and profile identity, preserving history and stable compatible-result IDs without embedding/person tables. Reuse requires exact qualified tensor/transform and profile identity, never similarity. Desktop composition keeps the optional operation disabled without a valid model and reuses inventory filters, safe read-only previews and the inspector; stale boxes are not rendered against changed photos, and crops remain transient memory. No portable metadata/identity or new dependency boundary is introduced. Actual pinned YuNet execution, EXIF transforms and bounded photographic qualification support default threshold 0.7; native crash isolation and commercial redistribution remain unresolved limitations. Weights are provisioned separately and excluded from Git/packages. [Details and limitations](development.md#phase-6a-local-face-detection-qualification).

## Phase 6B private facial similarity

Application owns facial profiles/results, eligibility/vector contracts and cancellable exact similarity retrieval with bounded top-K and deterministic ties. Existing numeric helpers are reused; facial evidence stays separate from general semantic models/stores. Infrastructure adds the hash-pinned CPU SFace adapter, deterministic five-point similarity alignment and an existing-workflow facial stage after explicitly selected detection. Embedding-only work never initiates detection. Schema 17 adds historical photo runs/current pointers and compact binary vectors referencing detection rows/runs, revision and exact input/profile identity; source/photo/detection/profile freshness gates every eligible comparison. No pairwise-score matrix, cluster/person tables or new project/package boundary is added. Desktop uses existing processing, inventory and Faces inspector, asynchronous ranked candidates and bounded memory-only previews. Models are independently provisioned outside packages; local-only biometric storage is not encryption and native isolation/redistribution limitations remain. [Evidence and limitations](development.md#phase-6b-facial-embeddings-and-similarity).


## Phase 15D search and desktop workflows

The application query selects a search field. SQLite evaluates the current evidence for each hit, including confirmed identity decisions and aliases. Broad text keeps its existing phrase indexes. A field label requires a matching value, with the index source shown for cross-field phrase matches. Window counts accompany bounded result pages. Visual ranking retains at most 100 hits and counts eligible vectors separately from library coverage. Neither search nor display changes identity decisions.

The desktop cancels superseded requests and retains the last completed gallery state. Page size lives in workspace settings. Processing inherits the last completed discovery for the current binding unless the caller supplies a scope. Preparation rechecks saved tools and explicit Start revalidates the plan. Jobs use committed cursor counts for measurable progress and operation counts for the workflow. The main window confirmation precedes the existing worker shutdown and lease recovery. Schema 31 records whether saved-place matching was skipped because no active places existed. The flag is saved with the reviewed workflow and survives restart. A later plan checks current place availability. Jobs reads the running stage and its cursor counts within one SQLite read transaction.

The metadata inspector is a shared control. The gallery hosts its evidence tabs directly and keeps the preview and current selection alive. Specialist searches open the same control with the full photograph tab. Returning from a contextual processing plan restores its originating gallery. Specialist completion messages use a shared accessible status action.

## Phase 15C private identity review and covers

Schema 30 adds `person_covers` with a confirmed face reference, occurrence and bounded crop settings. The catalogue updates the representative and preference in one transaction. Automatic fallback uses current confirmed membership and source availability. Crops use transient read-only previews. The existing pre-migration backup and version checks apply.

The People queue aggregates current discovery memberships against human decisions and exclusions. Review writes check the discovery fingerprint, current comparison vectors and decision versions in the same transaction as any new name. Additional matches compare up to 64 compatible confirmed references and return at most 100 eligible candidates. A candidate decision rechecks both vectors, the reference identity and exclusions. The group name hint uses up to 256 confirmed references and the existing representative and separation thresholds. Neither route changes the clustering profile. See the [Phase 15C evidence](phase-15-master-checklist.md#15c-evidence).

## Phase 6C recurring-person suggestions

Application owns deterministic conservative grouping and versioned profiles: representative and all-member admission, competing-group ambiguity, co-occurrence abstention, bounded sparse-hyperplane retrieval and fixed resource limits. It consumes compatible current vectors only; names and contextual identity inference are absent. Infrastructure schema 18 owns durable scoped jobs, reference-only evidence, run freshness, safe group-ID continuity and atomically fenced publication with bounded history. Unchanged cached detection/embedding processing preserves references; changed evidence conservatively rebuilds rather than trusting a similarity bridge. Overlapping scopes supersede complete results, disconnected sources preserve valid cached suggestions, and restart replays unpublished computation. Desktop composes the provider-independent worker and reuses read-only previews, thumbnail galleries and inspector navigation. There are no new projects, packages, models, network clients or portable metadata changes. [Rules, limits and measurements](development.md#phase-6c-recurring-person-discovery).


The completion programme adds independent named-person review (schema 19), FTS5 observation and description indexes and event review/durable candidate jobs (schema 20). Human decisions use occurrence revision, binding and optimistic version checks; automatic proposals retain independent provenance. Combined search applies structured predicates before bounded compatible vector ranking. Existing private/portable separation and local-only processing remain.


Schema 21 adds private human description reviews and durable file-operation plans/steps/history. The archive operation service uses qualified fixed NTFS, explicit immutable plans, distinct backups, staged SHA-256 verification, directory/source handle pins, journalled file identity and same-directory no-replace rename. Completed new sidecars trigger scoped metadata invalidation/reindex. Recovery revalidates inputs and refuses ambiguous changes; no automatic source deletion. Existing sidecar/embedded editing remain separate qualification work.


Workspace-specific preferences are private JSON alongside the catalogue. Existing environment overrides take precedence; optional dependencies are configured from installed local paths. The desktop exposes three experience presentations over shared services. Before any existing-schema upgrade, migration's immediate reservation excludes other catalogue writers while a separate read connection copies and verifies the old SQLite snapshot. Versioned framework-dependent application installation remains separate from workspace, photos, backups and supplied model assets.

Schema 26 fences approved original-file mutations from competing source jobs and rebinds, records restoration state and prevents older executables opening a catalogue with these journals. The same-length JPEG update retains the original NTFS object, writes only the changed extent of an independently verified staged packet through an exclusive write-through handle, and verifies the complete resulting digest. The durable write intent permits recovery of a mixture of verified old/new bytes; unexpected bytes stop automatic recovery. This is a recoverable packet update without a whole-file atomic swap. The verified original digest and physical identity are retained as the new expected binary input for the same visual occurrence, preserving private human decisions while later unexpected hashes advance the revision. The restricted same-source relocation uses handle-based no-replace renames, complete backup and companion fences, an intermediate journalled name for case-only renames and atomic catalogue path/key reconciliation. Both operations retain the occurrence, history and reviews and queue scoped metadata reindex. Cross-source and cross-volume relocation require additional qualification and retain organised-copy behavior.

Schema 27 extends the immutable relocation plan with a separate registered destination source and binding. Same-volume ordinary-file moves require matching current binding generations, successful authoritative inventories of both sources, exact directory/root identities, no catalogue collision and simultaneous source/destination processing and rebind fences. The original occurrence ID, revision and binding-linked human records stay intact while its source and relative path are reconciled in the completion transaction. Its last inventory job records the destination source's availability watermark; the operation journal records the actual relocation observation. Both sources' contextual generations are invalidated and source-scoped inference checks source identity while retaining historical human decisions. The same open verified NTFS file handle restores its planned creation timestamp immediately after rename if filename tunnelling altered it. Reopen/refusal and restoration still require exact file identity, digest and stamp. Cross-volume source removal and differing binding generations remain copy-only profiles. Windows path-based ReplaceFile requires a sharing mode incompatible with the protective source fence; a delete-shared handle permits pathname substitution. Atomic whole-file replacement remains unqualified. [ReplaceFileW](https://learn.microsoft.com/windows/win32/api/winbase/nf-winbase-replacefilew) · [NTFS filename tunnelling](https://learn.microsoft.com/windows-hardware/drivers/ddi/fltkernel/nf-fltkernel-fltgettunneledname)
