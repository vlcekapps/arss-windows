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
- Every Windows version handoff must include an Inno Setup installer built by
  `scripts/build-installer.ps1`; do not hand off a bare `bin` executable as an
  installable release. CI must build and retain installers for x86, x64, and ARM64.
- Preserve the permanent Inno AppId and installer mutex. Install per user without
  elevation or Developer Mode. Never force-close ARSS during an update.
- The user has granted standing authorization to install corrected Windows
  versions on this PC after successful verification as part of the normal handoff.
  Update the existing installation while preserving its identity and user data.
  This does not authorize bypassing security protections or system prompts,
  skipping tool-required confirmations, or committing or pushing changes.
- Preserve user data under LocalAppData/vlcekapps/ARSS on updates and uninstall.
  Legacy MSIX data migration must copy atomically, never delete the original or
  overwrite an existing destination. Keep install files separate from user data.
- Verify fresh installation, update/data preservation, running-app protection,
  Start shortcut, direct startup, and keyboard/UI Automation access before handoff.
- Build outputs and private signing material stay untracked. Do not claim a signed
  installer unless its Authenticode signature has actually been verified.
