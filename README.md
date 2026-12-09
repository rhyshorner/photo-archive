# PhotoArchive

PhotoArchive is a local-first desktop application for cataloguing and searching large photographic archives. Portable descriptions and tags belong with each photograph, in the image or a companion XMP sidecar. The local catalogue indexes those fields and retains private and operational state.

PhotoArchive provides read-only inventory and metadata extraction on Windows x64. Register an explicit directory in **Storage sources**, select it, then choose **Start scan**. **Jobs** shows durable progress and controls. **Inventory** lists filename-extension candidates with filters and pagination.

For metadata extraction, configure a trusted local [ExifTool installation](docs/phase-2-metadata.md#setup-and-provider-choice). Once discovery completes, select a source and choose **Extract metadata**. Select an inventory item and choose **Inspect metadata** to see existing observations, raw evidence and conflicts. Extraction leaves images and sidecars intact.

Select **Hash current revisions** for each registered source to establish SHA-256 identities. **Duplicates** shows matching byte streams, their independent occurrences and previously verified unavailable or missing paths. Logical redundant bytes count paths and their lengths. [Binary identity and group semantics](docs/phase-3a-binary-identity.md)

Phase 4A provides a separate developer harness for local model evaluation on labelled synthetic fixtures. Model acquisition requires owner approval. [Developer workflow](docs/development.md#local-ai-evaluation)

## Build and run

Install the .NET 10 SDK in the 10.0.400 feature band and run these commands from the repository root.

```powershell
dotnet restore PhotoArchive.slnx --locked-mode
dotnet build PhotoArchive.slnx --no-restore
dotnet test PhotoArchive.slnx --no-build --no-restore
dotnet run --project src/PhotoArchive.Desktop --no-build --no-restore
```

Run the shell on Windows x64 with a graphical session. The catalogue and diagnostics live in `%LOCALAPPDATA%/PhotoArchive`. For development, launch with an explicit repository-local workspace and register only synthetic fixture folders.

```powershell
dotnet run --project src/PhotoArchive.Desktop --no-build --no-restore -- --workspace (Join-Path $PWD '.artifacts/demo-catalogue')
```

## Project guide

- [Requirements and MVP](docs/requirements.md)
- [Architecture](docs/architecture.md)
- [Phase 1 inventory design, formats and safety](docs/phase-1-inventory.md)
- [Phase 2 metadata design, provider and formats](docs/phase-2-metadata.md)
- [Phase 3A binary identity and exact duplicates](docs/phase-3a-binary-identity.md)
- [Phase 3B canonical visual identity and perceptual similarity](docs/phase-3b-visual-identity.md)
- [Metadata contract and standards mappings](docs/metadata.md)
- [Architecture decision records](docs/decisions.md)
- [Technology evaluation](docs/technology.md)
- [Roadmap, phase gates and acceptance criteria](docs/roadmap.md)
- [Developer workflow](docs/development.md)
- [Phase 0 verification](docs/phase-0-verification.md)
- [Phase 1 verification and performance](docs/phase-1-verification.md)
- [Phase 2 verification and performance](docs/phase-2-verification.md)
- [Phase 3A verification and performance](docs/phase-3a-verification.md)
- [Phase 3B verification and performance](docs/phase-3b-verification.md)
- [Phase 4A local AI infrastructure](docs/phase-4a-ai-infrastructure.md)
- [Phase 4A runtime and model evaluation](docs/phase-4a-model-evaluation.md)
- [Phase 4A verification and owner review](docs/phase-4a-verification.md)
- [Repository guidance](AGENTS.md)

Source code is distributed under the [MIT license](LICENSE).

Local semantic image/text search is available after folder-scoped embedding generation with the approved CLIP model. See the Phase 4C section in [developer instructions](docs/development.md#phase-4c-model-measurements-and-manual-acceptance).
