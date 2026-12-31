# PhotoArchive Engineering RC6 owner acceptance

## 1. Open a fresh private trial

Use the Windows x64 installation at `C:\Users\Rhysh\repos\photo-archive\.artifacts\irc6\PhotoArchive-engineering-rc-6\app\PhotoArchive.Desktop.exe` after the engineering qualification record confirms the installed payload. The application requires the .NET 10 x64 Desktop Runtime. The previous RC5 installation and its pre-upgrade catalogue backup form the rollback baseline. [Engineering qualification and remaining gates](phase-15-master-checklist.md#15e-qualification)

From the repository root, run the following in PowerShell. The checksum comes from the qualification record supplied separately from the package. The installer verifies every package and installed file.

```powershell
$package = (Resolve-Path '.artifacts/release/PhotoArchive-win-x64-engineering-rc-6').Path
$parent = (Resolve-Path '.artifacts/irc6').Path
$expected = Read-Host 'RC6 manifest SHA-256 from the qualification record'
if ($expected -notmatch '^[a-fA-F0-9]{64}$' -or (Get-FileHash "$package/manifest.json").Hash -ne $expected) { throw 'Unexpected manifest' }
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$package/Install-Windows.ps1" -Destination $parent -VerifyOnly
if ($LASTEXITCODE) { throw 'Installation verification failed' }
$trial = Join-Path $PWD ('.artifacts/owner-acceptance/' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path "$trial/photos","$trial/backup" | Out-Null
& "$parent/PhotoArchive-engineering-rc-6/app/PhotoArchive.Desktop.exe" --workspace "$trial/catalogue"
```

Put a few approved, expendable copies in **photos** before registering it. Useful examples include a high-resolution phone JPEG, a file with recorded GPS, one without GPS, and a folder whose name matches a person. Keep the trial catalogue, photographs and backup separate. Use the same explicit workspace when reopening. [Offline user guide](user-guide/README.md)

## 2. Owner judgement

1. Try **Select minimal**, change one feature and use **Finish later**. Reopen the draft. Check whether the saved selection, tool status and point at which processing begins are clear.
2. Review the scope in **Process photographs**. Run only the operations you approve. For phone images or OCR previously reported unsuccessful, record the operation, outcome and reason. An owner-observed failure requires evidence from the corresponding photograph and operation. Matching totals alone cannot identify it.
3. Try **Confirmed people** and **All text** with the same name. Check whether each explanation identifies a face decision, filename, folder or other matching text. Try **Visual meaning** if its local model is configured.
4. In **People**, review two suggested groups for a known person. Confirm only faces you recognise. Inspect an ambiguous face at full size, skip it if uncertain, and check the remaining count. Adjust a cover and reopen the workspace. Record whether grouping and cropping match your expectations.
5. For geographic processing, record the difference between missing GPS, unsuitable evidence, an unavailable pack and a lookup failure. Evaluate a suggestion against a known location. Keep unsupported locations unknown.
6. Try returning from the inspector and cancelling a quit request. Record any unclear focus, clipped action or unreadable status, with the theme, window size and scaling. Independent keyboard and assistive-technology acceptance remains open.

Send the requirement identifier, expected result and actual result. Keep names, paths, coordinates, face crops and OCR text private unless you explicitly choose to share them. The qualification record identifies the engineering checks already exercised.

## 3. Optional technical verification

The 29 December 2026 RC4 qualification passed all 83 executable scenarios. RC5 independently passed all 83 on 30 December, including one installed retry. The four open gates cover constrained storage and cross-volume refusal, physical interruption and reconnection, independent usability and accessibility with owner acceptance, and the deferred file operation scope. The [programme checkpoint](programme.md) records the evidence split.

The installer checked 188 files from implementation commit `0fceef7a9986b8ae6f28d1feee0ef58e3eeff802`. The launch instructions inside the package prompt for the manifest hash above. Use the hash from this repository or the separate report. This candidate is unsigned. Retain RC2, RC3 and RC4 and keep each workspace with its matching version.

The automated programme covers synthetic registration, gallery navigation, private review, publication, recovery and service-level file operations. See the repository's programme checkpoint for results. To repeat the matrix, run `tools/rc2/Run.ps1` from the repository root with the pinned SDK, local components and an interactive Windows session. The script uses a fresh run and reports physical blockers separately. Compare the package and installed manifest with **-VerifyOnly**. For independent checks use `Get-FileHash -Algorithm SHA256` on trial files before and after operations.

Keep the original workspace backup and each required executable. An RC5 schema 28 catalogue upgrades to schema 30 with a pre-upgrade database under **migration-backups**. To roll back, close PhotoArchive, restore the pre-upgrade backup into a separate workspace and use the matching earlier executable. Keep newer work and reconcile any changes separately. To uninstall, close the application and remove only the verified version directory. Retain the package, workspaces, archives, models and recovery evidence.

## 8. Outstanding physical and accessibility checks

These owner tests require resources beyond normal application use. Record the actual device type, NTFS or other filesystem, free capacity, operation, result, hashes and recovery outcome.

- **Spare physical hardware and disposable files.** Use a dedicated test drive or isolated spare device. Exercise discovery while disconnecting/reconnecting the device. Check offline catalogue browsing, same-device reconnection and deliberate replacement-device binding handling. For original mutation qualification, use a spare fixed NTFS device in a controlled environment, deliberately interrupt a disposable operation and recover after reconnecting. Expect unsupported removable mutations to refuse. Use controlled shutdown or device interruption only on expendable hardware and fixtures. Repeat receipt, companion movement and restoration at the intended failure boundaries.
- **Capacity-limited volumes and administrator access.** On an isolated Windows test system, create two small disposable fixed NTFS virtual disks using approved administrative tooling. Confirm the backing file, drive identities, capacity and destination before filling only the test volume. Exercise staging and backup capacity refusal with less than the planned output size available, release space and retry, verify hashes and recover. Exercise cross-volume copied output and confirm original relocation refuses a different volume. Virtual-disk results establish those storage conditions separately from physical-device qualification.
- **Independent participants and assistive technology.** Ask a participant unfamiliar with PhotoArchive to complete the owner tasks above, including setup, search, a confirmed decision and understanding an approval. Exercise Windows 100%, 125%, 150% and 200% scaling, light and dark themes, reduced-size windows, keyboard-only tab order, visible focus, Narrator and readable status. Record clipping, blocked actions, contrast and unclear terminology with exact reproduction steps. Repeat affected flows after fixes.

Use only a spare system for hardware, storage and operating-system changes. Keep original images, backups and journals for independent verification. Record actual disconnection, process termination and injected faults separately. Check each resumed operation and compare restored hashes before accepting the result.
