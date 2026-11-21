---
name: chordbook-windows-acceptance
description: Verify a ChordBook Windows acceptance build, publish and mirror it to Maui.Acceptance, or resume a blocked mirror. Use for native smoke checks and Surface or two-PC acceptance handoffs.
---

Run from the Chords repository root. For the current acceptance scope, read the latest entry in `eng/plans/IMPLEMENTATION_STATUS.md` when present. Use [Windows integration checks](../../../eng/tests/README.md) to select the existing harness that exercises the changed behavior. The setlist harness also covers the native browser, metadata, file activation, comparison and simulated sync flows. Use disposable fixtures. When changing the mirror itself, use `eng/tests/Test-AcceptanceMirror.ps1` to exercise the production copy logic against temporary folders.

When the task calls for a new publish, run `.\eng\Publish-ChordBook.ps1` from the repository root with the SDK selected by `global.json` and the MAUI Windows workload. Match the runtime identifier to the destination PC. The publisher validates the output before it mirrors the binary distribution, and prints the timestamped artifact path and mirror counts.

If publication and asset validation succeeded but the mirror failed, retain that artifact. For a running app or locked file, identify the reported blocker and have the operator save and close the app if necessary. Once cleared, retry from that same validated folder with `.\eng\Copy-ChordBookAcceptance.ps1 -SourceDirectory '<validated artifact path>'`. If publishing or validation failed, fix the failure and publish to a fresh folder. See [Windows deployment](../../../eng/WINDOWS_DEPLOYMENT.md) for hydration, launch prerequisites and receiving-PC checks.

Record the artifact path and added/updated, removed, unchanged and verified counts when a mirror runs. Record native harness results and capture paths where applicable. For live acceptance, use [the two-PC OneDrive sequence](../../../eng/ONEDRIVE.md#start-with-a-disposable-book), [recovery scenarios](../../../eng/RECOVERY.md#acceptance-still-needed) and the [manual Windows and Surface checks](../../../eng/tests/README.md#remaining-manual-acceptance). Claim only the physical devices, inputs and live cloud operations actually exercised. A completed binary mirror establishes local distribution readiness. Confirm hydration and launch separately on the receiving PC.
