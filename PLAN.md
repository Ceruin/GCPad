# GCPad reconnect and updater

## Goal
Repair saved-controller reconnect behavior and add an in-app updater using GitHub Releases.

## Decisions
- The running GCPad was the published Release executable; the earlier fix had only built Debug.
- Retry used the saved profile address, even when SYNC advertised another address. Retry now offers live advertisements and reassigns the existing profile after successful handshake, preserving calibration.
- Connection errors remain visible. Pair New recreates its BLE watcher when opened, retries watcher aborts, and displays watcher errors/states.
- Updater checks GitHub's latest `win-x64.zip`, stages beside the install folder, then swaps after GCPad exits. User config remains in AppData. Latest public release v0.3.0 is older than local v0.3.1.

## Steps
1. Trace reconnect and release flows. **Done:** Retry was pinned to the saved address; latest asset name confirmed.
2. Repair reconnect and expose failures. **Done:** live-address reconnect flow and existing-profile rebind.
3. Add updater. **Done:** Settings check/download/stage/apply flow with rollback.
4. Fix empty Pair New list. **Done in code:** force fresh watcher, recover aborted watcher, report scan failure/state; Release built and relaunched.

## Remaining check
Reopen Pair New and report the scan status if the device list is still empty. No physical BLE advertisement was observable remotely.
