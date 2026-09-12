# All RSS articles and podcast episodes

Version 1.11.0 adds **All / Vše** as the first list row when at least two real
subscriptions of that kind exist. RSS and podcast thresholds are both two. The
row is a transient view, not a subscription: it is never saved to OPML, exported,
deleted, selected as a default feed, or included in ordinary/voice monitoring.

Activating All downloads the currently available feed items from every real
subscription of that kind, using at most four simultaneous requests. Each
source is limited to 35 seconds for the entire download, including its response
body; a stalled body becomes an individual source failure. One failed
source does not discard successful sources. The live status reports loaded and
failed source counts and the first five failed source names. Cancelling, Back or
changing selection invalidates late results. This is not a historical archive or
an offline cache: a failed source contributes no items on that load.

The visible and UI Automation row name is **title, source, date** (followed by
episode duration, when present). All always shows dates independently of the
single-feed date toggles. Missing dates are explicitly labelled. Real source
identity and episode media URLs stay attached to each row; identical titles and
URLs in different feeds are not merged. RSS still opens only in the browser and
podcasts use the existing native player.
Ordinary news entries without a playable enclosure in mixed podcast feeds are
excluded from the combined episode list and its item count.

Settings contains independent **Sort all RSS articles** and **Sort all podcast
episodes** selectors:

- By date (default): newest first, missing dates last.
- By source: source names in the active culture's alphabetical order, then
  newest first within each source, missing dates last in that source.

Source URL/ID and item title/URL/media/ID/position provide deterministic ties.
Changing one preference does not change the other, subscription order or the
ordinary and voice check schedules. Unknown persisted values normalize to date.
The new order is used the next time All is opened or refreshed.

The subscription filter matches All only by its localized label. Filtering a
source name does not make All silently represent that filtered subset. Back and
Backspace retain the selected All row, using existing guarded native navigation.

## Verification

- `dotnet test ARSS.Core.Tests/ARSS.Core.Tests.csproj -c Release`: includes
  threshold, virtual-row naming/type isolation, localized sorting, deterministic
  ties, missing dates, cross-source duplicates/media identity, partial failure,
  cancellation, concurrency limit and independent preference persistence.
- `scripts/verify-aggregate-feeds.ps1`: source-wiring/resource guard, invoked by
  every Inno build. This is not a runtime accessibility certification.
- Actual UI checklist: check All first at two subscriptions, explicit Enter opens
  only its item list, arrow keys do not activate items, source/date names, source
  deletion disabled, Backspace returns to All, filters retain all-membership
  semantics, independent sort selectors, unchanged user subscriptions/settings.

See the release verification record for the checks actually performed.
