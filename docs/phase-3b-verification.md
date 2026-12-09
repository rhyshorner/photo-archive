# Phase 3B verification

Run on 8 December 2026 Sydney time, with synthetic fixtures in the ignored repository workspace. Starting `main` and tracked `origin/main` pointed to `0336f4d`, with the Phase 3A worktree changes awaiting commit. Those changes were retained. The recommended prior checkpoint message is `Add streaming SHA-256 identity and exact duplicate explorer`. Owners can review the Phase 3A and 3B changes together if separating the overlapping edits is impractical. No commits or pushes were made during Phase 3B.

## Build, dependencies and tests

```powershell
$localFeed = Join-Path $env:USERPROFILE '.nuget/packages'
dotnet restore PhotoArchive.slnx --locked-mode --source https://api.nuget.org/v3/index.json --source $localFeed -p:NuGetAuditMode=all
dotnet list PhotoArchive.slnx package --vulnerable --include-transitive --no-restore
$env:PHOTOARCHIVE_EXIFTOOL = (Get-ChildItem .artifacts/exiftool -Filter exiftool.exe -Recurse | Select-Object -First 1).FullName
dotnet build PhotoArchive.slnx -c Debug --no-restore
dotnet build PhotoArchive.slnx -c Release --no-restore
dotnet test PhotoArchive.slnx -c Debug --no-build --no-restore
dotnet test PhotoArchive.slnx -c Release --no-build --no-restore
Get-ChildItem -Path 'src/*/*.csproj','tests/*/*.csproj' -File | ForEach-Object {
    dotnet msbuild $_.FullName '-getItem:ProjectReference,PackageReference,FrameworkReference'
}
node .artifacts/verify-docs.cjs
git diff --check
```

- Locked dependency restore and the direct/transitive NuGet audit succeeded for all five projects. ExifTool 13.66 is a separately configured executable and is outside the NuGet audit. The solution keeps the existing projects. Infrastructure directly references pinned SkiaSharp 3.119.4 and the lock files record its Windows and macOS native dependencies. Application remains dependency-free.
- Debug and Release each built with zero warnings and errors and passed all 64 standard tests. The standard run skips five opt-in scale workloads. Those have separate commands.
- Real Windows tests decode PNG, JPEG and BMP, test alpha and raster ordering, normalise EXIF orientation, and compare metadata-only and lossless conversions. Gating tests cover unsupported formats, animation, embedded or explicit unqualified colour metadata, high bit depth, malformed JPEG/PNG and resource limits. Windows integration also covers independent binary and canonical groups, forced same-stamp detection and sidecar-safe reuse.
- Deterministic tests inject lease expiration, transaction failure, idempotent checkpoint replay, pause, cancellation, source disconnection, stale revisions and incompatible protocols. They compare the indexed query with exhaustive Hamming scoring across all eight supported thresholds, including a case with different values in all four bands.
- A read-only SQLite backup of the original Phase 3A benchmark migrated from version 4 to 5. The row signatures matched for two sources, 10,000 occurrences, 16 jobs, 303 directory rows, 40,017 binary attempts and 10,000 current binary rows. A second populated Phase 3A UI fixture preserved two sources, two occurrences, six jobs, two directory rows, two metadata runs and projections, and two binary attempts and current rows. SQLite integrity and foreign-key checks passed for both.
- UI Automation exercised the exact binary tab, selected a canonical group containing PNG and BMP members, searched from an available member, set the maximum Hamming distance to seven and refreshed candidates, then opened a candidate's metadata inspector. The desktop closed with exit code zero.

The migration helpers open the original test database read-only. UI Automation launches a hidden desktop on the synthetic workspace.

```powershell
node .artifacts/phase3b-profile/migrate.cjs copy $original $copy
node .artifacts/phase3b-profile/migrate.cjs signature $original
dotnet run --project .artifacts/phase3b-profile/Profile.csproj --no-build --no-restore -- $migrationWorkspace
node .artifacts/phase3b-profile/migrate.cjs signature $copy
$smoke = [ScriptBlock]::Create((Get-Content -Raw '.artifacts/phase3b-desktop-smoke.ps1'))
& $smoke -Workspace $visualFixtureWorkspace
```

## Labelled perceptual evaluation

```powershell
dotnet test tests/PhotoArchive.InventoryTests -c Release --no-build --no-restore --filter FullyQualifiedName~VisualAccuracyTests
```

The seeded test used 24 scene designs with 14 same-image transformations and five unrelated cases per scene. This yields 336 positive and 120 negative pairs. Labels are test ground truth. In particular, a different small subject in the same synthetic composition is labelled negative. No metric represents a calibrated likelihood on personal photographs.

| Algorithm | Maximum distance | TP | FP | FN | TN | Precision | Recall |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| dHash64 | 0 | 175 | 19 | 161 | 101 | 90.2% | 52.1% |
| dHash64 | 2 | 228 | 24 | 108 | 96 | 90.5% | 67.9% |
| dHash64 | 4 | 240 | 24 | 96 | 96 | 90.9% | 71.4% |
| dHash64 | 7 | 246 | 24 | 90 | 96 | 91.1% | 73.2% |
| aHash64 reference | 4 | 254 | 24 | 82 | 96 | 91.4% | 75.6% |
| aHash64 reference | 7 | 269 | 29 | 67 | 91 | 90.3% | 80.1% |
| DCT pHash63 reference | 4 | 208 | 24 | 128 | 96 | 89.7% | 61.9% |
| DCT pHash63 reference | 7 | 228 | 24 | 108 | 96 | 90.5% | 67.9% |

At radius four, dHash matched 21 of 24 resizes, 3 of 24 crops and zero rotations, mirrors or screenshots. It matched every exact copy, metadata-only edit, lossless conversion, recompression, slight brightness, contrast and colour change, watermark and text-overlay positive in this fixture. It also proposed all 24 different-small-subject negatives, including 19 at distance zero. The four other negative categories produced zero false positives. These outcomes justify treating the entire output as suggestions, including the shortest distances. Candidate retrieval correctness is measured separately.

## Representative workloads

Measurements used Windows x64 build 26300, Intel Core 5 210H with 12 logical processors, about 31.6 GiB visible memory, WD PC SN5000S NVMe and local NTFS, .NET SDK 10.0.400 and runtime 10.0.11. Native and managed allocations were sampled together as testhost working set. Native-only memory was not isolated. The host built and snapshotted fixtures before measuring. OS caches were uncontrolled, and repeat and force passes were warm in sequence. Cross-run performance is susceptible to filesystem, background and testhost activity.

```powershell
$desktop = Join-Path $PWD 'src/PhotoArchive.Desktop/bin/Release/net10.0/PhotoArchive.Desktop.exe'
$env:PHOTOARCHIVE_BINARY_BENCHMARK = '1'
$env:PHOTOARCHIVE_BINARY_DESKTOP = $desktop
dotnet test tests/PhotoArchive.InventoryTests -c Release --no-build --no-restore --filter FullyQualifiedName~Run_binary_baseline --logger 'console;verbosity=normal'
$env:PHOTOARCHIVE_VISUAL_BENCHMARK = '1'
$env:PHOTOARCHIVE_VISUAL_DESKTOP = $desktop
dotnet test tests/PhotoArchive.InventoryTests -c Release --no-build --no-restore --filter FullyQualifiedName~VisualBenchmark --logger 'console;verbosity=normal'
dotnet run --project .artifacts/phase3b-profile/Profile.csproj --no-build --no-restore -- $migrationWorkspace profile
```

The Phase 3A repeat matched the 10,000-file manifest and passed in 4 min 51 s. The fixture and before-and-after timing table, query plan and filesystem/SQLite breakdown are in the [performance checkpoint](phase-3b-visual-identity.md#phase-3a-performance-checkpoint). Raw results are in `.artifacts/inventory-tests/binary-performance/b14244b9ac9d4ad29fdcdb9c460b295e/results.json`.

The visual workload included 750 PNG, 125 BMP and 125 JPEG occurrences plus 15 XMP companions. Image sizes ranged from 96 × 72 to 640 × 480, with a total of 36,146,785 encoded image bytes and 26,006,592 path pixels. The Phase 3A catalogue contained 250 duplicate pairs. The initial visual pass reused 250 exact binary results, decoded 19,430,400 pixels and found 250 canonical groups. All 1,000 originals and all 15 companions retained their paths, SHA-256 bytes, timestamps and attributes. The fixture tree had zero added files.

| Run | Duration | Successful new records | Reused | New records/s | Decoded MP/s | Concurrent inventory p95 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Initial, one read | 4.67 s | 1,000 | 250 | 214.0 | 4.16 | 19.42 ms |
| Unchanged, one read | 3.43 s | 0 | 1,000 | 0 | 0 | 20.74 ms |
| Warm force, one read | 4.78 s | 1,000 | 0 | 209.1 | 5.44 | 22.03 ms |
| Warm force, two reads | 4.46 s | 1,000 | 0 | 224.3 | 5.83 | 25.74 ms |

Peak sampled working set was 111,947,776 bytes across these passes. Logical database size was 479,232 bytes after inventory, 1,064,960 after hashing, 2,068,480 after the first visual pass and 5,419,008 after repeats and retained history. Exact visual group listing p95 was 4.38 ms and the radius-seven similarity query p95 was 2.97 ms from 15 samples each. Pause acknowledged in 3.53 ms with the worker stopped in 24.56 ms. Cancellation acknowledged in 3.11 ms with the worker stopped in 24.51 ms. A terminated desktop had committed 16 results. Relaunch recovered the expired lease and completed all 1,000 in 38.03 s. Raw results are in `.artifacts/inventory-tests/e6b6dc19955242fe9b16296cd6d07133/visual-results.json`.

The 100,000-row catalogue was seeded with uniformly distributed deterministic fingerprints and an anchor variant every 512 rows. It contained 50,000 synthetic binary and canonical pairs. The indexed radius-seven search returned all 195 reference matches without extras. A separate bounded test compares several seeds and every supported radius. Across 15 queries each, first-page p95 was 14.44 ms for the candidate search, 197.07 ms for binary groups, 472.99 ms for binary statistics and 211.33 ms for visual groups. The logical synthetic database used 151,691,264 bytes. Collision-heavy real data can populate much denser buckets. Raw results are in `.artifacts/inventory-tests/568033e4f96847de9df3bb02e05774a6/visual-scale.json`.

The two older scale regressions use the same desktop executable and configured ExifTool.

```powershell
$env:PHOTOARCHIVE_BENCHMARK = '1'
$env:PHOTOARCHIVE_BENCHMARK_DESKTOP = $desktop
$env:PHOTOARCHIVE_METADATA_BENCHMARK = '1'
$env:PHOTOARCHIVE_METADATA_DESKTOP = $desktop
dotnet test tests/PhotoArchive.InventoryTests -c Release --no-build --no-restore --filter 'FullyQualifiedName~Run_windows_inventory_baseline|FullyQualifiedName~Run_metadata_baseline' --logger 'console;verbosity=normal'
```

The 1,000-candidate metadata regression passed in 2 min 29 s, including manifest, extraction reuse, pause, cancellation and desktop recovery tests. Results are in `.artifacts/inventory-tests/metadata-performance/dad2459cb621482a882828f2d61b5b74/results.json`.

The 100,000-file inventory regression passed in 3 min 31 s. It matched 80,000 discovered candidates and verified pause, cancellation, desktop restart and original fixture integrity. Results are in `.artifacts/inventory-tests/performance/1e0b72c26e1946f8b4a5c610c0e09361/results.json`.

## Remaining qualification and owner acceptance

1. Use an explicit synthetic workspace with two roots. Verify binary groups, PNG/BMP canonical groups and perceptual candidates as three independent results. Check different source and metadata context for group members.
2. Search from both Inventory and a canonical member. Adjust the Hamming threshold and review a different-small-subject negative and an edited positive. Confirm only successful, eligible occurrences have a perceptual fingerprint.
3. Pause, resume and cancel a running visual job. Confirm forced processing, companion-only reuse and an inventory revision change. Close and reopen the test desktop to confirm recovery.
4. Keep native decoder isolation, broader malformed-input and colour/format corpora, native-only memory, cross-platform behaviour, physical USB/SMB, file symlinks, case-sensitive NTFS and previously outstanding ExifTool/provider checks open. Separate controlled cache and workload profiling from functional acceptance. Preview storage and full photo browsing remain later work.

**Recommendation** — GO for separately approved Phase 4 synthetic experiments. First qualify bounded orientation-corrected model input and cache provenance. Require independent operational and security qualification before processing real archives or using external services.
