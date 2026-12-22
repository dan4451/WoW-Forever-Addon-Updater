<img src="assets/updater.png" alt="Gold W with a central up arrow on a blue shield" width="80">

# WoW Forever Addon Updater

A portable Windows app for checking, installing and rolling back World of Warcraft Forever addons. Requires Windows with .NET Framework 4.8. Released under the [MIT license](LICENSE).

**Current test builds are unsigned.** Windows may show “Unknown publisher.” See the [Code signing policy](#code-signing-policy).

## Try the updater

1. Download the Windows ZIP from the repository’s **Releases** section or use the ZIP shared by the maintainer. Extract both files into a separate folder, outside WoW.
2. Keep `ForeverAddonUpdater.exe` and `catalog.json` together. Run the executable and confirm that the path points to the right `_forever_\Interface\AddOns` folder. Use **Choose folder** to change it.
3. Click **Check for updates**. Review the project and version before installing. No API key is required.
4. Close WoW, select one addon and click **Update selected**. Check the installed version again after restarting the updater. **Roll back** restores the previous package.

For a first test, use a **copy** of your addons. Create a folder such as `C:\WoW-Test\_forever_\Interface\AddOns`, copy one addon and its companion folders there and select that copy with **Choose folder**. The updater keeps backups and tracking data under the selected installation's `Interface\.ForeverAddonUpdater`.

## Finding your WoW installation

The updater checks Blizzard's Windows registry entries and common game folders on fixed drives. It looks for an existing `_forever_\Interface\AddOns` directory. If it finds several installations, select the one you want to manage. **Choose folder** also accepts the game directory, its `_forever_` folder or the AddOns folder itself.

The app remembers your selection in `%LOCALAPPDATA%\ForeverAddonUpdater\addons-folder.txt` after a successful scan. If the folder moves, the app checks again and asks before switching to another installation. Use `--folder` to open a different installation for one session without changing the saved path.

## Updating the app

If you have v0.1.8 or earlier, download the Windows ZIP from [GitHub Releases](https://github.com/dan4451/WoW-Forever-Addon-Updater/releases) once. Close the old app and extract both files into a folder you can write to. Keep the original executable name.

Starting with v0.1.9, the app checks this project's public GitHub releases in the background at startup. **Check for app updates** repeats the check on demand, even without a WoW installation. **Stable** is the default. Select **Beta** to include GitHub pre-releases, then check again. The channel is saved in `%LOCALAPPDATA%\ForeverAddonUpdater\channel.txt`. Changing channels never downgrades the installed app.

Review the notes, then choose **Remind me later** or **Update and restart**. The updater verifies the ZIP against the SHA-256 digest supplied by GitHub, checks the executable version and validates the catalog. A temporary helper backs up and replaces those two files. If restart fails it attempts to restore the previous files. Your addons, mappings and WoW backups stay in place. A session-only API key must be entered again after restart. If GitHub is unavailable you can keep using the app.

### Report a problem

Open a GitHub issue with the updater version from the window, the addon name, installed and offered versions, steps to reproduce and the exact message. Include whether you used an online check or a local ZIP. Crop usernames, personal paths and keys out of screenshots.

## How updates work

- **Update all** applies available updates and skips addons requiring a review. If the ZIP still reports the installed TOC version, both online update buttons ask before using a newer verified CurseForge release. **Yes** approves that addon once. **No** skips it and continues the batch. The project, file ID and checksum checks still apply.
- **Find on CurseForge** lets you search by name or enter a project ID. Check the author and filename before choosing **Track this addon**. The choice is saved in the selected installation.
- **Review install** lets you inspect an uncertain match or version before proceeding. Hover over the installed version to see when it came from the changelog or a verified release with an unchanged TOC.
- **Install ZIP** updates the selected addon. **Update all ZIPs** checks the top level of Downloads for newer compatible packages. **Install new ZIPs** adds addons whose folders do not already exist.
- The updater reads addon TOC metadata locally. Online checks can send project IDs, slugs, addon titles or folder names to CurseForge, the community proxy at `api.curse.tools` or GitHub. An optional CurseForge key can be supplied for the session using **CurseForge API key** or `CURSEFORGE_API_KEY`.
- **Matches catalog** means the version matches the saved snapshot. A live check may find a newer file later. The catalog contains metadata only. Online downloads require internet access.

## Code signing policy

Signing is pending approval. The intended arrangement is “Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/)”. The maintainer [dan4451](https://github.com/dan4451) is the committer, reviewer and designated signing approver. Outside contributions require maintainer review. Each signing request requires manual approval of the release build.

Once enabled, the release workflow will verify the Windows signature before packaging. To check a downloaded build, open the extracted executable's **Properties → Digital Signatures**, select **SignPath Foundation** and verify the signature under **Details**. The company name on the Details tab alone does not prove who signed the file. The in-app updater checks GitHub's ZIP digest and the app version. It does not enforce a publisher signature.

### Privacy policy

The app checks GitHub Releases at startup and on request. Requests include the updater version. A remote catalog is fetched if configured. Online addon checks and searches can send addon identifiers to GitHub, CurseForge or the independent [Curse.tools proxy](https://api.curse.tools/). Downloads can also contact the providers' content delivery networks. These services receive your IP address. See the privacy policies for [GitHub](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement) and [CurseForge](https://www.overwolf.com/legal/privacy/).

If you supply a CurseForge key, the app sends it only to `api.curseforge.com` and `edge.forgecdn.net`. The app keeps settings, backups and tracking files locally and has no analytics service.

### Uninstall

Close the app and delete its extracted folder. To remove saved preferences, also delete `%LOCALAPPDATA%\ForeverAddonUpdater`. Removing the app leaves installed addons in place. Keep `Interface\.ForeverAddonUpdater` if you need backups or tracking data.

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

## Publishing a release

1. Increment the version in `src/MainWindow.cs` and `src/app.manifest`. Run the test and package command above. Commit and push the changes to the default branch.
2. On GitHub, publish a release for that commit with a matching tag such as `v0.1.11`. Include the [policy link and signing status](SIGNING.md#release-notes) in the notes. Mark it as a pre-release to offer it only to **Beta** users.
3. Check **Actions → Package Windows release**. The workflow builds and tests the tagged commit on Windows. If [signing is enabled](SIGNING.md), review and approve the request in SignPath. Actions then packages the app, uploads `ForeverAddonUpdater-v0.1.11-windows.zip` for that version and compares GitHub's SHA-256 digest with the build.
4. Confirm the Windows ZIP appears under **Assets** before checking for updates. If a build failed, inspect the workflow log before retrying. The workflow leaves existing assets in place. Local builds are unsigned.

The app checks the 100 most recent releases. It requires a matching Windows ZIP and a valid GitHub digest. GitHub's automatic source archives cannot be installed as app updates.

| File or folder | Purpose |
| --- | --- |
| `src/MainWindow.cs` | Application entry point and Windows Forms interface |
| `src/` | Addon discovery, providers, ZIP handling, installation and rollback |
| `tests/` | Integration tests, desktop smoke tests and a temporary app update target |
| `build.ps1` | Builds the executable, runs tests and packages releases |
| `assets/` | Icon artwork and embedded Windows icon |
| `tools/Package-Windows.ps1` | Checks product metadata and, when enabled, the signature before packaging |
| `.github/workflows/windows-release.yml` | Automates Windows builds and uploads for published releases |
| `catalog.json` | Bundled CurseForge fallback metadata |
| `tools/Refresh-Catalog.ps1` | Regenerates the catalog for maintainers |

To update the snapshot, run `powershell -NoProfile -File .\tools\Refresh-Catalog.ps1 -Keyless` and review changes before committing. To test a different catalog, pass `--catalog` with a local file or GitHub raw URL, or set `FOREVER_UPDATER_CATALOG`.

Use four spaces for indentation. Keep test data synthetic and share only the versioned Windows ZIP with testers.
