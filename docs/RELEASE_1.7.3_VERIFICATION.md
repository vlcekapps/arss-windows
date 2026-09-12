# Windows 1.7.3 accessible list-name verification

Date: 2026-09-11. Host: Windows 11 Home, build 26200, x64.

## Change

- Subscription, article and episode view models expose a meaningful string
  fallback, so an unrealized item does not expose its CLR class name to UIA.
- List item containers receive an explicit accessible name during preparation,
  before selection/focus. Names are cleared when containers are recycled.
- Initial RSS/podcast focus waits for subscription loading and checks that the
  page/load request and current focus still match. Late loading must not take
  focus back after the user has moved elsewhere.

## Verification

- Release offline tests: 130 passed, 0 failed, 0 skipped. This includes 14 new
  tests using the actual subscription view model, covering Czech/English names,
  pre-container string conversion, changed titles and blank-title URL fallback.
- Source-wiring navigation verification and `git diff --check`: passed.
- Debug WinUI x64 build: passed with no warnings or errors.
- Inno installers for x64, x86 and ARM64: built, version 1.7.3; all three
  SHA-256 sidecars were verified against their final installer files.
- Two Debug launches and the installed x64 Release launch exposed channel names
  in the UI Automation tree; the first iDNES row had the visible focus rectangle.
  End/Home moved within the channel list without opening a channel.
- NVDA remained enabled. No accessibility service was stopped. NVDA speech was
  not captured or automatically asserted; the rare timing was not forced with
  an artificial storage delay.
- x64 1.7.3 was installed as an in-place update using the normal Inno installer.
  Installed EXE, DLL and PRI hashes matched the final x64 payload. The permanent
  installation identity and Start shortcut remain present.
- Subscription/settings files remain present with pre-update last-write times.
  The monitoring checkpoint was updated by normal app activity. The in-memory
  pre-install hash snapshot was lost when the host restarted, so this pass does
  not claim a complete before/after data hash comparison.
- Installers are not Authenticode signed. x86/ARM64 execution and populated
  podcast playback were not tested in this focused pass.

## Additional report: Alt+P

After the installed-app check, the user reported that Alt+P in the article list
closed both ARSS and the ChatGPT desktop host. This remains unresolved:

- No new ARSS/ChatGPT application-error, .NET exception or crash dump was found
  around the report; earlier ARSS 1.7.0 startup failures are unrelated evidence.
- RSS assigns B/A/D/R access keys and F5, not P. The only P access key is on the
  podcast-manager button in Settings. There is no global key hook or command
  in ARSS for terminating another process.
- The desktop host restarted; its preceding log ends without an explicit exit
  reason. These observations do not establish which application closed first.
- Alt+P was not reproduced during this pass, to avoid another disruptive close.
  A separate launch from the installed Start shortcut, outside automated UI
  testing, is needed to distinguish an ARSS defect from a host/session issue.

No speculative shortcut blocking or exception swallowing was added. Source
changes remain uncommitted; no commit or push was authorized for this task.

Final x64 installer SHA-256:
`97abcff0e94fbf8d0a8238fa5d8c4e494f79970eac4a0b477b714ce8e36060c4`.
