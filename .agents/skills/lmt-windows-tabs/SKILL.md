---
name: lmt-windows-tabs
description: Design, implement or audit Local Media Transfer WinUI tabs, shared transfer feedback, pairing, receiver lifecycle, reports or navigation regressions. Use for Windows UX and cross-tab behavior, including mobile-to-Windows effects. Skip unrelated mobile-only UI, pure builds or benchmarks.
---

# Local Media Transfer Windows experience

Start in the requested worktree. Check git status, branch, packaged build and TEST versus production. Read AGENTS.md, src/LocalMediaTransfer.GUI/README.md and docs/TRANSFER_METRICS.md. For a regression inspect the last known working revision and trace its changes through the shell, feature, client and server. Screenshots establish visible behavior. Match report direction, time, outcome and confirmed bytes before inferring which side stopped.

Read [Tab contracts](references/tabs.md) for the affected tab and its consumers. Use [Failure scenarios](references/checks.md) to select realistic acceptance checks. Use lmt-windows-build and lmt-reliability-tests for commands, ui-ux-pro-max for interaction reviews when available.

## Decide what the user needs to know

- Identify the actor, destination and owner of each action. On A sending to B, A's receiver accepts incoming connections. The client on A sends to B's receiver independently. Model simultaneous directions separately. Label stop, cancel, forget and revoke with their scope.
- Trace idle, working, succeeded, declined, canceled, failed and disconnected. Identify the true source for each state. Never infer trust from discovery, completion from bytes alone, or success from a button press.
- For each state give the next safe action and a way back. Keep navigation and selections usable. Guard conflicting operations at the command and control. Recheck after awaits. Reserve dialogs for consent, risk and the agreed result summary. Use inline progress for ongoing work.
- Share presentation models across pages. Keep transfer ownership outside disposable views. Rehydrate from snapshots on navigation, unsubscribe on exit, ignore stale callbacks and bound work on the UI thread. Support multiple unrelated connections.
- Use Resources/Styles.xaml, shared file rows and semantic theme brushes. Make focus, keyboard action, hover and disabled reasons obvious. Pair color or motion with text. Test compact and expanded navigation, high contrast, large text and reduced motion.
- Preserve explicit product decisions. Explain material tradeoffs and ask only when intent cannot be inferred safely. Distinguish implemented behavior from design targets. Never represent local builds as pushed or reviewed.

Finish with targeted regression tests, a two-PC checklist, remaining device gates and the required ignored session note. Update these references when the product contract changes.
