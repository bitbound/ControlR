using System.Security.Cryptography;

namespace ControlR.WebRtc.Dtls;

// The handshake_messages input of RFC 5246 sections 7.4.8 and 7.4.9. RFC 6347 section 4.2.6
// requires it to hold each message as a single fragment however the peer fragmented it.
internal sealed class DtlsHandshakeLog
{
  private byte[] _data = new byte[2048];
  private int _length;

  public void Append(DtlsHandshakeMessage message)
  {
    Append(message.Type, message.MessageSequence, message.Body.Span);
  }

  public void Append(DtlsHandshakeType type, ushort messageSequence, ReadOnlySpan<byte> body)
  {
    var needed = _length + DtlsHandshakeCodec.HeaderLength + body.Length;
    if (needed > _data.Length)
    {
      Array.Resize(ref _data, Math.Max(needed, _data.Length * 2));
    }

    _length += DtlsHandshakeCodec.Encode(_data.AsSpan(_length), type, messageSequence, 0, body, body.Length);
  }

  public void Clear()
  {
    _length = 0;
  }

  public byte[] Sha256()
  {
    return SHA256.HashData(_data.AsSpan(0, _length));
  }

  public byte[] ToArray()
  {
    return _data.AsSpan(0, _length).ToArray();
  }
}
