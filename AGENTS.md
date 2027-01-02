# PhotoArchive repository guidance

Implementation-first approach and resource efficiency
Prioritise getting the requested functionality implemented and working. Apply a pragmatic, incremental development approach rather than treating every task as a production release.
- Begin implementation immediately. Do not produce another implementation plan unless explicitly requested.
- Minimise token usage, context consumption, unnecessary tool calls and redundant work.
- Inspect only the files and dependencies necessary to complete the task.
- Reuse existing code, components, documentation, tests and verification evidence.
- Prefer simple, maintainable solutions over unnecessary abstractions, dependencies or architectural changes.
- Make reasonable implementation decisions independently without requesting approval for minor details.
- Avoid unrelated refactoring, speculative improvements and scope expansion.
- Work around non-critical missing information or assets where practical.
Testing and verification
- Use focused, risk-based testing directly related to the changes.
- Run only the tests and build checks necessary to establish that the requested functionality works.
- Do not automatically run complete regression suites, historical security audits, extensive browser checks or exhaustive acceptance matrices.
- Do not repeat successful verification unless subsequent changes invalidate the results.
- Preserve existing security controls, authorisation boundaries and data integrity.
- Expand verification only where the nature or risk of the changes genuinely requires it.
Documentation and reporting
- Update existing documentation only where necessary.
- Do not generate redundant implementation plans, audit reports, architecture documents or acceptance reports.
- Keep progress updates brief and avoid narrating routine operations.
- Provide a concise completion report covering implemented functionality, verification results and any genuine blockers or outstanding decisions.
The objective is working, maintainable functionality delivered efficiently. Comprehensive hardening, optimisation, documentation and production-readiness validation can be undertaken separately when explicitly requested.
Once the requested functionality is implemented and sufficiently verified, stop. Do not continue searching for additional improvements.

## Issue-driven work

- Follow [findings management](docs/findings-management.md). Capture even minor findings in GitHub Issues. Confirm the saved issue number and link before proceeding to the next manual finding. Report failed saves as unsaved and retain the observation privately.
- Read the referenced issue and acceptance criteria first. Carry its number through implementation, verification, authorised commits and the completion report. Inspect relevant code and tests, correct the root cause and use targeted checks proportionate to risk.
- Report evidence and remaining limitations separately from owner acceptance. Leave owner checks open until the owner records a decision. Use neutral references such as `Refs #123` while acceptance remains pending. Avoid automatic closing keywords in commits and pull requests.
- Keep public evidence synthetic and non-identifying. Retain private evidence locally and cite only an opaque reference.

## Architectural principles

- Keep PhotoArchive local-first. Design the SQLite catalogue as an index of portable descriptions and an owner of private and operational state. Keep those two retention classes explicit.
- Keep the application layer independent of UI, storage, metadata tooling and model vendors. Compose concrete adapters at the desktop entry point. Add projects and interfaces when a concrete use case establishes a boundary.
- Preserve provenance and conflicts. Mark unknown information as unknown. Distinguish original observations, machine suggestions and human confirmation per field.

## Development and verification

- Use the pinned .NET feature band, nullable reference types, repository EditorConfig, central package versions and lock files. Use asynchronous I/O and cancellation where the feature needs them. Keep generated output out of source control.
- Build and run all tests for changes. Verify the evaluated project graph when changing boundaries. Use deterministic synthetic fixtures or explicitly authorised fixtures within the repository. Exercise failure, cancellation, restart and recovery when changing durable workflows.
- Update the applicable requirements, architecture decisions, metadata contract or phase acceptance criteria with behavioural changes. Record actual verification and any skipped checks.
- Keep development writes inside the repository and test catalogues and archives under approved repository-local fixture directories. Obtain explicit owner approval before committing or pushing. Phase 3A covers read-only binary hashing, and Phase 3B covers canonical pixels and perceptual suggestions using private catalogue writes. Start later phases only after owner approval.

## Artifact retention and cleanup

- Follow the artifact retention section in `docs/development.md`. Use `tools/Clean-Artifacts.ps1` in dry-run mode first; deletion requires `-Execute`. Never use blanket `git clean` or remove `.artifacts` wholesale.
- Retain the current and previous accepted release packages, active installation, required rollback version, owner workspaces, acceptance fixtures, private state, recovery backups, validation evidence and licensing notices. Identify active settings and registered archive/component roots before cleanup. Keep uncertain artifacts.
- Reuse acquired models, runtimes, data packs and package caches. Remove duplicate build/publish/install outputs after verification, rather than acquiring replacements. Inspect phase6a/phase6b dependencies before touching their contents.
- After successful validation, keep compact reports and remove reproducible synthetic datasets and temporary test workspaces once no acceptance, dependency or recovery use remains. Only mark reviewed generated fixture roots with `.cleanup-disposable`; never mark personal photographs or sidecars. Preserve explicitly retained fixture dependencies in the local protection list.
- Keep cleanup logs, protection lists and compact evidence under ignored `.artifacts/maintenance/`. Do not commit generated artifacts. Verify protected workspace/component availability and release manifests after cleanup without processing personal photographs.
- Keep the total persistent repository footprint at or below 20 GiB, including Git and ignored files. Warn at 18 GiB and prefer at or below 16 GiB where practical. Measure before and after development. Temporary build and qualification growth requires sufficient free space and safe cleanup. Protect RC2, RC3 and RC4 packages and installations, rollback baselines and UX evidence. Reuse build outputs and avoid intermediate UX release packages or duplicate installations. Report any blocker to compliance and preserve protected resources and unresolved operations.
- For automated RC3 acceptance use fresh GUID runs under ignored `.artifacts/rc3-acceptance/` and preserve the RC2 baseline. Reuse the installation and approved components. Preserve hashes, compact matrices, relevant screenshots and recovery evidence. Use the scoped cleanup preview for reviewed scratch only.

## Privacy and file safety

- Exclude personal archives from development and automation. Keep paths, names, coordinates, OCR, images, fingerprints and embeddings out of diagnostics by default.
- Disable external processing and telemetry by default. Require explicit runtime opt-in for any future approved external provider and disclose the destination and payload. Keep biometric embeddings local and private under all settings.
- Discovery and analysis open originals read-only. Keep portable writes behind an approved, format-specific transaction plan, a verified backup, a persistent journal and post-write checks. Preserve the encoded image payload, rendering-critical properties and untouched metadata. Put unsupported files on the sidecar path only when its own checks pass.
- Never automatically delete photographs or overwrite human-confirmed information. Require explicit owner approval before destructive development operations. Future archive mutations require an explicit user-approved plan. Use copy-only organisation when that phase arrives.

## Engineering journal

- Add a concise entry to [the engineering journal](docs/engineering-journal.md) for significant fixes and architectural decisions. Link the relevant issues and commits, explain the evidence behind the decision and record measured results and limits.
- Distinguish preparation, installed workflow checks and owner acceptance. Use aggregate evidence only and keep private material out of the journal.
