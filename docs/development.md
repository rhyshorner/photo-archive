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

Phase 4E is ready for owner acceptance. Limits remain English OCR/scene-text accuracy, unqualified real handwriting, region overlay, physical USB/SMB, broader format/native decoder isolation, exhaustive vector latency, history growth and unmeasured full-UI/large-archive inference behaviour. No throughput claim is extrapolated to 100k real inference operations. **Recommendation: GO for Phase 5 following owner acceptance and separate authorisation. Phase 5 has not begun.** Phase 12A–12G is a recorded future consumer usability/productisation programme, not a current redesign.
