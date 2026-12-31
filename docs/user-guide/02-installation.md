# 2. Installation and first-time setup

You need Windows x64, a graphical desktop and a trusted installed .NET 10 x64 runtime. .NET is a supporting Microsoft component needed to run this version. If it is missing, ask the person supplying PhotoArchive to help install the approved runtime.

1. Obtain the private **PhotoArchive-win-x64-engineering-rc-6** package from the owner. Keep the whole package together, including its installer and manifest. The manifest is the list used to check that supplied files are intact.
2. Ask your supplier to help run the packaged installer if you are unfamiliar with PowerShell. This RC uses a script installer. It has no illustrated setup wizard.
3. Choose a short installation parent folder. The installer creates a version folder inside it. Keep the workspace and photographs outside that installation folder.
4. For a trial, launch the executable with an explicit new workspace. The example below uses a separate folder for the catalogue and settings.
5. Select **Continue**, choose a folder and give it a name. Subfolders start off. Add other folders if needed. Check optional features, review your choices and select **Open photograph gallery**. **Finish later** saves the folder list for next time.

**What to expect** — the source appears in your catalogue and the requested initial scan starts. Check the folder in the Windows chooser. Keep the workspace outside your test photographs and backup folder.

**Select minimal** keeps browsing, filename search and duplicate checks. **Select all** checks every optional feature. Change individual choices or choose **Clear selection**. Feature choices determine which tools setup checks.

**Finish later** or closing setup saves a draft. Choose **Resume setup** in the gallery to recheck staged tools. **Skip setup** discards the draft. **Open photograph gallery** runs only the checked discovery and camera steps. **Prepare processing** registers the folders and opens a plan for the first folder. Choose **Start processing** in that plan to run it.

For someone helping with installation, open PowerShell and substitute the package location and an installation parent you have chosen.

```powershell
& 'C:\PhotoArchivePackage\Install-Windows.ps1' -Destination 'C:\PhotoArchiveApps'
& 'C:\PhotoArchiveApps\PhotoArchive-engineering-rc-6\app\PhotoArchive.Desktop.exe' --workspace 'C:\PhotoArchiveTrial\catalogue'
```

To check that installation later, run the installer command with **-VerifyOnly** added. This package is unsigned. Ask the owner to check an unexpected Windows warning or verification failure before proceeding. The tutorial does not ask you to disable Windows protections.

[Previous](01-introduction.md) · [Contents](README.md) · [Next](03-workspaces.md)
