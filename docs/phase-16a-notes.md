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

## Phase 16C owner-copy qualification for #23

The Phase 16B diagnostic at `970492b` verified the package manifests and the hashes of the application, infrastructure, SkiaSharp and native Skia libraries. The three packages used the same 16 MP, 8,192-pixel edge and 32 MiB policy. A read-only SQLite backup passed `quick_check`. All 1,245 current files matched unique RC6 workflow revisions by SHA-256 and relative path. There were no missing or conflicting digests, unmatched files or superseded revisions. The original catalogue hash stayed unchanged.

| Build | Policy | JPEG accepted | JPEG refused | PNG accepted | PNG refused |
|---|---|---:|---:|---:|---:|
| RC5 `0fceef7` | Analysis | 655 | 588 | 0 | 2 |
| RC5 `0fceef7` | OCR | 1,224 | 19 | 0 | 2 |
| RC6 `994ba68` | Both, each | 1 | 1,242 | 0 | 2 |
| Phase 16A `e276f21` | Both, each | 1 | 1,242 | 0 | 2 |

RC5 refused 18 JPEG trailers and one ICC-bearing JPEG under both policies. Analysis also deferred 569 JPEGs on resource limits. RC6 and Phase 16A accepted the ICC-bearing JPEG. Phase 16A recovered zero additional inputs over RC6. The RC6 workflow recorded one success, 1,242 trailer refusals and two rendering refusals in each of visual fingerprints, descriptions, semantic search, OCR and face detection. Face comparison excluded 1,244 inputs. Both PNGs contain sRGB and gAMA chunks with gamma 45455. The shared PNG preparation gate rejects gAMA in all three builds.

All 1,242 refused JPEGs have a complete primary EOI followed by a Samsung SEF version 107 directory with two to eight entries. The directory lengths, entry headers, offsets and extents account for the full trailers. RC6 rejected all 1,242 as extra data. Phase 16A reported 1,227 trailer refusals and 15 additional-image refusals.

- **1,224 metadata-only trailers** contain no additional JPEG start marker. The Phase 16A Samsung validator expects version 101 with a single motion entry. Primary-only diagnostics succeeded for all 1,224 under both policies. The 655 analysis and 1,224 OCR comparisons against accepted RC5 outputs matched dimensions, orientation and RGBA SHA-256. The one mutually accepted RC6 and Phase 16A JPEG also matched under both policies.
- **15 motion photos** have five SEF entries and a bounded MP4 with complete ftyp, mdat and moov boxes. XMP specifies 59 bytes of primary padding and zero video padding. The MP4 begins 161 bytes after EOI and the declared length includes the 72-byte SEF directory and 8-byte footer. The XMP parser rejects the explicit video padding attribute before validating the trailer. Phase 16D corrected the combined size from 68 to 80 bytes after rechecking all 15 files.
- **Three auxiliary-image files** contain depth data and a second JPEG with its own SOI and EOI. Keep these excluded.

The next correction should validate bounded SEF 107 metadata directories against observed type and name pairs, including repeated types with distinct names. Require complete, non-overlapping coverage and reject unknown or image-bearing entries. Validate motion declarations against the actual SEF blocks and MP4 bounds separately. For PNG, test a narrow sRGB and gAMA path with valid CRCs, consistent colour declarations and verified rendering. Keep existing mutation safeguards and resource limits.

All 1,245 files retained their SHA-256, length, creation and modification times and attributes through the final check. No sidecars were present. The qualification covered preparation only. Full inference and synthetic reruns were skipped. Limit manual UAT to unaffected workflows until the correction is requalified. RC7 and owner acceptance remain on hold.

## Phase 16D read-only preparation for #23

Analysis and OCR now validate the complete SEF trailer before decoding the primary image. Version 107 requires contiguous blocks with matching directory tags, known names, bounded text and full coverage. Two distinct names may share the editor type. Version 101 retains its single motion-block check. The five-entry version 107 motion layout requires the observed XMP padding, exact MP4 start and a length covering the MP4 and SEF directory and footer. Only the declared MP4 extent reaches the box validator. The PNG path accepts consistent sRGB and gAMA 45455 declarations with checked order, lengths and CRCs. The decoder identity advances to JPEG-v3 so existing results under the prior protocol can be retried. The resource limits and original-file mutation policies are unchanged.

Supply the Phase 16C inventory as the final argument to compare the current Release build against the exact baseline, including PNGs. The diagnostic checks the inventory before preparation and repeats the integrity check afterwards.

```powershell
dotnet run --project tools/PhotoArchive.AiEvaluation -c Release -- jpeg-qualification <copy-folder> <snapshot> <workflow-id> <baseline-inventory>
```

Both policies accepted 1,240 of 1,243 JPEGs and both PNGs, recovering 1,241 inputs over RC6. The accepted JPEGs include 1,224 metadata-only trailers, 15 motion photos and the previously supported ICC image. Three auxiliary JPEG and depth cases remained unsupported with `UnqualifiedJpegTrailer`. There were no resource deferrals. Bounded scaling handled 570 JPEGs above 16 MP.

All 1,245 SHA-256 revisions and file attributes matched Phase 16C. The original catalogue hash and the reconciliation report were unchanged. Dimensions, orientation and RGBA SHA-256 matched all comparable RC5 and RC6 outputs, the retained primary-only probes, and independent in-memory references for the 15 motion primaries and two sRGB PNGs. The diagnostic and desktop Release builds passed with 33 targeted tests. Full-library inference and installed end-to-end tests remain outstanding. Owner acceptance and RC7 remain on hold.
