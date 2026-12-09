# Phase 4A local AI infrastructure

The developer harness evaluates photo description over 32 built-in procedural images. It accepts fixture identifiers and generates inputs in memory. The optional export writes PNGs and a labelled manifest beneath `.artifacts/ai-evaluation/`. Inference writes a new run directory per invocation and flushes one JSONL record per result. The desktop has no AI controls or runtime dependency. The harness has its own composition root and the same Application and Infrastructure boundaries as Desktop.

## Contracts and provenance

Application owns `ILocalDescriptionProvider`, `DescriptionRequest`, `LocalModel`, `ModelInput`, `GenerationSettings`, `DescriptionResult` and the description validator. The adapter uses Ollama's version, tags, show, chat and optional running-model APIs. Reports capture provider and runtime versions, full installed manifest SHA-256, model name, licence via the separate evaluation record, quantization, prompt/schema versions, model-input protocol and SHA-256, source SHA-256, settings, latency, validation category and observed residency. Installed parameter size and context are included when the runtime reports them. Residency from model bytes in VRAM does not establish the exact execution backend or its peak memory. A pre- and post-request identity check detects most tag changes. Run against a dedicated service with a stable model store to exclude concurrent retagging, including a retag reverted before the final check.

Outcomes distinguish success, partial, invalid output, unsupported capability or input, unavailable service or model, unsupported hardware, resource exhaustion, timeout, cancellation and provider failure. Preprocessing failures carry Phase 3B's decoder category. Runtime error classifications depend on documented HTTP codes and recognizable error strings. Unclassified disconnects and crashes become provider failures. Results are unreviewed experimental evidence. The canonical schema and catalogue remain independent.

## Model input v1

Use the qualified SkiaSharp 3.119.4 Phase 3B decoder and its encoded-byte, pixel and edge limits. Defaults are 32 MiB encoded, 16 million decoded pixels and 8,192 pixels per edge. The existing bounded environment overrides still apply. The qualified subset is baseline JPEG, supported 8-bit static PNG and uncompressed 24-bit BMP. Keep the existing rejection policies for unqualified colour metadata, encoding and multiframe files.

Apply EXIF orientations 1–8 in sRGB RGBA8, composite straight alpha over neutral gray (127) in sRGB byte space, and box-average non-overlapping integer source cells. Fit the oriented image within the requested longest edge while rounding the second dimension to the nearest pixel and preserving at least one pixel. Keep the full frame without padding or crop. Skip upscaling. Encode an opaque PNG without copying source metadata and cap the payload at 5 MiB and 1,024 pixels per edge. Ollama and the model apply the model-specific vision transform. The representation includes decoder identity, transform version and configured edge. SHA-256 hashes the exact encoded bytes passed to the adapter. Skia encoder or platform changes may change those bytes and therefore the exact identity.

## Prompt and output v1

The prompt asks for visible observations and conservative, searchable terms. It instructs the model to treat instructions inside images as data. There are no tool definitions or retrieval calls. The schema uses a subset of the canonical descriptive vocabulary and experimental enums for image type, broad indoor/outdoor scene and conservative event class. It includes titles, short and detailed captions, environment, activities, objects, animals, clothing, people count, lighting, composition and keywords. Missing evidence is JSON `null`. An empty list means the field was assessable and no relevant item was observed. A model must return each key, including version 1.

The adapter asks Ollama to constrain output with JSON Schema. Application independently checks syntax, version, duplicate/missing/additional fields, value types, enums, lengths, array cardinality and count range. It rejects nonterminal/truncated generations and descriptions above 16 KiB. Valid null-bearing results are partial. Schema compliance says nothing about factual correctness. The client does zero repair and zero automatic retries in v1. A later controlled comparison can make one fresh constrained attempt and record both outcomes separately. No confidence values are solicited.

## Safety and resources

The client accepts HTTP to numeric `127.0.0.1` only, disables proxies and redirects, and checks the exact locally listed tag, full digest and vision capability. The harness requires an explicit digest and operator attestation of an offline local service. It never calls download or cloud APIs. Only the metadata-free synthetic PNG and versioned prompt/settings reach the service. Console output reports status and aggregate timings. Raw experimental descriptions are available only in deliberately created, ignored result files.

Use one serial request per harness run, with a per-adapter gate, a three-minute client deadline and a 1 MiB HTTP response envelope cap. Cancellation closes the client request. Continued work in a native worker after disconnection is a qualification item. A separate Ollama process isolates ordinary runner failures from PhotoArchive. It is not an OS sandbox, and loopback cannot attest which process owns a port or control that process's egress. Require a dedicated service with cloud disabled and an independently verified outbound block or disconnected external networking during real inference. Check NVIDIA driver-reported memory separately. System sampling reports a 100 ms host-wide estimate including unrelated processes. Concurrency across independent clients and instantaneous GPU peaks remain outside the harness.

## Content-based reuse design

| Identity | Meaning for future reuse |
| --- | --- |
| Phase 3A binary SHA-256 | Shortcut for unchanged source bytes under the corresponding archive revision and decoder policy. |
| Phase 3B canonical pixel SHA-256 | A candidate for skipping preprocessing when the exact decoded frame and full preprocessing configuration agree. |
| Phase 4A model-input SHA-256 | Primary content key for the exact bytes submitted under a versioned representation. Require capability, provider/runtime compatibility, model and digest, prompt, schema and all inference settings. Qualify backend-sensitive reproducibility before using auto placement across machines. |
| Approximate perceptual match | Review candidate only. |

Descriptions and future image-only embeddings can use compatible exact inputs. OCR will need its own region and resolution policy. Any future face capability requires a separate privacy decision and private retention. Keep occurrence context, sidecars, confirmed identities and contextual events on their own evidence. A later durable worker should claim a catalogue lease, check the archive/source revision, prepare bounded input, call the qualified adapter, then checkpoint typed evidence with provenance under the lease and revision fence. This phase has no persistent inference cache or durable job changes.

## Acquisition follow-up and offline qualification blocker

Owner-approved Ollama v0.40.21 portable Windows x64 was downloaded from the official GitHub release. The 1,742,541,101-byte ZIP matched SHA-256 fa72024c5efea1161a595d09838e045f2a100feb8ab0c01f4d5b3c9d92c64130. The client reported version 0.40.21. Runtime and models are under the ignored .artifacts/ai-evaluation workspace. No system-wide installation was performed.

Both approved models were acquired successfully through explicit Ollama pull commands. Installed identities are qwen3-vl:4b-instruct-q4_K_M, digest 84f7ed8042fa7cdbd902f7dcb7d0370e032095047cc3244179f263b77b5bc318, 3,337,225,651 bytes, and qwen3-vl:2b-instruct-q4_K_M, digest afc393e3572c07db0bc84aa460d928a16c75f3fbb9ca9e0dccc4fbd2dafb573e, 1,930,568,531 bytes. The registry reports Q4_K_M and vision support. Acquisition verifies layer SHA-256 values. Installed model metadata is retained in .artifacts/ai-evaluation/acquisition/installed-models.json. Prior licence findings apply to these approved packages.

The dedicated service used OLLAMA_NO_CLOUD=1, OLLAMA_HOST=127.0.0.1:11434, a repository-local OLLAMA_MODELS store and OLLAMA_NUM_PARALLEL=1. Its log detected the RTX 4050 using CUDA, compute capability 8.9. This is runtime device discovery. Actual inference acceleration and residency remain unmeasured.

Offline qualification is blocked. Get-NetFirewallProfile showed all profiles enabled. New-NetFirewallRule for the portable executable returned Windows error 5, Access is denied, even outside the tool sandbox. An initial address-range form was rejected as invalid, and the retry with RemoteAddress Any reached the permissions failure. No firewall rule was installed. The dedicated service was stopped. Administrator-installed egress rules covering the service and runners, or an owner-controlled network disconnection, are needed before asserting offline operation. No image inference was attempted. Accuracy, latency, sustained processing, cancellation, memory and archive estimates remain pending. No code changed, and regression tests were not repeated for this acquisition-only work. Phase 4B remains NO-GO pending qualification and owner review.

Actual local inference and effective firewall verification are now recorded in the Phase 4A evaluation and verification documents. The invoice injection failure requires treating model output as untrusted candidate evidence under human review.
