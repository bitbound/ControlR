namespace ControlR.WebRtc.Sctp;

// The fragments of one user message on their way to reassembly. RFC 9260 section 3.3.1 gives
// every fragment of a message the same stream sequence number and strictly sequential TSNs.
internal sealed class SctpMessageAssembly
{
  private readonly List<(uint Tsn, ReadOnlyMemory<byte> Payload)> _fragments = [];

  private uint? _beginningTsn;
  private uint? _endingTsn;

  public int BufferedBytes { get; private set; }

  public bool HasEnding => _endingTsn is not null;

  public bool IsComplete
  {
    get
    {
      if (_beginningTsn is not { } beginning || _endingTsn is not { } ending)
      {
        return false;
      }

      // Strictly sequential TSNs mean the fragment count alone proves that nothing is missing.
      return _fragments.Count == SctpTsn.Compare(ending, beginning) + 1;
    }
  }

  public uint? LastTsn => _fragments.Count == 0 ? null : _fragments[^1].Tsn;

  public bool Contains(uint tsn)
  {
    return _fragments.Exists(fragment => fragment.Tsn == tsn);
  }

  // Whether the assembly still misses a TSN at or below the given one. RFC 3758 section 3.6 makes
  // such a message unrecoverable once the cumulative point moves past the missing TSN.
  public bool IsMissingAtOrBelow(uint tsn)
  {
    if (IsComplete || _fragments.Count == 0)
    {
      return false;
    }

    // The beginning fragment carries the lowest TSN a message can hold, so an assembly that never
    // saw it misses at least the TSN right below its first fragment.
    var expected = _beginningTsn ?? unchecked(_fragments[0].Tsn - 1);
    foreach (var fragment in _fragments)
    {
      if (SctpTsn.IsGreater(fragment.Tsn, expected))
      {
        break;
      }

      expected = SctpTsn.Add(fragment.Tsn, 1);
    }

    return SctpTsn.IsLessOrEqual(expected, tsn);
  }

  public byte[] Reassemble()
  {
    var payload = new byte[BufferedBytes];
    var offset = 0;
    foreach (var fragment in _fragments)
    {
      fragment.Payload.Span.CopyTo(payload.AsSpan(offset));
      offset += fragment.Payload.Length;
    }

    _fragments.Clear();
    BufferedBytes = 0;
    return payload;
  }

  // Returns false when the assembly already holds this fragment.
  public bool TryAdd(uint tsn, bool beginning, bool ending, ReadOnlyMemory<byte> payload)
  {
    if (Contains(tsn))
    {
      return false;
    }

    // A fragment outside the range the beginning and ending fragments delimit belongs to another
    // message and would keep this one from ever completing.
    if (_beginningTsn is { } start && SctpTsn.IsLess(tsn, start))
    {
      return false;
    }

    if (_endingTsn is { } end && SctpTsn.IsGreaterOrEqual(tsn, end))
    {
      return false;
    }

    var index = _fragments.FindIndex(fragment => SctpTsn.IsGreaterOrEqual(fragment.Tsn, tsn));
    if (index < 0)
    {
      _fragments.Add((tsn, payload));
    }
    else
    {
      _fragments.Insert(index, (tsn, payload));
    }

    BufferedBytes += payload.Length;
    if (beginning)
    {
      _beginningTsn = tsn;
    }

    if (ending)
    {
      _endingTsn = tsn;
    }

    return true;
  }
}
