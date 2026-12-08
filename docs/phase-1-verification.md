# Phase 1 verification

Run on 8 December 2026 Sydney time. Development and automation used repository-local synthetic fixtures. The Phase 0 working tree matched the expected foundation and documentation checkpoint, with the approved message `Establish PhotoArchive Phase 0 architecture and desktop foundation`. Foundation and Phase 1 changes remain unstaged and uncommitted on `main`.

## Executed commands and outcomes

The verification session placed the .NET CLI home, package and HTTP caches, and temporary files under the repository's ignored `.artifacts/` directory. Public NuGet required the approved network execution path.

```powershell
$cache = Join-Path $env:USERPROFILE '.nuget/packages'
dotnet restore PhotoArchive.slnx --locked-mode --source https://api.nuget.org/v3/index.json --source $cache -p:NuGetAuditMode=all
dotnet list PhotoArchive.slnx package --vulnerable --include-transitive --no-restore
dotnet build PhotoArchive.slnx -c Debug --no-restore
dotnet build PhotoArchive.slnx -c Release --no-restore
dotnet test PhotoArchive.slnx -c Debug --no-build --no-restore
dotnet test PhotoArchive.slnx -c Release --no-build --no-restore
Get-ChildItem -Path 'src/*/*.csproj','tests/*/*.csproj' -File | ForEach-Object {
    dotnet msbuild $_.FullName '-getItem:ProjectReference,PackageReference,FrameworkReference'
}
```

| Check | Result |
| --- | --- |
| Locked restore | All five projects restored. No lock updates were needed for the final locked restore. |
| Direct and transitive advisories | The public NuGet query reported no known vulnerable packages in the five projects using the configured sources at verification time. |
| Debug and Release builds | Both passed with zero warnings and zero errors. |
| Debug and Release tests | Each passed 23 automated tests with zero failures. The opt-in scale test was skipped in the normal suite and run separately. |
| Evaluated references | Desktop points to Application and Infrastructure. Infrastructure points to Application. Application has no project/package references beyond the implicit .NET runtime framework. Inventory tests reference both layers and the architecture tests inspect project files. |
| Desktop | A temporary seed console populated one synthetic source and candidate. The hidden Release application was exercised through Windows UI Automation. All five tabs opened, source refresh and a second scan succeeded, the candidate appeared in Inventory, filename filtering returned an empty result, and the window closed with exit code 0. |
| Physical NTFS behaviour | Actual nested, empty, Unicode, hidden/system, and over-260-character paths passed. Directory junctions to a sibling and back into the archive were skipped without following either path. |
| Simulated failure modes | Deterministic tests exercise offline and reconnect, drive-letter change, replacement at the same path, stale and explicit rebind, limited access, sensitive directory semantics, file reparse points, rollback, concurrent reads, crash lease recovery, stale lease rejection, retry, pause, resume and cancellation. |

The desktop commands used the temporary and ignored verification harness below. Its seed directory contains two short synthetic files.

```powershell
dotnet restore .artifacts/phase1-ui-seed/Seed.csproj --source $env:NUGET_PACKAGES -p:NuGetAudit=false
dotnet run --project .artifacts/phase1-ui-seed/Seed.csproj --no-restore -- $seed
$verification = [ScriptBlock]::Create((Get-Content -Raw -LiteralPath '.artifacts/phase1-desktop-smoke.ps1'))
& $verification -Workspace (Join-Path $seed 'workspace')
```

## Scale benchmark

Windows x64 26H2 build 26300, Intel Core 5 210H with 12 logical processors, approximately 31.6 GiB visible memory, local fixed NTFS on the WD PC SN5000S NVMe drive, .NET SDK 10.0.400 and runtime 10.0.11. Release testhost measured the inventory worker while periodically issuing a 100-row filtered inventory query. Peak working set includes the testhost and fixture verification state. Results are from a single synthetic run on an active development machine and are a baseline for comparison rather than a production throughput guarantee.

The fixture contains 100,000 files in 220 nested directories under the archive root. Files contain 30 bytes each. There are 20,000 each of JPG, PNG, HEIC, NEF and TXT. Exactly 80,000 paths qualify as candidates. Timing covers scanning and catalogue work. Setup and the before/after manifest reads are outside the per-scan timing. Throughput uses 100,220 entries excluding the root.

```powershell
$env:PHOTOARCHIVE_BENCHMARK = '1'
$env:PHOTOARCHIVE_BENCHMARK_DESKTOP = Join-Path $PWD 'src/PhotoArchive.Desktop/bin/Release/net10.0/PhotoArchive.Desktop.exe'
dotnet test tests/PhotoArchive.InventoryTests -c Release --no-build --no-restore --filter FullyQualifiedName~Run_windows_inventory_baseline --logger 'console;verbosity=normal'
```

The opt-in test passed in 3 min 48 s including setup, manifest verification, pause/resume, cancellation and forced restart. The first benchmark attempt exposed a WAL sampling race and yielded no baseline. The successful rerun measured the following.

| Metric | Initial scan | Unchanged incremental scan |
| --- | ---: | ---: |
| Scan duration | 24.27 s | 20.09 s |
| Entries processed/s | 4,129 | 4,988 |
| Candidates persisted or revisited/s | 3,296 | 3,982 |
| Peak sampled working set | 128.2 MiB | 123.1 MiB |
| Peak sampled WAL | 5.07 MiB | 5.07 MiB |
| Concurrent page queries sampled | 348 | 260 |
| Page query latency p50 / p95 / max | 16.18 / 34.17 / 58.44 ms | 24.74 / 40.55 / 60.96 ms |
| Committed checkpoints | 1,042 | 1,042 |
| Maximum candidate and child records in one checkpoint | 103 | 103 |
| Checkpoint latency p50 / p95 / max | 15.02 / 30.35 / 167.57 ms | 11.68 / 17.12 / 34.31 ms |

- The database measured 32,559,104 bytes and the WAL 5,314,832 bytes before clean close.
- Pause acknowledged in 19.03 ms and the in-flight worker returned in 177.48 ms. Resume completed the full inventory. Cancellation acknowledged in 164.46 ms and the in-flight worker returned in 186.01 ms.
- A desktop process was terminated after it had committed 205 candidates. A new instance recovered the expired lease and completed all 80,000 candidates and 221 directories in 48.69 s from relaunch, including the expiry wait. Local diagnostics recorded `LeaseRecovered`.
- The final paged catalogue matched all 80,000 expected paths exactly once. The before/after manifest confirmed the same directory/file paths, SHA-256 bytes, attributes and last-write timestamps. The archive received zero application-generated files. Hashes were used only in verification.
- The incremental scan still walks the tree and refreshes filesystem hints. Checkpoint tail latency and repeated metadata and root probes are useful targets for follow-up profiling. Measure them separately on large single directories and higher-latency SMB before changing batch sizes or introducing shortcut rules.

Raw results are in the ignored fixture directory at `.artifacts/inventory-tests/performance/2523c5170d194b4aa3d9234bb9ad5944/results.json`.

## Known limitations and acceptance

Phase 2 migrated a copy of this benchmark catalogue. The 80,000 observations and five jobs were retained. USB, SMB, physical file-symlink and case-sensitive NTFS qualification below remain outstanding. [Phase 2 verification](phase-2-verification.md)

- Exercise physical USB unplug/replug, drive-letter reassignment and a genuinely different device at the old letter. Confirm persisted identity and inventory through restart. Exercise a dedicated SMB/UNC fixture, mapped-drive reconnect and share replacement or failover. These physical cases are outstanding.
- Verify the system folder picker, keyboard accessibility and visual layout in the owner's desktop session. The UI Automation pass exercised the views and controls above with a pre-registered synthetic source.
- File-level symlink setup was attempted but Windows reported that the session lacked the required privilege. Lookup and reparse handling for file links are covered by a deterministic filesystem double. Per-directory case-sensitive behavior is also covered with a double, with physical case-sensitive NTFS qualification outstanding.
- Discovery is based on extension and attribute observations of a live filesystem. Same-hint byte replacements can remain undetected. Large flat directories replay from their start after interruption. No filesystem snapshot is assumed. Test storage and filesystem configurations before production release.
- Review the DB backup/restore requirements and package notices before distributing binaries. Validate additional platforms separately.

**Owner acceptance checklist**

1. Build and launch against an explicit repository-local workspace.
2. Register a new synthetic folder with the picker, initiate scans, and inspect source, inventory and job views including errors and offline status.
3. Repeat with a synthetic removal/reappearance and confirm the availability and revision transitions.
4. Exercise physical removable and SMB cases, or explicitly retain them as outstanding qualification work.
5. Review the recorded performance baseline and approve the read-only Phase 2 scope before beginning it.

**Recommendation** — GO for owner-approved, read-only Phase 2 using synthetic fixtures. Key extraction runs to occurrence and observation revision, retain raw and normalised evidence, and qualify candidate formats and companion conventions before enabling wider use.
