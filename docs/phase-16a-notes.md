# Phase 16A engineering validation

This Windows x64 build requires the .NET 10 Desktop Runtime. Use an isolated workspace and approved test copies. The package manifest identifies the source commit and payload hashes. The installer verifies the package and installed files. Keep the previous installation and backup available.

- #23 adds bounded read-only JPEG analysis for progressive images, declared motion-photo containers and a single Samsung motion-video block. Uncalibrated EXIF colour requires a validated RGB profile. Unsupported auxiliary images, unknown payloads and malformed data remain excluded. Use **Review retry plan** in Jobs for failed inputs.
- #15–18 introduce first-run opt-outs, accessible step highlighting, advanced component controls and explicit incomplete-setup confirmation. Verified tools activate at **Finish setup**. Choose discovery or review a processing plan separately.
- #19–22 preserve processing choices, skip matching when there are no saved places, retain private processing approval and display committed progress. Jobs shows search when completed work produced searchable evidence.
- #24–26 retire the initial setup message when new work starts, format shutter speeds and distinguish conflicts and extraction warnings.

Schema 31 records skipped saved-place matching. Opening an older catalogue creates a pre-upgrade backup under **migration-backups**. To roll back, close the application and restore the backup into a separate workspace with the matching older executable. Retain newer work for reconciliation.

## Release gate

The owner reported 1,242 extra-data rejections and two colour rejections in RC6. Synthetic compatibility checks cannot identify the owner's payloads or establish identical revisions. RC7 qualification requires a local comparison on approved copies. Owner acceptance, physical accessibility and outstanding specialist checks remain open.

## Phase 16B diagnostic for #23

Run from the repository root with the three retained packages. Supply only an isolated, approved copy folder. The optional snapshot must be a consistent standalone SQLite copy with no journal or WAL files. Specify the RC6 processing workflow ID for revision matching.

```powershell
dotnet run --project tools/PhotoArchive.AiEvaluation -c Release -- jpeg-qualification <copy-folder> <snapshot> <workflow-id>
```

The tool checks the decoder assemblies and native library against the package manifests. It compares analysis and OCR preparation under the same policy, without inference. The private run under `.artifacts/ai-evaluation` contains the inventory, structural observations, decode results, representative IDs and integrity check. A primary-only decode after a trailer rejection is diagnostic evidence. Full-file acceptance governs coverage. A digest match establishes equivalent bytes. Multiple occurrences can share those bytes, and missing or conflicting digests leave revision identity unresolved.

The 12 retained synthetic JPEGs produced 7 RC5, 3 RC6 and 7 Phase 16A acceptances in each profile. Both profiles showed zero pixel differences between mutually accepted outputs. Phase 16A rejected unknown text, a truncated image, an additional JPEG, uncalibrated EXIF without a profile and a damaged Samsung directory. The owner selected synthetic checks only. RC7 remains on hold.
