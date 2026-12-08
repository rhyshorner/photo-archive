# PhotoArchive

PhotoArchive is a local-first desktop application for cataloguing and searching large photographic archives. Portable descriptions and tags belong with each photograph, in the image or a companion XMP sidecar. The local catalogue indexes those fields and retains private and operational state.

Phase 1 adds a Windows x64, read-only inventory. Register an explicit directory in **Storage sources**, select it, then choose **Start scan**. **Jobs** shows durable progress and controls. **Inventory** lists filename-extension candidates with filters and pagination. Candidate discovery reads filesystem attributes and preserves the registered archive.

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
- [Metadata contract and standards mappings](docs/metadata.md)
- [Architecture decision records](docs/decisions.md)
- [Technology evaluation](docs/technology.md)
- [Roadmap, phase gates and acceptance criteria](docs/roadmap.md)
- [Developer workflow](docs/development.md)
- [Phase 0 verification](docs/phase-0-verification.md)
- [Phase 1 verification and performance](docs/phase-1-verification.md)
- [Repository guidance](AGENTS.md)

Source code is distributed under the [MIT license](LICENSE).
