# Local Media Transfer mobile app

Developer guide for the shared iOS and Android Expo app. The source project
is `src/LocalMediaTransfer.Mobile`; generated native projects are local build output.
The user-facing overview lives in the
[root README](../../README.md).
The [styling guide](../../docs/IOS_STYLING.md) describes semantic colors, typed
appearance recipes, grouped controls, saved System/Light/Dark preference and
local problem-file previews, plus the Light/Dark device review checklist.
The shared user-visible transfer rules live in
[`docs/TRANSFER_UX_CONTRACT.md`](../../docs/TRANSFER_UX_CONTRACT.md).
The [maintainability plan and responsibility map](../../docs/IOS_REFACTORING.md)
describe diagnostics, transfer accounting, pairing helpers and UI lifecycle
ownership, including the native modernization work intentionally kept separate.

## Purpose

This project is one Expo SDK 57 TypeScript client for iOS and Android. Shared
screens and transfer orchestration remain in `src/app`, `src/features`, and
`src/services`. Swift in `modules/local-media-transfer-native/ios` and Kotlin
in `modules/local-media-transfer-native/android` provide installed-app features.
Android's system picker and review screen live in `src/platform/android/media`;
the PhotoKit album grid and drag selection live in `src/platform/ios/media`.
Small `.ios.ts` and `.android.ts` entry points select these implementations.
See [Android implementation and release gates](../../docs/ANDROID_MOBILE.md).

The installed iOS app is responsible for:

- QR/manual pairing with the Windows desktop;
- certificate-pinned HTTPS sessions;
- opt-in nearby desktop discovery;
- media selection and upload progress;
- original/current Photos resource expansion and candidate-only SHA-256;
- native raw file uploads in bounded chunks;
- trusted reconnect using a receiver-specific Keychain credential. Update the receiver
  and iPhone together and pair again after upgrading from shared credentials.

The Base64 compatibility path remains available for Expo Go, but the installed
TEST development client is the physical-iPhone development path because Expo Go
cannot load `LocalMediaTransferNative` and current iOS Expo Go releases may not
retain this SDK checkpoint.

From Home, **Photos** opens the album picker and **Files** opens the iOS document
picker in the installed app. Select individual files from On My iPhone, iCloud
Drive, or another document provider, then review the receiver and file list
before sending. You can add more files on review and retry eligible failures
from the results screen. Files requires a verified HTTPS receiver. The app
opens one provider file at a time and confirms duplicates with the receiver.

### Developer Files check and reports

On the installed iOS TEST development client, connect to the Windows TEST app
over verified HTTPS. In **Settings → Developer Reports**, tap **Run Files
check** and choose disposable files. The app starts the normal Files transfer
and sends the finished JSON report to the same receiver. Windows stores reports
in the **Reports** subfolder of its TEST upload directory. The transfer result
shows whether Windows confirmed the report.

The scrolling history retains up to 25 reports, subject to seven days and a
5 MiB total on the iPhone. Select one or more finished TEST reports and tap
**Send selected to Windows**, or use **Send all finished to Windows** to retry
the available reports. The share controls export a JSON file independently of
Windows. The Files check uses real transfers and is separate from the simulated
scenarios under **UI Preview**.
A provider file that makes no preparation progress for 60 seconds fails with a
message to select it again. Retry checks the staged content against the first
prepared version. A changed or unverified file must be selected again.

## Source structure

```text
src/
  app/             App shell, navigation, and app-level controllers
  api/             HTTP API client and response contracts
  components/ui/   Generic reusable UI primitives only
  features/        Shared home, connection, transfer, history, and settings screens
  security/        Pairing, fingerprint, trust, and credential helpers
  services/        Native bridge, upload manager, shared selection and storage
  platform/ios/    PhotoKit album picker, drag selection, media scanner
  platform/android/ System picker review and Android media adapters
modules/local-media-transfer-native/
  ios/             Swift native services
  android/         Kotlin native services
  theme/           Theme tokens and runtime theme helpers
```

Feature-specific UI, text, hooks, and types should stay inside `features/*`.
Shared UI primitives belong in `components/ui`. API calls, storage, security,
upload, and discovery logic should not be placed in generic UI components.

## Required constraints

- Keep `expo` and `jest-expo` on the Expo SDK 57 line.
- Keep `expo-dev-client` on the Expo SDK-resolved version. The TEST development
  client is a Debug-only developer tool; do not replace the production IPA with
  it.
- Use Node.js 24 LTS and npm 11 for local checks and the IPA workflow.
- Keep `@react-native/jest-preset` aligned with React Native so npm 11 clean
  installs satisfy the SDK 57 `jest-expo` peer contract.
- Keep `tailwindcss` pinned to exactly `3.3.2` for NativeWind v2.
- Keep `react-native-reanimated` at `4.5.1` and
  `react-native-worklets` at `0.10.1`, the Expo SDK 57-resolved versions. The media picker
  uses UI-thread worklets for frame-rate-independent drag auto-scroll.
- Use `npx expo install <package>` for Expo/native dependencies.
- The `ios-tests` verification target checks installed dependencies against the
  version map bundled with the locked Expo package. Expo's online recommendation
  can change after a commit, so this CI check runs in offline mode. When updating
  Expo dependencies, also run `npx expo install --check` online, update the
  manifest and lockfile together, and rerun `ios-tests`.
- Start Metro with `npx expo start --offline`.
- Use `npx expo start -c --offline` when Babel/CSS cache is stale.
- Expo Go cannot load `LocalMediaTransferNative`.
- Windows cannot compile the Swift module; the macOS GitHub workflow is the
  native compiler gate.

## Supported modes

| Mode | Use for | Capabilities |
|:---|:---|:---|
| Installed IPA | Real device testing and normal use | Pinned HTTPS, UDP unicast discovery, Keychain credential, original/current PhotoKit export, CryptoKit preflight, native raw uploads |
| TEST development client | Fast Refresh against Metro on Windows | Same native module as the installed IPA, plus the Expo launcher and developer menu; requires the Windows Metro server while developing |
| Expo Go | UI development and compatibility checks | QR/manual connection and Base64 compatibility uploader; no native hashing or archival Photos fidelity |
| Browser fallback | No installed app available | Local web upload page from the Windows server |

The TEST app has a **UI Preview** entry only in Settings, available before
pairing. Its catalog
opens real screens with sample loading, offline, transfer, result, and error
states without pairing or selecting real media. Transfer playback can be
paused or scrubbed; screenshot mode hides the developer controls. See
[Mobile UI Preview](../../docs/MOBILE_UI_PREVIEW.md) for usage and isolation
limits. Production does not expose this workspace.

Installed builds honor the persistent **Transfer while preparing** preference
through one 250-item prepare-first window. Larger native selections
automatically use storage-saving streaming and disclose that adjustment. In
streaming mode, native preparation uses windows of 16 assets and a two-item
ready queue so uploaded/skipped files can be released while later media is
prepared. ETA remains unavailable until preparation finishes and the final
planned bytes are known. The window and queue values bound native work and
temporary storage; they are not transfer limits.
After the first acknowledged upload, the transfer screen keeps the stable
`Transferring while preparing media` headline and replaces the large combined
ring with two compact rows for preparation and transfer. A separate three-column
row shows media left, acknowledged bytes, and current speed. Window-local
duplicate counters and queue-capacity transitions remain diagnostic so the
visible layout does not jump. The expanded headline disclosure always shows
its storage-protection and Windows duplicate-decision explanations as two fixed
paragraphs rather than switching with the active native window. Preparation progress events cross the React Native
bridge at most about every 100 ms, with an immediate first and guaranteed final
update.

Every native temporary file has layered ownership cleanup: terminal upload,
skip, or per-file failure releases it immediately; cancellation, fatal session
failure, and module teardown remove the remaining session directory; a later
app/module start removes stale directories left by process termination. PhotoKit and
AVFoundation failures also delete partially written destinations before session
registration. iOS suspension may retain a live session until it resumes, while
process termination relies on the next-launch stale-directory cleanup.

The app reads available disk capacity to choose safe preparation behavior. Keep
the corresponding `NSPrivacyAccessedAPICategoryDiskSpace` required-reason entry
in `app.json`; the value is not included in transfer requests or diagnostics.

Swift responsibilities are separated under
`modules/local-media-transfer-native/ios`: the Expo bridge composes dedicated
Photo preparation, native upload, pinned HTTP, discovery, and passive thermal
monitoring services. Production and TEST currently use monitor-only thermal
policy, so temperature observations never pause or reduce preparation or
uploads and no thermal banner is shown.

The free Windows-first install path is:

1. Commit and push the intended branch.
2. Run the manual `ios-unsigned-ipa.yml` GitHub Actions workflow.
3. Download the unsigned IPA artifact.
4. Use Sideloadly on Windows to sign and install it.

See [Unsigned IPA + Sideloadly](../../docs/IOS_SIDELOADLY.md).
See [Environments, build profiles, and Metro](../../docs/IOS_BUILD_CONFIGURATION.md)
for the supported build targets, JavaScript runtime selection, and installed
environment checks.
For Fast Refresh with the native module, run the `ios-unsigned-ipa.yml` workflow
with the `test-development` build target, sideload its TEST IPA, and start Metro with
`npm run start:dev-client`. That command explicitly selects the TEST environment
and its dedicated `exp+ronthedev-local-media-transfer-iphone-2026-test`
development-client URL scheme. Keep the production IPA installed for normal use.
The same macOS workflow also runs for pull requests and is required by the
Windows release workflow. It records the native toolchain and generated
Podfile.lock alongside the IPA; a local Jest pass does not replace that build.

## Commands

Run these from `src/LocalMediaTransfer.Mobile`.

Before using the iOS project on a fresh checkout, or after changing its
`package.json` or `package-lock.json`, restore its locked JavaScript and
TypeScript tools with `npm ci`. This includes the `cross-env` command used by
the Metro start scripts. You do not need to repeat this before every Metro
start.

```powershell
npm ci
npm run start:dev-client
npm run start:go
npx tsc --noEmit
npm run lint
npm test -- --runInBand
```

Use this if dependencies drift after changing Expo packages:

```powershell
npx expo install --fix
```

## System appearance

Both TEST and production, and both Development and Release, follow the iPhone's
system Light/Dark appearance. Keep NativeWind 2's native dark variant enabled
by leaving Tailwind's `darkMode` setting unset; setting it to `media` emits
browser-only conditions that do not match native appearance. Use paired light
and `dark:` color classes, or `useThemePalette()` for inline styles and icons.
Status-bar content follows the same normalized system theme.

After changing theme configuration, restart Metro with its cache cleared:

```powershell
npm run start:dev-client -- -c
```

An installed Release IPA uses its embedded JavaScript and must be rebuilt and
reinstalled to receive theme fixes. JavaScript tests exercise compiled native
styles, but appearance still needs a physical-iPhone check in both modes.

## Do not break

- Do not upgrade Expo, React Native, Jest Expo, NativeWind, or Tailwind without
  checking SDK 57 compatibility.
- Do not use broadcast or multicast discovery. The app uses bounded UDP unicast
  because multicast requires an Apple entitlement that does not fit the free
  sideloading path.
- Do not put session tokens or trusted-device credentials in discovery packets.
- Do not display or copy the trusted-device credential in the UI.
- Do not create upload `Blob`s from `ArrayBuffer` or `ArrayBufferView` on Expo
  SDK 57. Keep the bounded Base64 compatibility uploader for Expo Go.
- Do not start one native operation per selected asset with unbounded
  `Promise.all`.
- Keep installed-app Photos filename resolution sequential and capped at 250
  assets per native preparation call. By default prepare only the primary
  representation shown in Photos. The opt-in `Include additional media
  components` preference adds original edited resources, Live Photo motion,
  RAW/JPEG companions, and other legitimate secondary resources. Apply that
  policy in the Swift catalog before export, and never permit implicit iCloud
  downloads.
- Do not turn a bounded preparation-window size into a session-wide file-count
  limit. Before overlap begins, the active ring counts analyzed selected assets.
  During streaming overlap, compact preparation and transfer rows replace the
  ring without exposing window-local denominators. After preparation finishes,
  the ring visibly resets with a `files` unit for terminal transfer progress. The UI
  must label the active preparation,
  duplicate-checking, or transfer phase and explain that
  edited renditions, Live Photos, and RAW components can make the file total
  larger than the asset total. Do not imply that overlapping phases are a
  strictly sequential wizard.
- Diagnostic schema 6 names selected assets, prepared assets, and expanded
  files separately. Keep aggregate failure counts exact, retain at most 1,000
  allow-listed per-file failure rows, and report how many detail rows were
  omitted. It also records exact aggregate preflight effectiveness plus every
  window's base timing and at most 64 detailed hashing, retained-byte, worker-
  idle, and receiver-timing outlier windows; see
  `../../docs/DUPLICATE_PREFLIGHT_DIAGNOSTICS.md`. Diagnostic persistence remains
  optional and must not fail a transfer.
- Schema 5 also keeps fixed-size, privacy-safe materialization aggregates by
  broad path: request-to-ready duration, temporary bytes written, maximum
  outliers, and temporary-file lifetime through terminal release. It never
  records filenames, Photos identifiers, or one row per component.
- Keep `transferFilename` separate from Expo's filename. Resolve it once during
  bounded preparation, then pass that exact value to the native uploader; do
  not repeat a PhotoKit lookup for every uploaded file. Expo Go remains a
  best-effort filename fallback.
- Reconnect first requires the expected environment identity from public health,
  then validates the saved credential with the server; health alone is not
  authentication. Missing or mismatched environment identity fails before token
  verification.

## Current performance status

- Selection membership and counts use a `Set`, drag movement applies only the
  changed range, and drag activation records original state lazily for cells
  the gesture actually touches. It does not clone the complete selected set.
- The picker renders the first 120 assets promptly and fetches more pages near
  the end of the list. `Select All` deliberately finishes loading the album
  before selecting it. The grid keeps a five-viewport render window, uses disk
  thumbnail caching, and requests early iOS image resizing to bound decoded
  image memory during long Recents-library scrolls.
- The three-column FlatList layout callback treats its index as an already-
  grouped row index. Dividing it by the column count again corrupts virtual
  spacer offsets and causes increasingly large blank regions while scrolling.
- In Expo Go, a bare manually entered desktop address defaults to HTTP port
  8080 and the pinned-certificate field is hidden. The installed app keeps
  pinned HTTPS on port 8443 as its manual-entry default.
- Installed iOS hashes only receiver-selected candidates and local same-size
  groups in Swift with two bounded CryptoKit workers. Expo Go performs no
  JavaScript hashing and falls back to authoritative server finalization.
- Live transfer speed, elapsed time, and eligible rounded ETA update once per
  second; byte/file state is coalesced every 100 ms. Before all selected media
  is prepared and final planned bytes are known, the UI shows elapsed time and
  no ETA. Afterward ETA warms up and smooths variable rates, becomes
  `Calculating…` when samples are stale, and reports
  `Finishing…` after upload bytes are acknowledged but finalization is still
  running.

Review the local private engineering notes, when available, before revisiting
an earlier optimization or bug-fix approach.

## Related docs

- [Root README](../../README.md)
- [Discovery and pairing](../../docs/DISCOVERY_AND_PAIRING.md)
- [Upload protocol](../../docs/UPLOAD_PROTOCOL.md)
- [Unsigned IPA + Sideloadly](../../docs/IOS_SIDELOADLY.md)
- [Transfer metrics](../../docs/TRANSFER_METRICS.md)
- [Security policy](../../SECURITY.md)
