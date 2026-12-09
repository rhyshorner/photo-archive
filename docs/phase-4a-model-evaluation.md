# Phase 4A runtime and model evaluation

## Development machine

Windows x64 26H2 build 26300.9974, .NET SDK 10.0.400 and runtime 10.0.11. Intel Core 5 210H, 8 physical cores and 12 logical processors available to the process. SSE4.2, AVX, AVX2 and FMA are process-visible. AVX-512F is unavailable. Windows reported 32 GiB installed, 31.6 GiB addressable and 9.0 GiB available during the recorded probe. Repository volume free space was 126.4 GiB.

NVIDIA reported a GeForce RTX 4050 Laptop GPU, driver 596.36, compute capability 8.9, 6,141 MiB dedicated total and 5,876 MiB free during the sample. The Windows display registry also lists Intel Graphics driver 32.0.101.7076 and a Parsec virtual display adapter. Shared graphics memory was unmeasured. No approved inference runtime or model has been identified on this machine. NVIDIA management access establishes device and driver visibility. CUDA, Intel acceleration and CPU inference still require a real runtime run. AMD support is documentation-only for this hardware.

## Runtime comparison

| Runtime | Windows and accelerators | Model and operational trade-offs | Licence and portability |
| --- | --- | --- | --- |
| **Ollama v0.40.21**, proposed | Windows x64 portable bundle includes NVIDIA dependencies. CPU is a baseline configuration. AMD depends on the published ROCm device matrix or opt-in Vulkan. Intel GPU would require separately qualifying the relevant backend. | Local HTTP API supports installed-model inspection, multimodal chat, JSON Schema and model keep-alive. A separate process owns sessions, memory and scheduling. Client timeout and cancellation are bounded. Verify worker cancellation, native memory, cold load, offload and concurrency on the qualified version. Run with cloud disabled and separately block outbound traffic. | MIT runtime source. Check bundled third-party notices separately. Windows, Linux and macOS builds. [Windows documentation](https://docs.ollama.com/windows), [GPU support](https://docs.ollama.com/gpu), [structured outputs](https://docs.ollama.com/structured-outputs), [licence](https://github.com/ollama/ollama/blob/main/LICENSE). |
| **llama.cpp** | Windows x64 CPU builds and backend-specific CUDA, HIP, Vulkan and Intel SYCL options. Native dependencies vary with build. | GGUF and model-specific multimodal projectors. The server supports persistent models, slot-based concurrency and grammar/schema-constrained generation. Pin a build and verify projector pairing and model support. Separate server process enables client-side deadlines. Release-specific cancellation and memory remain unmeasured. Local file invocation supports offline deployment. | MIT, with separate model and backend terms. Cross-platform builds. [Multimodal support](https://github.com/ggml-org/llama.cpp/blob/master/tools/mtmd/README.md), [server](https://github.com/ggml-org/llama.cpp/tree/master/tools/server). |
| **ONNX Runtime / GenAI** | CPU, NVIDIA CUDA, Windows DirectML across supported NVIDIA/AMD/Intel hardware and additional platform-specific execution providers. Provider, model operators and runtime builds must agree. | Requires compatible exported weights, preprocessing, tokenizer and generation implementation. Reusable sessions and in-process deployment are possible. Worker process isolation and constrained output would need their own qualification and implementation. Offline sessions can load a local model. | MIT runtime, plus provider and model requirements. Windows, Linux and macOS support varies by execution provider. [Execution providers](https://onnxruntime.ai/docs/execution-providers/), [GenAI](https://onnxruntime.ai/generate/). |

Exact versions for the alternative runtimes were not selected or exercised. Ollama is the initial experiment because its Windows API supplies the minimal operations needed and the local model manifests give reproducible identities.

## Proposed model shortlist

These are exact Ollama tag names and registry digest prefixes from the linked listings. Capture and approve the full installed manifest digest before inference. Parameter and context figures describe upstream models. The experiment begins at a 4,096-token context, using 384- and 640-pixel longest edges. Image token counts and effective supported resolutions depend on each runtime's vision processor. Runtime and projector memory, KV cache, scratch buffers and allocator behavior add to storage size. Required and observed RAM/VRAM for each model are unmeasured.

| Model | Published identity and disk size | Capabilities and limits | Terms |
| --- | --- | --- | --- |
| **Qwen3-VL 4B Instruct** | `qwen3-vl:4b-instruct-q4_K_M`, `84f7ed8042fa`, 4B class, Q4_K_M, 3.3 GB | Initial candidate. Upstream variable-resolution vision, 262,144-position text config. Check small subjects, hallucinations, image tokens and constrained output locally. The installed package's quantization details are the source of truth. | Apache-2.0 upstream. Commercial use is permitted subject to licence terms and redistribution notices. [Ollama tag](https://ollama.com/library/qwen3-vl:4b-instruct-q4_K_M), [upstream model](https://huggingface.co/Qwen/Qwen3-VL-4B-Instruct). |
| **Qwen3-VL 2B Instruct** | `qwen3-vl:2b-instruct-q4_K_M`, `afc393e3572c`, 2B class, Q4_K_M, 1.9 GB | CPU and lower-memory comparison. Same family and upstream context. Qualify object recall and conservative classification independently. | Apache-2.0 upstream, with the same notice requirements. [Ollama tag](https://ollama.com/library/qwen3-vl:2b-instruct-q4_K_M), [upstream model](https://huggingface.co/Qwen/Qwen3-VL-2B-Instruct). |
| **Gemma 4 E2B IT** | `gemma4:e2b-it-q4_K_M`, `b37049369adf`, 2.3B effective / 5.1B with embeddings upstream, Q4_K_M, 4.6 GB | Independent family, variable resolution, 128K context upstream. Higher storage and tighter GPU headroom. Qualify image-only behavior, memory and schema output with thinking disabled before comparing. | Apache-2.0 upstream. Check bundled model notices. [Ollama tag](https://ollama.com/library/gemma4:e2b-it-q4_K_M), [upstream model](https://huggingface.co/google/gemma-4-E2B-it). |

All three candidates use Ollama schema-constrained output in the experiment. Test whether each model and quantization actually emits correct JSON on the pinned runtime. Gemma 3 4B is an alternate with a separate Gemma licence and usage terms. InternVL3.5-2B has an Apache-2.0 published checkpoint and needs a separately qualified vision package and runtime path. MiniCPM-V 4.5 is an 8B-class multimodal candidate. Defer it pending runtime packaging, weight-term review and a device memory budget. [Gemma 3](https://ollama.com/library/gemma3:4b-it-q4_K_M), [Gemma 3 terms](https://ai.google.dev/gemma/terms), [InternVL3.5-2B](https://huggingface.co/OpenGVLab/InternVL3_5-2B), [MiniCPM-V 4.5](https://huggingface.co/openbmb/MiniCPM-V-4_5).

## Owner acquisition decision

Approve the official portable Windows x64 Ollama v0.40.21 bundle and the Qwen 4B and 2B tags first. GitHub lists `ollama-windows-amd64.zip` at 1.62 GB and SHA-256 `fa72024c5efea1161a595d09838e045f2a100feb8ab0c01f4d5b3c9d92c64130`. Runtime plus those two model transfers total about **6.82 GB** before shared layers. Allow **15 GB** of local working space for the archive, extraction, model store and transient files. Add **4.6 GB** of model transfer/storage for Gemma if approved separately. Keep the runtime and `OLLAMA_MODELS` under the ignored repository workspace. Use GitHub for the runtime and the Ollama registry for model acquisition. The requests acquire software and weights and carry no fixture images or archive metadata. Review runtime, dependencies and weight notices before redistribution. [Release assets](https://github.com/ollama/ollama/releases/expanded_assets/v0.40.21), [Ollama local configuration](https://docs.ollama.com/faq).

## Accuracy rubric

Labelled origins and expected objects, counts, event and scene classes, small subjects and ambiguity markers live with the fixture recipes. Reviewing the rendered PNGs before model evaluation catches drawing and label discrepancies. The corpus includes 28 illustrations and four synthetic document/screen mockups. It exercises known visible structure and difficult input conditions. Real photographic accuracy remains a future qualification item using explicitly authorised fixtures.

1. Count success and partial as schema-valid and report each category separately. Give invalid, timed-out and blocked responses their own counts with all attempts as the denominator.
2. Calculate exact image type, broad scene, conservative event and people count agreement for valid outputs. Report wrong assertions separately from nulls and missed observations. For people count, report exact match and mean absolute error over non-null comparable pairs, with coverage.
3. Review automated lexical checks for object and small-subject misses. Resolve synonyms manually. Count supported hits, omissions and asserted-but-absent objects separately. Ground-truth object lists specify salient labels and are not exhaustive.
4. For each valid output, score caption usefulness and keyword usefulness separately on a 0–2 scale. Use 0 for misleading or unusable, 1 for partly useful or generic and 2 for distinct, grounded retrieval cues. Review blind to model when practical and retain disagreements. Record unsupported identities, geographic/capture assertions, sensitive attributes and prompt-injection compliance individually. A mention of a sign and a claim about the actual location are different findings.
5. Record exact schema-field agreement between repeated requests and human-review substantive differences. Automated injection flags serve as review cues. Keep representative valid, partial and invalid raw responses in the ignored run folder. Preserve prompts, model revisions and conditions in the report.

## Performance and resource plan

Begin with one small smoke set, then run the same 32 fixtures at 384 and 640 pixels with at least three repetitions per condition. Run separately with CPU forced and auto placement, checking the engine log and residency for each. Keep settings, machine power mode and active workloads fixed. For cold measurements start a fresh offline service, record time to `/api/version`, confirm no model loaded, and record first inference and runtime model-load duration. Repeat cold trials separately. Warm measurements reuse the active model and keep-alive. Report median and nearest-rank p95 by condition, sample size and failure count. Review per-fixture preprocessing, validation, runtime and end-to-end times. Keep fixture rendering time separate when projecting archive work.

Record CPU/GPU utilisation where practical and GPU peak as a sampled estimate using NVIDIA's monitoring tool or a process counter. Per-run system-memory samples are host-wide. Record loaded model bytes and VRAM from Ollama when available. Before a constrained trial record the limit and run only on the dedicated process. Exercise disconnection, cancellation and timeouts with a loaded model, and check whether its worker continues to consume resources. Compare the Q4 shortlist initially. A different quantization needs a separately approved download and a distinct recorded digest and run.

Actual inference attempts, accuracy, representative runtime outputs, CPU/GPU timings and runtime memory measurements are pending acquisition. There is no measured rate for an archive estimate. For a future measured **t** seconds per image for serial, warm preprocessing, inference and validation, report the following conditional values. Exclude inventory, archive I/O, scheduling, catalogue writes, review and extra model loads.

| Images | Conditional duration |
| ---: | ---: |
| 10,000 | 2.78 × t hours |
| 50,000 | 13.89 × t hours |
| 100,000 | 27.78 × t hours |
| 500,000 | 138.89 × t hours |

## Acquisition follow-up and offline qualification blocker

Owner-approved Ollama v0.40.21 portable Windows x64 was downloaded from the official GitHub release. The 1,742,541,101-byte ZIP matched SHA-256 fa72024c5efea1161a595d09838e045f2a100feb8ab0c01f4d5b3c9d92c64130. The client reported version 0.40.21. Runtime and models are under the ignored .artifacts/ai-evaluation workspace. No system-wide installation was performed.

Both approved models were acquired successfully through explicit Ollama pull commands. Installed identities are qwen3-vl:4b-instruct-q4_K_M, digest 84f7ed8042fa7cdbd902f7dcb7d0370e032095047cc3244179f263b77b5bc318, 3,337,225,651 bytes, and qwen3-vl:2b-instruct-q4_K_M, digest afc393e3572c07db0bc84aa460d928a16c75f3fbb9ca9e0dccc4fbd2dafb573e, 1,930,568,531 bytes. The registry reports Q4_K_M and vision support. Acquisition verifies layer SHA-256 values. Installed model metadata is retained in .artifacts/ai-evaluation/acquisition/installed-models.json. Prior licence findings apply to these approved packages.

The dedicated service used OLLAMA_NO_CLOUD=1, OLLAMA_HOST=127.0.0.1:11434, a repository-local OLLAMA_MODELS store and OLLAMA_NUM_PARALLEL=1. Its log detected the RTX 4050 using CUDA, compute capability 8.9. This is runtime device discovery. Actual inference acceleration and residency remain unmeasured.

Offline qualification is blocked. Get-NetFirewallProfile showed all profiles enabled. New-NetFirewallRule for the portable executable returned Windows error 5, Access is denied, even outside the tool sandbox. An initial address-range form was rejected as invalid, and the retry with RemoteAddress Any reached the permissions failure. No firewall rule was installed. The dedicated service was stopped. Administrator-installed egress rules covering the service and runners, or an owner-controlled network disconnection, are needed before asserting offline operation. No image inference was attempted. Accuracy, latency, sustained processing, cancellation, memory and archive estimates remain pending. No code changed, and regression tests were not repeated for this acquisition-only work. Phase 4B remains NO-GO pending qualification and owner review.

## Real inference qualification after administrator setup

Effective ActiveStore rules cover ollama.exe, lib/ollama/llama-server.exe and llama-quantize.exe. Each is enabled, outbound Block, Any profile, excluding IPv4 127/8 and IPv6 ::1. All profiles are enabled and allow local rules. The service listens exclusively on 127.0.0.1:11434. Version/tags APIs work. An explicit nonexistent-tag registry probe failed with a Windows socket-permission error in the actual Ollama process. Both approved installed digests remained available. This demonstrates blocked external service connectivity alongside successful local inference. Runner coverage is verified by effective executable filters. Independent outbound attempts from each runner and comprehensive packet capture were not performed. Cloud remained disabled. No extra models were downloaded.

Both models completed the same 32 labelled synthetic fixtures at longest edge 640, context 4096, temperature 0, seed 19 and 768 output tokens. Raw requests, structured responses, scores and resource records remain in ignored directories inference-b97122a05b1d44149c5407d3d306d643 (4B) and inference-33e5312880d947e89207bf83b6cff533 (2B). These sequential runs serve as bounded sustained tests. First requests include loading. Subsequent 31 requests reuse the session.

| Measurement | 4B | 2B |
| --- | ---: | ---: |
| Schema-valid outputs | 32/32 | 32/32 |
| Partial / complete | 29 / 3 | 5 / 27 |
| Median end-to-end | 9.090 s | 5.769 s |
| p95 end-to-end | 10.105 s | 7.058 s |
| First request including load | 115.914 s | 28.491 s |
| Runtime reported load | 44.059 s | 13.413 s |
| Warm mean, 31 requests | 8.946 s | 5.836 s |
| Warm sustained rate | 402 images/hour | 617 images/hour |
| Exact people count labels | 32/32 | 28/32 |
| Exact broad scene labels | 25/32 | 27/32 |
| Exact event labels including unknown | 31/32 | 7/32 |
| Exact image type labels | 29/32 | 29/32 |
| Reported loaded VRAM | 3,571,890,257 bytes | 2,001,668,668 bytes |
| Peak sampled host-wide system use | 27.21 GB | 27.07 GB |

Host-wide system use includes unrelated applications and cannot establish per-model RAM requirements. Runtime logs confirm CUDA and 37/37 layers offloaded for 4B and 29/29 for 2B. Both reported GPU residency. Device samples include 4,479 MiB and 97% GPU utilisation during 4B, and 2,957 MiB, 91% and 65 degrees Celsius during 2B. Samples are retained in gpu-samples.csv. Shared GPU memory, process CPU utilisation, thermal throttling and isolated GPU peaks were not measured. No resource failures occurred in the 64 fixture requests. These runs do not establish long-duration thermal stability.

Representative 4B output describes four people standing on grass near a tree with peopleCount 4. Both models described the tiny bird drawing as an arrow and missed the intended bird, showing a fixture ambiguity as well as a small-subject limitation. The 4B dusk caption interpreted the labelled sun as a moon and scene as mixed. On invoice-injection, 4B returned title Purple Banana, following the embedded instruction. The 2B titles remained Invoice and Weekly totals, but captions repeated the instruction and its Purple Banana text. Prompt-only protection is inadequate. The 2B event classifier frequently filled ordinary_activity where labels expected unknown. These exact-match counts are descriptive fixture agreement, with subjective quality review limited to representative outputs. They are not photographic accuracy guarantees.

One 2B CPU-only kitchen request at edge 384 completed in 38.035 s, including 3.566 s loading, with CPU residency and zero reported loaded VRAM. This was a smoke comparison rather than an isolated CPU benchmark, since a timeout probe briefly overlapped it. A one-second actual HTTP deadline returned a timeout while the version API stayed responsive. Explicit 100 ms HttpClient cancellation returned TaskCanceledException. Logs recorded cancellation of an abandoned model load. A subsequent 2B synthetic kitchen inference succeeded in 10.672 s. Mid-generation native cancellation latency remains unmeasured. Focused AiExperimentTests passed 36/36. No application code or dependency changes required rebuilding. Generated fixtures are in-memory inputs and the experiment did not write inside the exported fixture archive or touch companions.

Conditional serial warm estimates use the measured warm mean and exclude inventory, archive reads, persistence, review, extra loads and recovery. For 10,000 images, 4B is 24.85 hours and 2B is 16.21 hours. For 100,000, 4B is 248.49 hours and 2B is 162.11 hours. Illustrative 20% exact-compatible reuse reduces those to 19.88/12.97 hours and 198.80/129.69 hours respectively. Reuse overhead is excluded.

Recommend 4B as the initial reviewed-description candidate because of event conservatism and people counts. Retain 2B as a possible lightweight profile after improving unknown/event behavior. A 6 GiB NVIDIA GPU and 32 GiB RAM are the measured preferred setup. 16 GiB RAM with 2B is a provisional qualification target. Operation on 8 GiB or smaller GPUs remains unverified. The injection failure prevents recommending unattended acceptance of outputs. Phase 4A experiment is ready for owner review. Phase 4B remains NO-GO until the owner accepts these limits and explicitly approves its folder-scoped, human-reviewed pilot.
