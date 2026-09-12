# RSS and podcast navigation regression checklist

This is a manual test procedure, not a record of a successful runtime test.
`scripts/verify-feed-navigation.ps1` checks source wiring only. Passing that
script, a build, or core tests does not prove keyboard or screen-reader access.

## Preparation

Use a Windows build made from the change being verified. Record its version,
architecture, Windows version, and screen reader/version in the test report.
Keep NVDA or Narrator running throughout its pass; never disable accessibility
to make automation pass. Repeat the keyboard cases without a screen reader.
Do not clear application data, remove existing channels, or overwrite the user's
subscriptions. Use existing feeds or a separate, explicitly authorized test
profile. Do not let a delayed network request be mistaken for no request.

Run the RSS cases with at least two channels, including one with several
articles. Run the equivalent podcast cases with at least two podcasts and a
feed with playable episodes. Record absent test data or unavailable network as
an untested case, not a pass.

## Keyboard and screen-reader checks

- Start ARSS. The RSS channel list is immediately reachable/focused, with an
  intelligible list name and row label. Loading the overview must not open a
  channel, a browser, or media playback.
- Explicitly activate RSS or Podcasts in the application navigation, including
  activating the already-visible section. Focus lands in its channel/podcast
  list. Navigating between section labels must not cascade into feed activation.
- Use Down, Up, Home, End, and held Down/Up in the channel list. Only selection
  and focus change: no feed load, article list focus, browser, or playback.
- Press Enter on a channel once. Its articles/episodes load and focus moves to
  a row in the resulting list. The first article must not open in a browser;
  the first episode must not start playing.
- Repeat the preceding case with Space, and with Enter held long enough for
  keyboard autorepeat. A held activation key must not open the first article,
  start media, or repeatedly reload the channel. Release the key before the
  next step. A subsequent, fresh activation must still work normally.
- Browse articles/episodes with arrow keys. No external opening or playback
  occurs until explicit activation. Enter on an article opens that one article
  once in the default browser. Enter on an episode starts that episode once in
  the app player. Verify Space and pointer activation separately.
- Return from the browser normally; the article selection remains usable.
  Activate the visible Back button in ARSS. Focus returns to the same channel
  row. Press Down: the next channel is selected but not opened. Press Enter to
  open it deliberately. Repeat for podcasts, checking playback stops on Back.
- Repeat that return using a fresh, unmodified Backspace in the article list.
  Focus returns to the previously selected RSS channel, not the first channel
  unless that was selected. A second fresh Backspace in the channel list focuses
  the selected RSS item in the primary navigation (RSS, Podcasts, TV/radio guide,
  Settings). It must not navigate to another section or close ARSS. Repeat with
  episodes and podcasts; the first return stops playback just like visible Back.
- Hold Backspace in a populated article/episode list until autorepeat occurs.
  It returns only one level to the channel/podcast list, not directly to primary
  navigation. Release and press it again to return the second level. Repeat
  from the channel/podcast list: holding the key must not activate or dismiss
  the primary navigation. Backspace there has no ARSS Back action.
- After Backspace restores a channel row, use Up/Down/Home/End. These keys still
  only change selection. After Backspace focuses primary navigation, use its
  arrow keys: focus movement must not activate a section; Enter/Space activates
  the chosen section and focuses its list. Repeat in a narrow window where the
  navigation pane was collapsed, checking the pane opens and focus is visible.
- In the Add-channel dialog, and in editable settings, enter disposable text
  without saving. Backspace deletes text normally; Ctrl+Backspace retains native
  text-editing behavior. Cancel the dialog to avoid changing subscriptions.
  Modifier chords (Shift/Ctrl/Alt/Windows plus Backspace) in a list must not run
  ARSS Back. Use only chords safe for the current OS/screen-reader setup, and
  record any reserved chord as not tested rather than overriding its owner.
- Verify Tab and Shift+Tab: channel list, article/episode list when populated,
  then toolbar buttons. Native lists act as one tab stop with arrow navigation
  among rows; every toolbar and player control remains reachable. Reading order
  agrees with the visible layout, with the page heading before content.
- Test a slow feed: activate it, then select another channel, press Back where
  available, or switch application section before it completes. Completion must
  not restore stale articles, reveal an obsolete Back button, or steal focus.
  Include Backspace from the still-focused channel list while its feed is
  loading: focus remains in primary navigation after the request completes.
- Check an empty list and an empty feed. The list/empty state remains reachable,
  Add remains accessible, and focus must not jump to invisible or unrelated
  controls. Test a failed feed request and successful retry as well.
  Backspace on an empty article/episode list returns to the channel/podcast
  list. Backspace on an empty channel/podcast list returns to the selected
  primary-navigation item. Do not remove the user's existing feeds to test it.
- If add/remove are tested in an authorized disposable profile: a new channel
  is selected without unexpectedly launching content; removal leaves usable
  focus; a failed save cannot activate the restored selection.
- Activate an existing podcast episode notification deliberately. Its intended
  episode still loads/plays through the explicit notification path. Changing
  selection without invoking a notification must not trigger this behavior.

## Pointer, layout, and semantics

- Single-click a channel, then single-click an article or episode. Each action
  performs only its own level of activation. Check fast sequential clicks and
  an ordinary double-click for accidental opening of unrelated content.
- At both narrow and wide window widths, lists visually precede action buttons.
  At enlarged Windows text size, verify no clipped labels or unreachable
  controls and that the toolbar can scroll when needed.
- Inspect standard UI Automation list and row semantics with the screen reader
  still enabled. Selection and Invoke must remain distinct operations. Record
  focus placement and announcements; do not infer them from a screenshot alone.

## Recording results

Record each group as passed, failed, or not tested, including the specific input
and build used. Keep static source checks separate from actual keyboard,
pointer, UI Automation, and screen-reader observations. Include the expected
browser/media side effects only where the user deliberately activated content.
