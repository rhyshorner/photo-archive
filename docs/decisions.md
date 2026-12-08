# Architecture decision records

Records marked **Accepted** set Phase 0 direction. **Provisional** entries identify options that still need evidence. Delivery phases are listed in the [roadmap](roadmap.md).

| ADR | Status | Decision and rationale | Consequences and review |
| --- | --- | --- | --- |
| 001 Local-first | Accepted | Run a local desktop application with a private per-user workspace and optional approved network integrations. Support unavailable storage as a normal state. | Preserve offline access to catalogue data. Define workspace backup, migration and source rebinding separately. |
| 002 Application framework | Accepted for foundation | Use .NET 10, Avalonia with MVVM, and xUnit. Avalonia supports a future multi-OS desktop while permitting Windows-first qualification. | Validate native libraries, accessibility and packaging on each supported OS. Use open-source Avalonia packages with the build telemetry assets excluded. |
| 003 Module boundaries | Accepted | Use a modular monolith with an application policy/use-case boundary and a desktop composition root. Add concrete infrastructure when the first persistent feature needs it. | Dependencies point toward application policy. Feature folders and namespaces come before additional projects. |
| 004 Database strategy | Accepted direction | Use local SQLite for inventory, jobs and searchable projections. FTS5 is the planned lexical baseline. SQLite also holds private/operational truth. | Prove the chosen bundle, transactions, migrations and backup. Benchmark vector and spatial options before shipping them. |
| 005 Metadata portability | Accepted | Use interoperable photo standards first, with a versioned XMP extension for authorised gaps. Keep evidence, verification and provenance per field. | Index rebuild depends on media availability and companion binding. Private and unpublished information requires an independent backup. |
| 006 Embedded versus sidecar | Accepted policy | Prefer embedded projection only for a qualified format/storage combination. Otherwise use a qualified companion sidecar, or keep the operation read-only. | Tool support is insufficient evidence. Test companion conventions and round-trip behaviour before choosing a writer profile. |
| 007 File identity and hashing | Accepted | Separate source occurrence, whole-file SHA-256 and visual-content identity. Keep approximate vectors independent. | Metadata writes create a new binary revision. Version visual algorithms and avoid inferring moves from hash equality alone. |
| 008 Persistent background jobs | Accepted | Use a SQLite journal, idempotency keys, fenced leases, resumable checkpoints and bounded workers. | At-least-once execution requires repeatable effects. Use a separate durable journal for filesystem mutations. |
| 009 Provider abstraction | Accepted | Declare capabilities and typed validated candidates independent of models/providers. Store exact model/revision and schema provenance. | Missing answers stay unknown. Add interfaces when the first concrete provider is exercised. Evaluate Ollama and ONNX Runtime per capability. |
| 010 Biometric privacy | Accepted | Opt-in local-only face processing, review before identity assignment, and publish confirmed names and appropriate regions only. | Keep embeddings and clusters private with retention/deletion controls. Select models only after accuracy and rights validation. |
| 011 Geographic privacy | Accepted | Start with offline lookup and preserve measurement/inference separation. Require explicit permission for any external payload and recipient. | Dataset coverage, attribution and offline map source are independent decisions. Avoid transmitting map viewports by default. |
| 012 Safe file modification | Accepted | Require a revision precondition, verified backup, staged verification, prepared journal, qualified replacement and restart reconciliation. | If file state or payload preservation is ambiguous, pause. Never automatically delete photographs. |
| 013 XMP writer profile | Provisional | Start with JPEG on a qualified local filesystem and an interop-tested companion convention for other formats. | Freeze namespace URI, filename convention, metadata writer and integrity validator in Phase 7. |
| 014 Model, vector and geography stack | Provisional | Start with CPU and lexical/spatial baselines, then select optional runtimes, vector indexes and datasets based on benchmark, privacy and redistribution evidence. | Select per capability and distribution channel. Record model and dataset revisions separately from engine versions. |

## Open decisions

- Owner target platforms beyond Windows x64 and minimum hardware, including a release distribution policy.
- Volume/share identity and case comparison across mount changes, overlapping roots and network filesystem behavior.
- Workspace encryption and biometric retention, credential storage, backups and recovery guarantees.
- ExifTool redistribution packaging, supported read formats, approved write matrix, and backup storage retention.
- Local model and dataset selection, suburb/locality quality goals and vector index break-even.
- XMP namespace/sidecar conventions and how approved edits interact with third-party catalogue tools.

## Phase 1 refinements

| ADR | Status | Decision and rationale | Consequences and review |
| --- | --- | --- | --- |
| 015 SQLite provider | Accepted for Phase 1 | Use Microsoft.Data.Sqlite 10.0.11 with its bundled engine, WAL and immediate writer transactions. | Independent connections permit short concurrent readers. Validate future runtime packaging and backup tooling. |
| 016 Windows source identity | Accepted for Phase 1 | Verify handle-derived root ID with volume GUID or resolved UNC endpoint, and require explicit rebinding when normal evidence is insufficient. | Preserve records across disconnects. Confirm replacement as a new binding. SMB and removable storage need physical qualification. |
| 017 Directory replay and absence | Accepted for Phase 1 | Store a durable directory queue and replay unfinished directories with fenced idempotent upserts. Publish absence by advancing the authoritative job marker only after a complete checked traversal. | Partial coverage preserves prior absence decisions. Live filesystem limitations and per-directory case policy are documented. |
| 018 Inventory worker lifecycle | Accepted for Phase 1 | Own a single cancellable worker at the existing desktop composition root. | SQLite remains the coordination mechanism. Evaluate Generic Host when more lifecycle-managed services exist. |

See the [Phase 1 design](phase-1-inventory.md) for implementation details and deferred metadata refinements.

## Phase 2 refinements

| ADR | Status | Decision and rationale | Consequences and review |
| --- | --- | --- | --- |
| 019 Local read provider | Accepted for Phase 2 | Use an explicitly installed ExifTool 13.66-compatible provider with one persistent, bounded single-file request at a time. The benchmark showed a material startup cost for one process per file. | Retain raw grouped evidence. Qualify the exact binary, formats, security limits and licensing for distribution. |
| 020 Companion binding | Accepted | Bind one unambiguous full-name or unique basename XMP companion and observe its identity independently. | Ambiguous, redirected and malformed companions remain visible without taking precedence over embedded evidence. |
| 021 Revision-scoped extraction | Accepted | Extend the leased job queue and publish revision-checked evidence, observed assertions and filter projections in one SQLite transaction. | Schema 3 preserves Phase 1 catalogue rows. Extraction completeness, assertion status and current revision are independent. |

See the [Phase 2 design](phase-2-metadata.md) and [verification](phase-2-verification.md).
