## 2026-11-01 Codex - Restore historical scanner and expose hidden devices
- Goal: Use old revisions to diagnose empty pairing list and repair the icon.
- Done: Git history showed BleScanner unchanged since initial implementation. Reverted my watcher recreation/restart behavior to that original implementation. Pair New now includes saved addresses and falls back to recent ignored advertisements; Pair button no longer uses the suspect glyph and the dialog uses the app icon.
- Done: Release built and relaunched from the active publish folder (PID 33516).
- Open: Physical BLE advertisements still need user confirmation. If the list is empty with the legacy scanner restored and filters relaxed, Windows is delivering no advertisements to GCPad.
- Next: Reopen Pair New and confirm whether any device rows appear.
