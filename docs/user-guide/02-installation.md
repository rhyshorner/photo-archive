# 2. Installation and first-time setup

![Installation and first-time setup in the installed PhotoArchive Engineering RC 1](images/02-installation/screen.png)

*Actual installed RC 1. Authorised test catalogue, with disposable fixture information.*

You need Windows x64, a graphical desktop and a trusted installed .NET 10 x64 runtime. .NET is a supporting Microsoft component needed to run this version. If it is missing, ask the person supplying PhotoArchive to help install the approved runtime.

1. Obtain the private **PhotoArchive-win-x64-engineering-rc-1** package from the owner. Keep the whole package together, including its installer and manifest. The manifest is the list used to check that supplied files are intact.
2. Ask your supplier to help run the packaged installer if you are unfamiliar with PowerShell. This RC uses a script installer. It has no illustrated setup wizard.
3. Choose a short installation parent folder. The installer creates a version folder inside it. Keep the workspace and photographs outside that installation folder.
4. Open the installed **app** folder in File Explorer and double-click **PhotoArchive.Desktop.exe**.
5. In the welcome screen, select **Choose folder**, choose your folder of test photographs, give the source a friendly name and decide whether to include subfolders. Select **Add folder and continue**.

**What to expect** — the source appears in your catalogue and the requested initial scan starts. Including subfolders brings in photographs inside folders beneath the one you chose. This option starts off unticked.

For someone helping with installation, open PowerShell and substitute the package location and an installation parent you have chosen.

```powershell
& 'C:\PhotoArchivePackage\Install-Windows.ps1' -Destination 'C:\PhotoArchiveApps'
```

To check that installation later, run the same command with **-VerifyOnly** added. This package is unsigned. Ask the owner to check an unexpected Windows warning or verification failure before proceeding. The tutorial does not ask you to disable Windows protections.

The Windows folder chooser was not successfully automated during tutorial preparation. The screenshot shows the genuine PhotoArchive form. Manually check that your selected folder is the intended test collection before adding it. The existing installed RC was used for this tutorial, without reinstalling it.

[Previous](01-introduction.md) · [Contents](README.md) · [Next](03-workspaces.md)
