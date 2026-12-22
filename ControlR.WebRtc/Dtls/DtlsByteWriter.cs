using System.Buffers.Binary;

namespace ControlR.WebRtc.Dtls;

// Writes big-endian TLS presentation syntax into a buffer the caller sized.
internal ref struct DtlsByteWriter
{
  private readonly Span<byte> _buffer;

  private int _length;

  public DtlsByteWriter(Span<byte> buffer)
  {
    _buffer = buffer;
    _length = 0;
  }

  public ReadOnlySpan<byte> Written => _buffer[.._length];

  public void Write(ReadOnlySpan<byte> value)
  {
    value.CopyTo(_buffer[_length..]);
    _length += value.Length;
  }

  public void WriteByte(byte value)
  {
    _buffer[_length++] = value;
  }

  public void WriteUInt16(ushort value)
  {
    BinaryPrimitives.WriteUInt16BigEndian(_buffer[_length..], value);
    _length += 2;
  }

  public void WriteUInt24(int value)
  {
    _buffer[_length++] = (byte)(value >> 16);
    WriteUInt16((ushort)value);
  }

  public void WriteVector16(ReadOnlySpan<byte> value)
  {
    WriteUInt16((ushort)value.Length);
    Write(value);
  }

  public void WriteVector24(ReadOnlySpan<byte> value)
  {
    WriteUInt24(value.Length);
    Write(value);
  }

  public void WriteVector8(ReadOnlySpan<byte> value)
  {
    WriteByte((byte)value.Length);
    Write(value);
  }
}
