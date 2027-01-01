# Phase 16A engineering validation

This Windows x64 build requires the .NET 10 Desktop Runtime. Use an isolated workspace and approved test copies. The package manifest identifies the source commit and payload hashes. The installer verifies the package and installed files. Keep the previous installation and backup available.

- #23 adds bounded read-only JPEG analysis for progressive images, declared motion-photo containers and a single Samsung motion-video block. Uncalibrated EXIF colour requires a validated RGB profile. Unsupported auxiliary images, unknown payloads and malformed data remain excluded. Use **Review retry plan** in Jobs for failed inputs.
- #15–18 introduce first-run opt-outs, accessible step highlighting, advanced component controls and explicit incomplete-setup confirmation. Verified tools activate at **Finish setup**. Choose discovery or review a processing plan separately.
- #19–22 preserve processing choices, skip matching when there are no saved places, retain private processing approval and display committed progress. Jobs shows search when completed work produced searchable evidence.
- #24–26 retire the initial setup message when new work starts, format shutter speeds and distinguish conflicts and extraction warnings.

Schema 31 records skipped saved-place matching. Opening an older catalogue creates a pre-upgrade backup under **migration-backups**. To roll back, close the application and restore the backup into a separate workspace with the matching older executable. Retain newer work for reconciliation.

## Release gate

The owner reported 1,242 extra-data rejections and two colour rejections in RC6. Synthetic compatibility checks cannot identify the owner's payloads or establish identical revisions. RC7 qualification requires a local comparison on approved copies. Owner acceptance, physical accessibility and outstanding specialist checks remain open.
