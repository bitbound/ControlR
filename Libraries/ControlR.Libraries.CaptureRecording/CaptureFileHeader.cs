
namespace ControlR.Libraries.CaptureRecording;

internal readonly record struct CaptureFileHeader(
  short Version,
  short HeaderSize,
  long FileLength,
  long RecordingStartUtcTicks,
  long IndexOffset,
  int IndexEntryCount,
  int Flags);
