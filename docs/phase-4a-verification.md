# Phase 4A verification and owner review

Run on 9 December 2026 Sydney time. At the start `main` and `origin/main` both pointed to `0336f4d`, with uncommitted Phase 3A/3B code, tests and documentation present. The changes were retained. No files were staged, committed or pushed. Establish a reviewed Phase 3B checkpoint before staging Phase 4A. The proposed checkpoint message is `Add canonical visual identity and perceptual similarity explorer`.

## Commands and evidence

```powershell
dotnet restore PhotoArchive.slnx --locked-mode -p:NuGetAudit=true -p:NuGetAuditMode=all
dotnet list PhotoArchive.slnx package --vulnerable --include-transitive
$env:PHOTOARCHIVE_EXIFTOOL = (Get-ChildItem .artifacts/exiftool -Filter exiftool.exe -Recurse | Select-Object -First 1).FullName
dotnet build PhotoArchive.slnx -c Debug --no-restore
dotnet test PhotoArchive.slnx -c Debug --no-build --no-restore
$verifyArtifacts = Join-Path $PWD '.artifacts/ai-evaluation/release-verification'
dotnet restore PhotoArchive.slnx --locked-mode --artifacts-path $verifyArtifacts -p:NuGetAudit=false
dotnet build PhotoArchive.slnx -c Release --no-restore --artifacts-path $verifyArtifacts
dotnet test PhotoArchive.slnx -c Release --no-build --no-restore --artifacts-path $verifyArtifacts
Get-ChildItem -Path 'src/*/*.csproj','tests/*/*.csproj','tools/*/*.csproj' -File | ForEach-Object {
    dotnet msbuild $_.FullName '-getItem:ProjectReference,PackageReference,FrameworkReference'
}
$evaluation = 'tools/PhotoArchive.AiEvaluation'
dotnet run --project $evaluation --no-build -- hardware
dotnet run --project $evaluation --no-build -- export-fixtures
dotnet run --project $evaluation --no-build -- inspect qwen3-vl:4b-instruct-q4_K_M
node .artifacts/verify-docs.cjs
git diff --check
```

- Locked restore succeeded with NuGet network access. The direct/transitive audit reported zero known vulnerable NuGet packages across six projects using the configured feeds. Separate runtime binaries and model weights remain outside that audit.
- Final Debug and Release builds each reported zero warnings and errors. Each full standard suite passed 100 tests including all 36 deterministic Phase 4A tests and all three ExifTool integrations. Each standard run skipped five opt-in scale tests and one separately gated real-runtime AI smoke test. Earlier sandboxed ExifTool verification stalled in one integration case. The isolated case and both final suites passed with the same fixture and provider outside the sandbox. The final Release build used isolated repository-local output because Windows held the ordinary test binary open for the scale run.
- Evaluated references show Application with the implicit .NET framework only. Infrastructure references Application and the existing SQLite and Skia packages. Desktop references Application and Infrastructure plus its existing Avalonia packages. The console references Application and Infrastructure and adds no direct package.
- Hardware returned a local CPU, memory, GPU/driver and storage snapshot. Windows CIM was unavailable under the session's permissions. The tool used CPU registry entries, OS APIs, .NET intrinsics, NVIDIA's query utility and display driver registry entries. [Recorded hardware](phase-4a-model-evaluation.md#development-machine)
- The fixture manifest recorded 32 distinct source SHA-256 values and 32 distinct prepared model inputs. A second export produced the same source and input identities for all 32 fixtures. Visual checks sampled both injection images, a celebration and a portrait-oriented car.
- The loopback test double exercised successful, partial and invalid structured responses, service/model unavailability, timeout, cancellation, unsupported capability and hardware, resource exhaustion, provider failure, digest drift and redirect handling. It checked that the request omitted tools and used the CPU setting when requested. The integrity test checked original JPEG and companion bytes and the archive directory inventory.
- The existing documentation checker accepted two metadata examples, rejected five invalid examples and verified local Markdown links and code fences. `git diff --check` passed.

## Prior-phase scale regressions

The existing scale tests were enabled separately against the ordinary Release desktop binary. They use fresh synthetic repository fixtures and verify existing behavior. Their shared test run overlaps workloads, so elapsed times from this run are unsuitable for isolated comparative performance claims.

```powershell
$fixtureDesktop = Join-Path $PWD 'src/PhotoArchive.Desktop/bin/Release/net10.0/PhotoArchive.Desktop.exe'
$env:PHOTOARCHIVE_BENCHMARK = '1'
$env:PHOTOARCHIVE_BENCHMARK_DESKTOP = $fixtureDesktop
$env:PHOTOARCHIVE_METADATA_BENCHMARK = '1'
$env:PHOTOARCHIVE_METADATA_DESKTOP = $fixtureDesktop
$env:PHOTOARCHIVE_BINARY_BENCHMARK = '1'
$env:PHOTOARCHIVE_BINARY_DESKTOP = $fixtureDesktop
$env:PHOTOARCHIVE_VISUAL_BENCHMARK = '1'
$env:PHOTOARCHIVE_VISUAL_DESKTOP = $fixtureDesktop
dotnet test tests/PhotoArchive.InventoryTests -c Release --no-build --no-restore --filter 'FullyQualifiedName~InventoryBenchmark|FullyQualifiedName~MetadataBenchmark|FullyQualifiedName~BinaryBenchmark|FullyQualifiedName~VisualBenchmark' --logger 'console;verbosity=normal'
```

All five passed. The run reported 12 min 56 s for the 100,000-file inventory, 11 min 41 s for metadata, 13 min 7 s for binary identity, 1 min 40 s for the visual image workflow and 9 min 36 s for the 100,000-fingerprint catalogue. Earlier Phase 3B performance records retain their original workload conditions. [Phase 3B measurements](phase-3b-verification.md)

## Runtime qualification pending

The harness reported `ProviderUnavailable` at the configured loopback endpoint and rejected a run without the offline-service attestation. No owner-approved runtime or model was installed or downloaded. The real-runtime integration smoke test is opt-in and remains pending. Genuine inference, backend verification, constrained decoding qualification, model accuracy, representative real outputs, latency, runtime cancellation, peak VRAM and a CPU/GPU comparison remain pending. Archive throughput is conditional on future measurements. The deterministic provider double produced a schema-valid `Cup` description, a partial result with a null field and invalid output categories for malformed JSON and truncation. These exercise code paths only. Dedicated-service process isolation and whole-service egress require separate verification after acquisition.

Retain physical USB/SMB, case-sensitive NTFS and broader format/decoder qualification, including native decoder isolation, as previous acceptance items. [Phase 3B verification](phase-3b-verification.md)

## Owner acceptance and next phase

1. Verify the Phase 3B checkpoint and approve acquisition of the pinned portable runtime and the first Qwen model pair. Confirm the digest, licences, disk budget and controlled acquisition network. [Acquisition details](phase-4a-model-evaluation.md#owner-acquisition-decision)
2. Verify the dedicated offline service, execute approved synthetic cold/warm CPU and accelerated trials and record reproducible provenance, resource use, responsiveness, cancellation and timeout behavior. Review valid and invalid outputs, object omissions, false claims, injection fixtures and quality against the rubric.
3. Approve Phase 4A based on genuine evidence. Suggested Phase 4A commit message after review is `Add fixture-only local AI evaluation harness`.
4. **NO-GO for Phase 4B** until acquisition, labelled inference, performance, egress and owner review are complete. Proposed Phase 4B scope is a bounded, explicitly approved structured-description pilot with private typed candidate evidence, human review, revision fencing and retry/recovery through the existing durable queue. Further AI capabilities have separate phase gates.

## Acquisition follow-up and offline qualification blocker

Owner-approved Ollama v0.40.21 portable Windows x64 was downloaded from the official GitHub release. The 1,742,541,101-byte ZIP matched SHA-256 fa72024c5efea1161a595d09838e045f2a100feb8ab0c01f4d5b3c9d92c64130. The client reported version 0.40.21. Runtime and models are under the ignored .artifacts/ai-evaluation workspace. No system-wide installation was performed.

Both approved models were acquired successfully through explicit Ollama pull commands. Installed identities are qwen3-vl:4b-instruct-q4_K_M, digest 84f7ed8042fa7cdbd902f7dcb7d0370e032095047cc3244179f263b77b5bc318, 3,337,225,651 bytes, and qwen3-vl:2b-instruct-q4_K_M, digest afc393e3572c07db0bc84aa460d928a16c75f3fbb9ca9e0dccc4fbd2dafb573e, 1,930,568,531 bytes. The registry reports Q4_K_M and vision support. Acquisition verifies layer SHA-256 values. Installed model metadata is retained in .artifacts/ai-evaluation/acquisition/installed-models.json. Prior licence findings apply to these approved packages.

The dedicated service used OLLAMA_NO_CLOUD=1, OLLAMA_HOST=127.0.0.1:11434, a repository-local OLLAMA_MODELS store and OLLAMA_NUM_PARALLEL=1. Its log detected the RTX 4050 using CUDA, compute capability 8.9. This is runtime device discovery. Actual inference acceleration and residency remain unmeasured.

Offline qualification is blocked. Get-NetFirewallProfile showed all profiles enabled. New-NetFirewallRule for the portable executable returned Windows error 5, Access is denied, even outside the tool sandbox. An initial address-range form was rejected as invalid, and the retry with RemoteAddress Any reached the permissions failure. No firewall rule was installed. The dedicated service was stopped. Administrator-installed egress rules covering the service and runners, or an owner-controlled network disconnection, are needed before asserting offline operation. No image inference was attempted. Accuracy, latency, sustained processing, cancellation, memory and archive estimates remain pending. No code changed, and regression tests were not repeated for this acquisition-only work. Phase 4B remains NO-GO pending qualification and owner review.

## Administrator setup scripts

Set-RuntimeIsolation.ps1 and Remove-RuntimeIsolation.ps1 under tools/PhotoArchive.AiEvaluation provide scoped setup and removal. Setup discovers portable EXEs, checks elevation before mutation, blocks non-loopback IPv4/IPv6 destinations across profiles and updates named PhotoArchive rules idempotently. Removal targets the PhotoArchive group/name prefix. PowerShell parser validation and git diff --check passed. The current process is not an administrator. Script execution is also disabled by the current PowerShell policy. The owner must run setup from an elevated session with an execution policy permitting reviewed local scripts. Effective firewall rules and process-specific blocking remain unverified until setup completes. Real inference qualification remains pending. This session did not repeat acquisition or builds.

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
