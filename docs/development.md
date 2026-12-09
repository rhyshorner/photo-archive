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

## Binary identity benchmark

The opt-in run creates two repository-local synthetic sources and records a manifest, timings and measurements under `.artifacts/inventory-tests/binary-performance/`. It compares one- and two-read modes and can restart its own hidden desktop subprocess. For a regular desktop launch, use `PHOTOARCHIVE_HASH_CONCURRENCY` to configure 1–4 reads on fixed sources. The default is one.

```powershell
$env:PHOTOARCHIVE_BINARY_BENCHMARK = '1'
$env:PHOTOARCHIVE_BINARY_DESKTOP = Join-Path $PWD 'src/PhotoArchive.Desktop/bin/Release/net10.0/PhotoArchive.Desktop.exe'
dotnet test tests/PhotoArchive.InventoryTests -c Release --no-build --no-restore --filter FullyQualifiedName~Run_binary_baseline
```

## Visual identity qualification

The fixed-seed accuracy test records an ignored JSON report comparing dHash, aHash and pHash on labelled transformations. Opt-in visual benchmarks generate valid images and a separate 100,000-fingerprint synthetic catalogue. They measure recall against exhaustive Hamming scoring and can restart a hidden desktop on its own fixture workspace.

```powershell
dotnet test tests/PhotoArchive.InventoryTests -c Release --no-build --no-restore --filter FullyQualifiedName~VisualAccuracyTests
$env:PHOTOARCHIVE_VISUAL_BENCHMARK = '1'
$env:PHOTOARCHIVE_VISUAL_DESKTOP = Join-Path $PWD 'src/PhotoArchive.Desktop/bin/Release/net10.0/PhotoArchive.Desktop.exe'
dotnet test tests/PhotoArchive.InventoryTests -c Release --no-build --no-restore --filter FullyQualifiedName~VisualBenchmark
```

Configure visual concurrency and resource bounds before launching the desktop. Use synthetic workspaces and retain the decoder and platform qualification gates when changing provider versions. [Phase 3B verification](phase-3b-verification.md)

## Local AI evaluation

Run the following from the repository root. Hardware discovery and fixture export require no model or runtime.

```powershell
$evaluation = 'tools/PhotoArchive.AiEvaluation'
dotnet run --project $evaluation --no-build --no-restore -- hardware
dotnet run --project $evaluation --no-build --no-restore -- fixtures
dotnet run --project $evaluation --no-build --no-restore -- export-fixtures
dotnet run --project $evaluation --no-build --no-restore -- inspect qwen3-vl:4b-instruct-q4_K_M
```

After owner approval and checksum verification, unpack the portable runtime into `.artifacts/ai-evaluation/runtime/` and keep its model store under `.artifacts/ai-evaluation/models/`. For the dedicated service set `OLLAMA_HOST=127.0.0.1:11434`, `OLLAMA_NO_CLOUD=1`, `OLLAMA_MODELS` to that absolute model-store path, and `OLLAMA_NUM_PARALLEL=1`. Acquire only approved tags with Ollama's explicit `pull` command. Record the full digest from local inspection and check its prefix against the acquisition record. Use a dedicated service and model store.

For inference, restart the dedicated service with cloud disabled and verify its startup message, loopback listener and ownership. Verify an outbound block for the server and runner processes or disconnect external networking. Then attest this in the harness process and run a small synthetic selection. Check the server log for the actual backend and assign the recorded digest to `$approvedDigest`.

```powershell
$env:PHOTOARCHIVE_AI_OFFLINE_SERVICE_VERIFIED = '1'
dotnet run --project $evaluation --no-build --no-restore -- run qwen3-vl:4b-instruct-q4_K_M $approvedDigest 384 auto 3 mountain-bird group-party screen-injection
```

Use the explicit `all` selection for the labelled suite. For the CPU condition, change `auto` to `cpu` and verify runtime placement. Use Ctrl+C to cancel. Earlier records are flushed to an ignored JSONL file. Follow the evaluation protocol for cold trials and required runtime, quality and egress checks. [Evaluation protocol](phase-4a-model-evaluation.md)


The separately gated integration smoke test uses one synthetic image. Run it only against the approved offline service with the exact inspected digest.

```powershell
$env:PHOTOARCHIVE_AI_TEST_MODEL = 'qwen3-vl:4b-instruct-q4_K_M'
$env:PHOTOARCHIVE_AI_TEST_DIGEST = $approvedDigest
$env:PHOTOARCHIVE_AI_RUNTIME_TEST = '1'
dotnet test tests/PhotoArchive.InventoryTests --no-build --no-restore --filter FullyQualifiedName~AiRuntimeIntegrationTests
```

## Phase 4B desktop descriptions

Select a registered source, run discovery, then choose Describe folder. Choose the folder explicitly (the source root can be selected), optionally enable Include subfolders, select the 4B default or experimental 2B model, and check availability/count/estimate before Start. Recursion defaults off. Existing compatible results are reused unless Force reprocessing is selected. Start the qualified local Ollama service yourself with cloud disabled. No model downloads are triggered by this workflow. Use the existing Jobs controls or the dialog to pause, resume or cancel. Inventory displays AI status and Inspect metadata includes the suggested JSON, current/stale revision and provenance. Estimates use Phase 4A warm timing and inventoried supported-extension counts, so decoder failures and cold loads can change actual time.

Verification used synthetic fixtures only. Debug build succeeded with zero warnings/errors. Focused catalogue/description/provider tests passed 54 tests, with the separately gated real-model test skipped in that command. The real 4B production queue test passed separately and verified unchanged source bytes. Three architecture boundary tests passed. The desktop UI Automation smoke selected a synthetic source and invoked Describe folder. Native folder-picker interaction and exhaustive desktop review remain manual acceptance checks. Prompt v2 retested invoice-injection and screen-injection through the existing harness, yielding Invoice Template and Weekly totals bar chart. Both outputs were valid partial descriptions. Raw outputs remain in .artifacts/ai-evaluation/inference-2da61a83110b4a939b8a799a7dd4ffbc. Passing fixtures do not establish general resistance.

Focused command used dotnet test tests/PhotoArchive.InventoryTests --no-restore --filter 'FullyQualifiedName~CatalogueTests|FullyQualifiedName~DescriptionJobTests|FullyQualifiedName~AiExperimentTests'. Set PHOTOARCHIVE_AI_RUNTIME_TEST=1 and filter Actual_local_model_runs_through_durable_worker for the separately approved real inference test. Tests cover direct/recursive boundaries, reuse, pause/resume/cancel, expired leases and safe rejection after a selected folder is replaced with a junction. Previous provider timeout/cancellation tests remain applicable. Broader physical storage and decoder qualification remain open. Per-image failure counts include suspicious outputs held for review. Conflict review and confirmation controls remain future work. Phase 4C requires separate owner approval.

## Phase 4B.1 launch and manual acceptance

From the repository root, configure the existing trusted ExifTool and launch the current Debug desktop. Start the qualified local Ollama service separately with OLLAMA_NO_CLOUD=1, OLLAMA_HOST=127.0.0.1:11434 and the acquired local model store if AI is desired. The dialog checks dependencies and explains how to deselect unavailable operations. It never downloads a dependency.

```powershell
$env:PHOTOARCHIVE_EXIFTOOL = (Get-ChildItem .artifacts/exiftool -Filter exiftool.exe -Recurse | Select-Object -First 1).FullName
dotnet run --project src/PhotoArchive.Desktop --no-build --no-restore -- --workspace (Join-Path $PWD '.artifacts/manual-review-catalogue')
```

1. Click Process folder on Overview, Storage sources or Inventory. Select a registered source from the dropdown or Browse to the desired folder. A new location requires selecting the explicit registration checkbox.
2. Review the absolute path and Include subfolders (off by default). Leave all five operations selected or choose individual operations. Force reprocessing is optional. Check model and estimate previews known counts and dependency guidance. Start processing also performs these checks automatically.
3. Click Start processing once. Monitor the current stage and stage statuses in the dialog or select the grouped folder workflow in Jobs. Pause/resume/cancel apply to its unfinished stages. Cancel prevents subsequent stages from starting.
4. Open Inventory and Inspect metadata after results arrive. Review observations, fingerprints, AI suggestions, provenance and review holds. Originals and companions remain unchanged.

Verification used a synthetic source containing five images across direct/nested folders, an outside image and a companion. Recursive and non-recursive tests verified all stage boundaries and preserved outside inventory. Single-operation/reuse and workflow pause/resume/cancel tests passed. A catalogue reopen after discovery recovered the next stage. Twelve focused workflow/catalogue/recovery checks passed. A separate real-model test completed the unified sequence with actual ExifTool and the approved 4B model and verified source integrity. UI Automation opened the dialog from Overview, checked its operations, selected a registered source and started binary processing with one Start action. Native Browse interaction remains covered by the existing picker component and the manual procedure. Debug build passed with zero warnings/errors. One overlapping build encountered a Windows test-binary lock and passed after the inference test finished. No acquisition, model comparison, historical scale workload, commit or push was performed for this change.

## Manual acceptance correction: JPEG trailers and workflow outcomes

Read-only inspection of the manual-review catalogue showed the first workflow discovered five files, extracted five metadata records with ProviderWarning, and hashed five binaries successfully. Visual processing recorded five MalformedImage outcomes. Description processing recorded five UnsupportedInput outcomes with provenance MalformedImage and no model output. The repeat workflow reused metadata/binary and the previous visual failures, and repeated the five description decode failures. These were decoder failures before inference. ExifTool and model availability were not the cause.

Read-only structural inspection, without image rendering or AI inference, found 98, 205 or 267 bytes following the final JPEG EOI marker. The previous decoder rejected any bytes after EOI. The repaired qualified JPEG path accepts up to 4096 trailing bytes, rejects a second JPEG start marker or an excessive trailer, and retains all other colour, format and resource gates. Decoder identity SkiaSharp-3.119.4-JPEG-v2 invalidates earlier compatibility keys without changing stored outcomes or original bytes. Existing successful pixel hashing semantics remain intact.

The dialog and Jobs now distinguish successful completion, completion with warnings and completion with errors. Each stage includes processed/reused/failed/unsupported counts, and historical description decode reasons are read from existing records. New description failures also set the job issue and partial flag. Successful throughput excludes failed requests, terminal workflow controls are disabled, and ExifTool version, local Ollama and selected-model availability are displayed before starting.

Verification passed 28 focused decoder/workflow/description/feedback tests, with the separately gated inference test skipped in that command. The dedicated synthetic JPEG-trailer integration passed separately using actual ExifTool and the approved local 4B model. It verified scope, persisted progression, result reuse and unchanged image/companion bytes. The Debug solution build passed with zero warnings/errors. No manual-review catalogue rows were changed by diagnosis and no original files were modified. No inference or image rendering was run against the owner's source.

To repeat acceptance, close the old desktop, use the Phase 4B.1 launch command with .artifacts/manual-review-catalogue, then select the existing folder through Process folder. Check dependency availability, leave skip/reuse enabled, and select visual fingerprints and AI descriptions. The updated decoder identity causes the prior incompatible visual failures to be retried. Force reprocessing is optional. Existing metadata/binary results can be retained. Monitor per-stage outcomes and inspect suggestions or actionable errors. A full all-operations repeat is also supported. The failed history remains available.
