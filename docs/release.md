# PhotoArchive engineering RC 3 — owner acceptance guide

The owner accepts this private Windows x64 Engineering RC 1 at repository checkpoint `670e404` as the stable baseline for controlled private owner evaluation, subject to its documented limitations. All archive modifications in this guide require disposable photographs. Programme acceptance, independent human acceptance, physical-device qualification and commercial clearance remain open. Work entirely in an isolated collection and workspace.

Engineering RC 2 is the subsequent private defect-correction evaluation build. The accepted RC 1 package remains the historical baseline. Existing approved deferrals and all outstanding acceptance and release gates continue to apply. In RC 2, choose the anchored Publication action or Organisation action before using its preview button.

Engineering RC 3 is the private consolidated correction candidate. Retain RC 2 for rollback. The same approval, backup and original-file restrictions apply. Review the [programme](programme.md) for the tested scope.

## Automated functional acceptance

Owner testing paused at Step 79 before sidecar publication. The [programme](programme.md) retains prior evidence and approved limits. From the repository root in an interactive Windows session run `powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/rc2/Run.ps1`. Use the pinned SDK, the existing package cache, installed RC3, local ExifTool, English OCR data and local CLIP folder listed below. The command uses a fresh synthetic run and process-local component settings. Windows must allow the application's directory handles for mutation checks. The native picker can require an interactive desktop. The harness uses UI Automation, a native button message for the folder picker, and window captures. It records failures and blocked checks and returns a nonzero exit code for either.

Read `matrix.csv` under the printed run directory. Each service scenario groups its parameter cases. UI, read-only catalogue, independent file checks and simulated interruptions have separate method labels. Inspect the two event screenshots for the stale-preview check. The run also records the installed manifest, hashes, test reports and repository footprint. The owner catalogue and manually prepared source remain outside the run. Physical storage and human acceptance remain open.

The RC3 run passed all 69 previously executed scenarios. The installed harness and targeted follow-ups recorded 83 passed, zero failed, two blocked and two deferred. Use `comparison.csv` for the RC2 comparison and `matrix.csv` for the full result. The harness exits with status 1 while physical checks remain blocked. See the [programme](programme.md) for the checkpoint and outstanding gates.

The 27 December 2026 RC2 staged run produced 61 passes and eight failures across 69 executed scenarios, with three blocked and two deferred. The service and installed UI both reproduced confirmed-name search failure. Direct Explorer enabled CLIP while Named people and Events opened Explorer without it. The empty second event retained the first preview. Group confirmation cleared the selected member while retaining the group. The registration error persisted after a valid edit. Two gamma-tagged PNGs and a JPEG with an ICC marker lacked previews. The 597 × 440 PNG also failed in the inspector. These inputs reproduce the symptoms without establishing the owner files' metadata.

Conflicting dimensions and mixed capture precision preserved observations but left the projected values unknown. A synthetic image above the edge limit triggered `VisualResourceLimit` before OCR downsampling. A later successful scan retained the earlier metadata error in the tested summary. The recurring confirmation counter remains unverified. The installed desktop resumed and restored an injected interruption, with original and backup hashes verified. The service tests covered companion merge and recovery, embedded copies, relocation, saved places, albums, duplicate groups and filtering. Device interruption, capacity-limited storage and independent human assessment remain outstanding.

## 1. Install and prepare

Use a trusted installed .NET 10 x64 runtime. From the repository, open PowerShell and set the package and short installation parent:

```powershell
$package = (Resolve-Path '.artifacts/release/PhotoArchive-win-x64-engineering-rc-3').Path
$installParent = Join-Path $PWD '.artifacts/owner-install'
New-Item -ItemType Directory -Force -Path $installParent | Out-Null
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$package/Install-Windows.ps1" -Destination $installParent
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$package/Install-Windows.ps1" -Destination $installParent -VerifyOnly
$exe = Join-Path $installParent 'PhotoArchive-engineering-rc-3/app/PhotoArchive.Desktop.exe'
```

The installer checks the package manifest, stages and verifies the entire version, then moves the verified directory into place. It refuses an existing version, unexpected files, changed hashes or reparse points. Keep the package for verification. If installation fails, inspect the error and preserve any partial staging evidence. A different short installation parent allows a fresh attempt. Installation is per-version and side by side. This build is unsigned and for private evaluation. No administrator account is needed for ordinary use.

Create a fresh disposable test area in the repository. The local owner acceptance kit contains previously authorised and synthetic fixtures, and a baseline hash list. It is stored separately from the package.

```powershell
$kit = (Resolve-Path '.artifacts/owner-acceptance/engineering-rc-1/fixtures').Path
$test = Join-Path $PWD ('.artifacts/owner-acceptance/run-' + [Guid]::NewGuid().ToString('N'))
$archive = Join-Path $test 'archive'
$other = Join-Path $test 'other'
$workspace = Join-Path $test 'workspace'
$backup = Join-Path $test 'backup'
$copies = Join-Path $test 'copies'
New-Item -ItemType Directory -Path $archive,$other,$workspace,$backup,$copies | Out-Null
Copy-Item -Path "$kit/*" -Destination $archive -Recurse
Get-ChildItem $archive -File -Recurse | Get-FileHash -Algorithm SHA256 |
    Export-Csv (Join-Path $test 'before.csv') -NoTypeInformation
& $exe --workspace $workspace
```

Alternatively, use your own expendable copies with known hashes. Never point this acceptance workspace at the originals of a personal collection.

## 2. First run, discovery and browsing

1. Choose the archive folder in Welcome, name it, and explicitly choose whether to include subfolders. Recursion is initially off. The kit has seven top-level JPEG candidates and eight with recursion, including an exact duplicate in a nested directory. The companion XMP is associated metadata and is excluded from photograph counts. One deliberately malformed JPEG should produce a readable warning or unavailable image preview.
2. Configure ExifTool if the existing authorised executable is available. Choose Process folder for the selected source and run discovery, metadata and exact duplicate analysis. Observe progress, pause/resume or cancel a longer job, and then resume or start again. Check that search remains usable and completion or cancellation is clear. Check original hashes against before.csv after read-only processing.
3. Open Photo explorer. Search for crew, inspect a photograph and its metadata, use more filters and clear them. Search for an absent term and use Clear filters from the empty state. Browse the duplicate group and the nested photograph. Try navigating and inspecting with the keyboard. Check that selection, metadata values and photographic content correspond.
4. Close and reopen the workspace. Search again, including with a source unavailable. Cached catalogue information should remain available and unavailable originals should be identified.

## 3. Configure optional local processing

From Workspace settings, open Local components. Browse to already acquired, approved components when present. The following repository-relative paths identify the existing engineering resources, which are separate from the package.

| Component | Existing local path |
|---|---|
| ExifTool | .artifacts/exiftool/exiftool-13.66_64/exiftool.exe |
| Semantic search CLIP | .artifacts/semantic-model/clip-vit-base-patch32 |
| English OCR | .artifacts/ocr/tessdata |
| Face detection YuNet | .artifacts/phase6a/models/face_detection_yunet_2023mar.onnx |
| Face recognition SFace | .artifacts/phase6b/models/face_recognition_sface_2021dec.onnx |
| World geography | .artifacts/geography/world-pack |
| Australia geography | .artifacts/geography/australia-pack |

If previously acquired and approved, an existing local Ollama vision model can be selected, such as qwen3-vl:4b-instruct-q4_K_M. Keep cloud processing disabled. Verify active path status, including any environment override, save and reopen. Core catalogue operations work without optional models. Do not acquire new components during this exercise. The models and data have their own licensing and hardware requirements.

Run enabled operations on the small source independently. Try a semantic query, OCR text inspection, recurring people suggestions and visual description review where the components are configured. Treat suggestions and inferred locations as experimental. Check provenance, correct or reject inaccurate suggestions, and confirm only information you can establish. No automatic human confirmation is expected. Face embeddings remain private.

## 4. People, places, events and albums

Open People and confirm a named person or use manually reviewed memberships. Search by the confirmed name, edit a mistaken suggestion and verify the revised membership. Use Places/Map for known GPS evidence. The synthetic padded JPEG has Sydney coordinates. Create a saved place, associate a photograph and inspect confirmed versus inferred evidence. In Events, create an occasion and add selected photographs, then verify event membership in Photo explorer. Create an album and add selected photographs. Review a title and description privately. Reopen the workspace and verify that decisions and memberships persist. Use your own known facts for real photographs and retain unknown values as unknown.

## 5. Metadata review and publication

Open Review and archive management from the selected photograph. In Review, inspect observed metadata and conflicts, then confirm the intended title, description or attribution. For every operation, select an independent backup directory, preview the exact operation and read the paths and scope before approving. Attempt approval without checking the confirmation box and verify refusal. Save the reviewed plan, explicitly approve it and inspect the verification result and any recovery option.

- Companion publication on disposable with-companion.jpg updates the compatible adjacent .jpg.xmp while preserving the image hash and untouched companion information. Review the reindexed values and use the recovery history to restore the prior companion. Qualified companion formats are detected JPEG, PNG, TIFF, WebP and DNG matching their extensions on fixed local NTFS with unambiguous compatible companions.
- Embedded JPEG copy using ordinary-unpadded.jpg can grow an insufficient standard XMP packet. Confirm a longer description (for example 3,000 characters), choose JPEG with embedded XMP and the separate copies directory. Preview shows the expanded packet and output size when the qualified marker profile applies. Approve and verify the output opens, retains visual pixels, carries the reviewed description and leaves the original hash unchanged.
- Original JPEG metadata update using padded.jpg requires a compatible existing packet with sufficient capacity. Approve only after previewing a verified backup and specific fields. Verify changed metadata, inspect the photograph, then explicitly restore original bytes and compare the original SHA-256. Reindex and verify the observed metadata. Insufficient original capacity and atomic whole-file replacement remain restricted.

For an unsupported or ambiguous file, expect an explanation or a refused plan. Preserve all evidence and choose an available verified copy or compatible companion route.

## 6. Physical organisation and identity

Use only disposable copies. Create an existing target directory or add the empty other folder as a second registered archive and complete a successful discovery of both roots. Both roots must be on the same fixed local NTFS volume, with matching current binding generations and authoritative inventories. Both must remain available.

Choose a photograph with private reviewed information and a companion, if available. In Organise, choose the backup folder and preview a renamed pathname within the source. For relocation to the second registered source, select it in Relocation destination archive, leave the relative folder template empty to use its root and choose an unused filename such as relocated-{name}{ext}. Preview relocation to selected archive. Review the exact image and companion destination paths, approve and wait for completion.

Verify that the original path is now absent, the destination exists with the same SHA-256, and any companion moved as planned. Find the same catalogue photograph under the destination source. Its confirmed person, place, event, album and reviewed descriptions should persist. Source-specific contextual evidence may become stale and require review. Explicitly restore the operation and confirm the original path, hash, companion and catalogue identity. A collision must refuse or preserve the conflicting file for recovery. Cross-volume relocation, different binding generations, removable/cloud roots, hard links, alternate streams and unsupported paths remain restricted. A verified organised copy is the available route for broader movement.

## 7. Recovery, backup and upgrade

For an interrupted planned mutation, preserve the journal, backup, stage and all conflicting files. Reopen the workspace and inspect saved plans and attention messages. Read the operation state before explicitly choosing retry/resume or restore, including any renewed approval. A deliberate destination collision in a disposable experiment should protect the conflicting object and leave the source recoverable. Verify hashes and observed metadata after recovery. Do not delete the evidence to clear the status.

Close every application instance using the workspace before making an independent directory backup. Include the catalogue, any SQLite companion files present and workspace settings. Keep archive and operation backups separately. A live SQLite file copy is unsafe.

Install newer application versions alongside earlier versions. Open a backup-controlled copy of a previous workspace. Schema 26 upgrades to 27, with a verified pre-upgrade SQLite snapshot in migration-backups. Verify known photographs, decisions and search after migration. For rollback, close the application, restore the pre-upgrade catalogue into a separate workspace and open it with completion-preview-11. Keep the newer workspace and reconcile any subsequent archive or private changes separately. Earlier executables refuse subsequent schemas. To remove the application, close it and remove only its specifically installed version directory. Keep workspace, photograph, backup and model directories independently.

## 8. Additional physical and accessibility acceptance

These owner tests require resources beyond normal application use. Record the actual device type, NTFS or other filesystem, free capacity, operation, result, hashes and recovery outcome.

- **Spare physical hardware and disposable files.** Use a dedicated test drive or isolated spare device. Exercise discovery while disconnecting/reconnecting the device. Check offline catalogue browsing, same-device reconnection and deliberate replacement-device binding handling. For original mutation qualification, use a spare fixed NTFS device in a controlled environment, deliberately interrupt a disposable operation and recover after reconnecting. Expect unsupported removable mutations to refuse. Use controlled shutdown or device interruption only on expendable hardware and fixtures. Repeat receipt, companion movement and restoration at the intended failure boundaries.
- **Capacity-limited volumes and administrator access.** On an isolated Windows test system, create two small disposable fixed NTFS virtual disks using approved administrative tooling. Confirm the backing file, drive identities, capacity and destination before filling only the test volume. Exercise staging and backup capacity refusal with less than the planned output size available, release space and retry, verify hashes and recover. Exercise cross-volume copied output and confirm original relocation refuses a different volume. Virtual-disk results establish those storage conditions separately from physical-device qualification.
- **Independent participants and assistive technology.** Ask a participant unfamiliar with PhotoArchive to complete sections 1–6, including setup, search, a confirmed decision and understanding an approval. Exercise Windows 100%, 150% and 200% scaling, light and dark themes, reduced-size windows, keyboard-only tab order, visible focus, Narrator and readable status. Record clipping, blocked actions, contrast and unclear terminology with exact reproduction steps. Repeat affected flows after fixes.

## 9. Known limits and release decision

Qualified original embedded updates use the existing packet's fixed-length space. Expanded standard XMP copies are limited to known marker structures without opaque offset-sensitive application metadata. Whole-file atomic replacement lacks a safe conditional pathname-identity replacement under the current Windows sharing model. Cross-volume and differing binding-generation original transfers remain restricted. The owner explicitly approves deferral beyond initial release scope of race-safe atomic whole-file original replacement, original JPEG embedded metadata updates requiring packet expansion, and original relocation across volumes or unequal source-binding generations. Existing restrictions, safety guarantees, verified alternatives and future roadmap requirements remain in force. Actual hardware interruption and recovery, capacity-limited volume qualification, independent usability and accessibility acceptance and manual folder-picker verification remain outstanding.

The package manifest identifies the precise files, source commit and hashes. The 42 resolved dependency records in third-party/packages.json distinguish original cache notices, derived reference terms, exact matched payload hashes and additional acquisition evidence. Twenty-four packages lacked retained original cache notices, with 22 matched to payload files and two unmatched build/metapackages. Derived MIT, Apache-2.0 and BSD-3-Clause terms and matched Tesseract/Leptonica acquisition evidence are provided. Review authoritative version-specific upstream licences and native notices for every shipped dependency, including native graphics, ONNX Runtime, SQLite and OCR components. Review separately installed model and data rights, including the YuNet and SFace restrictions. Reference terms alone do not establish redistribution clearance.

Private evaluation requires no signing credential. With an explicitly approved trusted code-signing certificate and timestamp server, the release operator can create a fresh package from clean source using tools/Package-Windows.ps1 with -ApprovedSigningCertificateThumbprint and -TimestampServer. The script verifies SHA-256 Authenticode status, signer and timestamp before generating the manifest. Review signatures.json and verify the final installed payload. No certificate purchase or public distribution is authorised. Commercial and public release require explicit owner approval after outstanding qualification and rights review.
