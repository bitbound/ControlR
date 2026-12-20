using System.Buffers.Binary;

namespace ControlR.WebRtc.Dtls;

// Reads big-endian TLS presentation syntax. Every read reports failure instead of throwing,
// because the input comes from the peer.
internal ref struct DtlsByteReader
{
  private readonly ReadOnlySpan<byte> _data;

  private int _offset;

  public DtlsByteReader(ReadOnlySpan<byte> data)
  {
    _data = data;
    _offset = 0;
  }

  public bool IsEmpty => _offset == _data.Length;

  public bool TryRead(int length, out ReadOnlySpan<byte> value)
  {
    value = [];
    if (length < 0 || length > _data.Length - _offset)
    {
      return false;
    }

    value = _data.Slice(_offset, length);
    _offset += length;
    return true;
  }

  public bool TryReadByte(out byte value)
  {
    value = 0;
    if (IsEmpty)
    {
      return false;
    }

    value = _data[_offset++];
    return true;
  }

  public bool TryReadUInt16(out ushort value)
  {
    value = 0;
    if (!TryRead(2, out var bytes))
    {
      return false;
    }

    value = BinaryPrimitives.ReadUInt16BigEndian(bytes);
    return true;
  }

  public bool TryReadUInt24(out int value)
  {
    value = 0;
    if (!TryRead(3, out var bytes))
    {
      return false;
    }

    value = (bytes[0] << 16) | (bytes[1] << 8) | bytes[2];
    return true;
  }

  public bool TryReadVector16(out ReadOnlySpan<byte> value)
  {
    value = [];
    return TryReadUInt16(out var length) && TryRead(length, out value);
  }

  public bool TryReadVector24(out ReadOnlySpan<byte> value)
  {
    value = [];
    return TryReadUInt24(out var length) && TryRead(length, out value);
  }

  public bool TryReadVector8(out ReadOnlySpan<byte> value)
  {
    value = [];
    return TryReadByte(out var length) && TryRead(length, out value);
  }
}
