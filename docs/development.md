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

## Phase 4C model, measurements and manual acceptance

The accepted Phase 4B/4B.1 implementation is checkpointed locally at 0b98e4e. The staged-file review excluded photographs, catalogues, model weights, runtime executables and generated output. No push was made. Phase 4C additions are separate working-tree changes.

The selected model is Xenova/clip-vit-base-patch32 at revision 6ef1ebc8b0766a7a8d11b146462c99cdf74dd22d, using the separately approved quantized ONNX image and text encoders. Vision weights are 89.1 MB, SHA-256 583fd1110a514667812fee7d684952aaf82a99b959760c8d7dca7e0ab9839299. Text weights are 64.5 MB, SHA-256 73baab855d406190da9faa498cfedf65f15cf309f4cc7385b7b032e6d08e5c3a. Vocab and merges are pinned and hashed as well. The composite checked-model/tokenizer digest is 323b1f51fb386770b33f3cdbc65a1e467dca0a1426bf95157b2ad461a0820c22. Acquisition digests and the upstream MIT licence notice are retained with the ignored local model store. ONNX Runtime CPU 1.32.0 is pinned centrally and in package lock files. Its downloaded NuGet package is about 184 MB. The runtime and model use MIT terms; retain notices when redistributing. [Model](https://huggingface.co/Xenova/clip-vit-base-patch32/tree/6ef1ebc8b0766a7a8d11b146462c99cdf74dd22d), [ONNX Runtime](https://www.nuget.org/packages/Microsoft.ML.OnnxRuntime/1.32.0), [upstream notice](https://github.com/openai/CLIP/blob/main/LICENSE).

The local image representation applies existing qualified decoding and orientation, sRGB byte-space alpha compositing over gray 127, shortest-edge resize to 224 and a centred 224x224 crop with a versioned Catmull–Rom sampler. It produces RGB CHW float32 tensors normalised by means 0.48145466/0.4578275/0.40821073 and standard deviations 0.26862954/0.26130258/0.27577711. SHA-256 covers actual tensor bytes. This explicitly versioned sampler is not a claim of bit-identical Pillow antialiasing. Centre cropping can omit edge subjects. Text uses the pinned CLIP byte-level BPE vocabulary/merges, HTML unescaping, lower casing and a 77-token limit; overlong queries are rejected. Both outputs are 512-dimensional unit vectors. The runtime uses CPU, four intra-op threads, one inter-op thread, sequential sessions and a single shared request gate. GPU acceleration was not qualified or enabled for this model.

A real synthetic retrieval workflow generated four distinct embeddings and reused one duplicate in 894 ms with the model already loaded (about 4.5 distinct embeddings/s for these fixtures). Process peak working set during the qualification was 337 MB; roughly 8.0 CPU seconds covered the wider multi-query/reprocessing qualification, not just those four encodings. Cat, red-car, mountain/lake and pizza queries ranked the expected fixture first; the identical cat variant tied the cat result. Image-to-image search ranked its identical variant first. Scope/recursion, exact-input reuse, reopened-job progression, pause/resume, cancellation, incompatible spaces, revision invalidation and source/companion integrity passed. These small procedural fixtures do not establish photographic or compositional retrieval accuracy.

The separately enabled scale test seeded 100,000 deterministic synthetic 512-dimensional vectors into a repository-local catalogue. Five exhaustive top-30 searches measured 4031, 4125, 4262, 4191 and 4135 ms, with median 4135 ms. Logical SQLite size was 533,405,696 bytes including vectors, source records and indices. Each distinct raw vector uses 2048 bytes, with additional input, provenance and index overhead. Retrieval keeps only one vector and the bounded result heap in application memory. This linear baseline is asynchronous and cancellable; it makes no constant-latency claim for larger collections. No separate vector service or speculative ANN index was added.

The solution built with zero warnings/errors. Thirteen focused real-model, vector and catalogue tests passed, the scale test passed separately, and three architecture tests passed. Desktop UI Automation queried a pizza fixture, selected its highest-ranked result, requested the safe preview and opened the existing inspector. An initial UI smoke failure identified background-thread filter access, which was corrected before the successful run. The source and companion integrity assertions used synthetic files only. Existing physical-storage, native decoder isolation and broader format qualification limitations remain open. ONNX sessions execute within the desktop process; native crash isolation remains a future qualification concern. Queries are semantic similarity requests rather than factual confidence or person/event identification.

From the repository root, configure the approved local model folder and launch a catalogue. No model downloads occur during startup or processing.

```powershell
$env:PHOTOARCHIVE_CLIP_MODEL = Join-Path $PWD '.artifacts/semantic-model/clip-vit-base-patch32'
$env:PHOTOARCHIVE_EXIFTOOL = (Get-ChildItem .artifacts/exiftool -Filter exiftool.exe -Recurse | Select-Object -First 1).FullName
dotnet run --project src/PhotoArchive.Desktop --no-build --no-restore -- --workspace (Join-Path $PWD '.artifacts/manual-review-catalogue')
```

1. Open Process folder, select the folder and optional Include subfolders, and select Generate semantic embeddings. Deselect AI descriptions if only semantic processing is desired. Qwen and Ollama are independent of CLIP.
2. Start processing and monitor the Semantic stage in Jobs. Repeat without Force to verify reuse.
3. Open Semantic search from Overview, Storage sources or Inventory. Enter a natural-language query, optionally select a source and relative folder, and choose Search. Select a result for its preview and Inspect metadata for descriptions/provenance.
4. Select an embedded image in Inventory and choose Find semantic matches for image-to-image retrieval. Exact duplicate and perceptual tools remain separate entry points. Search is restricted to the compatible current embedding space.

Focused verification commands used dotnet test tests/PhotoArchive.InventoryTests --no-restore --filter 'FullyQualifiedName~SemanticTests|FullyQualifiedName~Real_retrieval_and_scoped_workflow|FullyQualifiedName~CatalogueTests' with PHOTOARCHIVE_CLIP_MODEL set. Set PHOTOARCHIVE_SEMANTIC_SCALE=1 and filter Search_100000_synthetic_embeddings to repeat the scale measurement only when needed. Qualification records remain in ignored fixture workspaces as semantic-qualification.json and semantic-scale.json. Phase 4C was subsequently owner-accepted; authorised Phase 4D continuation is recorded below.

## Phase 4D OCR implementation and owner acceptance

Phase 4C was owner-accepted and checkpointed locally at 9b5457e after excluding generated data, photographs, catalogues, secrets and downloaded models. No push was made.

On 15 December 2026 the owner authorised completion and acquisition of TesseractOCR NuGet 5.5.6, its bundled Tesseract 5.5.5 and Leptonica 1.87.0, and official tessdata_fast English data at revision 87416418657359cb625c412a48b6e1d6d41c29bd. The downloaded package is 23,700,800 bytes, SHA-256 CA113F0729CB785E9924C810122E74A7CF5DDCA130AAFE399B1506E0A00B5EE6. English data is 4,113,088 bytes, SHA-256 7D4322BD2A7749724879683FC3912CB542F19906C83BCC1A52132556427170B2. Source URLs, native DLL hashes and notices are retained in ignored `.artifacts/ocr/acquisition.json` and `.artifacts/ocr/licenses/`. Wrapper, engine and language data use Apache-2.0 terms; Leptonica has BSD-style terms. Required wrapper support libraries are pinned transitively in the desktop package lock. No additional model was acquired. [Runtime package](https://www.nuget.org/packages/TesseractOCR/5.5.6), [English language source](https://github.com/tesseract-ocr/tessdata_fast/tree/87416418657359cb625c412a48b6e1d6d41c29bd).

Independent implementation adds application-owned OCR profiles, statuses and normalised text regions; private revision-scoped SQLite records and FTS5 literal phrase search; full-frame orientation-aware preprocessing up to a 2048-pixel longest edge; transactional queued stage/cursor handling and exact-input reuse; catalogue coverage, inventory status, inspector sections and a separate OCR text search window. Recognised text remains untrusted private evidence. No identity, location, date or event is inferred from text, and no portable metadata is written. Names in text do not establish that a person appears in an image.

The desktop executable now dispatches `--ocr-host` before opening Avalonia or a catalogue. Each request starts a dedicated hidden child, checks the pinned English digest, loads LSTM-only English and uses sparse-text segmentation with two OpenMP threads. The actual bundled engine reports 5.5.5-17-gfe4a1; that exact identity is recorded and checked. The host accepts only prepared PNG input up to 2048 pixels per edge and 20 MiB, within a 28 MiB JSON request limit, checking IHDR dimensions before native decoding. Output is bounded to 1 MiB and validated against the text/region contract. Cancellation or the 30-second deadline kills the child process tree; crashes, startup failure and invalid output are contained and return bounded issue categories. Native stderr is drained and discarded. No recognised content is interpreted as a command, URL, identity or event; no network provider or automatic download is used.

At startup the desktop checks the data hash and performs an isolated engine-load probe. Process folder displays availability or configuration guidance. OCR runs independently of ExifTool, Ollama, Qwen and CLIP when their operations are deselected. Existing private revision-scoped storage, queue, inspector and literal phrase search are reused. Region overlay remains deferred.

Real synthetic qualification recognised clear print, two separate regions, EXIF-corrected rotation, near-edge text, low-contrast text and a mild perspective transform. A script-font sample was recognised but is not evidence of handwriting accuracy. The blank image returned NoText. Two scene/sign fixtures (a textured scene and an existing mountain illustration) returned NoText despite visible text: false negatives remain a material limitation. These procedural scenes do not qualify photographic-scene accuracy. English alone is qualified; small text, difficult contrast/perspective, arbitrary rotations and real handwriting remain unqualified. NoText means nothing was recognised, not that no text exists.

The instruction/URL/synthetic PIN fixture was recognised verbatim and persisted as private OCR evidence, remained literal-searchable after reopening, produced no AI description, and did not enter operation diagnostics. Targeted native integration verified folder boundaries, compatible reuse without a new child, actual file-revision invalidation and reprocessing, reopening, literal search and original/companion integrity. Process tests verified timeout, mid-request cancellation, abrupt nonzero exit, missing executable, invalid/null JSON and excessive output. Earlier deterministic pause/resume/cancel and recursion evidence remains applicable. Windows UI Automation selected OCR alone, started processing in a synthetic catalogue without CLIP or ExifTool configured, searched recognised text and opened the inspector; desktop shutdown returned zero. Native Browse and the owner's selected-folder review remain manual acceptance.

A representative 11-image sequential run (1000x600 synthetic inputs, including the corrected rotation) measured mean end-to-end OCR latency 400 ms, range 309–478 ms, about 2.5 requests/s including child startup. The first 11 child processes consumed 4.28 CPU seconds collectively; sampled peak child working set was 68,079,616 bytes (64.9 MiB), sampled every 20 ms. This excludes desktop memory, queue overhead and preprocessing and is not a large-archive throughput claim. The retained report is `.artifacts/inventory-tests/1f74bd8debf04b47a2ed5f18f04b464d/ocr-qualification.json`. The build passed with zero warnings/errors; affected OCR/catalogue tests and three architecture tests passed. Evaluated references preserve the dependency-free application and desktop composition boundary. Locked restore passed using the local cache with advisory auditing disabled for that offline check. No historical benchmarks or earlier AI qualification were repeated.

From the repository root, use the acquired dependencies and the built Debug desktop:

```powershell
Set-Location C:\Users\Rhysh\repos\photo-archive
$env:PHOTOARCHIVE_OCR_DATA = Join-Path $PWD '.artifacts/ocr/tessdata'
& .\src\PhotoArchive.Desktop\bin\Debug\net10.0\PhotoArchive.Desktop.exe --workspace (Join-Path $PWD '.artifacts/ocr/manual-catalogue')
```

1. Open **Process folder**, select **Clear selection**, then select **Discover new and changed images** and **Recognise text (OCR)**. Check that OCR reports available; other AI dependencies are optional.
2. Use **Browse...** to select a small owner-chosen folder, explicitly register it if needed, and leave **Include subfolders** off unless intended. Choose **Start processing** and monitor OCR outcomes in **Jobs**.
3. In **Inventory**, select a processed image, choose **Inspect metadata**, and review **Recognised text (OCR)** and technical provenance. Check both text-bearing and no-text results.
4. Open **OCR text search**, enter a word or literal phrase visible in a photograph, search, select a result and choose **Inspect selected result**.
5. Repeat the same folder and operations with **Force reprocessing** off. Confirm reused/skipped counts. Close the application, run the launch command again, and confirm the text and search results persist.

No personal archive was accessed during development. The owner subsequently reported successful manual OCR recognition and search and accepted Phase 4D within this scope. Manual reuse and restart-persistence checks were not reported; the automated evidence above remains applicable. English-only recognition, photographic scene-text limits, unqualified real handwriting, deferred region overlay, broader storage and native decoder qualification remain open. The owner authorised local commits, normal GitHub pushes and Phase 4E integrated qualification; Phase 5 is not authorised.

## Phase 4E integrated processing qualification

Phase 4D was closed in commit `3369f16` (`Complete local OCR processing and searchable text extraction`) and normally pushed to `origin/main`. Staging included only source, tests, central/package locks and documentation, excluding photographs, catalogues, models, binaries, secrets and generated artifacts. The owner accepted manual OCR recognition/search only; no additional manual acceptance is inferred.

Qualification used the existing approved ExifTool, Qwen3-VL 4B digest `84f7ed8042fa7cdbd902f7dcb7d0370e032095047cc3244179f263b77b5bc318`, pinned CLIP and English OCR. The portable Ollama service was started with cloud disabled, loopback binding, one parallel request and the existing model store. Existing effective non-loopback outbound blocks for server/runners and enabled firewall profiles were read; no firewall rules were changed. No model acquisition, external inference or personal-archive access occurred.

### Executed workload and measurements

The initial selected folder contained 120 image candidates: 116 valid occurrences of 12 distinct inputs, two malformed JPEG/PNG files, a valid GIF outside the qualified visual subset and a synthetic invalid HEIC. PNG, JPEG and BMP inputs included landscape/portrait resolutions, exact duplicates, closely related patterns, text/no-text examples, nested folders and an occurrence-specific XMP caption. Existing procedural and manually generated synthetic fixtures inside the repository were reused. An outside image remained outside discovery. All seven stages completed; expected unsupported/malformed outcomes remained visible without blocking later stages.

Measurements below use the Debug production adapters in the qualification harness on the home Windows x64 laptop with an RTX 4050 Laptop GPU (6141 MiB). They are measured processing results, not whole-archive predictions. Initial elapsed time was **147.36 seconds**. The complete experiment, including subsequent rounds, took about six minutes. Counts separate new expensive results from reuse; visual job candidate counters also include reused eligible occurrences.

| Operation | Initial elapsed | Actual initial outcomes | Successful throughput including stage overhead |
| --- | ---: | --- | ---: |
| Discovery | 0.105 s | 120 candidates; one companion skipped as an image | 1,139 candidates/s |
| Metadata | 4.570 s | 117 successful records, 3 rejected inputs | 25.6 successful records/s |
| Binary identity | 0.382 s | 120 identities | 314 identities/s |
| Visual identity | 1.246 s | 12 distinct computations, 104 reused eligible inputs, 4 unsupported | 93.1 eligible occurrences/s |
| AI descriptions | 101.407 s | 12 accepted new suggestions, 104 reused, 2 decode rejections; GIF/HEIC ineligible | 0.118 new results/s |
| Semantic embeddings | 17.227 s | 12 new vectors, 104 reused, 2 decode rejections; GIF/HEIC ineligible | 0.697 new vectors/s |
| OCR | 22.265 s | 12 new results, 104 reused, 2 decode rejections; GIF/HEIC ineligible | 0.539 new results/s |

Across the bounded experiment there were **15 actual calls** each to Qwen, CLIP image inference and OCR: 12 initially, one for a new similar image, one for its changed revision and one explicit forced image. All Qwen responses were accepted Success/Partial suggestions; no unexpected provider failure occurred. Provider-call median/p95 were Qwen **7.146/12.663 s**, CLIP **41.5/71.7 ms**, OCR **468/601 ms**. Metadata read calls had median/p95 **3.14/6.82 ms**. These exclude preparation and catalogue work; binary/discovery/visual per-image latency was not separately instrumented. Cold CLIP construction took **1.387 s**. Qwen's first request took **12.661 s**, including **5.800 s** runtime load; the next request took **6.628 s**, with **6.5 ms** load. The previous approximate 9 s/image UI estimate remains a rough warm inference guide and does not model duplicate reuse, cold loading or all seven stages.

The integrated harness peaked at **481.8 MiB** working set, Ollama at **55.1 MiB**, and its native runner at **4.02 GiB**. One-second process samples observed about **229.5 CPU seconds** for the harness and **146.8 CPU seconds** for the runner across the wider experiment; these are sampled process-time deltas, not machine-wide CPU utilisation. Two-second GPU samples during the active measurement window reached **100% utilisation**, **4431 MiB device memory** and **48.1 W**; device memory includes non-model allocations. The provider reported GPU residency of **3,571,890,257 bytes**. Existing Phase 4D OCR child memory evidence remains applicable; short-lived children are not reliably captured by one-second process sampling. A separate real OCR desktop recovery run peaked at **95.5 MiB**; that is not a full seven-stage desktop memory measurement.

The catalogue workspace grew from **290,896** to **6,233,784 bytes** during the initial workflow. Unchanged and sidecar-only rounds added about **0.56–0.58 MB** each because revision-scoped run history is retained; this is not a zero-growth cache. By the changed/forced rounds it occupied about **8.54 MB**. Figures include then-present SQLite/WAL files and operation state; they exclude the existing immutable model stores and fixture image files. No new image cache was introduced.

### Reuse, incremental work and focused improvements

The unchanged 120-image repeat took **45.99 s** and performed **zero** new description, embedding or OCR calls. A sidecar-only caption change took **46.60 s**, also with zero expensive provider calls; the updated caption remained specific to its occurrence, independent of its exact duplicate. A new similar image and a changed version each caused exactly one new call to each expensive provider. Perceptual similarity therefore did not authorise reuse. One forced image caused one fresh call to each provider. Source bytes, relative paths, creation/last-write timestamps and attributes were checked before/after each unmodified round, including companions. Last-access time was not used as an integrity assertion because read access can affect it.

Measured repeat cost was mostly unnecessary preparation: description, embedding and OCR stages took **9.76, 16.40 and 16.94 s** despite cache hits. Current compatible successful evidence now bypasses decoding/preparation after the existing source and file-stamp checks. Profile/model/settings/preprocessing compatibility, revision and binding checks, post-operation stamp/path checks and transactional lease fencing remain in force. As with incremental binary identity, edits that preserve every observed file stamp require Force to establish fresh content evidence. Force bypasses this path. Exact-input reuse still handles new duplicates after preparing their actual input; perceptual matches never supply cache keys. Focused tests reject reuse across changed OCR profiles, description preprocessing/settings and semantic spaces/revisions.

After this change, reopening the same catalogue and repeating its now **122-image** folder took **12.39 s** across stages (including slightly more files): discovery 0.147, metadata 3.135, binary 0.358, visual 0.530, descriptions 2.753, embeddings 2.749 and OCR 2.716 seconds. There were zero expensive provider calls, 118 compatible successful content results reused per AI stage, and the expected two decode rejections. Existing malformed inputs may still undergo bounded validation and retain visible failed/unsupported history; they never reached expensive inference. Metadata retries the three rejected inputs. No scheduling parallelism or provider-pooling architecture was introduced.

At 100k rows, selecting one next AI target previously materialised the entire remaining target list, taking median **233.5 ms**. Description, semantic and OCR selection now stops when the first eligible target is read. The same Debug scale check measured median **4.55 ms**, eliminating that repeated allocation; scoped predicates and durable cursors are preserved. Residual per-occurrence catalogue transactions and run-history growth remain known costs, without speculative batching changes.

### Catalogue scale and query responsiveness

Existing synthetic vectors from `.artifacts/inventory-tests/e310d1ce64bf4fc78c0274a892e57cc2/catalogue/catalogue.sqlite` were reused. Fresh repository-local copies/subsets supplied approximately 10k and 100k occurrences, deterministic literal OCR records and the existing 512-dimensional vectors; no scale inference or large physical archive was generated. Three query samples per size measured the following warm medians after the focused selection change:

| Synthetic catalogue | First inventory page | Overview | Literal OCR search (100 results) | Exhaustive semantic top-30 | Logical SQLite size |
| --- | ---: | ---: | ---: | ---: | ---: |
| 10k occurrences | 3.54 ms | 3.77 ms | 39.8 ms | 444 ms | 58,765,312 bytes |
| 100k occurrences | 4.00 ms | 10.36 ms | 850 ms | 4.95 s | 587,595,776 bytes |

These sizes include synthetic OCR runs/FTS and vector state; vectors alone were already measured in Phase 4C. All-record matching makes this a broad OCR search case, not typical selectivity. Semantic retrieval remains exhaustive, cancellable and linear; larger-collection constant latency is not claimed. During real integrated processing, 356 combined inventory/overview samples had median **7.77 ms**, p95 **16.75 ms**. Search latency during processing was not separately instrumented, and this is not a comprehensive UI responsiveness qualification.

### Interruption, verification and acceptance

A separate Release desktop processed a synthetic 16-image OCR job. It was forcibly terminated, including its child tree, after **two durable results**. Only that test catalogue's dead lease timestamp was then expired to avoid an idle 30-second wait. A fresh desktop reopened the catalogue, recovered the lease and completed with **exactly 16 OCR runs**, preserving source/companion integrity. Pause/resume/cancel, direct/recursive folder boundaries, replacement-junction rejection, partial completion and stale/expired lease fencing reuse the existing focused workflow/recovery tests. Previous local-provider unavailable/timeout/failure qualification and Phase 4D child termination/output-limit evidence remain applicable; no historical model qualification was repeated.

The Release solution build passed with **zero warnings/errors**. Focused description/OCR/semantic/workflow/recovery tests passed **35**, with **four** older opt-in native tests intentionally skipped; three preprocessing/compatibility tests and all **three architecture tests** passed separately. The real seven-operation experiment, optimized unchanged repeat, 10k/100k scale check and actual desktop interruption test passed separately. An attempted Debug solution build encountered a running desktop's locked assemblies; Release was used without stopping that instance. No successful check was repeated after documentation-only edits.

Qualification code is in `IntegratedQualificationTests`, `CatalogueScaleQualificationTests` and `IntegratedRecoveryQualificationTests`, gated by `PHOTOARCHIVE_INTEGRATED_QUALIFICATION=1`. They require the existing approved dependencies and repository-local synthetic assets; no test downloads them. Configure `PHOTOARCHIVE_CLIP_MODEL`, `PHOTOARCHIVE_OCR_DATA`, `PHOTOARCHIVE_OCR_HOST` (use the Release executable), and `PHOTOARCHIVE_EXIFTOOL`. Set `PHOTOARCHIVE_SCALE_CATALOGUE` to the retained synthetic vector catalogue; `PHOTOARCHIVE_INTEGRATED_WORKSPACE` selects the completed synthetic catalogue for repeat-only verification. Run only the relevant test by name when a change invalidates its evidence.

Retained ignored evidence includes `821a745ad77a4ba69d7679c040c31276/integrated-qualification.json` and `unchanged-after.json`, `e331dec5b30341b39cc081f2ab340140/catalogue-scale-qualification.json` (10k), `baf20c52820d459eb526abbf91513f90/catalogue-scale-qualification.json` (100k), and `41edda1a2a8a484081db5e3697fef60d/desktop-recovery.json` under `.artifacts/inventory-tests/`; GPU samples and test results are under `.artifacts/phase4e-results/`.

For optional owner review, close an older desktop and open the existing synthetic qualification catalogue with the verified Release build:

```powershell
$env:PHOTOARCHIVE_CLIP_MODEL = Join-Path $PWD '.artifacts/semantic-model/clip-vit-base-patch32'
$env:PHOTOARCHIVE_OCR_DATA = Join-Path $PWD '.artifacts/ocr/tessdata'
$env:PHOTOARCHIVE_EXIFTOOL = (Get-ChildItem .artifacts/exiftool -Filter exiftool.exe -Recurse | Select-Object -First 1).FullName
& .\src\PhotoArchive.Desktop\bin\Release\net10.0\PhotoArchive.Desktop.exe --workspace (Join-Path $PWD '.artifacts/inventory-tests/821a745ad77a4ba69d7679c040c31276/catalogue')
```

Inspect grouped Jobs and recognised text/descriptions, browse results and repeat **Process folder** on that synthetic archive's `selected` folder if desired. Enable all seven operations and Include subfolders; use the existing approved offline Ollama service for descriptions. Expected malformed/unsupported warnings are intentional. A full new manual acceptance matrix is not required by the automated evidence.

The owner accepted Phase 4E based on its reported integrated processing, reuse, recovery, scalability and verification results (commit `a7ae7ac`, synchronised with origin). Limits remain English OCR/scene-text accuracy, unqualified real handwriting, region overlay, physical USB/SMB, broader format/native decoder isolation, exhaustive vector latency, history growth and unmeasured full-UI/large-archive inference behaviour. No throughput claim is extrapolated to 100k real inference operations. Phase 5A was subsequently authorised; later geographic phases require separate approval. Phase 12A–12G remains a future usability/productisation programme, not a current redesign.

## Phase 5A geographic data foundation

Phase 5A (commit `e3f58e6`) is owner-accepted. The owner reported manually inspecting the functionality and being satisfied; no individual manual test outcomes beyond that report are claimed. The automated checks and measurements below remain separate evidence and were not rerun for closure. Documented limitations remain in effect. The owner subsequently authorised Phase 5B worldwide implementation and its bounded Natural Earth/GeoNames acquisition; see the Phase 5B section below. The roadmap subdivides geography into 5A foundation, 5B offline reverse geocoding, 5C saved locations, 5D contextual inference and 5E geographic/map browsing. Existing people, event, portability and consumer usability requirements remain in place.

The application-owned projection reuses the existing stored ExifTool/companion evidence, including decimal degrees, DMS/degree-minute forms, hemisphere references, signed altitude/sea-level reference, GPS UTC, horizontal accuracy, datum and existing textual locations. It retains origin, evidence IDs, metadata run, image revision and projection version independently of raw observations. Missing, invalid, conflicting, incomplete and stale states are explicit. Zero/zero is valid with a review note. Optional-field conflicts leave that effective field unknown. A coordinate conflict prevents authoritative results. Unspecified and unsupported datums are **not assumed to be WGS84**: their observations remain visible but excluded from spatial searches. No transform between datums is implemented.

Schema **9 to 10** is additive. The bundled SQLite **3.53.3** supports R*Tree and passed `rtreecheck`. Metadata checkpoints save projections and index changes in the same transaction. Unchanged metadata reuses the compatible projection, including after restart; force extraction can replace evidence even when its existing metadata run key is reused. Revision or metadata-current changes invalidate index entries; searches also check current run/version, source binding and inventory presence. Duplicate occurrences keep independent metadata. Existing catalogues can use **Rebuild cached geography** without ExifTool or original-file reads; it commits batches of 64, skips compatible records, supports cancellation and can be repeated after interruption. Stale metadata must first be refreshed through the existing metadata workflow. This maintenance command adds no eighth processing operation or competing queue.

R*Tree candidates are checked against stored double coordinates before returning results, avoiding index float-rounding false positives. Radius searches use Haversine distance on a sphere of mean radius **6,371,008.8 m**, ignoring altitude and GPS accuracy bounds; they are useful proximity estimates, not ellipsoidal/survey distances. Bounding boxes use inclusive latitude/longitude intervals; west greater than east crosses the date line. Radius bounds cover polar regions and both date-line sides. Stable pages follow catalogue occurrence order and include distance for radius results. Source/folder scope applies before pagination. [SQLite precision documentation](https://sqlite.org/rtree.html#roundoff_error) describes why exact post-filtering is necessary; [ellipsoidal geodesics](https://geographiclib.sourceforge.io/html/python/geodesics.html) remain outside this spherical approximation.

The first scale attempt exposed repeated remaining-row sorting during rebuilding. Rebuild now selects a bounded row-ordered batch before loading evidence. A second measured join-order issue made a local spatial query take median 176 ms despite very few matches; making R*Tree candidates drive the lookup reduced this to 4.25 ms. No general scheduling or unrelated optimisation was added.

### Spatial qualification

A deterministic 100,000-occurrence catalogue was populated with synthetic GPS evidence, including equator, poles and date-line examples. The completed indexed fixture was reused for subsequent measurements; no personal archive or previous AI benchmark was run. Indexed complete result sets were compared with an independent Cartesian-vector great-circle reference, including scope, pagination and crossing cases. Worldwide measurement checks its first 200-row page. Five first-page samples per workload measured:

| Query | Matching rows checked | Median | p95 (small sample) |
| --- | ---: | ---: | ---: |
| Local radius | 1 | 4.25 ms | 4.71 ms |
| Regional radius | 129 | 12.55 ms | 15.41 ms |
| Date-line radius | 2,376 | 49.36 ms | 59.49 ms |
| North-pole radius | 643 | 23.73 ms | 27.07 ms |
| South-pole radius | 622 | 17.89 ms | 25.92 ms |
| Crossing bounding box | 1,431 | 32.41 ms | 43.80 ms |
| Source and direct-folder bounds | 11 | 2.76 ms | 3.37 ms |
| Worldwide first page | 200 | 362.15 ms | 369.55 ms |

These are Release measurements on the home laptop, with 200-row pages; p95 is the maximum of five samples, not a broad latency guarantee. The private catalogue used **344,891,392 bytes** logically. Geographic projection tables and their indexes account for **80,928,768 bytes**, of which R*Tree shadow tables use **5,406,720 bytes** (about 54 bytes/point). The runtime lacks DBSTAT, so allocated-page differences were measured on a disposable database backup, leaving the qualified catalogue intact. A compatible 100k cached rebuild took **5.02 s**, reused every projection and did not grow the catalogue. Query-harness peak working set was about **108.6 MiB**. No archive-scale inference estimate is implied.

Verification passed **33 focused geographic, catalogue and metadata/recovery cases**, including a real ExifTool vertical slice, sidecar updates, duplicate independence, unchanged reuse, same-run replacement, projection-version invalidation, populated migration, reopening, original/companion integrity and stale/conflicting exclusion. A forced failure after 64 committed rebuild records left those records intact; reopening resumed the remaining 66 without losing or repeating completed projections. Pre-cancelled rebuild and the existing metadata lease/revision fencing tests passed. The final indexed-reference/spatial-scale checks passed separately, as did all **three architecture tests**. Release solution build passed with zero warnings/errors. Desktop UI Automation exercised radius search, folder entry, result preview selection, geographic inspector, cached rebuilding and both geographic inventory filters, then exited cleanly. Preview and metadata processing used synthetic originals only.

The retained benchmark is `.artifacts/inventory-tests/7f2695fe8fe44eaeb7bb7c0c994c70c4/geographic-qualification.json`; test results are under `.artifacts/phase5a-results/`. Opt-in scale verification uses `PHOTOARCHIVE_GEOGRAPHIC_SCALE=1` and the `GeographicScaleTests` filter. `PHOTOARCHIVE_GEOGRAPHIC_CATALOGUE` can point to that existing synthetic catalogue to avoid reseeding. Ordinary focused geographic tests need only the existing local ExifTool for their native case.

### Launch and manual owner acceptance

Close an older desktop before reviewing the new build. From PowerShell:

```powershell
Set-Location C:\Users\Rhysh\repos\photo-archive
$env:PHOTOARCHIVE_EXIFTOOL = (Get-ChildItem .artifacts/exiftool -Filter exiftool.exe -Recurse | Select-Object -First 1).FullName
& .\src\PhotoArchive.Desktop\bin\Release\net10.0\PhotoArchive.Desktop.exe --workspace (Join-Path $PWD '.artifacts/inventory-tests/bc106cbc1d4a45f0af1f2e2b68827965/catalogue')
```

1. Review geographic coverage on Overview. Open **Geographic search** and choose **Rebuild cached geography** to reuse current stored metadata; no other AI dependency is required.
2. For a known synthetic result, enter centre latitude **-34.25**, longitude **150.5**, radius **2** km and relative folder **selected**. Search, select `one.png` for its preview, and open **Inspect selected photograph**. Review coordinates, status, altitude/unknowns, datum and evidence provenance.
3. Select bounding-box mode with south **-1**, west **179**, north **1**, east **-179**. Search that crossing area; `two.png` is a known synthetic result. Try source/folder and Include subfolders filters, then geographic status/spatial availability filters in Inventory.
4. Close and reopen with the same command to inspect persistent evidence. For a separate owner-selected folder, use Process folder, Clear selection, and select discovery plus metadata only. GPS without an explicit recognised datum remains visible but not spatially searchable. No automatic datum assumption or reverse geocoding occurs.

Limitations remain spherical distance accuracy, unsupported/unspecified datums, unqualified unusual GPS encodings, existing storage/native decoder and preview format limits. Freshness follows known inventory/metadata revisions; cached rebuilding cannot discover an unobserved external file or sidecar change. No datasets, maps, external requests, coordinate-derived place names, people/events, photo/sidecar writes or consumer redesign were added. The Phase 5A acceptance and automated evidence above remain unchanged by the subsequently authorised Phase 5B work below.

## Phase 5B worldwide offline reverse geocoding

Worldwide implementation is ready for owner acceptance, **pending the owner's manual inspection**. Phase 5A's reported owner acceptance remains distinct from automated evidence. No Australian detail data, datum transformations, maps, saved places, contextual inference or subsequent phases were implemented.

### Acquired data and pack

Approved public downloads total **36,352,335 bytes** (36.35 MB decimal). Natural Earth admin-0/admin-1 are **layer 5.1.1** (the approved layers retained in source release v5.1.2), verified from archive version files; their HTTP Last-Modified values are 2022-05-13 05:36:40Z and 05:36:15Z. GeoNames is a rolling snapshot: acquired **2026-12-15 04:01:14Z**, with actual server Last-Modified values below; this does not establish immutable releases.

| Source | Download bytes | GeoNames Last-Modified (UTC) |
| --- | ---: | --- |
| Natural Earth admin-0 countries ZIP | 4,930,492 | — |
| Natural Earth admin-1 states/provinces ZIP | 14,909,524 | — |
| GeoNames cities500.zip | 13,957,093 | 2026-12-15 02:47:27 |
| GeoNames admin1CodesASCII.txt | 151,571 | 2026-12-15 02:47:27 |
| GeoNames admin2Codes.txt | 2,371,543 | 2026-12-15 02:47:27 |
| GeoNames countryInfo.txt | 32,112 | 2026-12-15 02:52:57 |

Exact acquisition URLs, source SHA-256 values, byte counts, CRS, versions and licences are retained in ignored `.artifacts/geography/sources/acquisition.json`, alongside source archives and `NOTICES.txt`, and embedded in the pack's SQLite manifest. The acquisition utility contains the six approved URLs: Natural Earth S3 `10m_cultural/ne_10m_admin_0_countries.zip` and `ne_10m_admin_1_states_provinces.zip`; GeoNames `https://download.geonames.org/export/dump/` plus the four filenames above. Import verifies source hashes, sizes, WGS84 CRS and Natural Earth versions. Source acquisition has a 42 MB hard cap to allow approved minor variation; it never accepts photograph inputs.

Natural Earth is public domain ([notice](https://www.naturalearthdata.com/about/terms-of-use/)). GeoNames uses [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/): retain GeoNames attribution, licence link and the modification notice (filtered/indexed nearby-place data), including for commercial redistribution. The source readme and notices are retained in the pack. Managed NTS 2.6.0, Esri.Shapefile 1.2.0 and Features 2.2.0 restored and compiled under .NET 10; all three package manifests declare BSD-3-Clause. Retain their notices when distributing binaries. No GIS server/native GIS framework was added.

Pack schema **1**, importer **world-pack-import-v1**, lookup **world-reverse-v1**. Installed SQLite: **69,218,304 bytes**, 258 country features, 4,596 admin-1 features, 237,748 eligible populated places. Pack SHA-256: `7AB80B9BD1646FD32B438A3D923E516EEF9591C2D9598E0788B76FCF1C6DD5C0`; source/import identity: `96170F44D2B9A73844A42E26393315BE961D85D7FAE0C8D74E0845EE573310B0`. Active pointer: `.artifacts/geography/world-pack/active.json`. Source CRS is EPSG:4326; no datum conversion occurs.

The read-only reference database is independent of catalogue schema **11** and uses polygon-part and settlement R*Trees. Import stages bounded, path-checked extraction and streaming records, validates hashes/schema/SQLite/R*Trees, then atomically replaces the active descriptor. Previous immutable files remain available to existing readers; failures retain the old pointer. Retained installed SQLite files are capped at 250 MB; older packs require deliberate management when this budget is reached. There is no automatic download or pack deletion. Independent pack/schema/source identities leave room for separately qualified regional packs without implementing them.

Optional **Enrich geography (offline pack)** runs last in the existing folder workflow; **Offline place names and enrichment** also queues cached-only enrichment directly. Both use explicit source/folder/recursion, reuse or force, the existing lease/cursor queue, pause/resume/cancel and restart recovery. Cached-only work does not discover or reopen photographs. Results preserve input revision, metadata run, exact projection snapshot, pack/implementation, feature IDs, methods, coverage, timestamp and distances separately from raw GPS, textual metadata and future human confirmation. Coordinate replacement (even within the same metadata run), revision, datum, source binding, projection or installed pack changes invalidate current results. A pack change during a job stops that request; queue it again against the new pack. Missing/corrupt packs disable enrichment without blocking startup or unrelated workflows.

### Qualification and limitations

R*Tree candidates undergo qualified polygon `Covers`/interior tests; holes, multipolygons, overlaps and shared edges are tested. Shared edges, disputes and incompatible matches remain ambiguous, without choosing one label. Rings crossing the date line are unwrapped; winding rings or invalid topology remain unsupported. Exact pole/clip-boundary points can remain uncertain. The strict shapefile reader rejected source topology; non-repairing reads retain invalid parts and the importer marks them unsupported. **Four real-data polygon parts are unqualified: Egypt admin-0, Antarctica admin-0/admin-1 and Goiás admin-1.** Their conservative candidate bounds return unsupported coverage rather than repaired or invented containment. This is a known coverage limit. Ocean/coastal gaps remain missing. Nearest suggestions can cross an international border and carry the settlement's own hierarchy, not the photograph's asserted location.

At most **three** populated-place points within **50 km** are returned after spherical distance checks, using the existing Phase 5A mean-Earth-radius calculation. cities500 omits many small/remote settlements and is not suburb containment. Names such as The Rocks or Westminster reflect dataset feature granularity. Natural Earth's generalisation/de facto boundaries, source age and GPS uncertainty limit all labels; no legal/survey accuracy is claimed.

Actual-pack qualification passed these public, synthetic test locations:

| Location | Containing country / admin-1 | Closest point suggestion (approximate distance) |
| --- | --- | --- |
| Sydney | Australia / New South Wales | The Rocks, 195 m |
| London | United Kingdom / Westminster | London, 190 m |
| Paris | France / Paris | Paris 04 Hôtel-de-Ville, 404 m |
| New York | United States of America / New York | New York City, 163 m |
| Tokyo | Japan / Tokyo | Eifuku, 941 m |
| Nairobi | Kenya / Nairobi | Nairobi, 346 m |
| São Paulo | Brazil / São Paulo | Se, 317 m |

A remote Pacific coordinate returned missing country/region and no settlement; the North Pole returned no country, while Antarctic interior coverage remains explicitly unsupported. These are representative checks, not exhaustive worldwide qualification.

Measured on this laptop (decimal bytes; small workloads): import including validation **16.70 s**, import process working set **81.33 MB**; first pack validation/open **11.07 s**; warm lookup median **4.46 ms**, p95 **8.50 ms** over seven examples plus 200 slightly varied coordinates; 200 direct lookups **0.911 s / 219.4 per second**, process working set **119.64 MB**. A separate 200-occurrence globally distributed synthetic cached-enrichment workload took **3.842 s / 52.1 records per second**, added **319,488 allocated catalogue bytes / 1,597 bytes per occurrence**, and observed **155.09 MB** process working set. Working sets are observations, not isolated peaks; catalogue overhead is allocated-page growth on a fresh sample, including job/index storage, not a long-history forecast. Measurements exclude original-file reads and do not extrapolate to full archives. Reports remain ignored under `.artifacts/geography/` and `world-pack/`.

Release solution build: zero warnings/errors. Five new reverse-geography tests passed across targeted runs, covering real packs, licence/manifest retention, safe activation/replacement, missing/corrupt packs, path/entry bounds, topology/date-line/poles, distances, scope/recursion, force/reuse, same-run coordinate/datum changes, revision/pack invalidation, pause/cancel, expired leases, persistence, classified name search and unchanged synthetic original/companion hashes. Seven affected catalogue/workflow/feedback tests and three architecture tests passed; two real-inference workflow tests were intentionally skipped. No AI qualification, Phase 5A 100k benchmark or historical audit was repeated. Desktop UI Automation on a copy of the existing synthetic native-image catalogue passed installed-pack display, cached enrichment, country-name search, preview selection and both derived inspector sections; missing-pack startup and disabled enrichment also passed. General runtime lookup contains no HTTP client; real-pack tests read installed local SQLite only. No personal archive was accessed, no original/companion was modified, and no portable publication was performed.

### Developer commands and owner acceptance

From the repository root, after the normal locked restore/Release build:

```powershell
# Explicit acquisition only; use a NEW empty source directory if reacquiring a rolling snapshot.
dotnet run --project tools/PhotoArchive.GeoData -c Release --no-build -- acquire .artifacts/geography/sources
# Repeatable local import; existing active data survives an import failure.
dotnet run --project tools/PhotoArchive.GeoData -c Release --no-build -- import .artifacts/geography/sources .artifacts/geography/world-pack
$env:PHOTOARCHIVE_GEO_PACK = Join-Path $PWD '.artifacts/geography/world-pack'
# Existing copied SYNTHETIC catalogue, not the owner's archive:
& .\src\PhotoArchive.Desktop\bin\Release\net10.0\PhotoArchive.Desktop.exe --workspace (Join-Path $PWD '.artifacts/geography/desktop-catalogue')
```

The source directory already exists on this laptop: **skip acquisition**, which deliberately refuses to overwrite existing files. No ExifTool, Ollama, OCR or semantic model is needed for cached enrichment. To repeat focused qualification, set the pack environment variable and run `dotnet test tests/PhotoArchive.InventoryTests -c Release --no-build --no-restore --filter FullyQualifiedName~ReverseGeographyTests`; real-pack tests explicitly report when the environment variable is absent.

1. Overview → **Geographic search** → **Offline place names and enrichment**. Wait for background pack validation and inspect version, installed bytes and attribution.
2. Choose the synthetic source and relative folder **selected**; leave Include subfolders off. **Enrich cached coordinates** completes three direct occurrences: `one.png` has Australia / New South Wales with nearby suggestions Buxton (~3.23 km), Thirlmere (~8.02 km), Bargo (~8.62 km); `two.png` has missing ocean coverage; `embedded.jpg` has ineligible unspecified datum. Review counts and inspector distinctions.
3. Search **Australia** as Country, **New South Wales** as State/province, and **Buxton** as Nearby settlement. Select `one.png` for preview and inspect derived evidence, methods, feature IDs, pack, observed metadata reference and uncertainty. Search classification must remain explicit. Try source/folder filters and Include subfolders.
4. Repeat enrichment for reuse, then force for fresh lookups. Close/reopen the same workspace to inspect persistence. Pause/resume/cancel are available in this window and the existing folder workflow/Jobs controls. For combined processing use **Process folder**, Clear selection, explicitly select enrichment and any other desired operations; discovery/metadata are required only if the desired observations are not already cached/current.
5. In a fresh process unset `PHOTOARCHIVE_GEO_PACK` (or point it to a missing directory): startup and other functions remain available, while enrichment is unavailable. Restore the environment variable for subsequent launches. Broader owner usability/accuracy inspection remains pending; automated evidence does not assert manual acceptance.

**Australian detail follow-up at the Phase 5B.1 checkpoint: NO-GO for acquisition/implementation in that turn.** A separately approved/qualified Phase 5B milestone must establish the exact Geoscape release, redistribution/attribution, size, GDA2020-to-WGS84 handling, boundary semantics and targeted Australian accuracy checks. The owner subsequently authorised Phase 5B.2 on 17 December 2026 (below). No technical dependency blocks worldwide owner acceptance; the documented geometry and data-granularity limits remain. Phase 5C has not begun.

## Phase 5B.2 Australian geographic detail

The owner authorised Australian acquisition/implementation and normal commits/pushes on **17 December 2026**, following completed worldwide Phase 5B.1 (`d148d3c`). This is permission to proceed; no additional individual manual acceptance outcomes for 5B.1 are asserted. Phase 5A acceptance and its separate automated evidence remain preserved. **Phase 5B.2 is implemented and ready for owner acceptance; owner acceptance remains pending.**

### Dataset, resources and installation

The approved [official catalogue](https://data.gov.au/data/api/3/action/package_show?id=geoscape-administrative-boundaries) identified resource `9af58fc0-da5f-4431-8f02-f3a4156fb277`, **NOV26 ESRI Shapefile GDA2020**, under CC BY 4.0. Its release/licence/attribution and HTTP size were checked before downloading. About 80.06 GB was available; the utility requires 18 GB free for acquisition and 13 GB before import. No other country pack, OSM data, models, GIS server or additional dependency was acquired.

Source URL: `https://data.gov.au/data/dataset/bdcf5b09-89bc-47ec-9281-6b8e9ee147aa/resource/9af58fc0-da5f-4431-8f02-f3a4156fb277/download/nov26_adminbounds_gda_2020_shp.zip`. Download: **1,282,408,231 bytes**, below the **1.5 GB** hard limit. Server Last-Modified: **2026-11-16 02:29:42 UTC**. SHA-256: `7C661EAA5CC0CC185BD6E93DB603A26A3CE8B9774E75694E705BAB4FF3A03A6D`.

Only the four required themes were extracted/imported. Actual component identities are **LOCALITIES 202611 001-002-002**, **LOCAL-GOVERNMENT-AREAS 202611 002-002-002**, **StateBoundaries AUG20 100** and **TownPoints AUG13 100**. The older state/town layers supplied within NOV26 are not represented as November 2026 observations. All supplied PRJs were checked for **GDA2020 / EPSG:7844**. The manifest retains individual shapefile paths, release identifiers, source hashes, CRS and the original archive identity. The source contains 15,787 locality polygon records / 15,669 distinct locality IDs (including ACT districts), 2,210 LGA polygon records / 564 distinct LGA IDs (including unincorporated areas), nine state/territory IDs and 1,977 town points.

The independent read-only Australian SQLite pack is **379,219,968 bytes** (379.22 MB decimal), within the 300 MB–1 GB target. Pack schema remains 1; importer **australia-pack-import-v1**. Pack SHA-256: `3AE69A4547AC02A866066AFCC6B5DA5FAD5BC9420FA8217EF0024B178EDD1B75`; identity combines archive/import source identity with this pack hash. It uses the existing polygon-part and settlement R*Trees, geometry qualification, source hash checks, staged validation, immutable files and atomic active-pointer replacement. Australian retained SQLite files are capped at 1 GB; older versions require deliberate management when that limit is reached. The worldwide pack retains its own limits and activation directory.

Ignored artifacts: `.artifacts/geography/australia-sources/` contains archive, actual catalogue JSON, acquisition manifest and notices; `.artifacts/geography/australia-pack/active.json` activates the installed pack. Full source/licence/layer provenance is embedded in the SQLite manifest. The exact supplied adapted-material attribution wording is retained, with the Geoscape copyright/disclaimer and CC BY 4.0 links and an explicit selected-layer/SQLite modification notice. [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) allows commercial redistribution subject to its attribution, licence-link, change-notice and other terms. No source photographs or portable metadata are published.

### Datum qualification and result semantics

This implementation uses the documented **inverse EPSG:8450 null/copy approximation**, not a precise realisation/epoch transformation. [EPSG operation 8450](https://epsg.io/8450) specifies a nominal 3 m approximation; [NSW Spatial Services](https://www.nsw.gov.au/environment-land-and-water/surveying/geodesy-and-geocentric-datum-of-australia/gda2020) explains that unspecified WGS84 is an ensemble, with unknown realisation/epoch and metre-level misalignment. The numerical copy is therefore explicit, approximate and independently versioned (**au-ensemble-guard-v1**); it does not claim that GDA2020 and WGS84 are precisely interchangeable. A photograph timestamp alone is not treated as a geodetic coordinate epoch. No custom Helmert mathematics, native GIS stack or additional transform dependency was introduced for this published null operation.

The operational boundary guard is **max(50 m, observed GPS accuracy + 3 m nominal datum allowance + 20 m dataset allowance)**; absent accuracy uses an explicitly assumed 25 m. These allowances are a conservative application policy, **not a guaranteed physical error bound**. Geoscape's [locality](https://docs.geoscape.com.au/projects/localities_guide/en/stable/technical_description.html) and [LGA](https://docs.geoscape.com.au/projects/lga_guide/en/stable/technical_description.html) guides describe varying jurisdictional positional accuracy. Unknown realisation/epoch and source quality remain disclosed even for a returned name. Survey/legal positioning, augmented sub-metre GPS, unusually poor GPS and precise historic realisations require separately qualified handling.

R*Tree candidates include the guard around the coordinate. Prepared NTS predicates establish nominal containment, and an indexed boundary-distance lower bound conservatively scales angular distance by the feature's latitude envelope. Boundaries within the guard, overlapping incompatible features and unsupported geometry remain ambiguous/unsupported. No alternative suburb is selected arbitrarily. Holes, multipolygons and boundary-sensitive points are tested. Geometry caches are bounded by count and approximately 16 MB of serialized geometry (one larger, individually bounded geometry can exceed that cache target); the complete Australian polygon dataset is never loaded into application memory.

Geoscape supplies ACT **District** polygons overlapping **Gazetted Locality** polygons. Their [documented classification](https://docs.geoscape.com.au/projects/localities_guide/en/stable/technical_description.html#locality-class) is preserved: district evidence is separate, and gazetted locality containment is evaluated among locality candidates. For example, Acton and Canberra Central remain distinct suburb/district evidence, with no invented ACT LGA. Dataset-designated unincorporated areas retain their LGA-layer feature/name and explicit classification; they are not promoted to a containing local government body. There is no requirement for a locality to have a town point or LGA.

One supplied Victoria state polygon is invalid and remains unsupported; its conservative bounding box also makes some NSW/ACT state queries unsupported where it overlaps their candidate area. No geometry was silently repaired. Valid locality/LGA evidence remains available, and worldwide state evidence is retained as explicit fallback. This is a material known state-coverage limitation. Coastal/offshore gaps remain missing, never filled with the nearest town.

Simultaneous worldwide/regional installation uses deterministic composition: qualified Australian state evidence takes precedence in the effective state field, while worldwide country/region/candidate evidence remains stored separately. Conflicts and fallback are explicit. Only the Australian pack derives the locality/LGA fields; at most three Australian town points within 50 km are proximity suggestions. When absent, eligible worldwide nearby suggestions remain explicitly classified as proximity. Detailed results retain feature IDs, source polygon IDs, jurisdiction, classification, pack/release, lookup/transform method/version, source/target CRS, uncertainty policy and input provenance.

The same durable geographic job kind handles source/folder/recursion, cached coordinates, compatible reuse, force, pause/resume/cancel and expired-lease/restart recovery. Combined identity includes both active packs and the regional policy version; regional replacement/addition/removal or input accuracy/coordinate/revision changes invalidate incompatible results. Worldwide-only identity stays compatible when the regional pack is absent. The catalogue remains schema 11: optional JSON result fields are additive, so existing worldwide-only records open safely without a destructive migration. Original GPS/text/human-confirmed information remains separate. Runtime adapters have no network dependency.

### Representative verification

Public landmark/civic locations were curated independently of GeoNames: [Sydney Town Hall](https://s3.ap-southeast-2.amazonaws.com/cdn.sydneytownhall.com.au/media/STHVenueSpecifications.pdf), [Campbelltown stadium in Leumeah](https://www.campbelltown.nsw.gov.au/Services-and-Facilities/Leumeah-Sports-Precinct/Campbelltown-Sports-Stadium), [Melbourne Museum in Carlton](https://store.museumsvictoria.com.au/pages/contact-us), [Brisbane City Hall](https://www.brisbane.qld.gov.au/libraries-venues-and-facilities/venue-and-places/brisbane-city-hall-and-king-george-square), [Perth Elizabeth Quay](https://www.perth.wa.gov.au/building-and-planning/future-perth/major-projects), [Adelaide Town Hall](https://www.adelaidetownhall.com.au/contact), [Hobart Town Hall](https://www.hobartcity.com.au/Services/Venues-and-promotion/Halls-and-venues/Hobart-Town-Hall), [Wagga civic centre](https://wagga.nsw.gov.au/the-council/rates), [Darwin civic area](https://smart.darwin.nt.gov.au/pages/contact/), [Alice Springs civic area](https://www.alicesprings.nt.gov.au/residents/community/events/council-events.aspx) and [National Museum in Acton](https://www.nma.gov.au/visit). Curated public coordinates and expected labels are reproducible in `AustralianGeographyTests`; these are engineering fixtures, not surveyed boundary control. Dataset LGA naming aliases are preserved.

| Public example | Returned gazetted locality | Returned LGA-layer evidence |
| --- | --- | --- |
| Sydney Town Hall | Sydney | Council of the City of Sydney |
| Campbelltown council / neighbouring stadium | Campbelltown / Leumeah | Campbelltown City Council |
| Regional NSW civic area | Wagga Wagga | Wagga Wagga City Council |
| Melbourne Museum | Carlton | Melbourne City |
| Brisbane City Hall | Brisbane City | Brisbane City |
| Perth Elizabeth Quay | Perth | City of Perth |
| Adelaide Town Hall | Adelaide | City of Adelaide |
| Hobart Town Hall | Hobart | Hobart City Council |
| Darwin city | Darwin City | Darwin Municipality |
| National Museum, ACT | Acton; separate Canberra Central district | Missing, not invented |
| Alice Springs | Alice Springs | Alice Springs Municipality |
| Lord Howe Island | Lord Howe Island | Explicitly unincorporated, not a local government body |

All 13 locality expectations and ten municipal expectations passed. Remote inland and offshore cases were included; offshore returned no containing locality/LGA. [Battersea Park, Abbotsford NSW](https://www.canadabay.nsw.gov.au/lifestyle/parklands-and-waterways/parks) and [Abbotsford Convent VIC](https://www.dcceew.gov.au/parks-heritage/heritage/places/national/abbotsford-convent) returned distinct locality IDs and jurisdictions; the [Yarra council reference](https://www.yarracity.vic.gov.au/business/centres-and-spaces/abbotsford-convent) independently identifies the Victorian municipal area. State-qualified searches separated these same-named places in a 60-occurrence synthetic workload.

Measured on this laptop: import/validation **35.04 s**, process working set **159.90 MB**, staging footprint before activation **748,729,680 bytes**. This footprint includes selected extracted inputs and staged database, excludes the retained download/final installed copy, and is not a continuously sampled peak; activation briefly retains a further installed copy. Both are well within the approved 12 GB workspace. Initial runtime validation/open **3.923 s**; 13 public examples plus 100 varied lookups measured warm median **55.93 ms**, p95 **337.31 ms**, 100-call batch **9.212 s / 10.86 per second**, observed process working set **336.29 MB**. A separate, already-open combined-pack 60-occurrence cached-enrichment sample took **3.247 s / 18.48 per second**, added **376,832 allocated catalogue bytes / 6,281 bytes per occurrence**, and observed **200.00 MB** working set. These are bounded workload observations, not isolated memory peaks or archive-scale forecasts; differing locations/cache residency explain workload differences. JSON measurements are ignored beside the pack and under `.artifacts/geography/australia-import.json`.

Release solution build passed with zero warnings/errors. Six Australian tests passed across focused runs: actual data/locality/municipality checks, synthetic topology/guard/unknown datum, source CRS/provenance, duplicate names, extraction traversal, scoped classified search, reuse/force, replacement invalidation, persistence/expired leases, pause/resume and source integrity. Nine affected pre-existing catalogue/workflow/reverse-geography tests and three architecture checks passed; two real-inference tests were intentionally skipped. Worldwide research, AI qualification and historical scale benchmarks were not repeated. Native desktop smoke passed installed regional display, cached enrichment, state-qualified locality search, preview selection and Australian transformation inspection; a separate launch passed worldwide availability with the regional pack missing and clean shutdown. Seven synthetic native originals/companions retained identical hashes, and fixture-only tests likewise preserved source bytes. No personal archive was accessed and no original/companion or portable metadata was written.

### Launch and owner acceptance

From the repository root after the normal locked restore/Release build:

```powershell
# These acquisitions/imports are already complete on this laptop; do not reacquire into an existing directory.
dotnet run --project tools/PhotoArchive.GeoData -c Release --no-build -- acquire-au .artifacts/geography/australia-sources
# Rebuild locally only when needed; failure retains the prior active pointer.
dotnet run --project tools/PhotoArchive.GeoData -c Release --no-build -- import-au .artifacts/geography/australia-sources .artifacts/geography/australia-pack
$env:PHOTOARCHIVE_GEO_PACK = Join-Path $PWD '.artifacts/geography/world-pack'
$env:PHOTOARCHIVE_AU_GEO_PACK = Join-Path $PWD '.artifacts/geography/australia-pack'
& .\src\PhotoArchive.Desktop\bin\Release\net10.0\PhotoArchive.Desktop.exe --workspace (Join-Path $PWD '.artifacts/geography/desktop-australian-catalogue')
```

1. Overview → Geographic search → **Offline place names and enrichment**. Allow background validation; inspect each pack's status, version, installed bytes and attribution. No model or ExifTool is required for cached enrichment.
2. Choose the synthetic source and relative folder **selected**, without subfolders. **Enrich cached coordinates** reuses compatible results; Force geographic reprocessing bypasses reuse. This copied synthetic catalogue's `one.png` has cached public Sydney Town Hall coordinates; originals/companions intentionally remain unchanged.
3. Select **Australian suburb/locality**, search **Sydney**, and optionally filter state **New South Wales**. Then select **Australian local government area**, search **Sydney**. Inspect `one.png` for its preview, Sydney locality, Council of the City of Sydney, state, source feature IDs and explicit approximate transformation/50 m guard. Review worldwide and Australian evidence separately in the inspector. Try source/folder/recursion and nearby-suggestion modes.
4. Pause/resume/cancel through the existing workflow controls and close/reopen this workspace for persistence. Existing catalogue records without current explicit WGS84 observations remain ineligible; no datum is silently assumed and no original file is reread by enrichment. Broader owner accuracy/usability checks remain manual acceptance.
5. In a fresh process unset `PHOTOARCHIVE_AU_GEO_PACK`, retaining the worldwide variable: startup and worldwide functions remain available, regional status shows fallback, and incompatible regional results are stale until a new requested enrichment. Restore the Australian variable for subsequent launches. Australian-only installation can serve its detailed fields without requiring the worldwide database; missing country-level polygon evidence remains unknown.

To repeat focused Australian tests when changes justify it, set both pack variables and run `dotnet test tests/PhotoArchive.InventoryTests -c Release --no-build --no-restore --filter FullyQualifiedName~AustralianGeographyTests`. Real-data tests explicitly report when their pack environment is absent. Pack acquisition remains an explicit developer action; no automatic downloads were added.

**Phase 5C recommendation: GO after owner review/acceptance and separate authorisation.** The geographic foundation can support saved places, with the documented approximate-datum, invalid-state-polygon and older-town-data limits retained. That was the Phase 5B.2 checkpoint. The owner subsequently authorised Phase 5C; see the implementation checkpoint below.

## Phase 5C named and saved places

The owner authorised implementation and normal commit/push on 17 December 2026 and accepted Phase 5C closure on 18 December 2026, including the manual acceptance corrections. Phase 5C is accepted and complete within its approved circular-place scope; polygon support remains explicitly deferred. No manual acceptance of Phase 5B.1/5B.2 is newly asserted. Existing worldwide/Australian data, provenance, qualification and limitations remain unchanged.

### Implemented behaviour

- Saved places are private catalogue records with GUID identity, editable display name, optional description/category/aliases/parent, active/archive state, creation/modification timestamps, edit version and independent definition revision. Names may repeat. Category suggestions do not restrict user categories. Parent validation rejects missing ancestors and cycles; parentage never implies geographic membership.
- Circular WGS84 definitions validate finite coordinates and a radius of 1–1,000,000 m (initial editor radius 100 m). The selected eligible photograph can populate the original observed centre. Polygon support/editor is explicitly deferred under the authorised circular-first fallback; unsupported geometry is not silently repaired or represented as a circle.
- The version-1 matcher reuses Phase 5A spherical distance and conservative R*Tree candidates, including wrapped date-line and polar bounds. Reported GPS accuracy is used; missing accuracy uses an explicit versioned 25 m envelope. Inside means distance plus accuracy is strictly below radius; outside means distance minus accuracy is strictly above radius; equality/intersection is boundary-sensitive. No Australian GDA2020 guard is applied to personal WGS84 circles. Unknown/unsupported datums and stale/conflicting coordinates retain existing eligibility restrictions. This is not survey-grade positioning.
- Optional inclusive civil start/end dates use capture assertions only, never filesystem modification dates. Year/month precision is evaluated as an interval. A partially overlapping interval is unknown; contradictory capture alternatives are conflicting. Unzoned clock values conservatively expand the possible civil date by one day on each side. Zoned clocks retain their recorded local date/offset without inventing a place timezone. Spatial and temporal uncertainty stay separate; historical restrictions cannot silently pass missing/uncertain capture evidence.
- Many-to-many derived evidence retains occurrence revision, metadata run, original eligible coordinates, projection/matcher version, place definition revision, method, spherical distance, accuracy envelope, temporal evaluation, capture evidence and processing time. Multiple overlapping places remain independent. Only matching/boundary/uncertain pairs and previously associated pairs are materialised; outside results do not create an exhaustive Cartesian product.
- Manual confirmation/rejection is independent of derived evidence and may associate a photograph without GPS. Such decisions create no fabricated coordinate. Text edits retain identity and compatible spatial reuse. Definition/date edits, relevant photograph evidence/revision changes and source lifecycle changes expose stale/review states. Recalculation replaces derived evidence while retaining human decisions and their review snapshots. Archived places remain available through an explicit filter; archive/restore retains associations.
- Saved-place jobs are appended as kind 8 to the existing lease/cursor framework and Process folder workflow. Direct jobs freeze the occurrence upper bound at enqueue; workflow stages freeze it after earlier discovery/metadata stages. Scope requires an explicit source/folder and optional recursion. Result updates, reuse marks and the cursor commit together with lease, source/input and place-generation fencing. Existing pause/resume/cancel/restart controls apply. Creation/editing never enqueue archive-wide work. Cached matching needs no ExifTool, model, OCR or installed geographic pack.
- Overview exposes Saved places with create/edit/archive, aliases and user categories, centre/radius/validity/parent editing, per-place status counts, scoped matching, name/alias/category/status/source/folder search, explicit descendant-place browsing, keyset result pages, preview selection and metadata inspection. Manual association/create-from-GPS use the selected inventory photograph. Bulk confirmation/rejection requires explicitly selected rows and shows their exact affected association count in a confirmation dialog. Place catalogue text search returns at most 1,000 definitions per request; association pages are bounded to 200 (desktop default 50).

### Verification and measurements

Release solution build passed with zero warnings/errors. Across the focused runs, **42 inventory/geographic cases and three architecture boundary checks passed**, with one existing configuration-gated ExifTool case skipped. The earlier geographic migration test retained its original expected projection-upgrade version; no legacy assertion was changed. New tests cover schema-11 additive upgrade, stable identity/text edits, duplicate names, aliases/categories, parents/cycles, archive/reopen, overlapping/neighbouring/nested circles, historical residences, partial/conflicting/unzoned dates, absent/unsupported GPS, accuracy/boundary classification, date-line/poles, manual no-GPS association, exact selection bulk writes/rollback, stale evidence including same-run capture replacement, compatible reuse/force, Process folder upper bounds, pause/cancel, fenced expired leases and interruption after a committed cursor. Synthetic originals/companions retained identical snapshot hashes.

The native desktop smoke used manufactured JPEGs and cached synthetic evidence with reference packs, ExifTool, OCR and models unavailable. It exercised the Overview entry point, create/edit, custom category/alias inputs, explicit-source/folder matching, place photograph browsing, selected-row confirmation with affected count, metadata inspector, archive filter/restore and clean shutdown. The harness checkbox invocation and process-exit retrieval were corrected; completed application interactions were retained rather than claiming owner acceptance. Visual preview quality and broader manual usability remain owner checks.

On this laptop the 1,000-occurrence/30-overlapping-place synthetic workload took **18,895 ms** to match, with a **2 ms** association page and **180,224 bytes** catalogue growth after WAL checkpoint. It stored **30 associations instead of 30,000 potential pairs**; most synthetic coordinates are intentionally outside the circles. This is a bounded workload measurement, not a production throughput guarantee. A private backup copy of the existing 100,000-coordinate synthetic catalogue qualified an indexed candidate query (**5.74 ms**), a deliberately one-occurrence-bounded saved-place match (**69.15 ms**) and association search (**18.85 ms**). It verified R*Tree query selection without regenerating a large image archive or rerunning historical geographic benchmarks. Synthetic fixture/report paths are under ignored .artifacts; focused TRX files are in .artifacts/phase5c.

No owner archive, external service, geographic acquisition, original/companion mutation, portable metadata publication or complete backup product was involved. Private definitions, coordinates, aliases and decisions are not written to general operational logs. They cannot be rebuilt from photographs alone and must be retained by future catalogue backup/recovery functionality. Polygon editing remains the explicit functional limitation for this circular-place milestone.

### Launch and short manual acceptance

From the photo-archive repository in PowerShell, use the prepared synthetic workspace:

```powershell
$placeWorkspace = (Get-Content -LiteralPath '.artifacts/inventory-tests/phase5c-desktop-workspace.txt' -Raw).Trim()
dotnet run --project src/PhotoArchive.Desktop -c Release --no-build -- --workspace $placeWorkspace
```

1. Overview → Saved places. Inspect the fictional park; create/edit a circle with a custom category/alias, optional validity and organisational parent. Check that saving does not start processing. Archive a place and retrieve it with Include archived places, then restore it.
2. Select the fictional source, relative folder selected and desired recursion. Calculate suggestions for the selected place or all active places; browse the results, inspect spatial and temporal evidence and use pause/resume/cancel in the shared controls. Re-run for reuse, then force recalculation.
3. Select explicit result rows, confirm or reject, and verify the displayed affected count. Change a definition/validity interval and inspect stale/review behaviour; recalculate and confirm that human decisions remain.
4. In Inventory select fictional-0.jpg, return to Overview → Saved places and create a place from its eligible GPS; check editable centre/radius. Repeat with fictional-2.jpg (no GPS): GPS-based creation is unavailable but manual association to an existing place works. Inspect the photograph preview and cached metadata.
5. Close/reopen the same workspace and confirm definitions and decisions persist. Review source/folder/status/category/alias and explicit descendant-place filters. Record any additional manual results separately; **Phase 5C is owner-accepted with the verification limits recorded below**. **Phase 5D remains NO-GO until separately authorised.**

### Phase 5C manual acceptance corrections — 18 December 2026

Owner-reported Inventory inspection failure was reproduced against a backup of the prepared synthetic catalogue. It is an application thread-access defect, not incomplete fixture evidence, failed persistence or metadata deserialisation: the geographic-enrichment background lambda accessed `MainWindow.Model`, whose `DataContext` belongs to the UI thread. Capture catalogue/geocoder services on the UI thread before scheduling the read. All catalogue readers succeeded independently; Inventory inspection now opens for all three fixtures. Failures report the failing stage and exception category, with JSON field or SQLite code when applicable and recovery guidance; raw exception messages/personal payloads are not added to diagnostics.

`fictional-0.jpg` and `fictional-1.jpg` intentionally have cached WGS84 observations **(0, 0)**. Their prefills were correct, not substituted defaults. GPS-based creation continues to re-read current eligible observations; the editor additionally rejects missing/ineligible/non-finite supplied coordinates. Manual creation leaves coordinates blank. Latitude, longitude and radius now have persistent visible labels and units. Desktop verification on a separate catalogue copy changed only `fictional-1.jpg`'s cached synthetic observation to (-33.8731, 151.2062), verified exact prefill and persisted the same nonzero centre with a 100 m radius. The owner's original fixture coordinates were preserved.

`fictional-2.jpg` intentionally has no GPS evidence, but the fixture factory incorrectly retained `Projection.HasGps=true` and inserted `metadata_current.gps=1`. Correct the factory/helper summaries and the owner's existing synthetic record. Before that narrowly scoped repair, SQLite backup captured the current catalogue under `.artifacts/phase5c/manual-acceptance-backup/`; every saved-place table and association/decision row was compared unchanged within the repair transaction. No fixture regeneration, workspace-pointer replacement, place removal or decision reset occurred. Inventory now distinguishes **GPS metadata recorded** from **eligible current WGS84** spatial evidence; recorded coordinates with unknown/unsupported datum can remain spatially unavailable. Missing evidence displays **No GPS observations**.

Verification: Release desktop build in an isolated output directory passed with zero warnings/errors; the owner's existing desktop was left running. Seven focused catalogue/saved-place regressions passed, with the three affected GPS/matching tests repeated after the fixture-helper correction. Native desktop smoke on the catalogue copy opened all three Inventory inspectors, checked genuine zero/nonzero GPS prefills, persisted the nonzero definition, verified no-GPS creation disabled, manual coordinate fields blank, persistent labels visible with populated inputs, and clean shutdown. No historical benchmark, model qualification or Phase 5D work was performed. These are development checks, separate from the subsequent owner acceptance recorded below.

Resume against the **same owner test workspace**, preserving saved places and decisions. Close the previous PhotoArchive instance when ready, then run from the repository root:

```powershell
$placeWorkspace = (Get-Content -LiteralPath '.artifacts/inventory-tests/phase5c-desktop-workspace.txt' -Raw).Trim()
& .\.artifacts\phase5c\corrections-bin\PhotoArchive.Desktop.exe --workspace $placeWorkspace
```

In Inventory, select `fictional-0.jpg` → Inspect metadata; review its actual zero-coordinate observation. Return to Overview → Saved places and create from selected photograph GPS: latitude/longitude are intentionally zero, with visible labels. Inspect `fictional-2.jpg`: Inventory reports no GPS observations and GPS-based creation is disabled, while manual association remains available. Existing matching suggestions for this no-GPS photograph correctly report spatial evidence unavailable. Continue the existing save/edit/association/restart checks using cached observations; do not regenerate the fixture or extract original-file metadata to recreate its intentionally cached GPS. The separate nonzero regression copy is not the owner's acceptance workspace.


### Phase 5C owner acceptance and final closure - 18 December 2026

The owner accepts Phase 5C as complete within its approved circular-place scope, including the completed inspector/GPS/label corrections. Reported manual passes cover saved-place creation and editing; scoped matching and existing-result reuse; associated photograph browsing; manual confirmation and rejection; metadata inspector opening following correction; intentional synthetic zero-coordinate evidence; creation from photograph GPS; manual association without GPS; and disabled GPS-based creation for the photograph without GPS.

**Archive/restore, forced recalculation and restart persistence were not independently confirmed during owner manual testing.** The owner accepts closure with these manual limitations. Existing automated coverage of those workflows and earlier Phase 5C qualification remains separate evidence; no manual pass is inferred from it. Closure reused the successful Release build, seven focused regression tests, desktop verification and earlier qualification without rerunning them. Review of the outstanding diff and Git whitespace checks found no unintended changes; no further implementation change required new tests.

The owner's existing synthetic catalogue, saved places and manual decisions remain preserved. Closure did not regenerate the fixture or access photographs. The previous repair backup and corrected Release launch instructions above remain applicable. Polygon definitions/editor, the established spherical-distance/GPS/date uncertainty limits, private catalogue backup/recovery requirements and the consumer usability work remain outstanding scope limitations.

Owner usability findings are carried into Phase 12: excessive simultaneous controls; confusing navigation/workflow; insufficient visual hierarchy; technical terminology exposed to ordinary users; excessive scrolling; fragmented geographic metadata presentation; and poor discoverability of photograph-specific actions. Retain the planned consumer interface redesign, guided onboarding and beginner usability testing. No redesign was implemented for closure.

**Phase 5D readiness:** Phase 5C's prerequisite is complete. Contextual location inference requires separate owner authorisation and has not begun.

## Phase 5D.1 temporal location inference

Owner-authorised implementation on 18 December 2026; implemented, **owner manual acceptance pending**. Phase 5D.2 has not begun. The optional Process folder operation consumes cached evidence only, uses the explicitly selected source/folder and defaults to no subfolders. Startup and browsing never enqueue inference. Existing pause/resume/cancel, expired-lease recovery, reuse and force apply; force preserves independent human decisions and historical runs. The accepted Phase 5C catalogue, places and decisions were not modified.

Defaults: references within 600 seconds either side, maximum pairwise separation including both GPS accuracy envelopes 250 m, reference accuracy at most 50 m (existing missing-accuracy policy uses 25 m), maximum 32 references. Desktop exposes window minutes and agreement metres; the validated application policy also controls accuracy/cap. More than the cap yields insufficient evidence, rather than silently selecting agreeing references. Single reference is Limited; agreeing multiple references are Supported; agreeing references before and after the target are Corroborated. These are evidence categories, not probabilities or proof that the target was stationary.

Capture time must have second/fraction precision and explicit offset, with one unconflicted capture assertion. Target and references must share a projected camera model and one usable embedded observed camera serial. Unknown camera identity, absent offsets, date-only values, conflicting dates and unrelated camera clocks are insufficient; filesystem dates are never substituted. Recorded clocks can still be wrong. This conservative pilot excludes many otherwise plausible photographs, including cameras without serial metadata. Reliable current observed WGS84 references exclude conflicting/flagged GPS, including zero-coordinate review flags. Existing valid/invalid/conflicting/stale GPS is not replaced; only current missing-GPS targets are eligible.

Suggestions identify a compatible saved place confirmed for all supporting photographs (including validity dates), a shared current geographic label where available, or an explicitly qualified observed reference group. They do not assign target coordinates, interpolate movement or assert containing locality. References retain their own observed coordinates, occurrence/revision, metadata and capture provenance. All inference and decisions remain private. Confirm/reject is explicit per photograph and evidence key; it neither changes observed GPS nor creates saved-place associations or recursive references.

Schema 13 adds bounded materialised capture indexes, separate derived history/current pointers and separate decisions. Source-generation, revision/binding, evidence, algorithm, active policy and optional geographic-pack checks protect freshness. Invalidation is deliberately conservative at source level: an unrelated change in that source can mark a scoped suggestion stale; rerunning the selected scope reuses unchanged evidence. Replacing policy also marks prior policy results stale. Previous decisions remain visible and require review after changed evidence. Inventory is a summary; the inspector and decision write perform full freshness checks. No external libraries, datasets or models were acquired.

### Verification

Release infrastructure and isolated desktop builds passed; desktop reported zero warnings/errors. Six new temporal tests passed: deterministic strength/conflicts, timestamps/camera identity, GPS exclusions, scope isolation, no recursion, reuse/force/staleness, preservation of manual decisions, persistence, migration, cancellation/pause and expired-lease fencing. Eight affected existing tests and three architecture tests passed; two configuration-gated real-inference cases were skipped. Existing unchanged geographic/model qualification was reused. Native desktop smoke on a separate SQLite backup passed optional scoped enqueueing, default recursion off, corroborated suggestion/reasoning/provenance, supporting photograph inspection, explicit confirmation and rejection, persisted rejection and clean shutdown. All six synthetic original SHA-256 values were unchanged; the owner acceptance catalogue remains unprocessed.

A 400-occurrence synthetic cached workload processed in 12.428 seconds (about 32 occurrences/s; seeding excluded). SQLite EXPLAIN reported `SEARCH temporal_inputs USING INDEX temporal_capture_lookup (source_id=? AND generation=? AND clock=? AND captured>? AND captured<?)`. Reference count is capped at 32; comparisons are bounded per target, not archive-wide quadratic matching. This small local measurement is not a large-archive throughput claim. Evidence: `.artifacts/phase5d1/phase5d1-focused.trx` and `.artifacts/inventory-tests/phase5d1-performance.json` (ignored development artifacts).

### Synthetic owner manual acceptance

A separate repository-local synthetic catalogue is prepared; do not regenerate it or extract original-file metadata (its observations are intentionally cached). No personal photographs are involved. From repository root:

```powershell
$temporalWorkspace = (Get-Content -LiteralPath '.artifacts/inventory-tests/phase5d1-desktop-workspace.txt' -Raw).Trim()
& .\.artifacts\phase5d1\desktop-bin\PhotoArchive.Desktop.exe --workspace $temporalWorkspace
```

1. Overview -> Process folder -> Clear selection. Select source **Fictional temporal photographs** and only **Suggest locations from nearby capture times (cached evidence)**. Leave Include subfolders off and defaults unchanged; start processing.
2. Inventory -> `target-no-gps.jpg` -> Inspect metadata. Expect Suggested / Corroborated and Fictional reference park, with before/after supporting photographs, reasons and temporal provenance. Select a reference to preview it or use Inspect supporting photograph to inspect its observed GPS. Target GPS remains missing.
3. Confirm the suggestion using the explicit one-photograph review prompt. Close/reopen inspector to verify the private decision, then test rejection and restart persistence. These owner outcomes remain unreported until performed.
4. `target-no-offset.jpg` and `target-other-camera.jpg` must be insufficient. The two reference photographs retain observed GPS and are ineligible inference targets.
5. Optionally process with subfolders enabled: the distant nested observed reference makes the target conflicting. Prior decisions remain stored but require review for changed evidence. Restore nonrecursive scope and process again (force is available) to recover the original agreeing suggestion. Repeat unchanged scope to inspect reuse; use shared job controls for pause/cancel.

No ExifTool, model or geographic pack is required for this fixture. The existing Phase 5C workspace pointer is unchanged. Broader timestamp compatibility, cross-camera inference, movement/event context, visual/OCR/semantic inference and the Phase 12 redesign remain outside this milestone.

## Phase 5D.2 visual and contextual location inference

Owner authorised progression from Phase 5D.1 (`79ac482`) on 18 December 2026 based on its existing automated evidence. **Phase 5D.1 manual acceptance was not performed.** Phase 5D.2 is implemented with owner acceptance pending; Phase 5D.3 is not authorised or started. Historical benchmarks/model qualification were not repeated; only regressions affected by the extended algorithm/schema were exercised.

The existing optional Process folder operation is now **Suggest locations (cached temporal, visual and context evidence)**. It retains the temporal thresholds, explicit folder scope, default recursion off, existing queue/recovery and per-photograph review. It reads current cached visual fingerprints, up to two latest cached embedding spaces, validated nonsuspicious description output and successful OCR. It never generates missing cache entries, contacts a provider or acquires data. Current missing-GPS targets can qualify without offsets or camera identity; incompatible clocks have null time differences, never invented zero differences. Observed/invalid/conflicting GPS is not replaced.

Candidate retrieval combines the existing temporal index with a job-specific SQLite key index: exact visual protocol/digest, five dHash bands, and four fixed eight-bit random-projection bands per compatible embedding space. Each lookup stops at 33 unique candidates for a 32-reference cap; dense raw buckets produce insufficient evidence rather than a truncated assertion. Only selected-scope observed-GPS references enter the job index. Semantic buckets are approximate and may miss relevant images; missing/incompatible caches reduce coverage. No archive-wide vector scan or per-target archive comparison is used. Existing GPS accuracy and geographic agreement guards remain.

Correspondence uses identical canonical pixels, or compatible normalised cosine at least **0.98** with dHash distance at most **4**, or that cosine with a qualified reference place-name mention. Generic perceptual/semantic resemblance alone is insufficient unless reliable temporal evidence also supports it. Target OCR/description names must match a current geographically compatible confirmed reference place or qualified reference locality; this is literal normalised multiword matching (at least eight characters), not geographic entity resolution or a landmark recognition service. Single-word names are not used as text anchors. Text is capped at 8,192 characters per channel. Untrusted descriptions/OCR never provide reference coordinates.

Perceptual and semantic signals count as one correlated visual family; OCR and descriptions count as one untrusted text family. An exact-pixel-only or single-reference suggestion remains Limited. Distinct observed reference images plus matching place text can be Supported. Reliable before/after temporal evidence can remain Corroborated; visual scores do not independently upgrade it. Duplicate canonical pixels do not establish independent reference corroboration. Disagreeing qualified observed reference locations, or disjoint OCR/description mentions of known candidate place names, produce a conflict. Historical saved-place validity requires a compatible target civil date. No target coordinates, movement interpolation, recursive propagation or automatic confirmation is introduced.

Schema **13 to 14** adds only the scoped candidate-key table and cache invalidation triggers. New cache/description/OCR/embedding or saved-place evidence invalidates current results; algorithm `contextual-observed-location-v2`, policy, source generation and full private input snapshots fence decisions and reuse. Prior derived history and independent human decisions remain; incompatible prior decisions are shown as requiring review. Schema-13 queued scopes retain their configuration and resume under the new algorithm. Invalidation remains deliberately coarse at source level (embedding-input changes conservatively invalidate all sources); unchanged evidence can be reused after rerunning a scope. Inspector provenance includes supporting revisions, cache identities, exact/perceptual/semantic measurements, untrusted text, place-name mentions and conflicts. Supporting photograph inspection/preview and explicit confirm/reject reuse the existing panel, now scroll-bounded.

Verification: Release infrastructure and isolated desktop builds passed with zero warnings/errors. Six focused contextual tests passed, including the opt-in fixture and a bounded performance scenario; an additional schema-13 migration test and ten affected temporal/catalogue/workflow regressions passed. Three architecture checks passed. The 240-occurrence cached contextual workload took **9.151 seconds** (about 26 occurrences/s, seeding excluded); EXPLAIN used `SEARCH contextual_keys USING PRIMARY KEY (job_id=? AND token=?)`, with a 32-reference cap. A deliberately dense bucket yielded insufficient evidence. Native desktop smoke on a separate SQLite backup passed optional scoped processing, default recursion off, Supported visual/context evidence with incomparable clocks, provenance, supporting metadata inspection, explicit confirmation/rejection, persisted rejection and clean shutdown. All seven synthetic original hashes were unchanged; the manual catalogue remains unprocessed. This synthetic measurement is not a large-archive throughput or retrieval-recall claim. Evidence: `.artifacts/phase5d2/phase5d2-focused.trx`, `phase5d2-regression.trx`, `phase5d2-architecture.trx` and `.artifacts/inventory-tests/phase5d2-performance.json` (ignored local artifacts).

### Synthetic contextual manual acceptance

A separate repository-local catalogue is prepared with fictional cached evidence and seven synthetic JPEGs. The accepted Phase 5C workspace and Phase 5D.1 acceptance workspace are unchanged. Do not re-extract metadata or generate AI/OCR/embedding evidence: these intentionally cached observations are the fixture.

```powershell
$contextWorkspace = (Get-Content -LiteralPath '.artifacts/inventory-tests/phase5d2-desktop-workspace.txt' -Raw).Trim()
& .\.artifacts\phase5d2\desktop-bin\PhotoArchive.Desktop.exe --workspace $contextWorkspace
```

1. Overview -> Process folder -> Clear selection. Choose **Fictional contextual photographs**, select only **Suggest locations (cached temporal, visual and context evidence)**, leave subfolders off and start.
2. Inventory -> filter filename `target-no-clock.jpg` -> Apply filters -> Inspect metadata. Expect **Suggested / Supported**, Fictional Lumen Pier, incomparable capture clocks and visual/text correspondence from two observed references. Inspect supporting photographs and expand Location inference provenance to review untrusted text, cache identities and scores.
3. Confirm or reject using the explicit one-photograph prompt, then close/reopen inspector and restart to check persistence. Repeat the same processing scope to inspect reuse. Owner outcomes remain unreported until performed.
4. Filter `generic-scene.jpg` and `target-no-embedding.jpg`: expect insufficient evidence. Reference photographs retain observed GPS and are ineligible targets. `target-exact-copy.jpg` combines an exact correspondence with a second reference and cached place text; it is a Supported suggestion, not verified geography.
5. Enable subfolders and process again: the distant observed nested reference produces conflicting evidence and previous decisions require review. Restore nonrecursive scope and reprocess to return to agreeing suggestions.

Limits: generic scenes, edited/repeated images, incorrect GPS/clocks, misleading/negated OCR or hallucinated descriptions can still mislead; textual matching is not semantic verification. Suggestions require human review. No additional models, datasets or dependencies, personal photographs, original/sidecar writes, portable publication or Phase 5D.3 work were involved.

## Phase 5D.3-5D.4 contextual inference completion

The owner authorised combined implementation/qualification and progression from `d89da8d` on **19 December 2026**, based on existing automated evidence. **Manual acceptance of both Phases 5D.1 and 5D.2 remains deferred.** The combined milestone is implemented and qualified, with owner acceptance pending. Phase 5E is ready for separate authorisation; it has not begun.

The existing location operation now retains stable saved-place identities, definition revisions/circles, confirmed supporting photograph IDs, target-date validity and an explicit saved-place resolution. One place confirmed on all supporting references can be Agreed. Multiple shared places or differing overlapping memberships remain Ambiguous, with every plausible option visible and no chosen membership. Disjoint confirmed places produce Conflicting evidence even when their nearby GPS points fall within the broader geographic agreement threshold. Parent relationships remain organisational: no parent membership is inferred. Archived, changed or no-longer-compatible place evidence is excluded by existing freshness/association checks. A bounded place-evidence overflow yields insufficient evidence instead of silently dropping competing memberships.

Target historical validity now reuses the existing saved-place evaluator, including partial dates, date conflicts and the unzoned-clock boundary envelope. Unknown validity produces an explicitly qualified Limited reference-group suggestion; contradictory/out-of-range validity produces a historical conflict unless a qualified compatible alternative exists. Excluded historical alternatives remain in provenance. Suggestions continue to carry observed supporting coordinates only; no target coordinates, original observations, saved-place associations or independent human decisions are written by inference.

Qualification exposed an overly strong case: generic perceptual/semantic similarity plus misleading OCR/description names could previously become Supported. The consolidated policy caps visual/text-only suggestions at **Limited**, regardless of repeated correlated signals. Reliable temporal corroboration retains its existing categories; known duplicate pixels and ambiguous/unknown place membership cap strength at Limited. OCR/AI remain untrusted, and a convincing false name can still cause a Limited false positive requiring human review.

Algorithm **contextual-observed-location-v3**, catalogue **14 to 15**. Migration invalidates derived snapshots and upgrades queued policy identities without altering approved scopes or human decisions. Previous decisions remain stored and require review after changed evidence. No candidate retrieval, thresholds, dependencies or job infrastructure changed. The previous 240-occurrence/9.151-second indexed contextual measurement and temporal performance evidence are reused; no historical benchmark, model qualification or additional workload was necessary.

### Integrated labelled qualification

Twenty-five developer-labelled deterministic policy scenarios reused cached synthetic evidence. They exercise combined temporal/contextual agreement, named/overlapping/disjoint/historical places, missing and contradictory dates, generic lookalikes at different locations, OCR/description ambiguity, missing clocks/cache, duplicates, stale references, original GPS precedence and nonrecursive evidence.

| Observed outcome | Count |
| --- | ---: |
| Correct suggestions consistent with labels | 11 |
| Incorrect suggestions | 1, Limited only |
| Explicit conflicting outcomes | 6 |
| Insufficient evidence | 6 |
| Existing valid GPS left ineligible | 1 |

Coverage was **12/24 eligible targets (50%)**; observed correctness among issued suggestions was **11/12 (91.7%)**. Correct outputs include seven agreed named places, two retained ambiguous sets and two reference groups with unknown historical membership. Among issued agreed names alone, seven of eight matched the label. The deliberately misleading text case retained a wrong Limited name; **zero incorrect suggestions exceeded Limited**. These small adversarial policy fixtures do not measure real-provider accuracy, retrieval recall or real-world geographic correctness. Detailed labels/outcomes: `.artifacts/inventory-tests/phase5d34-qualification.json` (ignored local evidence).

Verification: Release infrastructure and isolated desktop builds passed with zero warnings/errors; 19 focused inventory tests and three architecture checks passed. These include the 25-case matrix, scope/reuse/force, archival and definition changes, parent non-membership, date uncertainty, preservation of independent decisions, restart/lease handling and schema-13/14 upgrades with queued scopes. Existing unchanged Phase 5D.1/5D.2 verification was reused. Native desktop smoke on a separate catalogue backup passed default recursion off, two visible ambiguous places at Limited strength, date/provenance inspection, supporting metadata inspection, explicit confirmation/rejection, persisted rejection and clean shutdown. All seven original synthetic image hashes were unchanged; the isolated manual catalogue remains unprocessed. Current reports: `.artifacts/phase5d34/phase5d34-focused.trx`, `phase5d34-affected.trx`, `phase5d34-architecture.trx`.

### Optional completion manual acceptance

An isolated catalogue copy reuses the seven existing synthetic JPEGs and adds an overlapping Fictional Lantern Park. Earlier synthetic catalogues and their decisions remain untouched; do not regenerate photographs or extract their intentionally cached metadata. From repository root:

```powershell
$completionWorkspace = (Get-Content -LiteralPath '.artifacts/inventory-tests/phase5d34-desktop-workspace.txt' -Raw).Trim()
& .\.artifacts\phase5d34\desktop-bin\PhotoArchive.Desktop.exe --workspace $completionWorkspace
```

1. Overview -> Process folder -> Clear selection. Choose **Fictional contextual photographs**, enable only **Suggest locations (cached temporal, visual and context evidence)**, leave subfolders off and process.
2. Inventory -> filename filter `target-no-clock.jpg` -> Apply filters -> Inspect metadata. Expect Suggested / Limited, **Ambiguous**, and both Fictional Lumen Pier and Fictional Lantern Park, with no selected place. Inspect supporting photographs and Location inference provenance, including definition revisions and date validity.
3. Confirm/reject explicitly, reopen and optionally restart. The decision reviews this candidate set; it does not select a place, create an association or assign GPS. In Saved places, archive Lantern Park and reprocess: the remaining common place can be Agreed, while the earlier decision remains stored for review.
4. Optionally include subfolders and process to expose the distant observed reference conflict. Restore nonrecursive scope to return to the original candidate set. `generic-scene.jpg` and `target-no-embedding.jpg` remain insufficient; observed reference GPS remains unchanged.

Retained limits include approximate semantic retrieval, literal multiword text matching, incorrect clocks/GPS, untrusted model text, spherical circles and source-wide conservative invalidation. Polygon support, maps and the Phase 12 redesign remain deferred. No models/datasets/dependencies were acquired, personal archive accessed, originals/sidecars modified or inferred location published. No Phase 5E implementation was performed.

## Phase 5E offline maps and geographic browsing

On **19 December 2026** the owner accepted Phase 5D at `243ff5a` with its documented limitations and authorised Phase 5E. Outstanding Phase 5D.1/5D.2/completion manual checks remain deferred; acceptance does not invent manual passes or qualify real-world inference accuracy. Existing successful Phase 5D evidence is retained. Phase 5E is implemented with owner manual acceptance pending; Phase 6 has not begun and needs separate authorisation.

Overview -> **Offline map** opens an Avalonia custom drawing surface with drag/keyboard panning, cursor-anchored wheel zoom, zoom buttons, selectable photograph/cluster groups, fit-to-results and world reset. Only current eligible observed WGS84 GPS creates photograph points. SQLite aggregates viewport matches into a bounded 24 by 12 grid (at most 288 displayed groups); selecting a cluster zooms and pages its photographs, including coincident points. The photograph list uses keyset pages of 50, multiple selection, safe asynchronous thumbnails and the existing metadata/provenance/review inspector. No UI control is created for each archive photograph.

Filters cover source, normalised relative folder with recursion **off by default**, recorded capture civil-date range, cached geographic names/aliases and a current confirmed saved place. Partial/missing dates without a recorded day do not satisfy a day-range filter; filesystem dates are never substituted. Geographic names come from observed textual metadata, compatible cached enrichment or confirmed named associations; missing evidence is not generated. Separate list modes expose current contextual suggestions, confirmed associations and conflicting/stale/insufficient evidence. **These lists use source/folder/date/name/place scope, not viewport containment, because no precise photograph position is asserted.** Panning in an unlocated mode updates boundaries without repeating the same photograph query. Derived candidate tables drive these lists; the browser never discovers files, enriches GPS or enqueues inference.

Active saved places have separate orange names and spherical circular outlines, with up to 256 visible boundaries and bounded searchable choices. A selected place can browse its confirmed associations. Click an empty map position, then Create; or select an existing place, optionally choose a new map centre and Edit. The existing editor validates centre/radius/dates and requires explicit Save. Map-selected coordinates initialise a private place definition, never a fabricated GPS observation. Existing archival/restore forms are reused; no matching or association confirmation occurs automatically. Overlapping places retain independent identities; polygons remain deferred.

### Rendering, dependencies and privacy

No new dependency, dataset, model or download was needed. The renderer reuses existing Avalonia drawing and NetTopologySuite/SQLite infrastructure. The configured worldwide pack supplies only Natural Earth **5.1.1** country-part outlines, simplified for display; the installed approved pack remains **69,218,304 bytes**. Natural Earth is public domain. The map displays attribution and a local expandable panel with the existing full installed-pack notices (including GeoNames CC BY 4.0 and regional attribution where active). The basic map has **no road/street detail or online tiles**. Detailed Australian geometry is not loaded for the basemap.

Rendering is plate-carree with wrapped longitude, date-line-aware queries/fitting and bounded latitude. Poles appear on the map edge; their longitude is not a physical separation. Projection distortion and spherical circle approximations preclude survey/distance claims. Clusters are aggregate positions, not additional observations. The basemap is illustrative, generalised de facto geography, not an assertion of authoritative borders. Missing map data yields a coordinate grid; unrelated startup and archive operations remain available. Initial installed-pack validation can take about **10.6 seconds** on this laptop; it runs in the background while observed GPS browsing works. One bounded outline cache is retained per active pack, and missing/stale map data never triggers acquisition.

Superseded viewport requests are debounced/cancelled, with one active viewport query. Boundary lookups use the saved-place R*Tree. Preview work permits two safe decodes at once; its byte cache is limited to 32 entries/8 MB, invalidated on page refresh, and realised image bitmaps are disposed on detach. All map rendering, names, coordinates, source paths, photographs and catalogue state remain local. No original/sidecar publication or inferred target coordinate was introduced. Catalogue schema remains 15 and inference thresholds/policy are unchanged.

### Targeted verification

Release infrastructure/desktop builds passed with zero warnings/errors. Focused map tests passed navigation/anchor zoom/fit, date-line/polar handling, cluster-to-page consistency, filters/pagination, stale/ineligible exclusion, observed versus unlocated evidence, independent places, missing map data, cancellation, and no automatic jobs/original or companion writes. Seven focused map cases, three affected geographic/place regressions and three architecture checks passed. Native desktop verification passed actual pan/zoom/reset/rapid view changes, cluster selection, observed and inferred photograph inspection, installed basemap rendering, explicit map-position creation, radius editing/persistence and clean shutdown. The owned synthetic map screenshot was visually inspected; thumbnails and country outlines rendered. Existing original synthetic photographs remain unchanged. Phase 5D/model/geographic qualification was not repeated.

A private backup of the retained **100,000-coordinate synthetic catalogue** measured the new map queries; no large fixture was regenerated. Single representative runs (milliseconds):

| Viewport | Observed photographs | Clusters | Cluster query | First 50-row page |
| --- | ---: | ---: | ---: | ---: |
| World | 100,000 | 288 | 336.7 | 257.5 |
| Australia | 3,244 | 288 | 78.2 | 81.9 |
| Date line | 1,431 | 284 | 27.9 | 26.9 |
| North polar | 189 | 118 | 7.8 | 8.3 |
| Small local | 5 | 5 | 2.8 | 3.5 |

The query harness retained **52,448 managed bytes** after collection, with **101,781,504 bytes** peak process working set; this is not an overall UI/native-memory soak measurement or a frame-rate guarantee. The installed basemap produces **4,272 rings/24,251 display points**, bounded by 8,192 parts, 32 MB source geometry and 100,000 display points. No whole detailed regional geometry is materialised. Evidence is under ignored `.artifacts/phase5e/` and `.artifacts/inventory-tests/phase5e-map-performance.json`, `phase5e-basemap-performance.json`.

### Optional isolated map manual acceptance

The new private catalogue copy reuses the seven existing synthetic photographs, cached GPS/inference and overlapping Lumen Pier/Lantern Park definitions. Earlier acceptance workspaces and their decisions are preserved. No extraction/model runtime is required; do not regenerate or re-extract the intentionally cached observations.

```powershell
$env:PHOTOARCHIVE_GEO_PACK = Join-Path $PWD '.artifacts/geography/world-pack'
$mapWorkspace = (Get-Content -LiteralPath '.artifacts/inventory-tests/phase5e-desktop-workspace.txt' -Raw).Trim()
& .\.artifacts\phase5e\desktop-bin\PhotoArchive.Desktop.exe --workspace $mapWorkspace
```

1. Overview -> Offline map. Drag/scroll, select the Sydney cluster, fit/reset and inspect its two observed reference photographs and thumbnails. Try source/folder/day filters (cached capture day is 2026-12-18); recursion remains off unless explicitly selected.
2. Choose Contextual suggestions -> Apply map filters. Inspect `target-no-clock.jpg`: it remains unlocated, with two plausible saved places and Limited inference. Switch to stale/conflicting/insufficient modes as applicable; no inferred point appears.
3. Choose either saved place independently and Browse selected place photographs. Click an empty map position and Create, explicitly save, then edit centre/radius and reopen to check persistence. Use Manage / archive saved places for existing archive/restore controls. These operations do not enqueue matching.
4. Optionally launch without `PHOTOARCHIVE_GEO_PACK` to verify the coordinate-grid fallback. Cached inspection remains available when a photograph source is unavailable; its thumbnail may be unavailable. Record any manual outcomes separately.

Retained limitations: coarse outline-only basemap, generalised borders, projection/polar distortion, bounded pages/boundaries, exact-name/recorded-date semantics and existing unqualified inference accuracy. Consumer redesign, road/tile provisioning, polygon places and Phase 6 are outside this milestone.

## Phase 6A local face-detection qualification

Phase 5E owner acceptance at `61d8ea0` and Phase 5 closure for progression remain recorded with the documented geographic limitations and outstanding manual checks deferred. No individual manual outcomes are invented. The Phase 6A foundation was committed at `c8a0cc1` on 19 December 2026 pending model approval. On **20 December 2026** the owner explicitly authorised acquisition of the exact proposed model for local development/qualification, excluding commercial redistribution and public bundling. **Phase 6A implementation and bounded qualification are complete. The owner subsequently accepted `2d045d5`, deferred outstanding manual acceptance and authorised Phase 6B below. No individual manual passes are invented.**

### Qualified detector and retained licensing restriction

Selected **OpenCV Zoo YuNet 2023mar FP32**, pinned Zoo revision **48b10fa505aeb51fbd127fc60a5c660040e823b7**, file **face_detection_yunet_2023mar.onnx**, **232,589 bytes** (227.14 KiB), SHA-256 **8f2383e4dd3cfbb4553ea8718107fc0423210dc964f9f4280604804ed2552fa4**. [Exact acquisition URL](https://media.githubusercontent.com/media/opencv/opencv_zoo/48b10fa505aeb51fbd127fc60a5c660040e823b7/models/face_detection_yunet/face_detection_yunet_2023mar.onnx). Acquired bytes match both size and digest; every adapter construction verifies those bytes before loading its native session. Fixed float BGR `[1,3,640,640]` input and all twelve stride-8/16/32 output tensors were verified against the actual graph. Lightweight CPU execution, five landmarks and measured quality justify retaining this detector. SCRFD supplied weights remain non-commercial research only ([official statement](https://github.com/deepinsight/insightface#license)); no RetinaFace checkpoint established a justified advantage with clearer rights. No alternative weights were acquired.

The pinned [README](https://github.com/opencv/opencv_zoo/blob/48b10fa505aeb51fbd127fc60a5c660040e823b7/models/face_detection_yunet/README.md) applies its [MIT licence](https://github.com/opencv/opencv_zoo/blob/48b10fa505aeb51fbd127fc60a5c660040e823b7/models/face_detection_yunet/LICENSE) to directory files, including weights. Its notice credits Shiqi Yu (2020); retain the copyright/permission notice for any subsequently authorised redistribution. **Training-data/commercial-use clarification remains unresolved in [upstream issue 320](https://github.com/opencv/opencv_zoo/issues/320), checked 20 December 2026. Commercial redistribution is not cleared or owner-authorised.** Weights and the retained upstream notice are under ignored `.artifacts/phase6a/models/`; neither Git nor the Release desktop output includes weights. There is no application downloader or automatic provisioning.

### Implemented scope and privacy

Application-owned face profiles/results, normalised boxes, optional five-point landmarks, detection scores, distinct complete/no-face/unsupported/failed/stale/pending outcomes and transforms stay independent of ONNX/UI/storage. The adapter uses existing qualified EXIF correction, sRGB/alpha decoding and resource limits, centred zero padding, exact input identity, output validation, maximum 256 faces and IoU overlap suppression at 0.3. Five-point order is right eye, left eye, nose, right mouth, left mouth. Scores are **not calibrated probabilities**. No faces detected does not prove nobody appears.

Optional Detect faces is off by default in Process folder. Existing source/folder scope, recursion off, leases, pause/resume/cancel/recovery, revision/binding/stamp fences, force and exact compatible input reuse are preserved. Schema 16 retains private revision-scoped history, stable detection rows, requested-profile invalidation and preprocessing/model/runtime provenance. Threshold is part of that profile, so old 0.8 evidence becomes incompatible when a new 0.7 workflow is requested; historical records remain. No detection runs on startup, discovery or inspection. Missing/invalid weights disable only face processing. No recognition embeddings, identities or sensitive attributes are generated.

Inventory supports counts and presence/status filters. The inspector has corrected full-photo previews, resize-aware boxes, selection, in-memory face previews and stale-result/provenance presentation. No crops are persisted, and originals/XMP remain unchanged. Facial evidence is sensitive private catalogue state; **local-only does not mean encrypted**. Diagnostics exclude face coordinates/crops/personal content. CPU inference uses four intra-op threads, one inter-op thread and a serial gate with ONNX telemetry disabled. Native decoding/runtime remain in process: comprehensive hang/crash isolation and timeout guarantees remain unqualified. No new dependencies were added.

### Photographic qualification

The opt-in `FaceQualificationTests` harness uses **22 images / 50 annotated face instances**, from seven public NASA photographs plus controlled derivatives. Sources: [s114e6730](https://images.nasa.gov/details/s114e6730), [iss011e11403](https://images.nasa.gov/details/iss011e11403), [KSC-04pd1239](https://images.nasa.gov/details/KSC-04pd1239), [jsc2025e068207_alt](https://images.nasa.gov/details/jsc2025e068207_alt), [S65-66703](https://images.nasa.gov/details/S65-66703), [iss036e006524](https://images.nasa.gov/details/iss036e006524), [art002e014198](https://images.nasa.gov/details/art002e014198). NASA credits, acquisition URLs and descriptions are retained in ignored `photos/*.source.json`; the portrait credits NASA/Josh Valcarcel. These factual local evaluation uses follow [NASA media guidance](https://www.nasa.gov/nasa-brand-center/images-and-media/); no endorsement, blanket commercial/personality-right release or consent claim is made. Photographs are not bundled or committed.

Composition: three crew groups (7/9/7 faces), one portrait, two heavily occluded faces, one dark side profile; 320/160-pixel-wide group variants (roughly 10–25-pixel faces), seven inverse-pixel EXIF 2–8 portrait variants, dim portrait, 20-degree rolled portrait, two no-face photographic equipment/helmet crops and two synthetic negative texture/face-like-object images. Resolutions range from 160x106 to 1535x1920. Boxes were manually annotated before inference; derived boxes follow the known transforms. Raw annotations, exact input hashes and private detections are retained locally. Greedy descending-score one-to-one matching uses **IoU >= 0.5**; unmatched predictions count as false positives, unmatched annotations as misses.

| Threshold | Correct | False positives | Misses | Precision | Recall | Mean matched IoU |
| --- | --- | --- | --- | --- | --- | --- |
| 0.6 | 47 | 6 | 3 | 88.7% | 94.0% | 0.665 |
| **0.7 (default)** | **47** | **1** | **3** | **97.9%** | **94.0%** | **0.665** |
| 0.8 | 41 | 1 | 9 | 97.6% | 82.0% | 0.676 |
| 0.9 | 39 | 1 | 11 | 97.5% | 78.0% | 0.677 |

0.7 rejects five extra false positives seen at 0.6 and recovers six tiny faces lost at 0.8. Overlap remains 0.3. Matched IoU minimum is 0.523. At 0.7 the monochrome occluded face and dark profile are missed; the rolled face is visually found but its tighter box fails the enclosing rotated annotation's IoU criterion, counting as both one false positive and one miss. None of the four negative images yields a detection. This small, correlated set (including repeated crew members and transformed copies) was used to choose the threshold, **not an independent holdout**. It does not establish population accuracy, demographic fairness, identity accuracy or reliable severe-profile/occlusion performance; coarse hand annotations and axis-aligned roll boxes limit localisation conclusions. The fixed full-frame 640 input may miss crowded/distant faces. No tiling or orientation-search redesign was added.

Actual-model tests verify seven crew detections, valid five-point outputs, normalised full-frame mapping and all EXIF 2–8 variants (each portrait box IoU >0.90 against the upright detection). Portrait landmarks were checked against five independent approximate anatomical points (maximum normalised Euclidean error 0.020, test bound 0.035). Whole-image overlays with boxes/landmarks were visually inspected; landmarks on occluded faces are not independently qualified alignment truth.

Performance: Release .NET 10 / existing ONNX Runtime CPU, Intel Core 5 210H (8 cores, 12 logical processors), serial inputs, no concurrent test cases. Session initialisation **177 ms**, first inference **65.4 ms**; 20 warm crew inferences mean **7.84 ms**, upper median **7.48 ms**, p95 **10.96 ms** (nearest-rank). Full 22-image decode/preprocess/inference pass **2.753 s / 7.99 images/s**, process CPU **11.422 CPU-seconds** (~4.15 core equivalents, 34.6% of 12 logical processors). Test-host working set **86.8 MiB before session / 312.3 MiB after pass**, observed peak **312.9 MiB**; these include harness, managed image/tensor buffers, GC and runtime, not model-only memory or a production memory ceiling. Checkpointed catalogue grew **500 to 592 KiB (+92 KiB)** for the 24 processed fixture records including two unsupported inputs, jobs/provenance/indices. File size is measured locally. These are bounded local measurements, not historical/model comparisons or extrapolated large-archive guarantees.

### Verification and optional owner acceptance

Release desktop build passed with zero warnings/errors. The real-model qualification case and seven focused face regressions passed, including exact-size/digest rejection, malformed/unsupported outcomes, pre-cancel/recovery, actual scoped catalogue processing and unchanged fixture originals/companion hashes. Native desktop checks passed enabled-but-unselected detection, selected actual-model forced processing, seven boxes, face selection, memory-only previews, resize alignment, EXIF-6 portrait inspection, face/status filters and clean exit. Earlier nine affected regressions and three architecture checks remain retained; no boundaries/dependencies changed and unrelated qualification was not repeated. Runs used already-local files with HTTP/HTTPS/ALL proxies directed at an unavailable local port. The face adapter has no network client/provider and ONNX telemetry is disabled; no network access is required. This is not a firewall-level egress audit.

Local evidence: `.artifacts/phase6a/qualification.json`, `annotations.json`, `qualification-overlays.jpg`, `phase6a-real-model.trx`, `phase6a-qualified-regressions.trx`, `qualified-desktop-smoke-result.txt`. The opt-in harness accepts `PHOTOARCHIVE_FACE_QUALIFICATION` pointing at this repository-local directory, requires the existing pinned weights and named source photographs, never downloads inputs and creates a new fixture workspace. Old synthetic-only evidence remains separate. Owner manual acceptance has not been invented.

Optional isolated owner check (repository root):

```powershell
$env:PHOTOARCHIVE_FACE_MODEL = Join-Path $PWD '.artifacts/phase6a/models/face_detection_yunet_2023mar.onnx'
$faceWorkspace = (Get-Content -LiteralPath '.artifacts/phase6a/qualified-workspace.txt' -Raw).Trim()
& .\.artifacts\phase6a\desktop-bin\PhotoArchive.Desktop.exe --workspace $faceWorkspace
```

1. In Process folder, confirm Detect faces is available and initially unselected. Clear selection, choose Public NASA face qualification as the processing source, select only Detect faces; leave Include subfolders off. Start processing; cached results should be reused. Force reprocessing explicitly runs the model again. Two deliberately unsupported files produce warnings.
2. In Inventory, filter `crew-cabin.jpg` and Inspect metadata -> Faces (local). Expect seven regions; select individual faces and resize the inspector to inspect alignment and temporary previews. `crew-nine.jpg` has nine, `crew-suits.jpg` seven. `portrait-exif-6.jpg` remains upright with one correctly placed region; EXIF 2–8 examples are also available.
3. Clear the filename and use No faces detected / Unsupported filters. Inspect `occluded-monochrome.jpg` and `dark-profile.jpg` as documented misses. Treat `portrait-roll20.jpg` as a localisation limitation, not identity evidence. Inspect detector/threshold/transform provenance. Browsing must not start processing or create crop files. Close/reopen to inspect cached persistence; record any owner outcomes separately.

Commercial distribution/public model bundling remains blocked on rights clarification and separate owner approval. Phase 6B was subsequently authorised below; later phases still require separate authorisation.

## Phase 6B facial embeddings and similarity

On **20 December 2026** the owner accepted Phase 6A at `2d045d5` with its recorded qualification/licensing limits and deferred outstanding manual acceptance. Existing successful detector evidence remains retained. The owner authorised Phase 6B and then explicitly approved the exact proposed SFace download for **local acquisition and qualification only**, retaining redistribution restrictions. **The owner accepted Phase 6B at `85bceb0` on 20 December 2026 with its documented limitations and deferred outstanding manual acceptance, and authorised Phase 6C implementation, targeted verification, commit and normal push. No deferred manual check is claimed as performed.**

### Model and rights

Selected **OpenCV Zoo SFace 2021dec FP32**, a MobileFaceNet instance trained using SFace loss, pinned revision **48b10fa505aeb51fbd127fc60a5c660040e823b7**. File **face_recognition_sface_2021dec.onnx**, **38,696,353 bytes (36.90 MiB)**; SHA-256 **0ba9fbfa01b5270c96627c4ef784da859931e02f04419c829e83484087c34e79**. [Exact approved acquisition URL](https://media.githubusercontent.com/media/opencv/opencv_zoo/48b10fa505aeb51fbd127fc60a5c660040e823b7/models/face_recognition_sface/face_recognition_sface_2021dec.onnx). Both downloaded size and digest match the Git LFS metadata; the adapter rechecks the bytes before each native session. Actual input `[1,3,112,112]` float and output `[1,128]` float contracts passed. Its compact CPU runtime, documented five-point alignment and measured discrimination justify this primary selection. No other embedding weights or dependencies were acquired. Standalone MobileFaceNet exports lacked a clearer checkpoint-specific rights/provenance advantage; official InsightFace ArcFace-compatible supplied weights retain their non-commercial research restriction. Quantised SFace was not needed to establish this foundation.

The pinned [SFace README](https://github.com/opencv/opencv_zoo/blob/48b10fa505aeb51fbd127fc60a5c660040e823b7/models/face_recognition_sface/README.md) explicitly applies [Apache-2.0](https://github.com/opencv/opencv_zoo/blob/48b10fa505aeb51fbd127fc60a5c660040e823b7/models/face_recognition_sface/LICENSE) to directory files. Framework licensing alone would not establish weight rights. Exact training-data/upstream authorisation questions remain open in [issue 313](https://github.com/opencv/opencv_zoo/issues/313) and [issue 318](https://github.com/opencv/opencv_zoo/issues/318), checked for this investigation. References to research datasets in papers do not establish this checkpoint's exact training provenance or clear their terms. Any subsequently authorised redistribution would need the licence and applicable notices/modification notices; **commercial/public weight bundling is not cleared or owner-authorised**. The independent YuNet restriction remains. Weights and their retained licence stay under ignored `.artifacts/phase6b/models/`; Git and desktop build output exclude them. No automatic downloader exists.

### Alignment, persistence and processing

The explicit OpenCV [reference implementation](https://github.com/opencv/opencv/blob/4.10.0/modules/objdetect/src/face_recognize.cpp) uses YuNet's same image-left-to-right five-point order (anatomical right eye, left eye, nose, right mouth, left mouth), template `(38.2946,51.6963), (73.5318,51.5014), (56.0252,71.7366), (41.5493,92.3655), (70.7299,92.2041)` and RGB float values **0–255**, without external mean/gain normalisation. This is verified rather than assuming a generic ArcFace normalisation. The local adapter fits a deterministic least-squares positive similarity transform, inverse-samples orientation-corrected source pixels with bilinear interpolation, composites alpha over grey 127 and uses black outside-image borders. Its exact interpolation/profile is versioned; bitwise equivalence with OpenCV's quantised interpolation is not claimed.

Alignment is memory-only, 112-square, with finite/in-bounds five-point geometry, coherent eye/nose/mouth ordering, box size >=16 pixels, inter-eye distance >=6 pixels, roll within 60 degrees, landmark/box agreement, template RMS <=8 pixels and source coverage >=80%. Unsuitable faces are recorded distinctly; no unaligned fallback occurs. The 128-dimensional model output is checked and L2 normalised; stored vectors must retain finite unit norms. General application profiles allow other dimensions and representations only through explicit compatibility contracts; facial and semantic stores/models never share evidence (only existing numeric encoding/math helpers are reused).

Schema **16 to 17** additively adds facial jobs, historical photo runs/current pointers and face-referenced vector records. Each references the stable detection row/run, occurrence/revision, exact aligned tensor hash, model/digest/runtime, alignment/preprocessing profile, quality, status and timestamp. Vectors are little-endian float32 **BLOBs**, not JSON arrays; metadata serialisation excludes vectors. Exact aligned input and complete profile equality permit reuse; force bypasses it. Photo revision/binding/presence, changed current detection run/profile and changed requested embedding profile invalidate eligibility while preserving history. Incompatible vectors are rejected, not silently renormalised or compared across profiles. No person/cluster tables, identities or pairwise-score matrix are created.

Generate facial embeddings is off by default within Process folder. Existing scoped jobs/leases, recursion off, cancellation, pause/resume, restart/expired-lease recovery and file/source/catalogue fences are retained. If detection and embeddings are both explicitly selected, the existing stage dependency executes detection first. Embedding-only processing requires current compatible cached detections and **does not initiate detection**. No detected faces, unsuitable faces, missing/incompatible detections, unsupported decoding, failures and stale/unprocessed evidence remain separate. Missing embedding weights disable only generation; cached similarity remains usable without weights. No processing occurs on startup, discovery, browsing or inspection.

The application similarity service supports direct compatible comparisons and cancellable streaming exact retrieval, optional score filtering, limits 1–100, self-exclusion and stable face-row ordering for ties. A bounded top-K queue retains results instead of loading the catalogue. The inspector requests ten ranked candidates asynchronously, loads bounded temporary face previews, navigates to the original photograph's inspector and shows private provenance without raw vectors. Inventory adds embedding availability/status filters. Results are **similar-face candidates requiring review**, never identity confirmation or calibrated probabilities. No clustering, transitive merging or naming occurs.

### Photographic matching qualification

Reused the three distinct Phase 6A NASA crew photographs and cached qualified YuNet detections, without repeating detector qualification. **9 distinct individuals, 3 photographs, 23 face instances**; authoritative NASA row/position captions supply the identity relationships, independently of the detection box annotations. Source/credit/media-use references remain in the Phase 6A record. Test-only opaque labels are not written as application identities. Different images provide changes in expression, pose, clothing and cabin/studio lighting; transformed copies are excluded from genuine/impostor matching accuracy.

Calibration uses cabin + suit photographs: **7 genuine pairs / 84 impostor pairs**. Held-out-image evaluation uses the nine-person photograph against that 14-face gallery: **14 genuine / 112 impostor comparisons**, including two people with no gallery mate. The seven recurring people are shared across calibration/evaluation: this is an image holdout, **not a subject holdout**; cabin photographs also share mission/date/context. The samples/pairs are correlated and do not represent independent subjects or a diverse appearance/age/time/pose population. No curated hard-lookalike cohort or large appearance-change study is claimed.

| Comparison | Genuine cosine min / mean / max | Impostor cosine min / mean / max |
| --- | --- | --- |
| Calibration | 0.650 / 0.736 / 0.813 | -0.160 / 0.139 / 0.412 |
| Held-out image | 0.531 / 0.759 / 0.935 | -0.137 / 0.142 / 0.421 |

Provisional review cutoff **0.45**, selected *before* held-out scoring as calibration maximum impostor +0.03, rounded upward to two decimals. Calibration observed 0/84 false matches and 0/7 false non-matches; held-out observed **0/112 false matches, 0/14 false non-matches**, with 14 true positives (sample pair precision/recall both 100%). These small zero-error counts do **not** estimate population error rates. Desktop retrieval remains unfiltered ranking by default; callers can explicitly request the provisional cutoff. No reliable identity acceptance threshold, population recognition accuracy, demographic fairness or authentication suitability is established.

Held-out threshold trade-offs: 0.30 gives 4 false matches/0 misses; 0.40 gives 1/0; 0.45 and 0.50 give 0/0; 0.60 gives 0/2; 0.70 gives 0/4; 0.80 gives 0/9 (112 negative and 14 genuine comparisons at each cutoff). Top-1 and top-5 both find a correct gallery identity for **7/7 queries with known mates**; the two unknown people are not counted as retrieval successes. All 23 primary faces aligned/embedded successfully, with no runtime/output failures.

The wider cached 24-image fixture workspace yields **41 successful vector records, 7 unsuitable tiny faces, 6 no-face photograph outcomes and 2 missing-compatible-detection photograph outcomes** (the deliberately malformed/unsupported files). The 7 unsuitable faces are not inference failures; no fallback crop was used. An occluded face's produced vector is not independently identity-qualified. Lost faces in the detector's dark/occluded cases remain the Phase 6A limitation; embeddings cannot recover them. Photographic EXIF examples remain available, and separate lossless EXIF 2–8 tests produce identical aligned tensors.

### Performance, verification and retained limits

Release .NET 10 / existing ONNX Runtime CPU, Intel Core 5 210H (8 cores / 12 logical processors), four intra-op threads, one inter-op thread, serial model execution. Initialisation **266 ms**, cold inference **33.8 ms**; 20 warm inferences mean **10.14 ms**, p95 **12.63 ms**. Across the 23 primary faces, alignment/preprocessing averages **3.58 ms** and alignment+inference **14.18 ms/face**, excluding shared photograph decoding. The 24-image scoped workflow took **1.417 s**, including three compatible whole-photo input reuses; process CPU **3.93 core equivalents** (~32.7% of 12 logical processors). Working set before session **78.1 MiB**, after workflow **201.4 MiB**, observed peak **220.8 MiB**. These include harness/runtime/image/tensor/GC allocations, not model-only memory or a production ceiling. The pinned upstream export emits initializer-as-input optimisation warnings; weights are left unchanged.

Full read/decode/alignment/inference timings for the crew photographs: **7 faces / 142.1 ms**, **9 faces / 111.4 ms**, **7 faces / 81.9 ms**. These exclude catalogue persistence; the first group includes the fresh session's first inference.

The photographic embedding workflow added **72 KiB** of checkpointed catalogue storage, including 41 vectors (**20,992 raw bytes**), quality/provenance/history/indices. Exact-retrieval synthetic scale measurements (128-dimensional normalised vectors; **not photographic accuracy**):

| Eligible vectors | First / repeat top-20 retrieval | Raw vectors | Whole synthetic catalogue |
| --- | --- | --- | --- |
| 10,000 | 300 / 97 ms | 5,120,000 bytes | 29,249,536 bytes |
| 100,000 | 1,997 / 2,116 ms | 51,200,000 bytes | 293,683,200 bytes |

Both scans reproduce an independent top-20 reference, exclude self and retain bounded results; no thumbnails are decoded. Process working set changes were approximately +2.4/+2.7 MiB at the two scales (observed test-host peak 97.4 MiB); allocation/GC and OS cache affect measurements. Catalogue totals include synthetic occurrence/detection/provenance/index overhead and should not be extrapolated as a universal per-face cost. A ~2-second asynchronous 100k scan is a retained limit; approximate indexing or another database is not justified for this foundation. Larger scales were not measured.

Release desktop build passed with zero warnings/errors. A 24-case directly affected regression run passed; the final seven-case facial run passed after targeted profile/output/progress refinements. Three architecture checks, actual-model matching case, per-photo performance case and 10k/100k synthetic scale case passed. Coverage includes deterministic alignment/orientation, finite/unit/dimension validation, incompatible-profile rejection, ties/bounds/cancellation, mixed unsuitable/failed outcomes, additive migration preserving detections, scope/dependencies, exact reuse/force, photo/detection/profile invalidation, pause/cancel/recovered lease fencing and private persistence. Existing unrelated model/geographic/OCR qualification was not repeated.

Native desktop checks passed actual embedding-only forced processing without adding/replacing detection evidence, availability/opt-in, status filters, ranked temporary previews, candidate-photo navigation, close-during-preview cancellation and clean exit. A separate missing-weights check passed independent detector availability and disabled embedding selection/Select-all isolation. Original photographs/companions retain their hashes. All inputs were already local, external proxies were unavailable during inference checks, the adapter has no external client and ONNX telemetry is disabled; this is not a firewall-level egress audit. No personal archives were accessed, no crops/vectors were uploaded or published into images/XMP, and no aligned crops were saved.

Evidence is local/ignored under `.artifacts/phase6b/`: `qualification.json`, `photograph-performance.json`, `scale.json`, TRX files and native smoke logs. Native sessions/decoders remain in process: crash/hang isolation and comprehensive timeouts remain unqualified. Face embeddings are **sensitive biometric data, not anonymous**. Local storage is not encryption or protection against unauthorised local access. Future deletion must address historical vectors/current pointers/exact-input reuse and backup retention; consistent private database/WAL backup/recovery and access controls are required. No secure-erasure claim or deletion workflow was added.

### Optional isolated owner acceptance

From repository root (qualified weights stay local):

```powershell
$env:PHOTOARCHIVE_FACE_MODEL = Join-Path $PWD '.artifacts/phase6a/models/face_detection_yunet_2023mar.onnx'
$env:PHOTOARCHIVE_FACIAL_MODEL = Join-Path $PWD '.artifacts/phase6b/models/face_recognition_sface_2021dec.onnx'
$facialWorkspace = (Get-Content -LiteralPath '.artifacts/phase6b/qualified-workspace.txt' -Raw).Trim()
& .\.artifacts\phase6b\desktop-bin\PhotoArchive.Desktop.exe --workspace $facialWorkspace
```

1. Process folder -> Clear selection -> choose Public NASA face qualification -> select only Generate facial embeddings. Leave subfolders off. Start; compatible results reuse existing detections. Force regenerates embeddings only. Selecting both detection and embeddings explicitly runs them in that order. Expected warnings cover tiny unsuitable faces and two files without usable detections.
2. Inventory -> filter embedding status Available and `crew-cabin.jpg` -> Inspect metadata -> Faces (local). Select a face, Find similar faces, review ranked candidate previews/scores, select a result and Inspect candidate photograph. Scroll the existing side panel if needed. No score confirms identity; raw vectors are not displayed. Close/reopen to inspect persisted provenance.
3. Clear the filename and filter Unsuitable faces (`tiny-group.jpg`), No detected faces (equipment examples), or Missing compatible detections (`malformed.jpg`, `unsupported.jpg`). Unsuitable faces have no Find similar action. Browsing must not enqueue processing or create crop files.
4. Optionally restart with `PHOTOARCHIVE_FACIAL_MODEL` empty: generation is disabled independently, cached similarity remains available and no weights download occurs. Record owner manual outcomes separately.

Commercial redistribution/public bundling of both models remains restricted. Phase 6C was subsequently authorised below; Phase 6D and later work require separate authorisation.


## Phase 6C recurring-person discovery

The owner accepted Phase 6B at **`85bceb0`**, retained all photographic/native-isolation/licensing limitations, deferred outstanding owner manual acceptance and authorised this phase, commit and normal push to origin/main. Previous successful model qualification is retained; neither detector nor embedding inference was requalified. Phase 6D is not authorised.

### Conservative experimental grouping

Application-owned `bounded-complete-link-lsh-v1` compares only current compatible cached vectors. Admission requires **anchor cosine >=0.65**, **cosine >=0.60 against every member**, and **0.08 separation** from a competing anchor scoring at least 0.57. These clustering settings are independent of the Phase 6B 0.45 retrieval cutoff. A proposed face that lacks separation remains ambiguous; insufficient similarity, failed cohesion, co-occurrence, singletons and resource limits remain unassigned. Each supporting comparison contributes recorded minimum/representative scores and counts. ?Strong? means >=3 members and minimum pair score >=0.75, still an unconfirmed suggestion, not a probability or identity decision.

No group merges occur. All-member admission blocks transitive chains; a newly introduced bridge cannot merge existing groups. Separate faces in one photograph block admission even for identical vectors: mirrors, collages and repeated portraits are explicitly recorded as cases needing future human review, rather than claiming co-occurrence proves different identities. No contextual/filename/OCR/geographic/family evidence contributes. Representative selection is a deterministic cohesion medoid, with stable face-reference tie breaking; existing alignment eligibility supplies the minimum quality gate.

For up to 512 faces, candidate retrieval is exact. Larger scopes use an in-memory deterministic sparse random-hyperplane index: **8 tables x 10 bits**, exact and Hamming-distance-one buckets, **256 retained references per bucket and query**. At most 8 leading group proposals are relevant to admission; full member checks are capped at **64 members per group**. The index is approximate and can omit valid matches, particularly dense/saturated buckets, rotations in embedding space, or different poses. There is no catalogue scan for each face, complete pair matrix, persistent graph, new model/library/database or ANN dependency. The scope cap is **200,000 eligible faces**; choose smaller folders for larger archives. Caps and conservative thresholds trade coverage for fewer false merges. Beyond-64 recurrence remains unassigned rather than growing unrestricted comparison work.

### Persistence, scope and workflow

Schema **17 -> 18** additively adds discovery jobs, versioned profiles/runs, groups, anchor/representative references and per-face evidence including unassigned/ambiguous outcomes, competing proposals and vector references. It duplicates neither vectors nor crops. Successful publication and job completion share one fenced transaction, rechecking exact input references, requested profile, source binding, presence, revision and the lease before commit. Failures/cancellation roll back all new results. Superseded runs remain distinguishable; each exact scope retains at most two runs and all scopes together retain at most five superseded runs (current disjoint scopes remain). Storage therefore grows with evidence/current scopes, not the number of repeated runs.

Process folder adds an independent, initially unselected **Discover recurring people (local AI)** operation after explicitly selected detection/embedding stages. It never starts either model implicitly. Source/folder selection and recursion-off defaults are retained. The People window additionally requires an explicit source/folder or **Entire catalogue** selection; it displays scope, processing state, timestamps, profile and staleness. Overlapping active discovery is rejected. Publishing an overlapping scope supersedes the entire old scoped result atomically; it does not silently treat smaller-scope membership as a catalogue-wide identity. Other disjoint current scopes remain independent suggestions.

Compatible unchanged face/embedding runs now keep their references during non-force processing, after existing file/target fences, so processing newly discovered photographs does not unnecessarily invalidate old groups. Exact unchanged input reuses the completed run without inference weights. Incremental discovery seeds unchanged prior groups, evaluates new/unassigned faces and never merges old groups. If any old vector reference is replaced/removed or profiles change, conservative scoped rebuilding is required by the algorithm; **Rebuild groups / Force** is also explicit. IDs continue only for an unambiguous one-to-one predecessor sharing at least two unchanged members. Otherwise content-derived identifiers prevent transferring an unrelated group's assumptions. Incremental and fresh rebuild paths can differ for general arrival orders; both are deterministic for their recorded evidence/history, and rebuild is the explicit reconciliation path.

Disconnected sources retain valid cached evidence and group suggestions. They do not trigger group deletion. Missing/presence-invalid photographs, new revisions/detections and incompatible requested profiles cannot contribute; old results become stale. Preview availability is separate from cached validity. Pause/resume, cancellation, expired-lease fencing and restart use existing durable jobs/heartbeats. An interrupted grouping stage restarts its bounded computation using the last published groups; no unfinished membership is exposed as complete. This is stage replay, not persistence of a partial candidate graph.

People browsing supplies neutral candidate cards with face/distinct-photo counts, an on-demand temporary medoid preview, paged distinct-photo galleries or face-instance previews, original inspector navigation, unassigned/ambiguous filters and private membership/competing evidence without vectors. Pages are capped at 50, thumbnail caching/decoding reuses existing bounded components, and closing/switching views cancels outstanding previews. Naming, confirmed identities, merges/splits, manual corrections and description enrichment are deferred to 6D/later approval.

### Photographic and synthetic evidence

Reused only the three already authorised NASA crew photographs and qualified cached vectors: **9 individuals / 3 photographs / 23 face instances**. Opaque relationships reuse NASA-caption labels and original annotations from 6B; transformed copies do not enter this evaluation. No personal archive or new material was accessed/acquired. The evidence does not include an adequate hard-lookalike or long-term appearance cohort; no reliable population threshold, demographic fairness or general recognition accuracy is claimed. Settings remain **experimental**, chosen conservatively above the prior calibration impostor ceiling, with 0.60 all-member and 0.08 separation constraints; this small correlated set cannot qualify them generally.

Calibration uses cabin+suits (7 individuals / 2 photographs / 14 faces): 7 pure groups, 14 correctly grouped faces, no contamination, fragmentation, unassigned or ambiguous faces, coverage/observed pair precision/recall/purity 100% (7 true pairs). Incremental image holdout adds crew-nine (same recurring subjects plus 2 singletons): **7 groups, 19 correctly grouped faces, 0 incorrectly grouped, 0 contaminated groups, 0 fragmentation, 4 unassigned, 0 ambiguous, coverage 82.6%, pair precision 100%, recall 81.0% (17 TP / 0 FP / 4 FN), mean group purity 100%**. Two withheld recurring faces fail conservative admission; two have no recurrence. Fresh rebuild gives the same aggregate results. Image holdout is not subject holdout; related mission imagery and correlated pairs remain limitations. Algorithm-only sample timings are below 4 ms and are not archive-workflow timings.

Deterministic synthetic tests cover separated and neighbouring groups, anchor and all-member chain resistance, equal competition, isolated singletons, exact duplicates, same-photo conflict, unequal group sizes, outliers, incompatible vectors, changed references, 64-member bounds, new faces, incremental/rebuild agreement on fixed fixtures, pause/cancel/restart, expired leases, profile/input fences, overlap/recursion, publication failure rollback and original/companion integrity. Synthetic correctness is separate from photographic recognition quality.

Scale measurements use 128-dimensional synthetic normalised prototypes, five duplicate vectors per known group, distinct synthetic occurrences and actual SQLite workflow publication. Incremental timing restores one withheld unchanged face per group (80% -> 100%). This is deliberately simple algorithm/storage qualification, not photographic accuracy. Known-group contamination and fragmentation are checked separately. Measurements include scoped input reads, grouping and transactional publication, exclude fixture construction and thumbnail decoding, and retain the original 6B exact-retrieval evidence.

| Eligible faces | Initial / incremental | Initial / incremental comparisons | Peak working set | Initial catalogue growth | Cancellation after request |
| --- | --- | --- | --- | --- | --- |
| 1,000 | 0.515 / 0.320 s | 20,955 / 14,262 | 98.7 MiB | 0.52 MiB | 0.527 ms |
| 10,000 | 1.621 / 1.162 s | 384,975 / 212,000 | 125.9 MiB | 5.16 MiB | 0.059 ms |
| 100,000 | 170.405 / 13.295 s | 4,015,250 / 2,120,000 | 321.6 MiB | 52.38 MiB | 0.041 ms |

All three simple synthetic populations attained 100% coverage and observed pair precision/recall, with pure representatives, zero known-group contamination and zero fragmentation (200 / 2,000 / 20,000 groups). These duplicate-prototype metrics do not estimate real recognition accuracy. The 100k checkpointed catalogue grew from 289.4 to 341.8 MiB including synthetic inventory/detection/vector evidence and discovery; incremental re-publication retains bounded current/history records rather than duplicating embeddings.

An earlier pass measured 100k initial/incremental at **51.173 / 13.048 s**; the final table records **170.405 / 13.295 s** while separate 100k fixture preparation/native checks competed for CPU and disk. Comparison counts and known-group quality were unchanged. Expect minutes under load and avoid concurrent bulk work when measuring throughput.

Peak working set includes test host/runtime/GC and input/index/result allocations; it is an observation, not a guaranteed memory ceiling. Index and evidence storage are bounded by configured face/group/bucket limits. Larger/more difficult collections are unqualified. Long-running discovery stays in the background; there is no instantaneous-100k claim.

### Verification and owner acceptance

Release solution build: zero warnings/errors. Focused regression: **34 passed, 2 unrelated real-description-provider cases explicitly skipped**; architecture: **3 passed**. Photographic/synthetic qualification and scale outcomes are retained under ignored `.artifacts/phase6c/` (TRX, photographic-clustering.json, scale.json, native smoke scripts/results). No unrelated geographic, semantic, OCR or inference-model qualification was repeated. Restore used the repository-local package cache, pinned SDK/lock files and a separate artifacts directory; NuGet vulnerability network auditing was unavailable in this sandbox and disabled for this restore only. Shared compiler-server writes were unavailable; direct compilation succeeded.

Native 100k cached synthetic background discovery also passed pause/resume/cancel and clean exit; a filter-selection automation interaction took **2.267 s** (not a frame-latency measurement). Native Windows/Avalonia checks passed candidate cards, memory-only representative rendering, gallery/evidence, inspector navigation, unassigned/ambiguous filters, explicit cached discovery with both inference weights absent, independent opt-in and clean shutdown. Offline model/generation restrictions, original/companion hashes and prior native isolation limits remain. External proxy endpoints were unavailable; no new processing network client exists. No crop, vector or group evidence is exported into photographs/XMP or general logs. This is not a new firewall/egress audit.

Optional isolated owner procedure (outstanding manual acceptance remains deferred):

```powershell
$peopleWorkspace = (Get-Content .artifacts/phase6c/qualified-workspace.txt -Raw).Trim()
& .artifacts/phase6c/build/bin/PhotoArchive.Desktop/release/PhotoArchive.Desktop.exe --workspace $peopleWorkspace
```

1. Overview -> Recurring people. Review scope/profile/staleness, a candidate card and temporary representative; select a photograph, inspect membership evidence and open its inspector. Toggle distinct photographs versus face instances; browse unassigned/ambiguous views. The wider fixture also contains transformed detector examples and is not the 23-face accuracy population.
2. Explicitly choose the registered qualification source, leave recursion off and start cached discovery; review progress, pause/resume/cancel in People/Jobs and Refresh people after completion. Try Rebuild groups explicitly. No weights are needed; no inference runs implicitly.
3. In Process folder, clear operations and select only recurring-person discovery; select detection/embeddings separately only when intended. Close/reopen to inspect persisted results. Record owner outcomes separately.

Groups, membership evidence and embeddings are **sensitive private biometric data**, not anonymous or encrypted by being local. Future biometric deletion must cover group memberships/representatives, retained runs, referenced vectors/detections, caches and backup retention/recovery copies; no secure-erasure or deletion UI is added. Preserve consistent private SQLite/WAL backups and access controls. Native inference/decoder isolation limitations remain. **Both YuNet and SFace commercial/public redistribution restrictions remain in force**; weights/restricted evaluation material remain outside Git/packages. No Phase 6D work has begun.


On 21 December 2026 the owner accepted Phase 6C at `654d6a0` with its recorded limitations and deferred outstanding manual acceptance. The previously pending normal push completed. Standing authorisation now covers remaining phases under the autonomous completion programme; the acquisition, actual-archive mutation, privacy and distribution restrictions remain. No historical qualification was repeated.


## Completion programme ? intelligence and discovery block

Schema 19 adds stable named people, aliases, archive/restore, immutable identity reviews/current pointers, exact detection references and optimistic review versions. User decisions are scoped to occurrence revision/binding and kept independent of model-derived groups. Explicit group confirmation checks current member/vector references. Merge archives the source while retaining review history; correction and split reassign explicitly selected faces. Rejected group memberships and similarity pairs remain private. Confirmed-people description derivation stores the original validated AI output independently, includes only human-confirmed names and displays staleness after identity or description changes.

Schema 20 indexes selected metadata and validated AI description fields in FTS5 alongside existing OCR, and adds named/candidate events, parent links, separate versioned membership review/history and durable scoped cached event jobs. Combined explorer supports path/phrase/OCR/camera/date/source/status/exact duplicates, reviewed saved places, WGS84 bounds, confirmed people (all selected) and confirmed events, stable sorted pages and bounded top-100 compatible semantic ranking after structured filters. Event suggestions require usable recorded capture clock evidence and shared folder/nearby GPS/confirmed-person context, abstain on location conflicts, cap adjacent gaps at 90 minutes, total span at six hours and candidate groups at 200. Unoffset time requires a common recorded camera and folder. Suggestions retain reasons and competing proposals; review supports naming, type, nested events, multi-membership, rejection, split and merge. Cancellation, durable lease recovery and atomic publication preserve human decisions. No identity/event assertion is embedded in originals.

Release build passed. Focused regression: 31 passed, 4 configuration-dependent real-provider cases skipped. Native UI smoke passed named-person creation/validation, photo explorer search, Events entry and clean exit using an isolated copy of the already approved qualification workspace. Evidence under `.artifacts/completion/`. The original photographic/model qualification was not repeated. Additional event evidence, event-aware enrichment, combined retrieval/large-scale and fuller native integrated qualification remain open; this is a substantial implementation checkpoint within milestone A, not full milestone acceptance.


## Completion programme ? archive management safety block

Schema 21 stores explicit versioned description reviews, searchable confirmed text, review status and durable approved operation plans, stages and history. Private original suggestions are preserved. Review can load observed text, validated AI suggestions or current people-enriched text, explicitly confirm/edit/reject them and distinguish pending, confirmed, rejected, stale and published review states in Photo explorer. Publication separately asks whether to include confirmed names and confirmed event labels. No private biometric identifiers or vectors are exported.

Initial fixed local NTFS matrix: new full-name `photo.jpg.xmp` for a detected JPEG with current extracted metadata and human-reviewed text, no existing/ambiguous companion. RDF language alternatives, keyword set merge with observed values, optional approved IPTC person/event fields and `urn:photoarchive:metadata:1` field provenance round-trip through the existing XMP reader. Encoded original remains byte-identical. Other image formats, existing companion merge and embedded replacement require further qualification. Copy-only organisation supports safe relative year/month/date/name/extension templates, full-name and unambiguous basename XMP companions and a separate existing destination root. Existing destinations and ambiguous or unsafe companions are refused. Originals are retained.

Preview records exact root/occurrence/binding/revision, source/companion stamps, SHA-256 and proposed paths/XML. User explicitly selects an independent backup directory, reviews the immutable saved plan and approves it before execution. A workspace lock serialises operation execution. Source and output ancestor directory handles deny rename, source files are pinned read-only, each backup and staged output is flushed and independently hashed. A journal records stage path and exact staged file identity before same-directory Windows x64 no-replace handle rename. Recovery accepts a final file only when its journalled identity and digest match. Missing, changed or colliding outputs stop the operation; incomplete staging evidence is retained. Interrupted jobs resume explicitly from their journal and recheck backups/source/reviews, and current metadata and human confirmation are fenced at publication. New sidecar completion invalidates and queues exact-photo metadata reindex. Backup directory separation is verified; separate physical-device redundancy is a user storage choice.

Verification: 24 focused archive/discovery/migration cases passed, including five archive operation cases (new XMP round-trip and unchanged original, duplicate and companion integrity, explicit approval, source/companion changes, collisions, tampered backups, simulated interrupted stage/disk-write failure, cancellation, interruption after file rename before verified checkpoint, repeated recovery and read-only source). Fixed-NTFS directory pins require running these specific synthetic tests outside the workspace sandbox; only repository-local fixture roots were affected. Native Windows saved-plan preview, explicit approval, synthetic copy/companion verification and clean shutdown passed. No actual personal archive or existing companion was modified. Evidence under `.artifacts/completion/`. Physical disconnected-storage/full-disk tests, existing XMP merge and embedded JPEG qualification, broader format support, virtual albums and bulk review remain outstanding. The no-replace Win32 API contract was checked against [Microsoft FILE_RENAME_INFO](https://learn.microsoft.com/en-us/windows/win32/api/winbase/ns-winbase-file_rename_info).


## Completion programme ? first consumer experience and local Windows package

The library home now prioritises photo explorer, people, events, places, processing and review. Simple mode hides technical dashboard summaries and defaults optional AI/visual operations off; Advanced exposes specialised search and processing summaries, Developer exposes raw evidence and diagnostic settings. Guided setup explains read-only discovery, explicit folder/source, recursion off by default, optional extraction, workspace choice, privacy and backup requirements. Workspace preferences persist component paths, mode, theme, read concurrency and a default backup folder. Environment overrides remain available. Components supplied by the user are checked for existing paths; pinned adapters retain their actual model validation. No download or network fallback was introduced. Hardware summary reports .NET-accessible memory, logical CPU count, display adapters, workspace volume capacity and installed capabilities without promising GPU inference or throughput.

Existing catalogue migrations now take a consistent SQLite backup under the private workspace migration-backups directory while the migration holds the writer reservation; quick_check and expected old schema version must pass before migration. No migration backup is made for a new empty catalogue. Older executables reject newer catalogues. Restore separately with the workspace closed and retain later private decisions.

`tools/Package-Windows.ps1` produces a framework-dependent Windows x64 local qualification package from the pinned build/restored cache. It retains Windows x64 native runtime assets and managed assemblies, rejects model/data/private database additions, collects local package manifests and available licences/notices, and records file digests and lengths. `Install-Windows.ps1` checks .NET 10 runtime and manifest, installs to a new version directory without overwriting and supports verification. Package `.artifacts/release/PhotoArchive-win-x64-completion-preview-2` contains 140 files (184.7 MiB), verified under `.artifacts/completion/install-test`; no public distribution. Full third-party notice and signing review remain open.

Release build succeeded. 15 migration-related cases and then 9 catalogue cases passed, including direct verification of the pre-upgrade backup's schema, retained source and integrity. Native installed-package smoke passed first-run setup, recursion-off default, optional dependencies absent, Developer mode and persistence, empty gallery and clean exit. Installed-package upgrade of an isolated schema-20 qualification copy to schema 21 passed photo search and clean exit; both pre-upgrade backup and migrated catalogue preserved all 24 occurrences and returned `quick_check=ok`. [Installation, onboarding, privacy, recovery and release acceptance guide](release.md). No independent human acceptance, signed installer or commercial clearance is claimed. Further integrated UX, accessibility/display scaling, larger workloads, missing B capabilities and final release qualification remain.


## Completion programme ? merge recovery, event context, album and combined search block

Existing JPEG XMP companions with a single default RDF description now merge selected reviewed values while preserving unselected fields, non-default language alternatives, unknown namespaces, structured pre-existing region/location metadata and prior keywords. Ambiguous encodings, conflicting scalar events, unsafe paths and incompatible schema versions are refused. The approved plan verifies pre-existing companion evidence against extraction, backs up image and old XMP, stages the new XML and journal-retains the exact old companion under a separate no-replace filename before publishing the verified replacement. Recovery distinguishes old, retained and published identities/digests. If interruption leaves the original companion filename free, the owner can explicitly restore the retained exact original. Occupied filenames are never overwritten. Native fixed-NTFS tests covered restart after retention, collision refusal and repeat restoration; native desktop saved merge/approval verified image, old retained XMP and final bytes. Metadata reindex follows successful publication. This remains a conservative single-RDF-description JPEG profile.

A test-only staged synthetic JPEG ExifTool 13.66 spike edited title and default description while retaining byte-identical original, encoded scan and every non-XMP segment, French alternative, keyword/rights/person/location/unknown properties. The existing region property did not compare structurally equal and total observations changed (63 to 64). Therefore embedded original replacement remains unqualified and unavailable. See `.artifacts/completion/embedded-jpeg-spike.json`.

Schema 22 records an input key for event suggestions and treats changed metadata/context references as stale; human decisions retain their independent revision/binding identity. Context v2 can additionally support a time-bounded candidate using compatible perceptual distance <=5 or semantic cosine >=0.86 **and** at least two matching bounded text terms from cached OCR/description/filename. First 10,000 eligible rows in a scope can use up to 512-dimensional semantic vectors; visual/text, folder, GPS and confirmed-person evidence work throughout the scope. Conflicting observed locations and incompatible clocks block grouping. These are experimental contextual heuristics. Explicit event enrichment derives text from reviewed membership, preserving original AI description and staling after membership/name change. Schema 23 adds independent virtual albums, explicit bounded selected membership and current/stale browse. Multi-select photo explorer supports adding to albums and batch copy preview; repeated output paths in the same batch are rejected before saving the conflicting plan. Execution requires reviewing and explicitly approving selected saved plans and remains per-photo journalled.

Combined retrieval measured against a copy of the previously retained 100,001-record synthetic vector/OCR catalogue: first 50 OCR/source-filtered results 29.4 ms, next page 24.8 ms, exact top-30 compatible semantic ranking after OCR/source filters 3,886 ms, observed peak working set 91.1 MiB; results match independent exact retrieval and additional filename predicate. This is a synthetic correctness/latency check, not real photographic relevance. No original inference qualification repeated.

Final focused run: 30 passed with opt-in cases separately exercised. Broader standard regression (archive native tests run separately): 223 passed, 22 configuration-dependent cases skipped, one legacy geography migration test initially failed from incomplete synthetic downgrade. Corrected the fixture to remove subsequent schema objects and expect current schema 23; targeted rerun passed. Architecture 3 passed. Latest native existing-sidecar merge passed preview, approval refusal/acceptance, retained prior bytes and original hash checks and clean exit. The earlier verified package remains a private qualification artifact; preview-3 reflects latest application changes. Further release and independent human acceptance work remains documented in programme.md.


Final current-execution package `completion-preview-3` was generated from clean `99dc447679809d420a5061f94d29ae5ea0deb8ac` and installed side by side using the updated manifest verifier (rejects duplicate/reserved paths and extra/redirected files). Installation and VerifyOnly passed. Native installed-build schema 21?23 upgrade, virtual album creation and add-selected-photo explorer workflow passed; the pre-upgrade backup and migrated catalogue both retain 24 images and returned SQLite quick_check=ok. Evidence: `.artifacts/completion/native-final-result.txt`; local package `.artifacts/release/PhotoArchive-win-x64-completion-preview-3/`. This remains a private qualification package, not a claim of full release readiness.

## Completion programme follow-up qualification

Schema 24 adds private optional rights and headline fields, an updated review FTS trigger and additive migration backup. Rights are published as dc:rights (x-default), headline as photoshop:Headline. Explicit reviewed values have field provenance and observed alternatives, source groups and conflicts are displayed beside editable fields. Atomic common rights review is bounded to 100 photographs with no existing human review. Individual publication still checks current metadata, binding/stamps, digest, version, backup and journal; a batch waits for each same-source reindex before continuing. Gallery supports 30/60/100 per page, select displayed photos, visible count and double-click inspection. Selection handoffs support multiple photos for event review and keep the requested named person/event even beyond the first 200 filter entries. Accessible names were added to gallery, date/structured filters, event review and management controls.

The event input fingerprint now incorporates named-person decision versions and uses progressive hashing, avoids ambiguous null freshness values, and excludes stale competing proposals. Synthetic grouping at 10k and 100k and full catalogue discovery at 10k and 100k exercised initial creation, exact repeat reuse, human membership preservation and search. Isolated catalogue timings were approximately 0.55 s and 8.14 s initial, 0.37 s and 3.99 s repeat, respectively, on the test machine (500 and 5,000 known synthetic proposals). Clock/location conflicts, missing times, compatible perceptual/semantic evidence and weak shared text are explicitly exercised. Recognition and event heuristics remain experimental.

The ExifTool staged region change was from resource property attributes to explicit literal children, with order changes among unordered resource properties. A bounded comparison of the actual region checks semantic equivalence, retains the original list order and detects a changed coordinate. See the [RDF/XML syntax specification, sections 2.11 and 2.13](https://www.w3.org/TR/rdf11-xml/). The exact structural comparison still detects the rewrite. A second synthetic experiment replaced just the ordinary XMP APP1 segment of a disposable JPEG, preserving encoded scan and all non-XMP segments and untouched XMP structures; Windows File.Replace plus independent prior-byte backup and reverse replacement verified both versions. Extended/multiple XMP packets, complex real-world metadata, storage interruption and production transaction integration remain unqualified. No embedded original mutation is exposed.

Tests extend portable publication to detected PNG/TIFF matching extensions, with real local ExifTool extraction, existing compatible TIFF companion preservation, mislabel refusal, exact original/output digests and reindex. A ten-photo batch exercised atomic bulk rights review including stale rollback and refusal to replace previous human decisions, independent approval/publication and reindex. Simulated destination removal and replacement with a different directory identity after a partial copy refused the changed root; reconnecting the original directory allowed repeat recovery with image/companion hashes intact. Existing interruption, simulated disk-write failure, read-only source, collision, changed source, missing companion and backup-tamper tests remain. Genuine USB/removable and full-volume physical tests are still outstanding.

Final integrated default/ExifTool solution regression after format and scale changes: 246 inventory passed, 18 configuration-gated skipped, three architecture passed, zero failures (including geographic migration). Native package 4 was built from clean commit 25210f5 and installed with matching manifest. First-run and saved preferences passed, and gallery selection/event membership/review/copy workflows were exercised. The initial UI Automation run hit a transient COM failure after persisting the sidecar draft; native reopening and explicit approval of that exact draft succeeded, with confirmed rights/headline and unchanged original. Rendered windows exposed a need for persistent labels and easier navigation between review, publication and copy. The resulting desktop-only follow-up adds labelled Review/Publish/Organise tabs, a fixed shared backup picker and proportional split panes, removes empty event-preview space, and spaces gallery actions. Release build passed with zero warnings or errors.

The real-clock version of durable event scale qualification passed on 10k (0.52 s initial, 0.38 s repeat) and 100k (7.35 s initial, 3.79 s repeat). Under simultaneous broad regression, 100k initial/repeat measured 33.14/5.51 s; the measured latency is workload dependent. Preview-5 was built clean and installed. Schema 23 to 24 migration in preview-4 preserved all 24 photographs and verified the schema-23 backup and schema-24 database with quick_check=ok. A restored copy opened in the prior preview-3 version and known-photo search passed; both prior UI invocation timing failures were recovered by explicit wait for asynchronous gallery initialization. Preview-5 native reindex, review search, inspector and labelled review/publish/organise navigation, explicit correction and republished sidecar/original hash passed. Actual rendered capture showed long plan XML pushing approval below the fold, so the preview is height-bounded and operation buttons wrap.

Opt-in installed preview-5 OCR interruption/recovery test passed (16.4 s total test time). Actual process termination after two durable OCR results and restart after simulated lease expiry yielded exactly 16 results and byte-identical fixture inputs; observed desktop peak 134,164,480 bytes. Existing approved English data and installed native dependencies were reused, with network proxy isolation. No model acquisition.

Final private qualification artifact completion-preview-6 was generated from clean cc386bd551f2a272ace1fe3b70bdb1cbc4a50469 and manifest installed/verified (140 files, 193,718,080 bytes). Native installed follow-up completed previously queued exact-photo reindex, searched reviewed headline, inspected metadata, navigated the labelled tabs, explicitly corrected rights and approved/published the exact saved sidecar. Original SHA-256 remained unchanged. Approval was visible at actual 120 DPI; rendered capture at default and reduced 1000 x 720 pixel windows inspected. The reduced window requires scrolling for operation controls. SQLite quick_check=ok, four completed operations and one confirmed event association retained. Evidence: .artifacts/completion/native-preview6-result.txt and preview6-approval.png / preview6-reduced.png. GUI accessibility, physical and release acceptance remain separately outstanding.
