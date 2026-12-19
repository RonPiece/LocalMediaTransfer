---
name: lmt-release
description: Prepare a Local Media Transfer release. Use for product SemVer, release candidate checks, annotated version tags, Windows artifacts and provenance, or review of a GitHub Release draft.
---

# Local Media Transfer Release

- Read [the release runbook](../../../docs/RELEASING.md) and
  [the acceptance matrix](../../../docs/RELEASE_ACCEPTANCE.md). Compare
  `VERSION`, the latest published release, and the intended change before
  proposing a number. Use `scripts/set-version.ps1 -Status` to locate version
  copies and `-Check` to verify them.
- In the release PR, record the exact candidate commit, supported platforms,
  relevant automated runs, and the physical-device and installer evidence.
  Use `$lmt-windows-build` for Windows toolchain failures,
  `$lmt-reliability-tests` for transfer and process gates, and
  `$lmt-benchmarking` for comparable performance evidence.
- Use the existing release workflow for packaging. Check the draft's installer,
  portable ZIP, checksum file, license bundle, and artifact provenance against
  the tagged commit and review its release notes.
- Get the user's approval for each gated action described in the runbook.
  Keep published tags fixed. Keep local engineering notes and raw diagnostics
  private.
