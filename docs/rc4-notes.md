# PhotoArchive Engineering RC4

Private Windows x64 build for local evaluation. Requires the .NET 10 x64 runtime. The [user guide](user-guide/README.md) explains setup, private review and the separate publication and file operations. The [owner acceptance guide](release.md) includes installation and verification commands.

## Changes since RC3

- Guided setup reviews folder scope and optional components before discovery. The gallery opens directly and keeps selection and filters when returning from inspection.
- People, places, events and albums have searchable collections. Machine suggestions require human confirmation.
- Processing presets show prerequisites and unavailable operations. Jobs reports stage results, aggregate counts and saved progress. A reduced plan requires an explicit choice.
- Private editing, publication, organisation and recovery share the gallery context. Changing a plan requires fresh approval.
- Phase 13F corrects a processing-page crash, restores keyboard focus to the inspected photograph and keeps the active photograph associated with its actions when gallery results change.

## Limits

Schema 28. Keep an independent workspace backup and a matching earlier version. The portable sidecar, embedded JPEG and physical file operations have different eligibility rules. Original whole-file replacement, original JPEG packet expansion and original moves across volumes or unequal source bindings remain deferred.

Models, OCR language data, ExifTool and geographic packs are separate. Local descriptions require a separately approved local service and model. Component availability and recognition quality vary. Human evaluation, physical interruption, constrained storage and final owner acceptance remain open.

The package is unsigned. Check the supplied manifest with the installer and inspect the dependency inventory in **third-party**. Exact notices and redistribution rights require further review. Public distribution is outside this engineering release.
