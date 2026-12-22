# PhotoArchive

PhotoArchive is a local-first desktop application for cataloguing and searching large photographic archives. Portable descriptions and tags belong with each photograph, in the image or a companion XMP sidecar. The local catalogue indexes those fields and retains private and operational state.

PhotoArchive Engineering RC 1 is the owner-accepted baseline for controlled private evaluation at repository checkpoint `670e404`. The programme now focuses on owner acceptance, defect correction and release qualification. Engineering RC 2 is the subsequent private evaluation build with corrected identity association retrieval and clearer preview actions, settings and processing feedback. The desktop provides a photo explorer with combined lexical and semantic search, inventory, offline geographic browsing, duplicate review, local descriptions/OCR, recurring-person review, named people and event management. Basic discovery works without optional model weights. The guided first-run flow and Workspace settings support choosing local sources and configuring installed capabilities.

Archive management supports reviewed compatible XMP companions, virtual albums, organised copies, bounded embedded JPEG copies including qualified packet expansion, original JPEG packet updates and restricted NTFS relocation within or between registered archives on the same volume. Each original-file operation requires explicit saved-plan approval, an independently verified backup and a recoverable journal. Other storage or file profiles retain copy and compatible companion options. Read the [Windows engineering release candidate and owner acceptance guide](docs/release.md) and [programme checkpoint](docs/programme.md) for current capabilities, outstanding work, setup and limitations.

Start with the [illustrated beginner tutorial](docs/user-guide/README.md) for installation, quick start and everyday workflows.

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
