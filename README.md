# ARSS for Windows

ARSS is an accessible Windows feed reader for RSS and Atom news, podcasts,
and Czech television and radio schedules. The Windows port uses WinUI 3,
.NET 10, and standard Windows controls so it works naturally with Narrator,
NVDA, keyboard navigation, high contrast, and enlarged text.

## Features

- RSS and Atom subscriptions, including the TN.cz Atom variant.
- An **All / Vše** row appears first with two or more RSS channels or podcasts.
  It combines current items with title, source and date; RSS and podcast aggregate
  sort choices are independent (newest first by default, or alphabetically by
  source). Failed sources do not discard successful ones. This is a virtual view,
  never an exported subscription. See [aggregate feeds](docs/AGGREGATE_FEEDS.md).
- RSS articles open only in the user's default web browser; ARSS does not
  contain an article renderer.
- Podcast enclosure discovery and playback in the standard WinUI
  `MediaPlayerElement`, including native controls, 15-second rewind / 30-second
  forward buttons, and saved playback speed (0.5–2×).
- Television and radio schedules with provider-neutral stable station IDs.
  The fallback order follows ARSS Contract priorities: Czech Television XML,
  Czech Television web, Centrum.cz, and SMS.cz for television; Czech Radio and
  SMS.cz for radio.
- Czech Television audio-described programmes have a visible and accessible
  `AD` marker. Unavailable and unknown audio-description metadata are distinct.
  Station search matches normalized names and aliases. Today's current programme
  is marked and preferred for initial focus; clock updates do not steal focus.
- Programme details show the station, full start/end dates in Prague time,
  description and explicit audio-description availability. Enter or the visible
  detail button opens the dialog; returning restores the same programme row.
  Programme/archive links appear only when supplied and safe, and open solely
  on explicit request in the default browser. No embedded web renderer is used.
- Czech and English resources, with an in-app language choice activated on next
  start. The default follows Windows and uses English for other locales.
- Main RSS/podcast lists have normalized filters, configurable before or after
  the list. Single-feed article and episode dates can be hidden separately; All
  always identifies each item's source and date. RSS supports a
  default channel and quick opening; the manager can copy/open subscription URLs.
- First-run RSS defaults selected from the ARSS Contract by the user's language.
- A keyboard- and screen-reader-friendly subscription manager with manual
  entry, normalized filtering, OPML import/export, and a verified local RSS
  directory.
- Podcast discovery combines the public Podcast Index Apple-compatible search
  endpoint with the regional Apple Podcasts directory. Partial multi-word
  searches such as `srdce nevi` use a bounded set of fallback variants.
- RSS and podcasts have independent automatic-check intervals: 1, 5, 10, 15,
  30, or 45 minutes; 1, 3, 6, or 12 hours; or manual loading only.
- New articles and episodes use native Windows app notifications, with separate
  system sound selections, silent options, and preview notifications. Windows
  notification settings and Do not disturb remain authoritative. Custom Android
  WAV sounds are not bundled in this unpackaged Windows installer.
- Checks run while ARSS is open. Installed copies additionally offer explicit
  opt-in monitoring after closing the reader, using two per-user scheduled tasks
  with independent RSS/podcast intervals. No password, elevation, or automatic
  installer opt-in is used. The PC must be on and the user signed in; sleep and
  shutdown can delay checks. Manual mode removes the corresponding owned task.
  Foreground/background transactions share cross-process leases to avoid overlap.
- ARSS runs as a single Windows instance. Notification activation is routed
  back into that instance without exposing feed or episode URLs in the toast
  payload.
- Independent, opt-in spoken alerts use the default Windows OneCore voice:
  source name and new title only, with no navigation or playback action. RSS and
  podcasts each have a separate voice-check interval (off by default), unrelated
  to regular checks or notification permission. Voice checks after closing have
  their own opt-in. See [voice alerts](docs/VOICE_ALERTS.md) for quiet-mode limits.

The initial guide catalogue contains 192 stable stations (128 television and
64 radio), including Oneplay Sport MD1 through MD10. Legacy `centrum:`,
`rozhlas:`, and `sms:` identifiers are resolved only by the shared contract.

## Accessibility and keyboard use

Every section uses standard `NavigationView`, `ListView`, `ComboBox`, `DatePicker`,
`Button`, and media controls. Page headings have UI Automation heading levels,
status messages are polite live regions, and list rows expose useful names.

- Use Tab and Shift+Tab to move through controls and arrow keys within lists.
- RSS and podcast lists precede their action buttons. Opening a section focuses
  its selected (or first) channel. Arrow keys only select; Enter, a click, or a
  UI Automation invoke explicitly opens the channel. Back restores the same
  channel, and a held Enter cannot activate an item in the next list.
- Press Enter on an article to open it in the default browser or on a podcast
  episode to start the built-in player.
- Press Delete on a selected subscription to remove it.
- In the subscription manager, press F2 to rename a selected subscription and
  Enter on a selected directory result to add it.
- Press F5 to refresh the selected feed or displayed guide.
- In the programme list, Enter opens details; arrow keys only select. The detail
  has a read-only, selectable text field and a visible Back button. Optional page
  and archive buttons keep the detail open while the external browser is used.
- Each feed detail view includes a visible Back button that restores focus to
  the subscription list.
- In an article or episode list, Backspace returns to its subscription list.
  In a subscription list, another Backspace focuses the current section in the
  main navigation menu. It never closes ARSS; text fields retain normal editing.
- Alt access keys are available on the main action buttons.
- In wide windows, the section menu stays open without a redundant toggle.
  Compact/narrow windows retain the standard open/close navigation button.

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
- Inno Setup 7.1.0 or newer to build the Windows installer

```powershell
dotnet restore ARSS.slnx --locked-mode
dotnet test ARSS.Core.Tests\ARSS.Core.Tests.csproj -c Debug --no-restore
dotnet build ARSS.csproj -c Debug -p:Platform=x64 --no-restore
./scripts/verify-build-matrix.ps1
dotnet restore ARSS.csproj --locked-mode -p:Configuration=Release -p:Platform=x64 -p:AppRuntimeIdentifier=win-x64 -p:AppSelfContained=true
dotnet publish ARSS.csproj -c Release -p:Platform=x64 -p:AppRuntimeIdentifier=win-x64 -p:AppSelfContained=true --no-restore
./scripts/build-installer.ps1 -Platform x64
```

Release CI repeats the locked restore and self-contained publish for the exact
`x86`/`win-x86`, `x64`/`win-x64`, and `ARM64`/`win-arm64` pairs. The checked-in
project properties are authoritative; ignored local `.pubxml` files are never
selected implicitly. Release PDB files are disabled, and CI rejects publish
outputs containing PDBs, the checkout/user-profile path, or a mismatched PE
machine architecture. Debug builds retain their symbols.

### Windows installer and release handoff

Every new Windows release must include an **Inno Setup installer**, not just a
build folder. Run `scripts/build-installer.ps1 -Platform x64` (or `x86`, `ARM64`).
The script reads the version from `ARSS.csproj`, performs a locked restore,
publishes to a fresh staging directory, checks the native architecture and
private-file/path leakage, and compiles `artifacts/installers/ARSS-<version>-<platform>-Setup.exe`
with a matching SHA-256 file. CI does the same for all three architectures and
retains the installers as workflow artifacts. No release upload is automatic.

The installer uses standard Czech/English Inno Setup controls. It installs for
the current user under `%LOCALAPPDATA%\Programs\ARSS`, creates a Start menu
shortcut, and offers an optional desktop shortcut. Updating retains the chosen
install directory. The permanent Inno AppId is
`{69BC88EB-EBFA-4DA7-90D6-4B7370F2ACF3}`; never change it for later versions.
Setup and uninstall refuse to proceed while ARSS holds its installer mutex;
they do not forcibly terminate the reader.

ARSS is now an **unpackaged, self-contained WinUI application**. Both .NET and
the Windows App SDK framework are included, and `ARSS.exe` can be started
directly without MSIX registration or Developer Mode. Use the Unpackaged launch
profile in Visual Studio. `Package.appxmanifest` is retained only as a reference
to the former development identity, not as the current distribution format.
Windows notification availability still depends on the operating system's
notification support/services; ARSS checks that availability and shows its
status in Settings instead of failing startup.

`build/WindowsAppRuntimeResources.targets` carries the aggregate Insights
resource DLL from the checksum-locked Runtime NuGet package into each native
payload. This works around the component-copy omission in SDK 2.4, which would
otherwise make notification registration fail in self-contained deployments
([upstream fix](https://github.com/microsoft/WindowsAppSDK/pull/6725)). Extraction
is limited to one exact archive entry and checks the PE architecture. Do not
replace this with a copy from a developer's installed Windows runtime.
Startup errors are recorded locally in
`%LOCALAPPDATA%\vlcekapps\ARSS-diagnostics\startup.log`; diagnostics are bounded,
kept separate from the subscription store, and never uploaded automatically.

Installers are unsigned until a trusted Authenticode signing step is configured.
Windows may therefore display an unknown-publisher/SmartScreen warning. Never
disable security protections or import a development certificate into a user's
trusted store to conceal that warning. Keep signing keys outside the repository.

## Network and privacy

ARSS has no telemetry or user account. Besides user-configured feed URLs and
the guide providers defined by the contract, podcast searches contact the
public Podcast Index search endpoint and the regional Apple Podcasts search
endpoint. The search phrase is sent to both services; a bounded number of
shorter variants may also be sent to Apple for multi-word searches. The local
RSS directory never sends its search phrase over the network. No API keys or
credentials are embedded in the application.

Feed responses are limited to 4 MiB, podcast-directory responses to 2 MiB,
guide responses to 8 MiB, and OPML files to 8 MiB/1,000 outlines. Redirect
loops, credentials in URLs, and HTTPS downgrade redirects are rejected.
Subscriptions use separate `readFeeds.opml` and `podcasts.opml` files in the
application data folder; a legacy `subscriptions.json` is migrated without
discarding existing data. Settings remain local as well.

Unpackaged installations store data in `%LOCALAPPDATA%\vlcekapps\ARSS`, separately
from installed program files. Neither an update nor uninstall deletes this data.
On the first unpackaged launch only, data from the exact former MSIX family
`74C3599B-D810-41BA-8B4C-F4B1F73DA9F4_1z32rh13vfry6` is copied from its
`LocalState` directory via an atomic staging operation. The originals remain
untouched. An existing destination (even an empty one) is authoritative and is
never merged or overwritten; incomplete migration is not published as a usable
store and can be retried. Other package identities are not searched or imported.

## License and data attribution

ARSS source code is available under the MIT License; see `LICENSE`. The vendored
ARSS Contract has its own `LICENSE` and `THIRD_PARTY_NOTICES.md`. Television and
radio schedule data remains subject to the respective provider terms. No audio,
credentials, certificates, or private filesystem paths are stored here.
