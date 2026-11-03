## Breaking Changes

None.

## Enhancements

None.

## Fixes

- The agent installer now writes its log when run elevated, so a first install no longer finishes with no installer log to read.
- Downloading a log folder from a device now includes the log file the agent is still writing, which was previously left out of the archive.
- The desktop client no longer opens a second writer on its own log file for each remote control session, which could overwrite entries in that log.

## Removals

None.

## Internal

- Log file sinks no longer use shared-writer mode. Each log file has a single writer process, so the cross-process mutex that mode exists to coordinate is only another way for a sink to fail open.
- A file log sink that fails to open now reports it to a ControlR.SelfLog.txt beside the log instead of falling silent with no explanation.
