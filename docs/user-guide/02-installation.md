# 2. Installation and first-time setup

You need Windows x64, a graphical desktop and a trusted installed .NET 10 x64 runtime. .NET is a supporting Microsoft component needed to run this version. If it is missing, ask the person supplying PhotoArchive to help install the approved runtime.

1. Obtain the private **PhotoArchive for Windows x64** package from the owner. Keep the whole package together, including its installer and manifest. The manifest is the list used to check that supplied files are intact.
2. Ask your supplier to help run the packaged installer if you are unfamiliar with PowerShell. The installer verifies the package and installed files against the manifest.
3. Choose a short installation parent folder. The installer creates a version folder inside it. Keep the workspace and photographs outside that installation folder.
4. For a trial, launch the executable with an explicit new workspace. The example below uses a separate folder for the catalogue and settings.
5. Select **Continue**, choose a folder and give it a name. Subfolders start off. Add other folders if needed. Review the optional features and tools, then select **Finish setup**. Choose **Discover and browse** to list your photographs.

**What to expect** — the source appears in your catalogue and the requested initial scan starts. Check the folder in the Windows chooser. Keep the workspace outside your test photographs and backup folder.

First setup selects all seven optional features. Untick any you do not want. **Select all** restores the selection. These choices determine which tools setup checks and the initial processing plan. Downloads and processing require separate actions.

Closing setup saves a draft. Use **Resume setup** to continue. On subsequent setup visits, **Finish later** saves a draft and **Skip setup** discards it. **Finish setup** registers the folders and activates verified choices. **Discover and browse** lists the selected photographs. You can also choose **Review processing plan** for the first folder or **Browse without discovery**. Analysis requires **Start processing** and the applicable private processing confirmation.

For someone helping with installation, open PowerShell and substitute the package location and an installation parent you have chosen.

```powershell
& 'C:\PhotoArchivePackage\Install-Windows.ps1' -Destination 'C:\PhotoArchiveApps'
& 'C:\PhotoArchiveApps\PhotoArchive-engineering-rc-6\app\PhotoArchive.Desktop.exe' --workspace 'C:\PhotoArchiveTrial\catalogue'
```

To check that installation later, run the installer command with **-VerifyOnly** added. This package is unsigned. Ask the owner to check an unexpected Windows warning or verification failure before proceeding. The tutorial does not ask you to disable Windows protections.

[Previous](01-introduction.md) · [Contents](README.md) · [Next](03-workspaces.md)
