# ARSS for Windows

ARSS is an accessible Windows feed reader for RSS and Atom news, podcasts,
and Czech television and radio schedules. The Windows port uses WinUI 3,
.NET 10, and standard Windows controls so it works naturally with Narrator,
NVDA, keyboard navigation, high contrast, and enlarged text.

## Features

- RSS and Atom subscriptions, including the TN.cz Atom variant.
- RSS articles open only in the user's default web browser; ARSS does not
  contain an article renderer.
- Podcast enclosure discovery and playback in the standard WinUI
  `MediaPlayerElement`, including native transport controls.
- Television and radio schedules with provider-neutral stable station IDs.
  The fallback order follows ARSS Contract priorities: Czech Television XML,
  Czech Television web, Centrum.cz, and SMS.cz for television; Czech Radio and
  SMS.cz for radio.
- Czech Television audio-described programmes are exposed with a visible and
  screen-reader-readable `AD` marker.
- Czech and English resources. The application follows the Windows display
  language and uses English for other locales.
- First-run RSS defaults selected from the ARSS Contract by the user's language.

The initial guide catalogue contains 192 stable stations (128 television and
64 radio), including Oneplay Sport MD1 through MD10. Legacy `centrum:`,
`rozhlas:`, and `sms:` identifiers are resolved only by the shared contract.

## Accessibility and keyboard use

Every section uses standard `NavigationView`, `ListView`, `ComboBox`, `DatePicker`,
`Button`, and media controls. Page headings have UI Automation heading levels,
status messages are polite live regions, and list rows expose useful names.

- Use Tab and Shift+Tab to move through controls and arrow keys within lists.
- Press Enter on an article to open it in the default browser or on a podcast
  episode to start the built-in player.
- Press Delete on a selected subscription to remove it.
- Press F5 to refresh the selected feed or displayed guide.
- Each feed detail view includes a visible Back button that restores focus to
  the subscription list.
- Alt access keys are available on the main action buttons.

Automated tests cover semantic data and parser behavior. A release must also be
manually checked with Narrator and NVDA because a successful build cannot prove
focus order, speech quality, scaling, or high-contrast behavior.

## Repository layout

- `ARSS.Core` contains UI-independent parsers, storage, network policy, guide
  routing, and the checksum-verified contract snapshot.
- `ARSS.Core.Tests` contains offline xUnit tests against shared fixtures and
  normalized golden JSON.
- `Pages`, `Services`, and `Strings` contain the WinUI application and localized
  resources.
- `scripts/sync-contract.py` validates and atomically vendors an immutable
  contract checkout.

## ARSS Contract pin

The vendored public contract is exactly:

- repository: `https://github.com/vlcekapps/arss-contract`
- tag: `v1.0.1`
- commit: `029638197d24cda4de48d212d4fe1471d677cea2`

`ARSS.Core/Contract/Contract.lock.json` also records the SHA-256 digest of the
manifest. To verify or update from a clean, committed contract checkout:

```powershell
python scripts/sync-contract.py --source C:\path\to\arss-contract --check
python scripts/sync-contract.py --source C:\path\to\arss-contract
```

Never invent a lock value, sync from a dirty checkout, or replace a published
tag in place. Contract fixes require a new immutable tag.

Runtime verification deliberately requires the complete public contract
snapshot. Published builds therefore include its schemas, fixtures, goldens,
validation tools, tests, and nested workflow definitions. This is known size
overhead, not private application source or a secret; do not prune individual
files without a new contract distribution format and integrity model.

## Build and test

Requirements:

- Windows 10 version 1809 or newer
- .NET SDK 10.0.303 exactly (the checked-in `global.json` disables roll-forward)
- Visual Studio with WinUI/Windows App SDK tooling for interactive debugging

```powershell
dotnet restore ARSS.slnx --locked-mode
dotnet test ARSS.Core.Tests\ARSS.Core.Tests.csproj -c Debug --no-restore
dotnet build ARSS.csproj -c Debug -p:Platform=x64 --no-restore
./scripts/verify-build-matrix.ps1
dotnet restore ARSS.csproj --locked-mode -p:Configuration=Release -p:Platform=x64 -p:AppRuntimeIdentifier=win-x64 -p:AppSelfContained=true
dotnet publish ARSS.csproj -c Release -p:Platform=x64 -p:AppRuntimeIdentifier=win-x64 -p:AppSelfContained=true --no-restore
```

Release CI repeats the locked restore and self-contained publish for the exact
`x86`/`win-x86`, `x64`/`win-x64`, and `ARM64`/`win-arm64` pairs. The checked-in
project properties are authoritative; ignored local `.pubxml` files are never
selected implicitly. Release PDB files are disabled, and CI rejects publish
outputs containing PDBs, the checkout/user-profile path, or a mismatched PE
machine architecture. Debug builds retain their symbols.

Local `dotnet run` registers a temporary Debug package and may therefore use
Windows Developer Mode. Developer Mode is never a deployment prerequisite for
a Production release: the distributable MSIX must use the permanent identity,
be signed by its release certificate, and install through the normal trusted
package path. The CI `publish` directories above are architecture-checked
build inputs, not signed end-user packages.

The default template identity and development publisher in
`Package.appxmanifest` are placeholders. Choose the permanent MSIX identity and
publisher before the first signed public release, then preserve both and keep
private keys outside this repository.

## Network and privacy

ARSS has no telemetry or user account. It contacts only user-configured feed
URLs and the guide providers defined by the contract. Feed responses are
limited to 4 MiB and guide responses to 8 MiB. Redirect loops, credentials in
URLs, and HTTPS downgrade redirects are rejected. Subscriptions and settings
remain in the application's local data folder.

## License and data attribution

ARSS source code is available under the MIT License; see `LICENSE`. The vendored
ARSS Contract has its own `LICENSE` and `THIRD_PARTY_NOTICES.md`. Television and
radio schedule data remains subject to the respective provider terms. No audio,
credentials, certificates, or private filesystem paths are stored here.
