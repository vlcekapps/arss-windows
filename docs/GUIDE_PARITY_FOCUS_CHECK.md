# TV and radio guide focus verification

The deterministic `GuidePresentationTests` cover normalized station aliases,
start/end boundaries, missing ends, Czech calendar dates, DST transitions,
initial-row policy, three-state audio description and timer delay calculation.
They do not constitute an NVDA/UI Automation pass.

Before release, with NVDA kept enabled:

1. Open the guide and Tab through medium, station search, station list, date,
   actions and programmes. Test both a narrow window and enlarged text.
2. Search `ces roz` in Radio and an alias such as `ČRo Pl`. Verify the list and
   spoken result count; an unmatched phrase should announce no results and
   disable Show. Clear the filter and verify the previous canonical station is
   restored. Typing Backspace in the search field must only edit its text.
3. Show today's programme. The currently airing row should be focused; if none
   has a known end, prefer the next upcoming row, otherwise the first. Opening
   yesterday or tomorrow must start at its first row and not claim it is on air.
4. Check an audio-described programme, a known non-described programme and a
   source whose AD data is unknown. Both visible text and row names must clearly
   distinguish the three. Descriptions remain in the programme list.
5. During a programme boundary, keep focus on a different row or on the date.
   The NOW label should change without moving focus, changing the selection or
   clearing/recreating the list. Repeat after a system sleep/wake.
6. Start loading then change station/date or leave the guide. A late completion
   must not replace the new context or steal focus. Also Tab elsewhere while
   loading without changing filters: completion must leave that focus alone.

No machine clock changes, user subscription changes or screen-reader disabling
are required by this checklist. Use test data for controlled boundary checks.
