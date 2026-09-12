# Windows 1.10.1 verification

Verified on 2026-09-12. This is the follow-up to the user's real Settings-preview
failure in 1.10.0; the earlier isolated speech-service probe did not certify that UI.

## Fix and automated checks

- The diagnostic log confirmed speech was rejected by the Windows-session gate,
  before synthesis. The old log did not record the numeric session state, so it
  does not prove which state caused that specific failure.
- `VoiceSessionPolicy` distinguishes explicit previews from background speech.
  The Store-style-app state is not itself a request for silence. Absent/locked,
  failed-query and unknown states still fail closed.
- The initiating preview remains enabled as its local Stop action. Resource
  lookup and UI changes are inside the exception-safe preview lifetime.
- A real UI retry caught an invalid property-style resource lookup during this
  work. Dedicated `VoiceStopPreview` keys fix it; cleanup cannot leave a disposed
  cancellation source in `_voicePreview` after a failed lookup.
- Core tests: **325 passed, zero failed/skipped**.
- Release x64 build: zero warnings/errors.
- Czech/English resources: **283 keys each**, matching key sets.
- Feed-navigation, guide-details, voice-preview and build/publish guards passed
  as part of the x64 Inno build. These are source/payload checks, not substitutes
  for runtime screen-reader testing.

## Actual WinUI preview

- Ran the fixed 1.10.1 x64 application with the existing NVDA process still active.
- Actual RSS and podcast Settings buttons completed speech successfully.
- The user explicitly confirmed that **both samples were audible**.
- Repeated keyboard activation still operated the original RSS preview button.
  After the podcast sample, Shift+Tab visibly focused the preceding voice
  interval, consistent with focus remaining on the preview, not moving to the
  subscription manager. The capture helper's generic focused-pane field was not
  used as proof of control focus.
- The source button visibly changed to Stop while active and reverted afterward.
  Attempts to cancel the short sample did not establish a distinct stopped state
  before normal completion, so no new UI cancellation pass is claimed here.
  Service-level cancellation had passed in the previous isolated native probe.
- No new startup-log error appeared during the corrected UI run. Earlier errors
  from the discarded resource-lookup build remain in the local diagnostic log.
- RSS/podcast OPML, settings, checkpoints and notification-target files retained
  their hashes through this test. No ordinary/voice interval was enabled.

## Release handoff

The x64 Inno installer was built with SHA-256
`6d6a6e639f37ac15184734e9a618f8f3a00624b7d3efa14aaf402e7f2afaec5d`.
The user approved the update at installation time. The normal installer updated
the existing per-user installation to **1.10.1**, and the app opened successfully.
Registry version, executable version **1.10.1.0**, Start shortcut, and equality of
the installed executable with the verified x64 publish payload were checked.
The installed Settings page reports 1.10.1; its RSS preview also completed.
The five user-data file hashes listed by category above remained unchanged after
installation. NVDA retained its original process and start time throughout.
Authenticode status of the x64 installer is **NotSigned**; no signed-installer
claim is made.

The x86 and ARM64 Inno builds also completed, including locked restore, source
guards, architecture checks and self-contained payload validation. Their executable
metadata is 1.10.1 and their Authenticode status is also **NotSigned**.

| Installer | SHA-256 |
| --- | --- |
| `ARSS-1.10.1-x86-Setup.exe` | `b4a09a285910cb01db1eea199508c803f7aea06019c43baf4bd3943e0c066d93` |
| `ARSS-1.10.1-ARM64-Setup.exe` | `7b79fa9eba51997667bd4abad1411dadcd8f25d8d22d637d65f371c938243f94` |

Installers and publish outputs remain ignored; only source and verification records
are committed. No physical x86/ARM64 runtime pass was performed on this x64 PC.

This patch does not newly certify long-running scheduled delivery, every Windows
Focus/Do Not Disturb mode, or physical x86/ARM64 playback. The legacy Windows
notification-state query is not a comprehensive detector of modern DND settings.
