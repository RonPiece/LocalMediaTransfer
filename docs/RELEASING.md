# Release process

`VERSION` is the single source of truth for the Windows GUI, C++ server,
mobile app, installer, and benchmark client. Product releases use Semantic
Versioning in `MAJOR.MINOR.PATCH` form. Static manifests in several toolchains
must contain a copy; `scripts/set-version.ps1` updates them together, and
repository validation rejects drift. The installer takes its version directly
from `VERSION` at build time and places it in its filename and Windows file
properties.

| Identifier | Purpose | When to change it |
|---|---|---|
| `VERSION` | User-visible product release number across desktop, server, mobile, installer, and benchmark client | When preparing a new product release |
| Browser asset version | Cache key for the browser bundle and its dependent assets | When served browser assets change |
| Git commit | Identifies exact development source and built artifacts | Every commit; no product version bump required |
| `vMAJOR.MINOR.PATCH` tag, `CHANGELOG.md`, GitHub Release | Identifies and describes a published product release | Once the candidate is accepted |
| iOS `CFBundleVersion` build number | Distinguishes iPhone builds with the same product version | Increment before distributing another build when the distribution channel requires it |
| Android version code | Orders updates for the same Android application ID | Advance for distributed builds using the configured build service when Android is included |
| Protocol, pairing, database, and diagnostic schema versions | Select compatibility and storage formats | Only when their own contracts change |

`VERSION` may therefore remain `2.0.0` on commits after the `v2.0.0` tag. Those
commits are development work until a later version is prepared, tested, tagged,
and published. A local tag alone does not establish that a GitHub Release or
downloadable binary was published. Do not rewrite the existing tag just to
relabel later fixes.

The initial public GitHub Release is `v2.0.0` and is marked as a prerelease.
Choose the next version from the approved scope.

- use `2.0.1` for a compatible bug-fix release;
- use `2.1.0` for a backward-compatible feature release;
- use `3.0.0` for an intentionally incompatible product or protocol release.

Do not change the product version after every commit. Change it once while
preparing a release. Protocol versions, database schemas, diagnostic schemas,
and the iOS build number are separate values and are changed only when their
own compatibility rules require it.

## Prepare a version

From the repository root, run:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File `
  .\scripts\set-version.ps1 `
  -Status

powershell -NoProfile -ExecutionPolicy Bypass -File `
  .\scripts\set-version.ps1 `
  -Version "2.0.1"
```

The script updates all product-version locations. Confirm they agree:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File `
  .\scripts\set-version.ps1 `
  -Check
```

Then move the user-visible entries from `Unreleased` into a heading for the
new version. On release day, use the UTC date in `YYYY-MM-DD` format.

## Verify and release

1. Open a focused release-preparation PR. Record the candidate commit,
   intended platforms, and applicable checks from the
   [release acceptance matrix](RELEASE_ACCEPTANCE.md). Use the
   [publication checklist](PUBLICATION_CHECKLIST.md) to review packaged notices
   and confirm private material stays out of releases.
2. Run the full verification dispatcher. Check the hosted Windows and macOS
   compiler results for the candidate. If the candidate includes Android, also
   require its compiler and manifest check plus physical-device acceptance.
   Record device and installer results separately from automated checks.

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\verify.ps1 -Target all
   ```

3. Use a manual Windows release workflow run on the verified candidate to
   exercise packaging without a release tag. To build and independently verify
   the Windows artifact set locally, run:

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\LocalMediaTransfer.InnoSetup\build.ps1 -ReleaseArtifacts -KeepStaging
   powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\LocalMediaTransfer.InnoSetup\verify-release-artifacts.ps1
   ```

   Review the installer EXE, portable ZIP, checksums, and bundled notices.
   Record the source SHA and artifact hashes used for installation acceptance.
4. Obtain approval to merge the release PR. Confirm the exact resulting commit
   on `main` has passed the required checks. Review existing local and remote
   tags and GitHub Releases before obtaining approval to create and push a new
   annotated version tag. Keep existing tags at their original commits.
5. The tag starts the Windows release workflow. It builds from that commit,
   tests the staged server, verifies the checksums, attests artifact provenance,
   and attaches the verified artifact set to a draft. If a gate fails,
   diagnose and rerun the same candidate when possible. If a fix changes the
   candidate commit after tagging, prepare a new version and tag.
6. Review the draft's notes against `CHANGELOG.md`, verify the attached files
   and their provenance, and close the applicable acceptance rows. Obtain
   explicit publication approval before publishing the draft. Android Play or
   iOS store submission requires its own approval and acceptance evidence.

## iOS build number

The user-facing iOS version is the same product version in `VERSION`. Apple's
build number (`CFBundleVersion`) is a separate monotonically increasing value
when distributing multiple builds of the same product version. The current
unsigned-IPA workflow is not an App Store release; if App Store or EAS
distribution is added, document and automate the build-number increment before
the first submission.

## Workflow security

The Windows release build has read-only repository permission. Checkout does
not retain credentials. All actions in that workflow are pinned to official
repository commit IDs. Only the separate publish job receives `contents: write`.
It does not check out or execute repository/artifact code, restore dependencies,
or access build caches. It downloads this run's artifact by immutable artifact
ID, verifies the exact expected checksum entries and creates a draft release.
Branch dispatch still builds artifacts without creating a release.

`tests/test_release_workflow.ps1` executes the actual inline publisher script
against synthetic artifacts with a local `gh` stub. It checks valid publication
and rejection of missing/duplicate/wrong checksums, path traversal, invalid
versions and mismatched tags. It performs no GitHub writes. A hosted tagged run
is still required to validate real Actions permissions and artifact handoff.

This follows [GitHub's secure-use guidance](https://docs.github.com/en/actions/reference/security/secure-use)
on immutable action references and job-level least privilege.

The separate provenance job downloads the immutable tested artifact and uses
GitHub artifact attestations. Only that job receives `id-token: write` and
`attestations: write`; it does not execute repository or artifact code. The
draft publisher requires successful attestation. Verify a downloaded artifact
with `gh attestation verify <artifact-path> --repo RonPiece/LocalMediaTransfer`.
Provenance is not Windows Authenticode signing. A signing identity and an
installation acceptance run are still required before claiming signed release
readiness. See [GitHub artifact attestations](https://docs.github.com/en/actions/how-tos/secure-your-work/use-artifact-attestations/use-artifact-attestations).

The iOS build records its commit, Xcode, Swift, Node, CocoaPods and generated
`Podfile.lock` alongside the unsigned IPA. This makes resolution inspectable;
it does not freeze the hosted image or turn the generated lockfile into a
locked input. Establish a reviewed native lockfile/toolchain baseline from a
successful macOS run before claiming fully reproducible native iOS builds.
