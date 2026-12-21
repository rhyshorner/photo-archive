# Requirements

## Vision and users

PhotoArchive helps people inventory, understand and explore collections accumulated over decades across internal drives, removable disks and network shares. A photograph must retain its portable description outside PhotoArchive. An embedded standards-compliant representation is preferred when writing is proven safe. A discoverable companion XMP sidecar carries the same eligible fields when embedding is unsuitable. Search indexes may be rebuilt from available images and sidecars. Private review history, biometric records and recovery journals require their own backup lifecycle.

## Functional requirements

| ID | Capability | Expected behaviour |
| --- | --- | --- |
| F1 | Sources and discovery | Register multiple roots, recursively recognise supported formats, preserve observed path spelling and original filename, inventory incrementally and keep records for disconnected sources. Support durable progress, pause, resume, cancellation and restart. Count inaccessible, corrupt, unsupported and skipped entries without blocking healthy work. |
| F2 | Existing metadata | Extract EXIF, IPTC IIM, XMP, GPS, file-system attributes, captions, descriptions, keywords, people and face regions, capture/camera information and usable embedded thumbnails. Preserve source keys, raw evidence and conflicts alongside normalised fields. |
| F3 | AI understanding | Produce schema-versioned candidates for captions, descriptions, keywords, objects, scenes, events, activities, environment, clothing, animals, OCR, people counts, composition, quality and visual embeddings. Record model, revision and evidence. Permit partial results and unknowns. |
| F4 | Geography | Index original GPS, offline reverse-geocoded country, administrative area, city, suburb and locality, named places, clusters and map selection. Support contextual suggestions and record precision, dataset and provenance. |
| F5 | People | Provide optional local face detection, private embeddings, candidate clustering, manual tagging, review, cluster merge/split and filtering by confirmed person. Require human confirmation for identity. |
| F6 | Relationships | Use capture time, distance, directory context, filename sequence, visual similarity, existing metadata, confirmed people and shared content to propose events and related photos. Preview bulk changes and let a user apply a reviewed event or location to a selected group. |
| F7 | Portable metadata | Read and merge standard fields, write eligible fields after review, preserve originals and unmodified fields, and use versioned XMP extensions only for gaps. Carry field provenance, verification and model/schema versions. |
| F8 | Search and exploration | Combine keywords, FTS descriptions/OCR, structured filters, dates, geography, confirmed people, events and duplicate groups. Provide semantic and visual similarity search when validated. Distinguish exact duplicates and approximate families. |
| F9 | Organisation | Propose folder and filename changes, date/event/location rules, custom rules and virtual albums. Show dry runs and conflicts. Require explicit approval, independent backups, journal verification and recoverability. Allow original relocation only in qualified profiles with companion integrity and catalogue identity preservation. Other profiles remain copy-only. |
| F10 | Consumer usability and productisation | After core functionality is implemented and tested, provide Simple mode by default, Advanced configuration and Developer diagnostics/provenance. Guide first-time setup with hardware-aware recommendations, configure available dependencies and require explicit model-download approval. Provide clear progress/estimates, thumbnail browsing, unified search, accessible responsive design, installation/dependency distribution and non-technical usability testing. Delivery is proposed in Phases 12A–12G; redesign is not authorised during Phase 4E. |

## Non-functional goals

- Design for hundreds of thousands of files. Use bounded memory, paged results, persistent batches and independent I/O and compute budgets. Record throughput, memory, queue latency, catalogue size and cancellation latency on synthetic workloads. Phase 1 defines the baseline on named hardware, including a 100,000-entry inventory run and a disconnect/restart run. User-facing latency budgets depend on those measurements.
- Preserve browsing and search availability during background activity. Make progress and recoverable errors visible and offer keyboard navigation and accessible presentation.
- Keep current-schema reads deterministic. Make migrations explicit and test upgrades with a backup and restore path. Use format and platform capability matrices with documented fallbacks.
- Ship with offline operation by default. Review support, redistribution, notices, native dependencies, models and datasets before distribution.

## Privacy and integrity

- Read-only discovery and analysis. Preserve existing metadata, original encoded image content, rendering behaviour and quality. Require explicit approval to replace human-confirmed metadata. Never automatically delete photographs.
- Embedded writes require a verified independent backup, explicit approval, staged editing without recompression, verification, a durable journal and restart reconciliation. Whole-file hashes may legitimately change. Keep file occurrence, binary fingerprint and visual identity independent.
- Keep face embeddings, clusters, internal IDs, private paths and operational journals local. Portable face fields require confirmed names and appropriate confirmed regions under an explicit publish choice. Apply a separate publication choice for sensitive structured fields such as location and OCR.
- Require explicit opt-in before transmitting any photo or coordinates. Disclose the provider, destination and payload and minimise or coarsen data where feasible. Keep biometric embeddings off external services under every configuration. Disable telemetry by default and avoid sensitive fields in logs.
- Use synthetic or specifically authorised fixtures. Development and automated testing must avoid personal archives.

## MVP and exclusions

The first usable archive MVP is a read-only vertical slice of Phases 1, 2 and 3A plus the baseline explorer and lexical filters from Phase 8. A user can register sources, run or resume an incremental inventory, inspect extracted metadata, find exact duplicates and browse available and offline records. Phase 1 delivers registration, scan progress, basic filtered inventory and error summaries on Windows x64. [Implemented Phase 1 semantics](phase-1-inventory.md).

Phase 2 adds read-only extraction and inspection of existing embedded and companion metadata. The catalogue separates observed evidence, field-level assertions, conflicts, effective filters and stale or failed extraction states. [Phase 2 coverage](phase-2-metadata.md)

Phase 3A establishes SHA-256 identity by occurrence revision and groups byte-identical candidates across sources. The UI distinguishes available memberships from previously verified offline, missing and previous-binding paths. Logical redundant byte totals count paths, with hard-link evidence reported separately. Phase 3B requires separate approval for visual-content identity and perceptual similarity. [Phase 3A requirements and semantics](phase-3a-binary-identity.md)

Phase 3B provides orientation-corrected exact canonical pixels under a versioned decoding protocol. It separately offers approximate pairwise perceptual suggestions for available occurrences, with adjustable Hamming distance. Keep exact binary, exact canonical and perceptual evidence separate and preserve per-occurrence context. Unsupported inputs and stale revisions must remain visible as processing states. [Phase 3B requirements and semantics](phase-3b-visual-identity.md)

MVP excludes mandatory AI, semantic/vector similarity, external services, geographic maps, biometric processing, portable writes, event inference and physical organisation. These remain later capabilities gated by the roadmap. Automatic deletion, unattended replacement of confirmed metadata and default external uploads are excluded product behaviours.

Phase 4A qualifies local description infrastructure and a labelled fixture experiment for F3. Require explicit software/model acquisition approval, verified local-only inference, versioned inputs, independent schema validation and traceable experimental evidence. User-facing description jobs and catalogue integration require separate Phase 4B approval. [Phase 4A design](phase-4a-ai-infrastructure.md)


Phase 6C recurring-person discovery is explicitly scoped, local and opt-in over current compatible cached face embeddings. Candidate groups are unnamed review suggestions; ambiguous/singleton/conflicting faces may remain unassigned. Grouping resists similarity chaining, preserves scoped provenance and safe continuity, supports durable incremental/rebuild workflows, and publishes complete fenced results only. Browsing does not initiate inference or modify photographs/companions. Named identities, human corrections and description enrichment require later phase approval. [Implemented constraints and qualification limits](development.md#phase-6c-recurring-person-discovery).
