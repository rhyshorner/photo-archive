# Phase 3A verification

Run on 8 December 2026 Sydney time. The starting workspace was clean on `main`, aligned with the tracked `origin/main` at `0336f4d` (Phase 2), after `09b2310` (Phase 1) and `a02735f` (Phase 0). That checkpoint was retained. The Phase 3A changes are uncommitted. All archived test inputs and databases were synthetic and repository-local.

## Commands and outcomes

The session directed its .NET CLI home, NuGet caches and temporary paths into ignored `.artifacts/`. Public NuGet required the approved network execution path. ExifTool 13.66 was configured for the existing metadata integration tests.

```powershell
$cache = Join-Path $env:USERPROFILE '.nuget/packages'
dotnet restore PhotoArchive.slnx --locked-mode --source https://api.nuget.org/v3/index.json --source $cache -p:NuGetAuditMode=all
dotnet list PhotoArchive.slnx package --vulnerable --include-transitive --no-restore
$env:PHOTOARCHIVE_EXIFTOOL = (Get-ChildItem .artifacts/exiftool -Filter exiftool.exe -Recurse | Select-Object -First 1).FullName
dotnet build PhotoArchive.slnx -c Debug --no-restore
dotnet build PhotoArchive.slnx -c Release --no-restore
dotnet test PhotoArchive.slnx -c Debug --no-build --no-restore
dotnet test PhotoArchive.slnx -c Release --no-build --no-restore
Get-ChildItem -Path 'src/*/*.csproj','tests/*/*.csproj' -File | ForEach-Object {
    dotnet msbuild $_.FullName '-getItem:ProjectReference,PackageReference,FrameworkReference'
}
```

- Locked restore passed. The configured NuGet feeds reported no known vulnerable direct or transitive packages for all five projects. ExifTool remains separately installed and outside the NuGet audit.
- Debug and Release builds passed with zero warnings and errors. The standard test pass runs 45 automated cases and skips the three opt-in workloads, which are invoked separately.
- Project graph evaluation confirmed Desktop → Application and Infrastructure, and Infrastructure → Application. Application has no package or project dependencies beyond the implicit .NET runtime. Phase 3A adds no package or project.
- A read-only SQLite backup of the populated Phase 2 benchmark catalogue migrated from schema 3 to 4. Query signatures matched for the original and upgraded projections of one source, 1,000 occurrences, nine jobs, 52 inventory directory rows, 1,002 metadata runs and 1,000 effective metadata rows. SQLite integrity and foreign-key checks passed.
- Windows UI Automation selected **Duplicates**, selected the seeded group, observed both cross-source child occurrences, selected a member, opened its existing metadata inspector and visited its raw evidence. The hidden desktop closed with exit code 0.
- Physical NTFS tests verified empty and known SHA-256 vectors, a 17 MiB stream, denial of conflicting write sharing, hard-link evidence, cross-source groups, metadata-only image edits and companion-only changes. A same-size binary edit with restored last-write time was reused by the normal check and detected by forced rehash, which advanced the occurrence revision.
- Deterministic fault tests exercised file changes and replacement during hashing, source identity mismatch, retry and failure, stale inventory revisions, expired leases, transaction rollback, duplicate checkpoint delivery, concurrent snapshot reads, pause, cancellation and resumed work. Default operation diagnostics were verified to omit archive filenames and digest values.

Migration and desktop checks used these ignored repository-local helpers. The backup script compares only synthetic catalogues and opens the original read-only.

```powershell
& $python .artifacts/phase3-check/migration.py copy $old (Join-Path $migration 'catalogue.sqlite')
dotnet run --project .artifacts/phase3-check/Check.csproj --no-restore -- migrate $migration
& $python .artifacts/phase3-check/migration.py verify $old (Join-Path $migration 'catalogue.sqlite')
dotnet run --project .artifacts/phase3-check/Check.csproj --no-build --no-restore -- $seed
$verification = [ScriptBlock]::Create((Get-Content -Raw -LiteralPath '.artifacts/phase3-desktop-smoke.ps1'))
& $verification -Workspace (Join-Path $seed 'workspace')
```

## Previous phase scale regressions

```powershell
$desktop = Join-Path $PWD 'src/PhotoArchive.Desktop/bin/Release/net10.0/PhotoArchive.Desktop.exe'
$env:PHOTOARCHIVE_BENCHMARK = '1'
$env:PHOTOARCHIVE_METADATA_BENCHMARK = '1'
$env:PHOTOARCHIVE_BENCHMARK_DESKTOP = $desktop
$env:PHOTOARCHIVE_METADATA_DESKTOP = $desktop
dotnet test tests/PhotoArchive.InventoryTests -c Release --no-build --no-restore --filter 'FullyQualifiedName~Run_windows_inventory_baseline|FullyQualifiedName~Run_metadata_baseline' --logger 'console;verbosity=normal'
```

- Phase 1's 100,000-file test passed in 9 min 9 s, including pause, cancellation and desktop restart. All 80,000 image candidates matched the expected paths, with no fixture changes. Desktop recovery resumed from 400 committed candidates and reached 80,000 in 43.35 s from relaunch. Raw results are retained at `.artifacts/inventory-tests/performance/84227c851906467c9f6d5e6df42a2666/results.json`.
- Phase 2's 1,000-candidate test passed in 5 min 26 s, including reuse, image and companion changes, inventory reads during extraction, pause, cancellation, restart and archive integrity. It reproduced the reuse counts of 900 for unchanged inputs and 899 after a single change. The regression run overlapped other fixture workloads. Its elapsed times (78.91 s initial, 46.82 s unchanged, 46.31 s sidecar change and 45.23 s image change) do not isolate the effect of Phase 3A on extraction speed. Raw results are retained at `.artifacts/inventory-tests/metadata-performance/cc9ebda832224f408a27db6f20e3a5a5/results.json`.

## Hashing benchmark

Windows x64 build 26300, Intel Core 5 210H, 12 logical processors, approximately 31.6 GiB visible memory, WD PC SN5000S NVMe with local NTFS, .NET SDK 10.0.400 and runtime 10.0.11. Release testhost generated 10,000 candidate files in two registered roots and read the manifest before timing. Both roots were on the same volume. The fixtures include small JPEGs with distinct comment metadata, larger 24-bit BMPs, 800 triplicate groups spanning both roots, singleton keys and variant companions. The first measured hash followed fixture creation and integrity reads. The warm comparisons were sequential in the same workspace. OS caches were neither flushed nor controlled. Working set is sampled testhost memory, and timings are single-run results.

```powershell
$env:PHOTOARCHIVE_BINARY_BENCHMARK = '1'
$env:PHOTOARCHIVE_BINARY_DESKTOP = Join-Path $PWD 'src/PhotoArchive.Desktop/bin/Release/net10.0/PhotoArchive.Desktop.exe'
dotnet test tests/PhotoArchive.InventoryTests -c Release --no-build --no-restore --filter FullyQualifiedName~Run_binary_baseline --logger 'console;verbosity=normal'
```

The 10,000-file benchmark passed in 9 min 32 s including generation, manifest checks, repeat scans, control tests and restart. It included 66 larger BMP occurrences and 134 XMP companions. The image byte total was 48,705,173 bytes.

| Run | Duration | Files hashed | Fingerprints reused | Files hashed/s | MiB hashed/s | Concurrent inventory p95 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Initial, one read | 71.09 s | 10,000 | 0 | 140.7 | 0.653 | 43.52 ms |
| Unchanged, one read | 72.57 s | 0 | 10,000 | 0 | 0 | 87.22 ms |
| Warm force, one read | 64.78 s | 10,000 | 0 | 154.4 | 0.717 | 41.28 ms |
| Warm force, two reads | 72.22 s | 10,000 | 0 | 138.5 | 0.643 | 55.37 ms |
| One changed image, one 5,000-path source | 25.95 s | 1 | 4,999 | 0.039 | 0.00002 | 32.41 ms |
| One changed companion, one 5,000-path source | 25.70 s | 0 | 5,000 | 0 | 0 | 40.61 ms |

- The 10,000-path manifest matched every stored digest and length. The catalogue reported 8,400 distinct identities, 800 exact groups, 2,400 group members, 1,600 redundant paths and 8,687,620 logical redundant bytes. The integrity snapshots confirmed unchanged original paths, SHA-256 bytes, last-write times and attributes and zero application-generated files in the two archive roots. Intentional edits were confined to the fixture-change checks.
- Across 15 samples each after initial hashing, duplicate listing took 438.78 ms p50 and 1,521.97 ms p95. Statistics took 610.29 ms p50 and 3,006.47 ms p95. Group enumeration and statistics are background requests. The tail latency is a reason to profile grouping/index access and refresh cadence before qualifying larger catalogues.
- Unchanged checks still open and revalidate each file. They did no hashing and did not beat the first full run here. The higher concurrent query tail on the populated catalogue and the small payload mix motivate separate timing of open/stat, hashing and catalogue costs. Two reads were slower than one on this warm run. These uncontrolled single-machine measurements support retaining the conservative default, while leaving other media and cache conditions open.
- Peak sampled working set was 103,071,744 bytes including the testhost and manifest. Logical SQLite size was 3,981,312 bytes after inventory, 9,863,168 bytes after initial hashing, and 24,731,648 bytes after the repeated jobs and retained attempt history.
- Pause acknowledged in 5.61 ms and the worker stopped in 63.81 ms. Cancellation acknowledged in 4.10 ms and the worker stopped in 81.39 ms. A terminated desktop had committed 32 results. The relaunched process reclaimed the expired lease and finished its 5,000-path source in 41.73 s from relaunch, including lease expiry.

Raw results are retained at `.artifacts/inventory-tests/binary-performance/8dbb2cdd02314f96ae2a0b8b926795ef/results.json`.

The [Phase 3B performance checkpoint](phase-3b-visual-identity.md#phase-3a-performance-checkpoint) repeats the binary benchmark and profiles filesystem and catalogue time.

## Owner acceptance and remaining qualification

1. Launch against an explicit synthetic workspace. Register two fixture roots and finish inventory for both.
2. Hash both sources and compare **Duplicates** and Overview against a known manifest. Check source and availability filters, member order, member evidence and hard-link wording.
3. Pause, resume and cancel a synthetic job. Check that revoked work cannot publish and that a rerun processes pending revisions.
4. Confirm companion-only reuse, metadata-only image invalidation and forced rehash against a deliberately edited fixture. No cleanup action follows from a group.
5. Retain outstanding physical removable-device, SMB/UNC, file-symlink and case-sensitive NTFS checks and the Phase 2 ExifTool isolation and interoperability gates. Review the numbers on the owner's target media before changing default concurrency.

**Recommendation** — GO for independently approved synthetic Phase 3B. First define visual equivalence, orientation handling and algorithm versioning. Qualify decoding and measure perceptual false positives and false negatives. Continue to display exact byte identity as a separate result.
