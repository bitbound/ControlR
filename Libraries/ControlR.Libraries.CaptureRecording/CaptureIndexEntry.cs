
namespace ControlR.Libraries.CaptureRecording;

internal readonly record struct CaptureIndexEntry(
  long Offset,
  long TimestampTicks,
  int Sequence,
  long NearestKeyFrameOffset,
  CaptureRecordKind Kind);
