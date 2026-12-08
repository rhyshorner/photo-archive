# Phase 0 verification

Run on 8 December 2026 Sydney time, on Windows x64 with .NET SDK 10.0.400 and runtime 10.0.11. Verification used repository files and synthetic metadata examples.

## Executed .NET checks

The session pointed `DOTNET_CLI_HOME`, `NUGET_PACKAGES`, `NUGET_HTTP_CACHE_PATH`, `NUGET_PLUGINS_CACHE_PATH`, `NUGET_SCRATCH`, `TEMP` and `TMP` at ignored paths under `.artifacts/`. The existing NuGet package cache was read as a feed and restored packages were written to the repository-local cache.

```powershell
$cache = Join-Path $env:USERPROFILE '.nuget/packages'
dotnet restore PhotoArchive.slnx --source https://api.nuget.org/v3/index.json --source $cache --ignore-failed-sources
dotnet restore PhotoArchive.slnx --locked-mode --source $cache -p:NuGetAudit=false
dotnet build PhotoArchive.slnx --no-restore -t:Rebuild
dotnet test PhotoArchive.slnx --no-build --no-restore
Get-ChildItem src,tests -Recurse -Filter *.csproj | ForEach-Object {
    dotnet msbuild $_.FullName '-getItem:ProjectReference,PackageReference,FrameworkReference'
}
```

| Check | Actual result |
| --- | --- |
| Restore with online advisory feed | Failed with NU1900. The service index was inaccessible. |
| Offline locked restore | Passed for all three projects from the local cache. Network vulnerability auditing remains unverified. The audit override was limited to offline verification commands. |
| Debug rebuild | Passed, 0 warnings and 0 errors. An earlier build failed because Avalonia's transitive telemetry task tried to write outside the workspace. The final project excludes its assets, and the generated NuGet files contain no import for its targets. |
| Tests | 2 passed, 0 failed, 0 skipped. |
| Evaluated dependencies | Desktop → Application is the only project reference. Application has no package references and only the implicit .NET runtime framework. The test project references the test packages and copies project files for inspection. |
| Native Windows shell | Launched the Debug executable with `Start-Process -WindowStyle Hidden`. The process reached its message loop, exposed a top-level `PhotoArchive` window, and exited with code 0 after `WM_CLOSE`. No visual review was performed. |

## Documentation and contract checks

The documentation was reviewed against the brief and across the requirements, architecture, ADRs, metadata contract and phase gates. Mermaid diagrams received source review. Rendering was outside the verification performed.

Ran `node .artifacts/verify-docs.cjs` using a temporary repository-local check. Both examples satisfied the exercised schema rules and their evidence and model run references resolved. Five negative cases were rejected, covering an unsupported version, wrong field type, missing review, a non-null unknown value and an unexpected embeddings field. All relative Markdown links resolved and code fences were balanced. An attempt to install an independent JSON Schema validator failed because PyPI was unreachable.

`git diff --check` passed. `git status --short --branch` reported a modified README and new foundation files on `main`. The changes are unstaged and uncommitted.

## Open risks and Phase 1 gate

| Risk | Consequence and next validation |
| --- | --- |
| Source identity, mapped shares and reconnects | Incorrect binding can hide real files or mark healthy items missing. Establish source comparison and offline transition rules using synthetic roots, including mount replacement. |
| SQLite writer throughput and restart | Queue and inventory concurrency may cause contention or inconsistent checkpoints. Test resolved bundle capabilities, bounded batching, recovery and read latency with representative synthetic scale. |
| Archive metadata interoperability | Legacy encodings, RAW companions and conflicting third-party mappings can drop information. Validate extraction with format fixtures and hold publication until interoperability and fault injection pass. |
| Backup and replacement guarantees | Storage may give weak atomicity or durability. Qualify each target type and verify backups and journal reconciliation before enabling a writer. |
| Hardware, model and dataset costs | Local throughput and suburb coverage are unknown. Select target platforms and baseline hardware, then measure capabilities and review redistribution for individual components. |
| Private workspace and retention | Encryption, biometric retention and private backup strategy require owner decisions before sensitive data handling ships. |
| Distribution and package audit | Validate accessibility, packaging, dependency vulnerability auditing and notices on release targets. Phase 0 only verifies Windows x64 behaviour. |

**Recommendation: GO for owner-approved Phase 1.** Begin with Windows x64 source registration and read-only, persistent inventory against synthetic fixtures. Include durable pause, resume, cancellation, incremental refresh and disconnect/restart tests. Record source identity and concurrency findings before extending format coverage. Phase 1 begins only after owner review.
