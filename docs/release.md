# PhotoArchive Windows local qualification guide

PhotoArchive is a local desktop catalogue for Windows x64. The application is currently undergoing completion and release qualification. This local package must remain private pending owner approval of public distribution and dependency licensing review.

## Install, open and upgrade

Use an installed, trusted .NET 10 x64 runtime. The framework-dependent package contains the desktop application and resolved native libraries. It includes no model weights, OCR trained data, geographic packs or private catalogue. Run the package's `Install-Windows.ps1` with an explicit directory for application versions. It verifies the file manifest before and after copying and creates a version-specific installation directory. Launch `app/PhotoArchive.Desktop.exe` from that directory. The same executable can be run directly from the extracted `app` folder. Optional components are configured in Workspace settings.

For upgrade, close all PhotoArchive instances using the affected workspace and back up the workspace independently. Install the new application version alongside the previous one. Open the chosen workspace in the new executable. Each additive migration of an existing catalogue makes and verifies a consistent private SQLite pre-upgrade backup under `migration-backups` before changing its schema. Keep that backup and the previous application version. A previous executable cannot safely open a newer-schema catalogue. To roll back, restore a consistent pre-upgrade catalogue to a separate workspace with PhotoArchive closed and open it in the matching earlier version; later private changes need separate preservation/reconciliation. Do not replace a live SQLite/WAL database. Application removal means removing only the specifically installed version directory after closing it. The workspace, sources, backups and model directories have separate lifecycles and remain under owner control.

## Getting started

1. Launch PhotoArchive, create or choose a fixed local workspace, and add the photograph folder you intend to index. Include subfolders only when desired.
2. Discovery is read-only. Open Photo explorer while processing continues. Use filename, text, date, confirmed people, saved place and event filters. The catalogue remains browsable when a source disconnects.
3. Process folder offers independent optional operations. Local model installation is optional; configure approved existing paths in Settings. Current ONNX models run on CPU. Use small scopes and review actual resource use before processing large collections.
4. Use recurring people suggestions and manually confirm named people, then browse reviewed memberships. Use Events to discover cached candidate occasions and confirm event memberships. Suggestions are experimental.
5. Review description fields privately before preparing a portable publication or organised copy. Select an independent backup directory, preview exact paths/content and explicitly approve. Incomplete operations remain in saved plans for review and recovery. The qualified writer creates full-name XMP for detected JPEG on fixed local NTFS and merges a single compatible unambiguous existing companion. Existing bytes are backed up and retained under a journalled name. Copy-only organisation supports multi-selection, templates and unambiguous XMP companions. Virtual albums are private reviewed selections.

## Privacy, backup and troubleshooting

The catalogue includes private paths, metadata, descriptions, OCR, face observations and biometric embeddings. Protect access to the workspace, its consistent SQLite backups and the separately stored operation backups. Local storage is not encryption or anonymity. Do not copy a live database file alone; use a consistent SQLite backup or close all instances and account for WAL files. No processing network service is required for inventory, metadata browsing, cached search, people discovery or events. Local Ollama-based descriptions require the separately configured qualified service with cloud disabled; models must be acquired only after applicable approval. No model is automatically downloaded. If a provider is missing, use other available operations. If a source disconnects or changes binding, reconnect/reconcile before processing. For file operations, resolve the journal's issue and resume the exact approved plan; never manually overwrite a conflicting output or discard staging/backup evidence before understanding the state.

## Release acceptance still required

- Complete remaining programme work and integrated journeys, including embedded JPEG replacement qualification, additional portable fields and review workflows, companion/backup recovery under physical failure conditions and fuller integrated event/description workflows. The staged-only ExifTool spike preserved the encoded JPEG scan but changed the structure of an untouched region property, so embedded replacement remains unavailable.
- Verify keyboard/focus, display scaling, contrast and beginner usability with independent participants. Automated native desktop smoke tests do not establish human acceptance.
- Complete Windows dependency installation validation, licensing review of every redistributed component, signing and release approval. The package's `third-party/packages.json` enumerates resolved dependencies and retained licence/notice material. Missing full notices require review before external distribution.
- Preserve the independent YuNet/SFace redistribution restrictions, other model/data acquisition and licensing boundaries. No public product release is authorised by this local package.

See the repository's development record and programme checkpoint for the measured limits and completed verification.
