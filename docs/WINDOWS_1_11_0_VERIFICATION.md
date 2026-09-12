# Windows 1.11.0 verification

## Implementation and automated checks

- Both RSS and podcasts offer a virtual All row at **two or more** subscriptions.
- The row is separate from persistent subscriptions and cannot become an OPML,
  deletion, default-feed or monitoring target.
- Aggregate loading is bounded to four concurrent downloads. Successes survive
  individual source failures; user cancellation still propagates. Real source
  identities and episode media are retained.
- Independent date/source settings default to newest first and survive reload.
  Locale-aware source order, deterministic ties and undated items are covered.
- Row text and UIA fallback name put title before source before date, independently
  of the single-feed date toggles.
- **349 Core tests passed**, zero failed/skipped, including 24 aggregate cases.
- Independent review caught the podcast subscription template's old `Title`
  binding. Both subscription templates now bind `DisplayTitle`, which exists on
  real subscriptions and the virtual All row. The strengthened source guard
  failed on the old template before the fix and passes after it.
- Mixed podcast feeds exclude non-media announcements from All. Both sort modes
  have regression coverage retaining the original episode source/media identity.
- Every source has a 35-second linked cancellation deadline covering response
  body download as well as headers. A stalled-body regression confirms successful
  sources remain available; outer cancellation during download still propagates.
- Release x64 application build passed with zero warnings/errors.
- Source guards and **294 matching Czech/English resource keys** passed during
  the x64 Inno build.
- Installer template compilation/policy passed for x64, x86 and ARM64. No
  installation or user-data mutation was performed by this template test.
- All 40 ordinary/voice Task Scheduler XML definitions passed TASK_VALIDATE_ONLY;
  no task was registered. Missing-task COM error handling also passed.

## Built installers

The x64, x86 and ARM64 self-contained Inno builds passed source, architecture,
version and payload guards with locked restores. All three installers' actual
Authenticode status is **NotSigned**. No physical x86/ARM64 runtime pass was
performed on this x64 PC.

| Installer | SHA-256 |
| --- | --- |
| `ARSS-1.11.0-x64-Setup.exe` | `5400ec098ac7ba1a21c2b83d9b20eb2ffb5000c27659ae1e1ed6952c2861b926` |
| `ARSS-1.11.0-x86-Setup.exe` | `6d422845910a5065f7c5660ca53aeacdf1d8fb0da9df3e1748c6f3cdbc4e76f7` |
| `ARSS-1.11.0-ARM64-Setup.exe` | `3fd48f74bdfee85b4b6a7c6c786b4745c149a410c3788f25629c65a34af3e558` |

## Native x64 runtime verification

- With the existing NVDA session left running, the fresh 1.11.0 Release build
  exposed All as the first focused RSS row. Delete and Set default were disabled.
- Enter loaded 160 items from all five subscribed RSS sources, without opening
  a browser. The first article received keyboard focus. UI Automation names and
  visible rows both contained title, source, then date.
- Default date order correctly interleaved items from different sources and
  publication time zones. Backspace returned focus to the All subscription row.
- Changing RSS sorting to source in Settings and reopening All put Czech News
  first, with newest items first inside that source. The RSS setting was then
  restored to date; podcast sorting remained date throughout.
- Both OPML files remained byte-identical across these checks. The existing NVDA
  process remained running without a restart. ARSS was closed normally with
  Alt+F4; no process was force-terminated.
- Runtime checking used the existing RSS subscriptions. Podcast source/media
  identity and both sort settings also have offline automated coverage; no
  additional user subscriptions were created for testing.

## Installation status

- After explicit action-time approval, the corrected x64 Inno installer updated
  the existing per-user 1.10.1 installation to **1.11.0**. Registry DisplayVersion
  and installed executable FileVersion (**1.11.0.0**) were verified.
- The installed executable SHA-256 matches the corrected x64 publish payload.
  Settings and both OPML files remained byte-identical before and after update.
  The Start-menu shortcut remains present and points to the established install.
- The installed application opened successfully and its native UI Automation tree
  exposed All as the first RSS row with visible text and keyboard focus. NVDA
  remained the same running process throughout the update.
- The first launch attempt was stopped by the computer-use tool before any
  installation took place. A subsequent attempt completed the update; the tool's
  missing-installer-window result was resolved by checking the actual installed
  version, payload and open application, without blindly rerunning the installer.
