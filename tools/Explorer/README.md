# Optional File Explorer integration

The regular viewer works without registration. Build the optional package from the repository root on Windows x64 with the .NET 8 SDK. The published package needs the x64 .NET 8 Desktop Runtime. Keep all published files together in a stable directory.

```powershell
dotnet publish tools/Explorer -c Release --no-self-contained -o publish/Explorer
$script = '.\publish\Explorer\Explorer.ps1'
```

## Install or remove a feature

Run the desired commands in 64-bit PowerShell as the user who will use STPViewer. Add `-WhatIf` to preview an action. Either switch works alone or together with the other.

```powershell
& $script Install -OpenWith
& $script Install -Thumbnails
```

- **Open with** registers STPViewer for `.step`, `.stp` and `.stl` under the current user's `Software\Classes` and `Software\RegisteredApplications`. Choose the default for each extension in Windows **Settings → Apps → Default apps**. The script leaves extension defaults and `UserChoice` alone. To use another copy of the viewer, pass `-ViewerPath 'C:\My Apps\STPViewer.exe'` on both install and removal.
- **Thumbnails** registers the x64 COM provider for these extensions. The script checks the selected entries before writing and stops if a different handler is registered under an extension for this user or machine. It leaves Windows thumbnail process isolation enabled.

Before moving, replacing or deleting this folder, choose another default app if needed and remove the features you installed from the original directory.

```powershell
& $script Remove -OpenWith -Thumbnails
```

Removal preserves unrelated entries. If another installation owns the viewer command or COM server path, use that installation's script to remove it first.

## Preview limits

The provider reads the Shell stream and passes a temporary copy in `LocalAppDataLow` to the viewer's file-based importer. It deletes the copy after import, including when parsing fails. A software renderer draws the mesh on a transparent background. No viewer window is opened.

To limit work while browsing, previews accept up to 4 MiB of STEP or 32 MiB of STL data, render at most 512 × 512 pixels, and stop if the projected triangle bounding boxes exceed 40 million pixels in total. Invalid, empty or overly expensive models fall back to a file icon. These limits apply only to previews.

## Verification

After publishing, run both checks from the repository root. The first generates models in memory and on disk and exercises the provider directly. The second runs the registration logic under a disposable `HKCU\Software\STPViewer-Test-…` key. Neither check registers a Shell handler or changes defaults.

```powershell
dotnet run --project tools/ExplorerTests -c Release
.\tools\Explorer\Test-Explorer.ps1 -PublishDir .\publish\Explorer
```

For a manual check, install the desired components, open a folder of small STEP and STL files in **Large icons** view and check that Explorer allows thumbnails. Use **Open with → STPViewer** on a path containing spaces and verify the previous default still works. Remove the components and check with newly named files, since Explorer can cache thumbnails and application choices.
