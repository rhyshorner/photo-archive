# PhotoArchive Engineering RC5 owner acceptance

This is a private Windows x64 evaluation. Use the [user guide](user-guide/README.md) and [Phase 14E results](phase-14e-qualification.md). Keep your catalogue and photographs outside the installation. Use only disposable test copies for this exercise.

## 1. Launch an isolated trial

The candidate installation path is `C:\Users\Rhysh\repos\photo-archive\.artifacts\irc5\PhotoArchive-engineering-rc-5\app\PhotoArchive.Desktop.exe`. Use a Windows desktop with the trusted .NET 10 x64 runtime. From the repository root in PowerShell, verify the existing install and launch a fresh trial.

```powershell
$package = (Resolve-Path '.artifacts/release/PhotoArchive-win-x64-engineering-rc-5').Path
$parent = (Resolve-Path '.artifacts/irc5').Path
$installer = Join-Path $package 'Install-Windows.ps1'
$expected = '185986BA471138837AD4842FFE76568D5FBC5D371526714E924DA1843FEBDD94'
if ((Get-FileHash (Join-Path $package 'manifest.json')).Hash -ne $expected) {
    throw 'Unexpected RC5 manifest'
}
powershell.exe -NoProfile -ExecutionPolicy Bypass -File $installer -Destination $parent -VerifyOnly
if ($LASTEXITCODE -ne 0) { throw 'RC5 verification failed' }
$exe = Join-Path $parent 'PhotoArchive-engineering-rc-5/app/PhotoArchive.Desktop.exe'
$trial = Join-Path $PWD ('.artifacts/owner-acceptance/' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $trial | Out-Null
New-Item -ItemType Directory -Path "$trial/photos","$trial/output","$trial/backup" | Out-Null
& $exe --workspace "$trial/catalogue"
```

For a new installation, choose an empty installation parent and run the installer without **-VerifyOnly** first. For evaluation use a few expendable JPEG and PNG copies, including a duplicate, a dated picture, a nested folder and an image without GPS. Put these in the trial's **photos** folder before selecting it. Keep another independent backup. For a second session use the same explicit workspace.

## 2. Owner judgement

1. Read the welcome screen. Check that the purpose, privacy and folder choices are clear. Leave subfolders off and check the selection in the Windows picker. Review optional features, finish setup and find the first photograph. Try **Finish later** in another fresh workspace.
2. Open **Components** and choose **Activate saved tools** when Jobs is idle. Open **Process photographs**. Try **Quick scan** and **Recommended**. Check whether you can tell what is unavailable, what will run and which folder it covers. Review any reduced plan before starting. Browse during processing and find the result in **Jobs**.
3. Find a photograph by filename and try **Filters**, **Duplicates** and **Inspect photograph**. Check that returning from detail keeps the correct selection. Restart and check the workspace and settings.
4. Try **People**, **Places**, **Events** and **Albums**. Check that suggestions and confirmed facts are easy to distinguish. Use an approved test image for any identity review. Create an album, add and remove a photograph, and verify that the original stays in place.
5. Use **Edit photograph details** to save a private title. Try closing an unsaved draft. Open **Publish metadata**, select only the intended fields and review the names warning, paths and exact packet. Check that the image remains unchanged after publishing an eligible separate XMP file. Use the trial backup folder.
6. In **Organise files**, preview a separate copy into **output**. Change the name and confirm that approval clears. For a disposable eligible original on fixed local NTFS, preview a rename, check the backup and approve it only if you want to exercise restoration. Open **Review and recovery**, check the saved operation and approve its supported restoration. Retain the journal and backup.
7. Try light and dark themes. Use Tab, Shift+Tab, Enter, Space and Esc. Check visible focus, labels, scrolling and action visibility at reduced sizes. Assess whether you can complete each task without help. Repeat with Narrator on a test machine.

Report the step, expected and actual result, exact message, theme, display scale and input method. Exclude personal photographs, names, paths and other private information. Record acceptance or outstanding concerns explicitly.

## 3. Optional technical verification

The 29 December 2026 RC4 qualification passed all 83 executable scenarios. RC5 independently passed all 83 on 30 December, including one installed retry. The four open gates cover constrained storage and cross-volume refusal, physical interruption and reconnection, independent usability and accessibility with owner acceptance, and the deferred file operation scope. The [programme checkpoint](programme.md) records the evidence split.

The installer checked 188 files from implementation commit `0fceef7a9986b8ae6f28d1feee0ef58e3eeff802`. The launch instructions inside the package prompt for the manifest hash above. Use the hash from this repository or the separate report. This candidate is unsigned. Retain RC2, RC3 and RC4 and keep each workspace with its matching version.

The automated programme covers synthetic registration, gallery navigation, private review, publication, recovery and service-level file operations. See the repository's programme checkpoint for results. To repeat the matrix, run `tools/rc2/Run.ps1` from the repository root with the pinned SDK, local components and an interactive Windows session. The script uses a fresh run and reports physical blockers separately. Compare the package and installed manifest with **-VerifyOnly**. For independent checks use `Get-FileHash -Algorithm SHA256` on trial files before and after operations.

Keep the original workspace backup and each required executable. Schema 27 upgrades to 28 with a pre-upgrade database under **migration-backups**. To roll back, close PhotoArchive, restore the pre-upgrade backup into a separate workspace and use the matching earlier executable. Keep newer work and reconcile any changes separately. To uninstall, close the application and remove only the verified version directory. Retain the package, workspaces, archives, models and recovery evidence.

## 8. Outstanding physical and accessibility checks

These owner tests require resources beyond normal application use. Record the actual device type, NTFS or other filesystem, free capacity, operation, result, hashes and recovery outcome.

- **Spare physical hardware and disposable files.** Use a dedicated test drive or isolated spare device. Exercise discovery while disconnecting/reconnecting the device. Check offline catalogue browsing, same-device reconnection and deliberate replacement-device binding handling. For original mutation qualification, use a spare fixed NTFS device in a controlled environment, deliberately interrupt a disposable operation and recover after reconnecting. Expect unsupported removable mutations to refuse. Use controlled shutdown or device interruption only on expendable hardware and fixtures. Repeat receipt, companion movement and restoration at the intended failure boundaries.
- **Capacity-limited volumes and administrator access.** On an isolated Windows test system, create two small disposable fixed NTFS virtual disks using approved administrative tooling. Confirm the backing file, drive identities, capacity and destination before filling only the test volume. Exercise staging and backup capacity refusal with less than the planned output size available, release space and retry, verify hashes and recover. Exercise cross-volume copied output and confirm original relocation refuses a different volume. Virtual-disk results establish those storage conditions separately from physical-device qualification.
- **Independent participants and assistive technology.** Ask a participant unfamiliar with PhotoArchive to complete the owner tasks above, including setup, search, a confirmed decision and understanding an approval. Exercise Windows 100%, 125%, 150% and 200% scaling, light and dark themes, reduced-size windows, keyboard-only tab order, visible focus, Narrator and readable status. Record clipping, blocked actions, contrast and unclear terminology with exact reproduction steps. Repeat affected flows after fixes.

Use only a spare system for hardware, storage and operating-system changes. Keep original images, backups and journals for independent verification. Record actual disconnection, process termination and injected faults separately. Check each resumed operation and compare restored hashes before accepting the result.
