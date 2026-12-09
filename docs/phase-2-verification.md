# Phase 2 verification

Run on 8 December 2026 Sydney time. The starting checkpoint was a clean `main` at `09b2310` on `origin/main`, following the Phase 0 commit `a02735f`. Work and verification used repository-local synthetic files and catalogues. Phase 2 remains uncommitted.

## Commands and outcomes

The shell session kept .NET CLI, NuGet and temporary paths under ignored `.artifacts/`. Network package checks and maintainer downloads used approved network execution.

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

- Locked restore completed for all five projects. The advisory query reported no known vulnerabilities in the direct or transitive NuGet packages using the configured sources. ExifTool is an independently installed executable and is outside the NuGet audit.
- Debug and Release builds completed with zero warnings and errors. Both standard test runs passed 33 tests with two opt-in benchmark tests skipped. The benchmarks are invoked separately.
- Reran the Phase 1 inventory regression after integrating metadata jobs. The 100,000-file benchmark and its restart and integrity checks passed in 3 min 8 s. Invoked with `PHOTOARCHIVE_BENCHMARK=1`, `PHOTOARCHIVE_BENCHMARK_DESKTOP` pointing to the Release desktop, and `dotnet test tests/PhotoArchive.InventoryTests -c Release --no-build --no-restore --filter FullyQualifiedName~Run_windows_inventory_baseline --logger 'console;verbosity=normal'`.
- Evaluated references still match the dependency tests. Application has no package or project references and uses only the implicit runtime framework. Infrastructure references Application and Microsoft.Data.Sqlite. Desktop composes Application and Infrastructure.
- Opened an SQLite backup of the populated Phase 1 benchmark database through the production catalogue constructor. The copied schema moved from 2 to 3 with all 80,000 occurrences, one source and five jobs retained. The bundled SQLite runtime reported 3.53.3. The source database was opened read-only by the backup helper.
- ExifTool 13.66 came from the maintainer-linked SourceForge Windows x64 package. SHA-256 of the downloaded ZIP was `B9C8CEFA6884698F645BCA9F676596C9F06840B25261F43F32DD2B823856788C`. The tool was unpacked under `.artifacts/exiftool/` and its executable version was queried there.
- The provider test ran both execution modes. It extracted synthetic EXIF, IPTC and XMP with multilingual descriptions, GPS, orientation-aware regions, ownership and conflicting embedded/sidecar observations. A separate test killed the owned provider process, verified a clean next read, and checked timeout and delimiter rejection. Deterministic doubles also exercised disconnection, stale image and companion observations, revocation and recovery.
- Independent Python `jsonschema` 4.26.0 accepted both Draft 2020-12 schemas, the two existing v1 examples and the stored extraction with 77 evidence items and 49 assertions. Application tests reject invalid references, dates, GPS, rectangles and assertion values. The temporary verifier also checks reference resolution.
- Windows UI Automation opened the prototype against a seeded synthetic catalogue, selected a candidate and opened and closed the metadata inspector after visiting Observed metadata and Raw evidence. The shell exited with code 0. Manual folder selection, keyboard and full visual review remain owner checks.

The migration and UI checks used ignored helpers. The migration helper takes a repository-local backup directory prepared with Python SQLite's read-only source and SQLite backup API.

```powershell
dotnet run --project .artifacts/phase2-check/Check.csproj --no-restore -- migrate $target
dotnet run --project .artifacts/phase2-check/Check.csproj --no-restore -- $seed
$env:PYTHONPATH = Join-Path $PWD '.artifacts/phase2-validator'
& 'C:/Users/Rhysh/.local/bin/python3.15.exe' .artifacts/phase2-validate.py (Join-Path $seed 'record.json')
node .artifacts/phase2-ui-script.cjs
$verification = [ScriptBlock]::Create((Get-Content -Raw -LiteralPath '.artifacts/phase2-desktop-smoke.ps1'))
& $verification -Workspace (Join-Path $seed 'workspace')
```

## Measured workload

Windows x64 26H2 build 26300, Intel Core 5 210H with 12 logical processors, approximately 31.6 GiB visible memory, local NTFS on the WD PC SN5000S NVMe drive, .NET SDK 10.0.400 and runtime 10.0.11. Release testhost ran 1,000 images in 25 directories and 200 sidecars. There were 400 JPEGs, 100 TIFFs, 100 PNGs, 100 BMPs, 100 GIFs, 100 PNGs with a JPG suffix and 100 invalid JPG candidates containing text. Sidecars included equal and conflicting descriptions and a malformed packet. Additional WebP, HEIC/HEIF and DNG fixtures are covered by the format integration test. Timings apply to this small-file synthetic workload.

```powershell
$env:PHOTOARCHIVE_METADATA_BENCHMARK = '1'
$env:PHOTOARCHIVE_METADATA_DESKTOP = Join-Path $PWD 'src/PhotoArchive.Desktop/bin/Release/net10.0/PhotoArchive.Desktop.exe'
dotnet test tests/PhotoArchive.InventoryTests -c Release --no-build --no-restore --filter FullyQualifiedName~Run_metadata_baseline --logger 'console;verbosity=normal'
```

The benchmark passed. An earlier run detected an incorrect test expectation for the unsupported samples. ExifTool correctly identified them as TXT and the expected manifest was corrected.

| Run | Duration | Inputs checked/s | Provider reads | Reused | Page query p95 |
| --- | ---: | ---: | ---: | ---: | ---: |
| Initial | 18.53 s | 54.0 | 1,000 | 0 | 9.63 ms |
| Unchanged | 13.06 s | 76.5 | 100 | 900 | 12.90 ms |
| One sidecar changed | 11.71 s | 85.4 | 101 | 899 | 14.28 ms |
| One image changed and inventoried again | 11.98 s | 83.5 | 101 | 899 | 13.82 ms |

The 100 unsupported inputs remained eligible for retry. Provider timing for 27 equivalent requests was **6,347 ms** per-file process mode and **404 ms** persistent mode. Separate version-probe launches took **186 ms** and **174 ms**, respectively. Peak sampled working set across the four runs was 104,972,288 bytes for the testhost and 57,077,760 bytes for ExifTool. At the end of the benchmark the database was 13,893,632 bytes and the WAL was 4,214,792 bytes. A separate inventory-only catalogue for the same 1,000 paths measured 471,040 logical bytes. The extraction catalogue had 13,893,632 logical bytes after the run sequence, a difference of 13,422,592 bytes including retained revisions. Both logical values use SQLite page count × page size.

Pause acknowledged in 1.89 ms and the worker stopped in 14.83 ms. Cancellation acknowledged in 2.59 ms and the worker stopped in 26.94 ms. The interrupted desktop had committed 11 candidates. A fresh process reclaimed the expired lease and completed all 1,000 in 45.56 s from relaunch, including lease expiration. Unchanged runs still perform source and companion observations. Those checks and one transaction per occurrence are candidates for separate profiling at higher scale.

The fixture manifest verified reported file types and preserved paths, SHA-256 bytes, attributes and last-write times before and after extraction. No products appeared inside the archive. Intentional changes for the re-extraction tests were confined to synthetic files. Raw benchmark results and a representative extraction record are in `.artifacts/inventory-tests/metadata-performance/f5f72f7b85e34d979d95f69c4170ca1e/`.

## Owner acceptance and outstanding qualification

The Phase 3A review measured the Phase 2 restart log and traced the unchanged and single-edit workload through the provider and cursor checks. Physical storage and provider qualification remain outstanding. [Follow-up findings](phase-3a-binary-identity.md#phase-2-follow-up)

1. Configure the trusted ExifTool installation. Start discovery and extraction against a fresh synthetic source.
2. Inspect the effective summary, unresolved embedded and sidecar alternatives, multilingual text and raw evidence.
3. Exercise removal and replacement of a synthetic companion, source disconnect, and re-extraction. Confirm that no archive files change during processing.
4. Review the outstanding Phase 1 USB, SMB, physical file-symlink and case-sensitive NTFS cases. Additional RAW models, generic HEIF, provider sandboxing and broader interoperability remain release work.
5. Approve the next read-only phase. Begin with SHA-256 exact duplicate grouping keyed by occurrence and revision, verified from synthetic fixtures, and keep visual candidates and any cleanup actions independently gated.

**Recommendation** — GO for owner-approved, synthetic-fixture Phase 3. Release qualification of extra providers, formats and storage types remains separate.
