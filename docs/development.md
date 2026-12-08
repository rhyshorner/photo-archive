# Development workflow

## Layout

| Path | Responsibility |
| --- | --- |
| `src/PhotoArchive.Application` | Dependency-free future policy and use-case assembly. Begin adding code with the first Phase 1 use case. |
| `src/PhotoArchive.Desktop` | Avalonia view, view model and composition root. `Program` wires dependencies explicitly and owns lifetime and local diagnostics. |
| `tests/PhotoArchive.ArchitectureTests` | xUnit assertions against declared production project references. Check evaluated references as well when changing build imports. |
| `docs/` | Product scope, design, ADRs, metadata and roadmap; synthetic JSON examples and actual Phase 0 verification. |

## Build

Use the SDK band specified in `global.json` and run the commands in the [README](../README.md). Dependencies use central versions and per-project NuGet lock files. After an intentional package change, restore without locked mode to update lock files, review the differences and restore again with locked mode. Normal restores use NuGet vulnerability auditing. Phase 0 excludes the transitive Avalonia build telemetry package assets so developer builds avoid running its task.

For a constrained development environment, set the dotnet CLI home, NuGet caches and temporary directory to ignored paths under `.artifacts/` before running the build. An offline restore can use a trusted local package cache as a source and temporarily skip the network advisory audit on the command line. The [verification record](phase-0-verification.md) gives the exact Phase 0 invocation.

## Test discipline

Use synthetic files and temporary directories under the repository in development and tests. Keep filesystem enumeration and mutation tests on explicitly registered fixture roots. For durable changes, exercise interruptions and replays as well as the success path. Log operation IDs and bounded counts instead of file paths or extracted fields. The foundation uses TraceSource with the local debugger/trace mechanism. Add structured logging when real jobs give it an operational use.

Review the requirements, design and phase boundary before adding a feature. Update affected ADRs and contract docs alongside implementation. Follow [repository guidance](../AGENTS.md) for approvals and archive safety.
