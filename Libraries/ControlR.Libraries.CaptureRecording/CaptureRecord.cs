
namespace ControlR.Libraries.CaptureRecording;

internal readonly record struct CaptureRecord(
  long Offset,
  CaptureRecordHeader Header,
  byte[] Payload);
