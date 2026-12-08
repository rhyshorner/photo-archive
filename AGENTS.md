# PhotoArchive repository guidance

## Architectural principles

- Keep PhotoArchive local-first. Design the SQLite catalogue as an index of portable descriptions and an owner of private and operational state. Keep those two retention classes explicit.
- Keep the application layer independent of UI, storage, metadata tooling and model vendors. Compose concrete adapters at the desktop entry point. Add projects and interfaces when a concrete use case establishes a boundary.
- Preserve provenance and conflicts. Mark unknown information as unknown. Distinguish original observations, machine suggestions and human confirmation per field.

## Development and verification

- Use the pinned .NET feature band, nullable reference types, repository EditorConfig, central package versions and lock files. Use asynchronous I/O and cancellation where the feature needs them. Keep generated output out of source control.
- Build and run all tests for changes. Verify the evaluated project graph when changing boundaries. Use deterministic synthetic fixtures or explicitly authorised fixtures within the repository. Exercise failure, cancellation, restart and recovery when changing durable workflows.
- Update the applicable requirements, architecture decisions, metadata contract or phase acceptance criteria with behavioural changes. Record actual verification and any skipped checks.
- Keep development writes inside the repository and test catalogues and archives under approved repository-local fixture directories. Obtain explicit owner approval before committing or pushing. Phase 2 permits read-only discovery and metadata extraction with private catalogue writes. Start later phases only after owner approval.

## Privacy and file safety

- Exclude personal archives from development and automation. Keep paths, names, coordinates, OCR, images and embeddings out of diagnostics by default.
- Disable external processing and telemetry by default. Require explicit runtime opt-in for any future approved external provider and disclose the destination and payload. Keep biometric embeddings local and private under all settings.
- Discovery and analysis open originals read-only. Keep portable writes behind an approved, format-specific transaction plan, a verified backup, a persistent journal and post-write checks. Preserve the encoded image payload, rendering-critical properties and untouched metadata. Put unsupported files on the sidecar path only when its own checks pass.
- Never automatically delete photographs or overwrite human-confirmed information. Require explicit owner approval before destructive development operations. Future archive mutations require an explicit user-approved plan. Use copy-only organisation when that phase arrives.
