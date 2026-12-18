## Breaking Changes

- Deleting a script stops the schedules that run it instead of deleting them with their run history.
  - Each stopped schedule stays off until you choose a new script for it.
  - Doing this now needs the edit-schedules permission instead of the delete-schedules permission.

## Enhancements

- An info button in the Avalonia Viewer control now shows which ControlR Docker image version to run for the best compatibility.
- The Microsoft and GitHub buttons on the log in page show their own brand artwork again.
- Name and timeout for new scripts are now set in the same dialog.
- Pressing Ctrl+S on the scripts page now saves the open script.

## Fixes

- Editing a device alias in the device list no longer loses the typed text when the list refreshes.
- Signing in with GitHub now works when your GitHub email address is private.
- The installer keys list shows an infinity symbol for unlimited allowed uses and the word "Never" for a key that does not expire.
- Bypass `ScriptReachGate` when scripting feature is disabled.
- Adding a device to a group, assigning it to a customer, or tagging it no longer requires script permissions unless a script schedule would run on that device.

## Removals

None.

## Internal

- The desktop client now answers a viewer request to block input or blank the screen on a Linux or macOS device with a clear failure instead of staying silent.
- PostgreSQL-backed server tests now start from a cloned, already-migrated database instead of replaying the full migration chain for each test.
