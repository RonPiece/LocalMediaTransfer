# Tab contracts and source map

Paths below are relative to src/LocalMediaTransfer.GUI. Use MainWindow.xaml.cs, App/AppShellController.cs and Services/Pipe for cross-page state. Inspect each referenced feature's XAML and code-behind.

## Receive — Features/Dashboard
Own local readiness, address, QR and temporary pairing. Share App/ReceiverControls across surfaces. Start, verify, ready, stopping, stopped, conflict and failure need distinct states. Enable entry points only after verified readiness. Preserve position and the edge indicator across TEST and production. Keep discovery opt-in. A remembered sender may reconnect while first pairing is closed. Require consent for every new Windows transfer. Keep mobile and browser policies separate. Use folder, stop and play icons with labels. Tint the readiness badge red when stopping or offline and restore the default tint once ready. On stop or restart consider active clients, pending approvals and the other direction.

## Send — Features/Send and ../LocalMediaTransfer.WindowsClient
Guide destination, selection, then transfer. Show a useful name plus address once, with either alone as fallback. Verify identity, environment, protocol and credential before trust. Never replace a pin using a display name. Preserve selections through navigation and retry. Merge picker and drop selections by path. Reject folders or unusable sources explicitly. Freeze mutation during approval and sending. One fresh manifest and approval per send, up to 10,000 files. Keep UI row identifiers independent of wire IDs.
Show stage, elapsed time, acknowledged bytes over planned payload excluding skips, file outcomes and rolling decimal MB/s. A large file can be 99% sent and still have zero files completed. Separate approval wait from payload time. Keep cancel accessible. Clear successful selections and retain pairing. Preserve completed files on interruption. If permission is lost, require new approval for remaining work. Do not promise byte-level resume without evidence.

## Activity — Features/Activity and App/TransferReport*
Use one responsive table with Windows transfers and Mobile transfers tabs. The latter includes browser sessions from the same receiver history. Keep clear history scoped to that store. Report locates the exact Windows JSON or exports the selected mobile session under Reports/Mobile using its own stable key. Never guess by timestamp or file count. Keep navigation stable. Offer live outgoing progress from the sender even with the local receiver stopped. Show incoming metrics only while active and fresh. Label directions independently. Idle users need searchable or browsable results, not empty graphs. Source receiver history from the pipe and Windows diagnostic entries from local JSON. Make their retention and clear scope explicit. Support old schemas, corrupt or missing files, failed writes and app restart. Avoid drawing the same session twice as two successful copies. Open the exact report. Separate user summary and typed diagnostics. Omit credentials, fingerprints, local paths, names and raw remote messages. Record unknowns as unavailable.

## Network — Features/Network
Reflect current local endpoints, connectivity and log events. Disable stale copy actions while offline or restarting. A listening socket does not prove pairing. Refresh after navigation, interface change and reconnect. Preserve logs without secrets.

## Security — Features/Security
Separate inbound trusted senders from saved destinations. Distinguish Windows, Android and iOS. Labels and device icons are presentation hints. Show offline versus empty versus unreadable. Put Trusted devices and saved receivers first with the phone policy below both. Stretch Session Token and Connection History to the same height on wide layouts. Put HTTPS identity last across the full width. Keep the fingerprint row visible, masked by default, with an inline eye and explicit copy. Remask after navigation. Explain identity reset consequences and prevent destructive actions racing a transfer. Verify revoke, forget and stale credentials in both directions.

## Settings — Features/Settings
Trace settings to actual server options. Protect folder changes, collision policy and HTTP changes that restart the receiver. Keep independent preferences available. Revert denied or failed changes. Verify persistence, tray exit versus hiding and TEST isolation.

## About — Features/About
Check version and channel, support links, licensing and update action. Distinguish protocol incompatibility from a different build string. Give actionable offline, current and update-available states. Keep network checks user initiated unless explicitly enabled.
