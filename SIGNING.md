# Windows release signing

**Status** — The project is preparing to apply. Leave `SIGNPATH_ENABLED` unset until SignPath has approved the project and configured its certificate. Local builds are always unsigned.

## Apply as the repository owner

1. Push the MIT license, README, icon and workflow to the public default branch. Confirm that GitHub displays the license, the [Code signing policy](README.md#code-signing-policy) and a downloadable Windows release. Add the policy link to the download page.
2. Review the [Foundation terms](https://signpath.org/terms.html). Confirm the listed roles and enable multi-factor authentication for all team members on GitHub and SignPath. Review contributions from outside the team before merging.
3. Complete the [SignPath Foundation application](https://signpath.org/apply) with your own contact information. Use the following project information.

| Project detail | Value |
| --- | --- |
| Name | WoW Forever Addon Updater |
| Repository | https://github.com/dan4451/WoW-Forever-Addon-Updater |
| Windows downloads | https://github.com/dan4451/WoW-Forever-Addon-Updater/releases |
| Policy | https://github.com/dan4451/WoW-Forever-Addon-Updater#code-signing-policy |
| License | MIT |
| Description | Portable Windows Forms utility for discovering, checking, updating and rolling back World of Warcraft Forever addons. It also checks GitHub for updates to itself. |
| Build | GitHub-hosted Windows runner, .NET Framework 4.8, C# compiler, PowerShell and automated tests |
| Signing scope | Only the project's own `ForeverAddonUpdater.exe`. Addons and third-party downloads are excluded. |

## After approval

Follow the [SignPath GitHub guide](https://docs.signpath.io/trusted-build-systems/github) for the approved organization.

1. Grant the SignPath GitHub App access to this repository. Restrict signing to the release workflow, the project repository and approved release tags. Require manual approval. Use a submitter token with no approval authority.
2. Configure the default artifact as a ZIP containing just `ForeverAddonUpdater.exe` at its root. Configure Authenticode signing for that file. Enforce the product name `WoW Forever Addon Updater` and matching product and file versions in the SignPath artifact metadata restrictions. Tag `v0.1.11`, for example, corresponds to `0.1.11.0`.
3. In the repository's **Settings → Secrets and variables → Actions**, add the following entries. Keep the token out of source control, screenshots and chat.

| Kind | Name | Value |
| --- | --- | --- |
| Secret | `SIGNPATH_API_TOKEN` | SignPath submitter API token |
| Variable | `SIGNPATH_ORGANIZATION_ID` | Approved organization ID |
| Variable | `SIGNPATH_PROJECT_SLUG` | Project slug |
| Variable | `SIGNPATH_SIGNING_POLICY_SLUG` | Production signing policy slug |
| Variable | `SIGNPATH_ENABLED` | Set to `true` last |

4. Publish a fresh beta tag. Compare the signing request with the release commit, workflow run and version, then approve it in SignPath within one hour. If verification or signing fails, the job stops before uploading the ZIP. Inspect the failure and retry the job after fixing the cause.
5. Download and extract the release ZIP. Run `Get-AuthenticodeSignature -LiteralPath .\ForeverAddonUpdater.exe` in its folder and check for **Valid** and **SignPath Foundation**. Verify an update from the previous version. Once confirmed, replace the pending status in this file and README with the first signed version and retain the provider attribution.

## Release notes

Include this Markdown on the GitHub release page for the unsigned v0.1.11 test build.

```markdown
WoW Forever Addon Updater checks, installs and rolls back WoW Forever addons on Windows.
This build adds the new W and up-arrow icon and Windows product information.
The Windows executable is unsigned. Windows may show “Unknown publisher.”

[Code signing policy](https://github.com/dan4451/WoW-Forever-Addon-Updater#code-signing-policy)
```

For a signed release, update the description and signing status and keep the policy link. Only describe a release as signed after verifying the downloadable executable.
