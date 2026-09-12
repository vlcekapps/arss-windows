# Windows 1.10.0: independent spoken alerts

Date: 2026-09-12. Tested host: Windows x64, with NVDA continuously running.

## Completed checks

- 308 offline Core tests passed, including voice settings/migration/generations,
  independent scheduling/ownership, safe localized titles, persistent completed
  receipts and partial-feed failure retention.
- Release WinUI build passed without warnings or errors. Czech/English resources
  have 282 matching keys and no duplicate keys.
- All 40 ordinary/voice Task Scheduler definitions passed `TASK_VALIDATE_ONLY`;
  no test task was registered. The dynamic-COM missing-task regression probe passed.
- Inno template safety checks passed for all three architectures. Final x64,
  x86 and ARM64 installers passed architecture, self-contained dependency,
  content and private-path/credential exclusion checks.
- A real unpackaged STA process (no XAML, package-identity error 15700) synthesized
  Czech OneCore WAV in memory. User-approved playback using the actual service
  completed RSS and podcast examples in approximately 6.4 and 6.2 seconds.
  Cancellation stopped a third example after about 3.5 seconds, releasing the
  speech lease. Disabled eligibility produced cancellation without playing audio.
- Review fixes cover receipts loaded only under the transaction lease, settings
  rechecked during headless playback, MediaEnded winning a concurrent cancellation,
  and retaining receipts belonging to temporarily unavailable feeds.

## Installed runtime

The standard x64 installer was launched following explicit action-time approval;
it completed while the installer window was being discovered. The registered
installation and executable now both report 1.10.0. Its executable hash matches
the verified publish payload. The Start Menu shortcut still points to the same
per-user executable and installation directory. No forced close, uninstall,
Developer Mode, security-setting change or silent-install workaround was used.

Computer Use verified the actual installed Settings page, separate named RSS and
podcast voice ComboBoxes, background checkbox, preview buttons and default voice
label (Microsoft Jakub on this host). Opening the RSS voice dropdown exposed Off
and all ten supported intervals in UI Automation. Escape closed it without
changing the value; Tab visibly moved keyboard focus to the preview button.
The tool's structured focused_element sometimes reported the parent pane; visual
focus was therefore checked as well. This is not an automated certification of
every utterance produced by NVDA or of all screen-reader configurations.

Immediately after installation, all five existing settings/subscription/checkpoint/
notification-target files retained their pre-update SHA256 hashes. During the
later Settings/UI session the settings file was reserialized with the new voice
fields at their disabled defaults; its byte hash therefore changed. Ordinary and
voice intervals were rechecked and remain zero, both background options false.
No settings restoration or overwrite was performed. Existing ordinary checks remain manual,
background checks remain off, and voice remains off. The installed disabled
`--background-voice-check rss` worker exited 0 without creating a window or task.
NVDA retained its process identity and original startup time throughout verification.

## Artifacts

All three installers are **NotSigned** according to Authenticode; no claim of a
trusted code-signing certificate is made. Generated binaries and sidecars remain
ignored rather than committed.

| Architecture | Installer SHA256 |
| --- | --- |
| x64 | `bad02cfc66de5a21526c0ad6a328dbe09d4735721facae17a5f617cb2ce011b9` |
| x86 | `65670be3519be070afa677fca324397d7785e9022e5c9c5a9b41445918452c9b` |
| ARM64 | `bcfb496f573cba1ab61d25955f51f3612b88b1fca4caf6881b4af8e2c6e4e12e` |

## Remaining coverage

Real timed fetching of a newly published item through an enabled Windows voice
scheduled task was not exercised against the user's subscriptions. Scheduling
policy, schema, baseline/delivery storage and the headless native speech engine
were tested separately. x86/ARM64 packages were built but not run on corresponding
hardware. A fresh empty-profile installation was not substituted for the user's
existing data. Quiet-mode limitations are documented in [VOICE_ALERTS.md](VOICE_ALERTS.md).
