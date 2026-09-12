# Windows 1.7.4 Backspace navigation verification

Date: 2026-09-11. Host: Windows 11 Home, build 26200, x64.

## Change

- Backspace in RSS articles returns to the selected RSS channel; in podcast
  episodes it uses the same return action as the visible Back button.
- Backspace in either subscription list focuses the current section in the
  primary navigation, opening the pane if needed. This does not switch sections
  or close the app. Returning cancels pending feed loading and queued page focus.
- The key handler is local to the four lists. Editing controls and modified
  shortcuts keep their normal behavior. Repeats are consumed without navigating
  another level. Czech and English UIA help text describes the shortcut.
- Existing Back buttons and Alt+B remain available. This change does not claim
  to diagnose or fix the separately reported simultaneous Alt+P termination of
  ARSS and the desktop host.

## Automated/build checks

- Offline Release core tests: 130 passed, 0 failed, 0 skipped.
- Expanded `verify-feed-navigation.ps1`: passed. Checks include level-specific
  callbacks, shared button/keyboard return, modifier and editor exclusions,
  autorepeat handling, pending-load cancellation and primary-menu focus.
  These are source-wiring checks, not synthesized keyboard or speech tests.
- Debug WinUI x64 build: passed, zero warnings/errors.
- Self-contained Release payloads and Inno installers for x64, x86 and ARM64:
  built and verified, including architecture/content checks and all three
  final installer SHA-256 sidecars.
- `git diff --check`: passed.
- An independent source review found no blocking issue in the new key paths.

## Runtime observations

Used Computer Use for normal keyboard/pointer input, bounded screenshots and
the standard UI Automation tree. NVDA stayed running throughout; speech output
was not captured or automatically asserted. No subscription was added or removed.

- Debug: initial iDNES channel row exposed its real name and had the visible
  focus rectangle. Down selected TN.cz without opening it; Enter loaded 50
  articles and focused the first article without opening the browser.
- Backspace from those articles cleared the detail and restored TN.cz focus.
  A second fresh Backspace focused RSS in the primary menu. Down focused
  Podcasts but left RSS visible until Enter explicitly opened Podcasts.
- Backspace from the empty podcast subscription list focused Podcasts in the
  primary menu. The empty profile was preserved rather than seeded for testing.
- In the Add podcast dialog, Backspace changed a temporary title from
  `Test ABC` to `Test AB`; Ctrl+Backspace removed the last word. Focus remained
  in the editor and the dialog stayed open. The dialog was cancelled, not saved.
- Installed x64 Release: initial row name/focus was correct. Ctrl+Backspace in
  the channel list did not navigate; unmodified Backspace focused the RSS menu
  item without closing the app.

The helper sometimes returned a previous UIA tree immediately after a change;
settled observations and visible focus rectangles were used to verify results.
Its generic outer-pane focus field was not treated as proof of row focus.

## Installation

- Updated the existing per-user installation from 1.7.3 to 1.7.4 using the Inno
  installer after closing Debug normally. No force-close or uninstall was used.
- Registered version is 1.7.4; installed executable version is 1.7.4.0.
- Installed EXE, DLL and PRI hashes match the final x64 installer payload.
- All five data-file hashes matched the snapshot taken immediately before the
  update. Subscriptions, settings, the checkpoint and lock file were preserved.
- The permanent installation identity and Start shortcut remain present.
- Installers are unsigned; no Authenticode signature is claimed.

## Limits

Holding a physical key, populated podcast playback, collapsed/narrow-pane
geometry, slow-storage races, Narrator speech, enlarged text/high contrast and
execution on x86/ARM64 were not runtime-certified in this focused pass. The
corresponding manual cases remain in `FEED_NAVIGATION_VERIFICATION.md`.

No commit or push was performed; the existing unrelated working changes remain.

Final x64 installer SHA-256:
`a4582d3265dc54584d3afae4112e7f793d3dde976e185dd46ac953941869dbbc`.
