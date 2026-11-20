
namespace ControlR.Libraries.CaptureRecording;

internal readonly record struct CaptureRecordHeader(
  CaptureRecordKind Kind,
  CaptureRecordFlags Flags,
  int Sequence,
  long TimestampTicks,
  int PayloadLength,
  int CanvasWidth,
  int CanvasHeight);
