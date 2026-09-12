# Windows 1.9.0: programme details and podcast lifecycle

Date: 2026-09-11. Host: Windows 11 Home 26200, x64.

## Changes

- TV/radio programmes have an explicit detail dialog, opened by Enter/click or
  the visible detail button after the list. Arrow keys still only select rows.
- The detail exposes station, start/end dates and times in Europe/Prague, full
  available description, and distinct available/unavailable/unknown AD states.
  Unknown or invalid end times are not invented. Text is selectable and read-only.
- Programme and archive links are optional. Only credential-free HTTP(S) links
  are offered; identical archive/programme links are not duplicated. Opening a
  link is a separate explicit action in the external browser and keeps the detail
  open. Returning from the dialog restores the same row if the page is unchanged.
- A podcast opening owns its own native player and an immutable session identity.
  Late opened/failed callbacks cannot affect a newer episode, even with the same
  title. Stop, Back and page unload invalidate callbacks before native cleanup.
  Synchronous native creation failures report an error rather than escaping the
  click handler. Existing native controls, seek/rate settings and navigation stay.

The implementation is original Windows code; Linux behavior was inspected as a
reference, not copied into the differently licensed Windows repository.

## Checks completed

- 263 offline Release core tests passed, 0 failed, 0 skipped: 18 new programme
  detail cases and 7 new playback-session cases on top of the previous 238.
- Guide tests cover dates crossing midnight, winter offset, unknown/invalid end,
  all AD states, safe/unsafe URLs, duplicate links and case-sensitive paths.
- Playback tests cover obsolete senders, queued events, identical titles, Stop,
  replay/reload and cross-thread callbacks. They exercise the production gate;
  they do not synthesize native MediaPlayer audio events.
- Final Debug WinUI x64 build passed with zero warnings/errors.
- Czech/English resources have the same 259 keys without duplicates.
- Inno template checks passed for x64/x86/ARM64, including permanent identity,
  non-elevated per-user installation and no forced application shutdown.
- Existing feed-navigation source checks and `git diff --check` passed.
- The new `verify-guide-details.ps1` source-wiring guard passed and is called by
  subsequent installer builds. It protects multiline property ordering, explicit
  activation, safe links and modal/focus guards; it is not a speech/runtime test.
- Independent source review found no blocking defect in the guide-detail changes.

## Runtime observations

Computer Use supplied standard input, UI Automation observations and bounded
screenshots. NVDA stayed running throughout without restart or suppression. The
user's positive NVDA assessment concerns the preceding release; speech output of
the new dialog was not recorded or automatically certified.

- Debug loaded today's CT1 guide. Enter on a selected programme opened its detail
  without opening a browser. The initial test caught TextBox truncation because
  `Text` had been assigned before `AcceptsReturn=true`. This was corrected before
  the final installer builds and verified again in the actual application.
- The final detail showed the complete station/time/AD/description text. Tab
  reached the programme link. An explicit activation opened the corresponding
  Czech Television page in Chrome while the ARSS detail remained open.
- Back returned to the same programme (Branky, body, vteriny), with its visible
  focus rectangle. Down selected Na telo without opening a dialog or browser.
- Live provider fallback varied between requests (34 versus 31 programmes and
  differing description detail). The new dialog presents the supplied metadata;
  this test does not certify provider schedule/AD accuracy or archive availability.
- No subscriptions or settings were changed by these tests. Both check intervals
  remain manual and background monitoring remains off; no ARSS task is registered.

## Handoff

All three final self-contained payloads passed architecture/content/private-path
checks and were packaged with Inno Setup. SHA-256 sidecars match the actual
installers; Authenticode reports `NotSigned` for each.

| Architecture | SHA-256 |
| --- | --- |
| x64 | `29d6f5dc763752c74302b26df79cfc83e690cfbf095f0112f745f288d9cf6824` |
| x86 | `a1e4163bf9b714a7d6bc3687adad6e38e8cbb457f7c69d8bc847a337ba98b574` |
| ARM64 | `cee5c78d40114e702198677ace77f0f7446b7175897cbf8b125b290974bdf63f` |

The normal x64 installer is open, awaiting user completion or action-time approval
for automated installer interaction. The registered installation is still 1.8.2;
an installed 1.9.0 startup/data-preservation check is therefore **pending**, not
claimed complete. All five JSON/OPML hashes still match the pre-test/pre-installer
snapshot. No force-close, uninstall, security change or silent-install workaround
was used. No commit or push was performed.

## Remaining coverage and next parity work

Populated native podcast playback/failure on real media, archive links supplied by
other providers, long-description scrolling with enlarged text, and x86/ARM64
execution remain separate runtime checks. Core tests and build checks are not a
substitute for them. No production subscription was added just to seed a test.

Next bounded parity candidates are RSS item information/copy-title-and-link
without changing Enter's browser action, and explicit podcast metadata for Windows
media controls. Feed-add validation is also inconsistent between the direct Add
buttons and the subscription manager and warrants a separate unified validation
pass. None of these are claimed complete by this release.

Primary WinUI reference used for the dialog behavior:
[ContentDialog](https://learn.microsoft.com/en-us/windows/apps/develop/ui/controls/dialogs-and-flyouts/dialogs).
