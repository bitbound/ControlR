## Breaking Changes

None.

## Enhancements

None.

## Fixes

- The agent installer now writes its log when run elevated without a usable TMPDIR, so a first install no longer finishes with no installer log to read.
- Downloading a log folder from a device now includes the log file the agent is still writing, which was previously left out of the archive.

## Removals

None.

## Internal

- A file log sink that fails to open now reports it to a ControlR.SelfLog.txt beside the log instead of falling silent with no explanation.
