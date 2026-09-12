# Independent spoken alerts

Introduced in Windows 1.10.0. Voice is **off by default**, independently for RSS
and podcasts. Choose an interval from one minute to twelve hours in each section
of Settings. Ordinary feed checks may remain manual and Windows app notifications
may remain disabled. A separate checkbox allows voice checks after closing ARSS;
it is also off by default and available only in the installed copy.

The initial successful fetch after every off-to-on transition is a silent
baseline. Further checks say only `source reports. title` for RSS or
`podcast releases. title` for episodes, localized in Czech and English. They never
open a browser, change selection, start a podcast or capture media transport keys.
The default Windows OneCore voice is used without changing Windows or NVDA
settings. Preview buttons speak synthetic examples and do not enable monitoring.
During a preview the invoked button stays enabled and becomes a Stop action, so
keyboard focus remains on it. That button, the common Stop preview button and
leaving Settings cancel only that preview.

## Delivery and quiet conditions

Voice checkpoints have their own generation directory. Reading a feed manually or
delivering a toast cannot acknowledge voice items. Successful `MediaEnded` events
are written to an atomic hash-only receipt journal before acknowledging the batch;
partial errors, unavailable feeds and process handovers retain completed receipts.
This reduces duplicate speech on retry, but an operating-system crash exactly
between audio completion and durable receipt writing cannot guarantee exactly-once
audible delivery. A new opt-in generation avoids reading a backlog on re-enabling.

RSS and podcast speech share a cross-process lease and use one separate player at
a time. A title has a two-minute synthesis/playback bound; a whole check has a
five-minute cooperative bound. Titles are plain text, HTML/control characters are
removed, and source/title lengths are limited. Unfinished items retry later rather
than being silently acknowledged. Cancellation and saved settings are checked
throughout playback; no screen reader or other media player is stopped.

Automatic speech waits when `SHQueryUserNotificationState` reports an absent
desktop, presentation, full-screen/busy or initial quiet-time state. The modern
app state `QUNS_APP` is allowed: it identifies a running Store-style app, not
a request for silence. Explicit previews requested in ARSS may play during the
known busy/quiet states, but never on a locked/inactive desktop or after a failed
or unknown session-state query. Session safety is checked throughout playback.
This API **does not reliably cover every modern Windows Do Not Disturb/Focus
mode**. Since speech is independent audio, users should switch voice checks off
when that additional silence is required. Ordinary Windows notification sounds
continue to follow Windows notification policy. Deferred speech can be delivered
on a later successful check. Sleep, network availability and Windows scheduling
mean check intervals are not a real-time guarantee.

## Verification

- Offline policy/storage tests cover own intervals, opt-out defaults, baseline
  generations, unrelated preference preservation, task ownership/argument
  separation, safe text and durable per-item receipts.
- The Task Scheduler schema probe validates 40 definitions without registration.
- A real unpackaged STA process without XAML synthesized Czech OneCore audio.
  Explicitly approved runtime speech tests completed RSS and podcast audio and
  canceled a third example; NVDA retained its process identity and startup time.
- Native UI and installed-build results belong in the release verification record.

## Primary platform references

- [SpeechSynthesizer](https://learn.microsoft.com/en-us/uwp/api/windows.media.speechsynthesis.speechsynthesizer?view=winrt-26100)
- [MediaPlayer](https://learn.microsoft.com/en-us/uwp/api/windows.media.playback.mediaplayer?view=winrt-26100)
- [SHQueryUserNotificationState](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/nf-shellapi-shqueryusernotificationstate)

The high-level Windows input documentation mentions package identity for speech,
but the runtime probe succeeded without package identity on the tested PC. No
voice registration hacks, sparse package or registry changes are used.
