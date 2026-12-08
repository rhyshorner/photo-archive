# Development workflow

## Layout

| Path | Responsibility |
| --- | --- |
| `src/PhotoArchive.Application` | Dependency-free inventory policy, data contracts, storage and filesystem ports, and scan orchestration. |
| `src/PhotoArchive.Infrastructure` | SQLite catalogue and migrations, Windows filesystem adapter and local job diagnostics. |
| `src/PhotoArchive.Desktop` | Avalonia views, view model and composition root. `Program` wires dependencies and owns the worker lifetime. |
| `tests/PhotoArchive.ArchitectureTests` | xUnit assertions against declared production project references. Check evaluated references as well when changing build imports. |
| `tests/PhotoArchive.InventoryTests` | Real SQLite and Windows fixture tests, deterministic filesystem doubles, and an opt-in scale benchmark. |
| `docs/` | Product scope, design, ADRs, metadata and roadmap; synthetic JSON examples and actual Phase 0 verification. |

## Build

Use the SDK band specified in `global.json` and run the commands in the [README](../README.md). Dependencies use central versions and per-project NuGet lock files. After an intentional package change, restore without locked mode to update lock files, review the differences and restore again with locked mode. Normal restores use NuGet vulnerability auditing. Phase 0 excludes the transitive Avalonia build telemetry package assets so developer builds avoid running its task.

For a constrained development environment, set the dotnet CLI home, NuGet caches and temporary directory to ignored paths under `.artifacts/` before running the build. An offline restore can use a trusted local package cache as a source and temporarily skip the network advisory audit on the command line. The [verification record](phase-0-verification.md) gives the exact Phase 0 invocation.

## Test discipline

Use synthetic files under `.artifacts/inventory-tests/` and explicitly register only those fixture roots. For durable changes, exercise interruptions and replays as well as the success path. Log bounded categories, operation IDs and counts instead of file paths or extracted fields. The catalogue workspace holds `operations.jsonl` with local job lifecycle events. Keep this file and the catalogue out of source control.

Build Release before running the opt-in scale benchmark. It generates 100,000 tiny files, retains the fixture and report under `.artifacts/inventory-tests/performance/`, and can terminate and restart its own hidden desktop subprocess to verify lease recovery.

```powershell
$env:PHOTOARCHIVE_BENCHMARK = '1'
$env:PHOTOARCHIVE_BENCHMARK_DESKTOP = Join-Path $PWD 'src/PhotoArchive.Desktop/bin/Release/net10.0/PhotoArchive.Desktop.exe'
dotnet test tests/PhotoArchive.InventoryTests -c Release --no-build --no-restore --filter FullyQualifiedName~Run_windows_inventory_baseline
```

Review the requirements, design and phase boundary before adding a feature. Update affected ADRs and contract docs alongside implementation. Follow [repository guidance](../AGENTS.md) for approvals and archive safety.

## Metadata integration tests

Configure the trusted, locally unpacked Windows ExifTool executable before running provider integration tests. Fixtures are synthetic and kept in the ignored repository directory. The opt-in metadata benchmark includes a provider strategy comparison and can force-restart its own hidden Desktop subprocess.

```powershell
$env:PHOTOARCHIVE_EXIFTOOL = (Get-ChildItem .artifacts/exiftool -Filter exiftool.exe -Recurse | Select-Object -First 1).FullName
dotnet test PhotoArchive.slnx -c Release --no-build --no-restore
$env:PHOTOARCHIVE_METADATA_BENCHMARK = '1'
$env:PHOTOARCHIVE_METADATA_DESKTOP = Join-Path $PWD 'src/PhotoArchive.Desktop/bin/Release/net10.0/PhotoArchive.Desktop.exe'
dotnet test tests/PhotoArchive.InventoryTests -c Release --no-build --no-restore --filter FullyQualifiedName~Run_metadata_baseline
```
