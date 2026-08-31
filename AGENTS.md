# ARSS Windows project rules

- Use standard WinUI 3 controls and Windows UI Automation semantics. Keyboard,
  Narrator, and NVDA access are release requirements, not optional polish.
- Keep RSS articles external: open them only in the user's default web browser.
  Podcast media may play only in the app's standard `MediaPlayerElement`.
- Canonical guide station IDs are provider-neutral `tv.*` and `radio.*` values
  from the vendored ARSS Contract. Resolve legacy provider IDs only through the
  contract provider maps.
- Vendor only immutable, checksum-verified ARSS Contract releases. Never record
  a fabricated tag or commit in the lock file.
- Never commit credentials, signing certificates, private filesystem paths,
  licensed audio, generated packages, or build output.
- Keep core parsing, storage, and guide logic independent from WinUI so it can
  be exercised by offline unit tests against contract fixtures and goldens.
- Do not commit or push until the coordinating task explicitly approves it.
