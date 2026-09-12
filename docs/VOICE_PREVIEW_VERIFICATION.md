# Voice preview regression checks

`scripts/verify-voice-preview.ps1` runs automatically before every Inno installer
build. It is a source-wiring guard, not runtime accessibility or speech certification.

The guard verifies matching Czech/English voice resource keys, dedicated plain
runtime resource names (not XAML property identifiers), a still-enabled initiating
preview button that becomes Stop, exception-safe cancellation-token lifetime, and
the tested `VoiceSessionPolicy` for explicit previews versus background speech.

Before a release, verify on the running installed application with NVDA active:

- Activate each voice preview with the keyboard and confirm the expected feed
  name and headline are spoken using the selected system voice.
- Confirm focus remains on the initiating button, which becomes Stop; activate
  it again to cancel, then run another preview successfully.
- Check the separate Stop control and focus return to the initiating preview.
- Leave Settings during a preview; speech stops without changing subscriptions,
  ordinary monitoring, or independent voice intervals.
- Repeat previews after completion and after cancellation; no disposed-token
  exception or permanently disabled controls may remain.
- Confirm explicit preview works in an active WinUI/Store-style app session.
  Background speech still respects the stricter availability policy; neither
  path may speak when the desktop is absent, locked, unknown, or the query fails.

Run the offline Core tests for the exact session-state policy. Source checks alone
do not establish actual audio output, focus behavior, NVDA announcements, lock-screen
privacy, or delivery from a scheduled Windows task.
