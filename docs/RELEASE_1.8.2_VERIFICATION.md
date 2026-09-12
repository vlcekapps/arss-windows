# Windows 1.8.2 parity and background-check verification

Date: 2026-09-11. Host: Windows 11 Home, build 26200, x64.

## Scope

This release extends Windows preferences, feed management, guide presentation,
podcast controls and optional background monitoring. It is not a claim that every
platform-specific behavior or screen-reader utterance is identical across ports.
Windows uses native notification sounds and respects Windows notification policy.

## Automated and build checks

- Release core suite: 238 passed, 0 failed, 0 skipped.
- Feed navigation source-contract checks passed during all three installer builds.
  These are source checks, not synthesized speech or keyboard certification.
- Inno template compilation and identity/per-user safety checks passed for x64,
  x86 and ARM64; a missing version is correctly rejected.
- All three self-contained Release payloads and Inno installers built successfully.
  Payload checks include native architecture, required resources and absence of
  credentials, PDBs and private build paths.
- Background schema validation passed for all 20 kind/interval definitions using
  `TASK_VALIDATE_ONLY`; the validation script registered no task.
- The read-only C# dynamic COM missing-task probe passed. Windows/.NET reports
  `0x80070002` as `FileNotFoundException`, which is now handled by HRESULT without
  suppressing unrelated errors.
- Regression tests cover Windows omitting default `RunLevel=LeastPrivilege` and
  `Enabled=true` elements, and equivalent repetition duration representations.
  Independent review found no weakening of owner, current-user SID, executable,
  argument or single-action validation. Explicit elevation is still rejected.
- `git diff --check` passed.

## Real scheduled-task test and restoration

The user expressly approved a temporary one-minute RSS interval after closing the
reader, a possible test notification, and restoration of the original settings.
Subscriptions were not added, removed or edited.

1. In installed 1.8.1, enabled background monitoring and set RSS to one minute;
   podcasts stayed manual. The RSS task used `PT1M` and the exact installed
   executable with `--background-check rss`.
2. Closed ARSS normally before the next scheduled run. No reader process remained.
3. Windows naturally ran the task at 19:10:21 and 19:11:22 local time, both with
   `LastTaskResult=0`. The second target time was 19:11:21. No reader window
   appeared and no worker process remained after completion.
4. Reopening exposed a defect: Windows had omitted schema-default fields, causing
   ARSS to reject its own task. This led to the 1.8.2 ownership/schedule fix.
5. Restored both intervals to manual and disabled background checks through the
   application UI. The settings file exactly matched the pre-test hash. Under
   these restored settings, the leftover task could no longer perform feed checks.
6. After the normal 1.8.2 installer update, application startup automatically
   removed that owned leftover task. Two subsequent Task Scheduler inventories
   contained zero ARSS tasks. No script manually deleted the task.
7. Settings UI reported that checks after closing ARSS were disabled, with no
   reconciliation warning. Both saved intervals remained zero.

The native RSS preview reported successful notification submission. Actual new-item
toast delivery during the two scheduled runs and audible playback were not
independently observed; this is a real worker/scheduling pass, not a full audible
notification delivery certification. Windows may defer execution when asleep,
offline or constrained; these observations do not establish real-time guarantees.

## UI and accessibility observations

Computer Use supplied bounded screenshots, normal input and standard UI Automation
observations. NVDA remained running throughout, without restart or suppression.
Its speech output was not recorded or automatically asserted.

- RSS initial rows exposed useful channel names rather than a view-model type.
- Filtering by `tn` retained TN.cz; opening its live Atom feed loaded 50 articles
  without automatically opening the first article in a browser. Backspace restored
  the filtered channel selection.
- English navigation and page resources worked after restart; system/Czech
  language was restored afterward.
- The live CT1 guide loaded 34 programmes. Current-programme and AD metadata
  appeared in visible/accessibility text. Provider metadata accuracy was not
  independently certified for each programme.
- Wide navigation exposed the section list without the redundant pane-toggle
  button. A narrow-window attempt did not yield a verified layout change; compact
  toggle geometry remains a manual check.
- Installed 1.8.2 started without the old warning and exposed the version and
  restored background status in the Settings accessibility tree.

## Installation and data preservation

- Updated the existing per-user x64 installation normally; the user completed the
  standard Inno installer. No force-close, uninstall, elevation or security bypass
  was used. Registered version: 1.8.2; installed executable: 1.8.2.0.
- Settings, RSS OPML, podcast OPML, checkpoints and notification-target file hashes
  were identical immediately before and after the 1.8.2 update. Monitoring had
  legitimately updated checkpoints/notification targets during the approved test;
  those were not rolled back, avoiding duplicate notification acknowledgement.
- Both subscription files match their pre-test hashes; settings match the original
  manual configuration exactly. No background task remains registered.
- Permanent installer identity and the Start shortcut are preserved.
- Installed EXE, application/core DLLs and ARSS PRI match the final x64 payload.
- Installers are unsigned (Authenticode `NotSigned`); no signing claim is made.

Installer SHA-256 values:

| Architecture | SHA-256 |
| --- | --- |
| x64 | `83dc792cf015ab897b3eb97468759bd4760ef2ae2cbf8477917e4c3abb7abd74` |
| x86 | `095156dec5e14e8f6e6a1e4a1a07ddd307416df976d283a685a63373f3fa3d75` |
| ARM64 | `2f305c878cf16ccbf78c0a95fce4340fdbdf8d62de8fd6715a5b9e896cc52546` |

## Remaining manual coverage

Populated podcast playback/rate changes, notification activation from an actual
new-item toast, compact navigation, Narrator speech, enlarged text/high contrast,
and execution on x86/ARM64 were not runtime-certified in this focused pass.
No fresh-user reinstall or real uninstall was performed on the user's long-lived
profile. Installer template and previous installation checks do not replace those
separate scenarios.

No commit or push was performed. Existing unrelated working changes are preserved.
