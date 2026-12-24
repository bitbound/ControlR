## Breaking Changes

None.

## Enhancements

- The Permission page on the desktop client has been updated for macOS 27.3+ and walks users through the new flow for granting permissions.
- A new setting lets the web viewer send system shortcuts such as Win and Alt+Tab to the remote device while you are fullscreen. It needs a Chromium-based browser, and holding Esc still exits fullscreen.
- On phones, the Input menu has buttons that hold Win, Ctrl, Alt, and other modifier keys until you press another key, plus quick buttons for Del, Esc, and Tab.
- Each device now reports a machine identifier and where it came from, available on the device API responses.
- The device summary API response now includes the device name and its public IPv4 and IPv6 addresses.
- The agent installer now returns a distinct exit code for each failure, so scripts can tell one failure from another.
- You can now assign or change a device's customer from the device overview.
- You can now log out from the device access menu.

## Fixes

- This release includes a security fix. Update as soon as possible.

## Removals

None.

## Internal

- ControlR now includes a WebRTC data-channel library, parked for future use and not yet connected to any live service.

## Experimental/WIP

- Deleting a script stops the schedules that run it instead of deleting them with their run history.
  - Each stopped schedule stays off until you choose a new script for it.
  - Doing this now needs the edit-schedules permission instead of the delete-schedules permission.