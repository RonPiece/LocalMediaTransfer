# Regression scenarios

Use isolated test profiles as specified in AGENTS.md. Never manipulate a running user's receiver or normal media. Use the same verified ZIP for baseline tests and record each build for compatibility tests.

1. Pair A to B manually, then through discovery. Reconnect saved trust with pairing closed. Check renamed host, missing name, duplicate IP label, stale address, changed fingerprint and incompatible protocol. Try both directions.
2. Select a photo, video and archive together, then append a drop. Navigate away and back. Remove invalid rows and repeat a successful send without re-pairing. Verify thumbnails, fallback, focus, result list and reveal on supported local files.
3. Exercise 0, 1, 102, 1,000, 1,001, 10,000 and over-limit selections as appropriate. Assert one logical approval, bounded rows, no lost tail, all-skipped, mixed duplicate, same name different content and unavailable source.
4. Transfer uneven files. Compare acknowledged bytes, completed files and elapsed time on Send, Activity, both dialogs and JSON. Navigate through all tabs during upload. Test A receiver already off, A stop attempt, B stop attempt, cancel, decline, lost network, low disk and a fresh retry. Never conflate A stopping its receiver with B dropping the upload.
5. Restart and inspect history. Parse legacy and current reports, unreadable or malformed JSON, failed report directory and simultaneous finish events. Confirm no confidential data, duplicate dialog or stale graph. Clear history only in an isolated profile and check its stated scope.
6. Check phone/browser regressions separately. Verify no discovery before consent, QR/manual access, trust revocation and runtime profile separation. A Windows loopback test cannot prove physical Android or iPhone behavior.
7. Record the observed state, reproduction steps, expected result and evidence for each failure. Distinguish code inspection, build, automated runtime, human visual checks and physical devices.
