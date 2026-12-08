# PhotoArchive

PhotoArchive is a local-first desktop application for cataloguing and searching large photographic archives. Portable descriptions and tags belong with each photograph, in the image or a companion XMP sidecar. The local catalogue indexes those fields and retains private and operational state.

Phase 0 provides an Avalonia desktop shell and architecture specifications. The shell opens without accessing an archive or configuring any service.

## Build and run

Install the .NET 10 SDK in the 10.0.400 feature band and run these commands from the repository root.

```powershell
dotnet restore PhotoArchive.slnx --locked-mode
dotnet build PhotoArchive.slnx --no-restore
dotnet test PhotoArchive.slnx --no-build --no-restore
dotnet run --project src/PhotoArchive.Desktop --no-build --no-restore
```

Run the shell on a supported desktop with a graphical session. The Phase 0 build and automated tests target Windows x64 first. Linux and macOS are candidates for subsequent validation.

## Project guide

- [Requirements and MVP](docs/requirements.md)
- [Architecture](docs/architecture.md)
- [Metadata contract and standards mappings](docs/metadata.md)
- [Architecture decision records](docs/decisions.md)
- [Technology evaluation](docs/technology.md)
- [Roadmap, phase gates and acceptance criteria](docs/roadmap.md)
- [Developer workflow](docs/development.md)
- [Phase 0 verification](docs/phase-0-verification.md)
- [Repository guidance](AGENTS.md)

Source code is distributed under the [MIT license](LICENSE).
