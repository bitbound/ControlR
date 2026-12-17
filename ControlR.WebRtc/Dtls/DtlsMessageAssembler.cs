namespace ControlR.WebRtc.Dtls;

internal enum DtlsAssemblyResult : byte
{
  // The fragment contradicts its message. The record carrying it is dropped.
  Invalid,

  // The message_seq is below the next one expected, so the peer is retransmitting.
  Duplicate,

  // The message is incomplete or belongs to a later message_seq.
  Pending,

  // A whole message is ready. Take it with TryTakeReady.
  Delivered,
}

// Reassembles the handshake fragments of RFC 6347 section 4.2.3 and applies the message_seq
// receive rules of section 4.2.2.
internal sealed class DtlsMessageAssembler
{
  // A later message that does not fit is dropped, which section 4.2.2 permits. The peer's
  // retransmission timer delivers it again.
  private const int MaxLaterMessages = 4;

  private readonly Dictionary<ushort, PartialMessage> _later = [];
  private PartialMessage? _next;
  private ushort _nextReceiveSequence;

  public DtlsAssemblyResult Add(in DtlsHandshakeFragment fragment)
  {
    if (fragment.Length > DtlsHandshakeCodec.MaxMessageLength || fragment.Body.Length > fragment.Length - fragment.FragmentOffset)
    {
      return DtlsAssemblyResult.Invalid;
    }

    var sequence = fragment.MessageSequence;
    if (sequence < _nextReceiveSequence)
    {
      return DtlsAssemblyResult.Duplicate;
    }

    if (sequence > _nextReceiveSequence)
    {
      if (!_later.TryGetValue(sequence, out var queued))
      {
        if (_later.Count >= MaxLaterMessages)
        {
          return DtlsAssemblyResult.Pending;
        }

        queued = new PartialMessage(fragment);
        _later.Add(sequence, queued);
      }

      return queued.TryFill(fragment) ? DtlsAssemblyResult.Pending : DtlsAssemblyResult.Invalid;
    }

    if (_next is null)
    {
      _next = new PartialMessage(fragment);
    }
    else if (_next.Length != fragment.Length)
    {
      return DtlsAssemblyResult.Invalid;
    }

    if (!_next.TryFill(fragment))
    {
      return DtlsAssemblyResult.Invalid;
    }

    return _next.IsComplete ? DtlsAssemblyResult.Delivered : DtlsAssemblyResult.Pending;
  }

  // Drops everything buffered and starts expecting the given message_seq.
  public void Reset(ushort nextReceiveSequence)
  {
    _later.Clear();
    _next = null;
    _nextReceiveSequence = nextReceiveSequence;
  }

  public bool TryTakeReady(out DtlsHandshakeMessage message)
  {
    if (_next is not { IsComplete: true })
    {
      message = default;
      return false;
    }

    message = _next.ToMessage(_nextReceiveSequence);
    _nextReceiveSequence++;
    _later.Remove(_nextReceiveSequence, out _next);
    return true;
  }

  private sealed class PartialMessage
  {
    private readonly byte[] _data;
    private readonly bool[] _received;
    private readonly DtlsHandshakeType _type;

    private ulong _recordSequence;
    private int _remaining;
    private bool _touched;

    public PartialMessage(in DtlsHandshakeFragment fragment)
    {
      _data = new byte[fragment.Length];
      _received = new bool[fragment.Length];
      _type = fragment.Type;
      _remaining = fragment.Length;
      _recordSequence = fragment.RecordSequence;
    }

    public bool IsComplete => _remaining == 0;
    public int Length => _data.Length;

    public DtlsHandshakeMessage ToMessage(ushort sequence)
    {
      return new DtlsHandshakeMessage(_type, sequence, _data, _recordSequence);
    }

    // RFC 6347 section 4.2.3 lets fragments overlap, so each byte is claimed once.
    public bool TryFill(in DtlsHandshakeFragment fragment)
    {
      if (fragment.Type != _type || fragment.Length != _data.Length)
      {
        return false;
      }

      if (!_touched)
      {
        _touched = true;
        _recordSequence = fragment.RecordSequence;
      }

      var body = fragment.Body.Span;
      var end = fragment.FragmentOffset + body.Length;
      for (var i = fragment.FragmentOffset; i < end; i++)
      {
        if (_received[i])
        {
          continue;
        }

        _received[i] = true;
        _data[i] = body[i - fragment.FragmentOffset];
        _remaining--;
      }

      return true;
    }
  }
}
