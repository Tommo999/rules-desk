# Release Rules Desk

Rules Desk publishes two independent releases. The Windows app uses the latest desktop release for its update feed. Foundry uses the stable module manifest.

## Windows desktop

1. Update `release/windows-notes.md` and push a desktop tag such as `v0.2.1` from the tested commit. **Windows release** builds two self-contained Windows x64 distributions, creates the Velopack full package and feed, generates a SHA-256 checksum file, and attests the assets. It uploads everything to a draft.
2. On a Windows 11 x64 test machine, check the installer, portable ZIP, and exact contents of the draft. For upgrade testing, build two versions into fresh output directories with `release/Build-Windows.ps1 -SmokeTest`. Use a separate Windows test account to check local-data persistence. Serve the newer build's `assets` directory on `127.0.0.1:42820` and install the older build. Smoke builds use a separate installer ID and the loopback feed. Check quiet offline startup, manual check, failed-download retry, download cancellation, restart deferral, and preservation of existing files in `%LOCALAPPDATA%\RulesDesk`.
3. Run **Publish verified release** on `main` with the desktop tag. It verifies the draft's attested checksums, publishes the release as **Latest**, and checks the public feed. The installer and updates are unsigned, so Windows can show a publisher or SmartScreen warning. The GitHub attestations and checksums verify distribution integrity and build origin.

To verify a downloaded asset, run `Get-FileHash -Algorithm SHA256 .\<file>` and compare the result with `SHA256SUMS.txt`. To verify its GitHub build provenance, run `gh attestation verify <file> --repo Tommo999/rules-desk`.

## Foundry module

1. Bump the version in `foundry-module/module.json` and push the matching tag, such as `foundry-v0.1.0`. **Foundry release** stages the versioned ZIP, its manifest, and attested checksums.
2. Verify the draft in a disposably hosted Foundry V14 instance. Start with a fresh module install and test an upgrade when a previous module version is available. Use the same Foundry world with GM and player sessions to check that the private queue stays private and that chat and panel sharing still work.
3. Run **Publish verified release** with the Foundry tag. The workflow checks that the desktop feed is available. It publishes the module release, verifies the public ZIP, then advances the manifest on `foundry-manifest`. The Windows release keeps its **Latest** slot.

Review release assets before promotion. The starter index contains rule names, citations, aliases for lookup, and links. PDFs, model weights, user libraries, and session captures belong outside the repository and release assets.
