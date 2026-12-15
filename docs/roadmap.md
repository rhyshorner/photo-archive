# Development roadmap

Phase numbers identify workstreams. Proceed by dependency and owner approval. Each acceptance check uses synthetic or explicitly authorised fixtures. Record commands, actual results, benchmark environment and any deferred work.

| Phase | Objective and dependencies | Deliverables | Acceptance and verification | Boundary |
| --- | --- | --- | --- | --- |
| 0 Architecture and foundation | Establish architecture, canonical contract and buildable foundation. | Requirements, diagrams, ADRs, roadmap, schema, synthetic examples, solution and repository guidance. | Restore locked packages, build, run tests, verify project references and review documentation. | Shell and documentation only. Owner review gates Phase 1. |
| 1 Image discovery and inventory | Establish a read-only source, inventory and jobs vertical slice after Phase 0. | Register explicit roots; persist source/occurrence records, resumable cursors, errors, progress and cancellation. Define supported candidates and source identity semantics. | Test persistent restart, incremental refresh, disconnect/reconnect, inaccessible directories, replacements, reparse-point policy and overlapping roots. Compare inventories and original bytes; benchmark 100k synthetic entries and report resource/cancellation measurements. | Read-only filesystem access. Skip metadata parsing, content hashing and inference. |
| 2 Metadata extraction | Add typed evidence and projections over Phase 1 file revisions. | Read EXIF, IIM, XMP and existing companions, normalise capture/camera, GPS, captions, keywords, people/regions and useful thumbnails. | Fixture matrix for conflicting tags, offsets, orientation, corrupt inputs and unsupported formats. Confirm stable re-extraction, observation provenance and unchanged input hashes. | Read and catalogue only. |
| 3A Binary identity | Identify byte-identical occurrences using Phase 1 revisions and the shared durable worker. | Streaming SHA-256, current binary catalogue, cross-source groups, coverage and exact duplicate explorer. | Verify revision and lease fencing, valid and historical members, hard links, interruption recovery, manifest and no archive mutations. | Read-only exact grouping. Phase 3B requires its own review. |
| 3B Visual-content identity | Evaluate visual identity over separately approved synthetic fixtures after 3A review. | Versioned orientation-aware visual identity and an evaluated perceptual candidate pipeline. | Qualify metadata-only and orientation variants, near matches, false positives, format limits and scalability. | Report similarity separately from exact hashes. Hold cleanup and AI work for their own phases. |
| 4A Local AI infrastructure and model evaluation | Qualify a provider-independent local description experiment. | Hardware probe, versioned inputs, experimental provenance, local adapter and labelled fixtures. | Verify offline inference, describe the accuracy and performance actually observed and record owner acceptance. | Developer fixtures only. Runtime and model acquisition require owner approval. |
| 4B Structured image understanding | Integrate a qualified, selected local description capability after 4A acceptance. | Revision-scoped suggestions, foreground review or a bounded durable queue pilot. | Verify unknowns, conflict handling, cancellation, restart, revision and lease fencing. | Private candidate evidence only. |
| 4C Visual embeddings | Qualify local models for image-only content embeddings. | Versioned private embeddings and similarity evaluation. | Measure relevance, latency, resource use and model-version compatibility. | Requires separate approval. |
| 4D OCR and visible text | Qualify local text extraction with data-handling controls. | Typed, versioned text evidence linked to the applicable image or region. | Initial English pilot: orientation, instruction-like text, privacy, native isolation and literal search. Multilingual qualification is deferred. | Owner-accepted for recognition and search within documented limits. |
| 4E Large-scale processing and qualification | Qualify all seven approved processing operations as an integrated system. | Bounded synthetic workloads, measured throughput/resources, compatible reuse, incremental processing and recovery. | 120-image real-provider workflow, incremental repeats, desktop interruption and 10k/100k synthetic catalogue queries. | Owner-accepted based on reported results; documented limitations remain. |
| 5A Geographic data foundation | Reuse Phase 2 stored GPS and textual location evidence. | Versioned observed projections, explicit invalid/conflicting/stale/unknown states, private R*Tree index, scoped radius/bounds queries and technical desktop inspection. | Current metadata lifecycle, cached rebuild, migration/recovery, exhaustive-reference comparison, 100k spatial measurement and desktop smoke. | Owner-accepted after reported manual inspection; automated evidence remains separate. Documented limitations retained. |
| 5B Offline reverse geocoding | Use validated Phase 5A coordinates and separately approved offline data. | Local reverse geocoder, geographic attribution, uncertainty and separate derived provenance. | Dataset coverage/licensing, antimeridian/polar cases, accuracy and offline operation. | Worldwide implementation ready for owner acceptance; Australian detail is a separately approved/qualified follow-up. |
| 5C Named and saved locations | Build reviewed places over the geographic foundation. | Saved places, manual naming and reviewed location associations. | Preserve original observations, uncertainty, conflicts and independent human confirmation. | Separate approval; no automatic publication. |
| 5D Contextual location inference | Combine approved evidence to suggest locations. | Explainable contextual location candidates and provenance. | Missing/weak evidence, conflicting observations, uncertain matches and human review. | Suggestions only; advanced event context depends on Phase 9. |
| 5E Geographic search and map browsing | Extend basic Phase 5A queries with qualified geography capabilities. | Geographic search integration, clusters and map browsing. | Offline browse, performance, uncertainty and attribution. | Map/tile infrastructure requires separate approval; no network default. |
| 6 People intelligence | Add an opt-in local workflow over orientation normalisation and vetted local inference. | Face regions, private embeddings, candidate grouping, manual tagging, merge/split and confirmed-person filter. | Verify default disabled, local execution, fixture false matches, correction and retention. Confirm exports omit embeddings and unconfirmed names. | Local privacy pilot. Publication waits on Phase 7 and review controls. |
| 7 Embedded metadata persistence | Qualify safe projection using Phase 2 mappings, Phase 3 identity and a minimal Phase 10 approval workflow. | Supported-format matrix, verified sidecars, backup and journal recovery, JPEG embed spike, reindex after write. | Verify encoded payload, orientation, colour, untouched tags and standards round-trip. Inject failures before/after stage, replacement and commit. Exercise stale targets, disk-full and unplug behaviour. | Synthetic fixtures during qualification. Release only proven storage/format pairs with explicit approval. |
| 8 Photo explorer and intelligent search | Deliver baseline browsing after Phases 1–3 and progressively surface later evidence. | Paged explorer, exact and lexical search, date and combined filters, then vectors, geography and confirmed people/events. | Test combined predicates, stable ordering, offline records, FTS/OCR and relevance. Benchmark large catalogues and filtered vector recall before enabling semantic search. | Core browse unblocks the read-only MVP. Optional filters follow their data producers. |
| 9 Contextual event intelligence | Suggest events from time, geography, directory and filename patterns, similarity, metadata and confirmed people. | Relationship graph, confidence/evidence reasons, explainable event proposals and reviewed selection handoff. | Verify split/merge cases, missing offsets and GPS, weak evidence, and outlier handling against labelled fixtures. | Suggestions only until Phase 10 review. |
| 10 Human review and enrichment | Apply reviewed metadata to individual photos and selected groups. Depends on evidence producers for each field. | Conflict resolution, explicit publication choices, corrections, bulk previews, audit and replay protection. | Verify protected human values, stale plans, partial approvals, field provenance and review independence. | Metadata workflow only. Originals may be updated solely through qualified Phase 7 adapters. |
| 11 Archive organisation | Propose folder and name rules after inventory, search and relevant confirmed enrichment. | Virtual albums, dry-run plans, conflict detection, copy-only execution and transaction journal. | Test collisions, concurrent changes, full disk, interrupted copies, destination verification and rollback planning. Require explicit approval before removing completed copies and preserve sources throughout. | No moves or automatic photo deletion. Explicit plan approval before copying. |
| 12 Consumer usability, productisation and release readiness | Follow implementation and testing of core functionality. | Stages 12A–12G below, preserving local-first privacy, portable metadata and scoped processing. | Non-technical usability testing plus measured accessibility, reliability and release qualification. | Roadmap only; consumer interface redesign is not currently authorised. |

## Phase 12 proposed delivery stages

The functionality-first strategy remains in effect. The following programme follows implementation and testing of core capabilities; it does not authorise interface redesign during Phase 4E.

| Stage | Intended delivery |
| --- | --- |
| 12A Consumer UX design and usability | Intuitive workflows, visual browsing with thumbnails and unified search across descriptions, recognised text, confirmed people, events, places and dates. |
| 12B Guided onboarding and automatic configuration | Guided first-time setup, hardware-aware recommendations, automatic configuration of available dependencies and explicit approval for required model downloads. |
| 12C Simple, advanced and developer experiences | Simple mode by default; advanced processing/search configuration; developer diagnostics, provenance and processing internals. Understandable progress and completion estimates. |
| 12D Installer and dependency distribution | Install/update/rollback, approved dependency distribution, licences, signing and supported-platform documentation. |
| 12E Accessibility, responsiveness and visual polish | Accessible, responsive and consistent controls, layouts and interaction. |
| 12F Beginner usability testing | Observe non-technical users completing setup, browsing, processing and search; resolve demonstrated usability problems. |
| 12G Final security, reliability and release qualification | Restore/recovery, migrations, native integrity, privacy/offline operation and measured performance limits. Release only qualified formats, models, datasets and storage. |

## Sequencing adjustments

- Move Phase 8 basic browse, filter and status feedback into the first read-only vertical slice. Add FTS after Phase 2 evidence stabilises and exact duplicate views after Phase 3.
- Begin Phase 7 format and protocol spikes after Phase 2 and identity work. Move minimal Phase 10 review and approval ahead of usable write features. Later enrichment phases supply new fields incrementally.
- Phase 5 can run after Phase 2 in parallel with AI work. Phase 6 needs orientation and a vetted runtime but can use an independent detector. Phase 9 can start with time and directory evidence and incorporate geography, similarity and people when available.
- Phase 12's fixture discipline, privacy checks, fault injection and dependency reviews begin in earlier phases. Unsupported platform/format pairs remain read-only or use an independently qualified sidecar path.

## Phase 1 scope

The Windows x64 slice registers explicit roots, stores inventory and jobs in local SQLite and exposes durable progress and offline state. Qualification covers local NTFS and deterministic failure scenarios. A dedicated physical removable drive and synthetic SMB share remain owner acceptance checks.

Phase 1 was approved after owner review. See the [inventory contract](phase-1-inventory.md) and [remaining physical qualification](phase-1-verification.md#known-limitations-and-acceptance).

## Phase 2 checkpoint

Phase 2 delivers provider-backed, read-only extraction, conservative companion binding and a metadata inspector with revision-linked evidence. [Phase 2 design](phase-2-metadata.md), [verification](phase-2-verification.md)

## Phase 3A checkpoint

Phase 3A delivers revision-scoped binary identities and read-only exact duplicate review. Review the [design](phase-3a-binary-identity.md) and [verification](phase-3a-verification.md) before authorising Phase 3B. Start the next stage by defining visual equivalence and orientation semantics, qualifying synthetic decoders and evaluating a versioned visual fingerprint. Keep perceptual matches separate from byte-exact groups.

## Phase 3B checkpoint

Review the [visual identity design](phase-3b-visual-identity.md) and [verification](phase-3b-verification.md) before authorising Phase 4. Start Phase 4 with synthetic experiments for versioned, bounded model inputs and content-only reuse. Keep contextual assertions independent. Retain native decoder isolation, physical storage and format qualification for broader acceptance.

## Phase 4A checkpoint

For Phase 4B, AI processing must be explicitly initiated against a user-selected folder with an optional Include subfolders setting. Keep processing within that scope and prevent symbolic links or junctions from escaping it. Never automatically process an entire registered storage source. Reuse compatible results for unchanged images and support persistent progress, pause, resume and cancellation.

Review the [infrastructure](phase-4a-ai-infrastructure.md), [acquisition proposal and evaluation](phase-4a-model-evaluation.md) and [verification](phase-4a-verification.md). Approval of Phase 4B depends on genuine local inference evidence, acceptable accuracy and latency for the intended pilot, verified runtime egress controls and owner review. Physical USB/SMB, native decoder isolation and broader format qualification remain open.

Phase 4B implements explicit folder selection, recursion off by default, pinned local models and private revision-linked description suggestions through the existing queue. Review the Phase 4B sections in architecture and development before authorising Phase 4C. Native folder-picker and inspector review remain owner UI acceptance checks.

Phase 4B.1 adds a unified Process folder entry point and persisted orchestration of scoped discovery, metadata, binary, visual and description jobs. Manual acceptance follows the Phase 4B.1 developer instructions. Phase 4C remains separately gated.

## Future combined intelligence requirements

People intelligence will use local face detection and candidate grouping with human-confirmed names, multiple confirmed reference examples per person, person-specific browsing and named description enrichment. Preserve the original AI descriptions. Biometric embeddings remain private and unconfirmed identities are never published automatically.

Event intelligence distinguishes event types from named instances. Holiday is a type and 2025 Queensland Holiday is an instance. Birthday is a type and Hailey's 8th Birthday is an instance. Future work includes manual creation, AI-assisted suggestions, temporal/geographic grouping and evidence from descriptions, semantic embeddings, recognised people and OCR. Support nested events/sub-events, multiple event associations per photograph, bulk confirmation, splitting, merging, rejection, event-aware description enrichment, timeline/browsing and portable publication of confirmed event metadata. Membership is independent of physical file organisation. Membership never establishes that every participant appears in every associated photograph.

Future combined search should combine semantic meaning with confirmed people, named events, dates, locations and other structured metadata. These requirements establish future scope and add no current people/event tables or recognition processing.

Phase 4C is owner-accepted at 9b5457e. Phase 4D's English OCR pilot is owner-accepted for manual recognition/search within documented limits; manual reuse/restart checks were not reported. Scene-text false negatives remain material. The owner accepted [Phase 4E](development.md#phase-4e-integrated-processing-qualification) based on its reported results. [Phase 5A](development.md#phase-5a-geographic-data-foundation), commit `e3f58e6`, is owner-accepted after reported manual inspection, distinct from the recorded automated checks. Phase 5B worldwide offline reverse geocoding is implemented and ready for owner acceptance; the Australian detail pack remains a separately qualified follow-up. People, events, portable metadata and the Phase 12 usability programme retain their existing gates.
