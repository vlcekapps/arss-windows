# Windows 1.7.2 navigation verification

Date: 2026-09-11. Host: Windows 11 Home, build 26200, x64.

## Automated/build checks

- Offline core tests: 116 passed, 0 failed, 0 skipped (Release).
- `verify-feed-navigation.ps1`: passed. This is a source-wiring check, not
  a runtime accessibility test. It runs in CI and before installer builds.
- Debug WinUI build: passed with no warnings/errors.
- Self-contained Release payloads and Inno installers: x64, x86, ARM64 passed
  architecture/content/privacy verification and compilation.
- `git diff --check`: passed. Existing unrelated work was preserved.
- Installers are not Authenticode signed.

## Runtime observations

Checked the final x64 Release payload used by the installer, with NVDA left
running throughout. Used normal keyboard/pointer input, bounded screenshots,
and the standard UI Automation tree. No accessibility service was disabled.

- Fresh launch focuses the first RSS channel, before any toolbar button.
- Down from iDNES selects TN.cz without loading its feed or opening articles.
- Enter on TN.cz loads 50 entries and focuses the first article. The status
  remains the loaded-items message, not the browser-opening message.
- Tab from an article reaches the visible Back button. Enter on Back restores
  the TN.cz row. Down then selects Novinky.cz without loading it.
- Back clears the previous loaded-items status along with the article list.
- Opening Podcasts focuses its empty podcast list. Both list controls precede
  toolbar buttons in the accessibility tree and visible layout.
- In the corresponding Debug check, Tab from the empty podcast list reaches
  Add podcast; navigation does not remain trapped in the application's sidebar.
- Subscription and settings file hashes remain identical to their pre-test
  values. Normal feed viewing updates the separate monitoring checkpoint.

The UI Automation helper reported a generic outer pane as focused even when
keyboard behavior and the visible focus rectangle identified a row/control.
Focus observations above therefore rely on those keyboard/visual checks,
not on that generic field. NVDA speech output was not automatically asserted.

## Limits / still requiring a manual pass

- There were no subscribed podcasts in the user's profile. Populated podcast
  list/episode playback and notification activation were not runtime-tested;
  the user's subscriptions were not modified to create fixtures.
- Held-key autorepeat, explicit external-article activation, Narrator speech,
  enlarged text/high contrast, and ARM64/x86 execution were not certified by
  this targeted pass. The repeat-key guard and sole activation handlers are
  checked statically; see `FEED_NAVIGATION_VERIFICATION.md` for the full matrix.
- In-place installation of 1.7.2 awaits the user's confirmation. The installed
  copy was not silently replaced as part of these runtime checks.

Final x64 installer SHA-256:
`d5c3d6348b792a5795a4bc765f02a68fc5a387bfe0eead07486529d9617f202a`.
