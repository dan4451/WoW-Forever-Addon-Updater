# WoW Forever Addon Updater

A portable Windows app for checking, installing and rolling back World of Warcraft Forever addons. This is a test build for Windows with .NET Framework 4.8. The executable is unsigned.

## Try the updater

1. Download the Windows ZIP from the repository’s **Releases** section or use the ZIP shared by the maintainer. Extract both files into a separate folder, outside WoW.
2. Keep `ForeverAddonUpdater.exe` and `catalog.json` together. Run the executable and confirm that the path points to the right `_forever_\Interface\AddOns` folder. Use **Choose folder** to change it.
3. Click **Check for updates**. Review the project and version before installing. No API key is required.
4. Close WoW, select one addon and click **Update selected**. Check the installed version again after restarting the updater. **Roll back** restores the previous package.

For a first test, use a **copy** of your addons. Create a folder such as `C:\WoW-Test\_forever_\Interface\AddOns`, copy one addon and its companion folders there and select that copy with **Choose folder**. The updater keeps backups and tracking data under the selected installation's `Interface\.ForeverAddonUpdater`.

### Report a problem

Open a GitHub issue with the updater version from the window, the addon name, installed and offered versions, steps to reproduce and the exact message. Include whether you used an online check or a local ZIP. Crop usernames, personal paths and keys out of screenshots.

## How updates work

- **Update all** applies available updates and skips addons requiring a review. If the ZIP still reports the installed TOC version, both online update buttons ask before using a newer verified CurseForge release. **Yes** approves that addon once. **No** skips it and continues the batch. The project, file ID and checksum checks still apply.
- **Find on CurseForge** lets you search by name or enter a project ID. Check the author and filename before choosing **Track this addon**. The choice is saved in the selected installation.
- **Review install** lets you inspect an uncertain match or version before proceeding. Hover over the installed version to see when it came from the changelog or a verified release with an unchanged TOC.
- **Install ZIP** updates the selected addon. **Update all ZIPs** checks the top level of Downloads for newer compatible packages. **Install new ZIPs** adds addons whose folders do not already exist.
- The updater reads addon TOC metadata locally. Online checks can send project IDs, slugs, addon titles or folder names to CurseForge, the community proxy at `api.curse.tools` or GitHub. An optional CurseForge key can be supplied for the session using **CurseForge API key** or `CURSEFORGE_API_KEY`.
- **Matches catalog** means the version matches the saved snapshot. A live check may find a newer file later. The catalog contains metadata only. Online downloads require internet access.

## Build and test

Use Windows PowerShell 5.1 and .NET Framework 4.8. The build uses the included 64-bit C# compiler and Windows Forms. No package restore is required. Run these commands from the project root.

```powershell
# Build into dist
powershell -NoProfile -File .\build.ps1

# Run the test suite and create a two-file ZIP in releases
powershell -NoProfile -File .\build.ps1 -Test -Package

# Launch against an empty temporary installation
$testRoot = Join-Path $env:TEMP ("WoW-Test-" + [guid]::NewGuid() + "\_forever_")
New-Item -ItemType Directory -Path (Join-Path $testRoot "Interface\AddOns") -Force
.\dist\ForeverAddonUpdater.exe --folder $testRoot
```

The suite uses temporary addon fixtures and simulated provider responses. It also performs a read-only scan if it detects a local Forever installation.

| File or folder | Purpose |
| --- | --- |
| `src/MainWindow.cs` | Application entry point and Windows Forms interface |
| `src/` | Addon discovery, providers, ZIP handling, installation and rollback |
| `tests/PrototypeTests.cs` | Integration tests and desktop smoke tests |
| `build.ps1` | Builds the executable, runs tests and packages releases |
| `catalog.json` | Bundled CurseForge fallback metadata |
| `tools/Refresh-Catalog.ps1` | Regenerates the catalog for maintainers |

To update the snapshot, run `powershell -NoProfile -File .\tools\Refresh-Catalog.ps1 -Keyless` and review changes before committing. To test a different catalog, pass `--catalog` with a local file or GitHub raw URL, or set `FOREVER_UPDATER_CATALOG`.

Use four spaces for indentation. Keep test data synthetic and share only the versioned Windows ZIP with testers.
