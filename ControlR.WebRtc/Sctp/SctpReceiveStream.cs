namespace ControlR.WebRtc.Sctp;

// Reassembly and delivery order for the messages of one inbound stream, following RFC 9260
// sections 6.5, 6.6, and 6.9.
internal sealed class SctpReceiveStream
{
  private readonly Dictionary<ushort, SctpMessageAssembly> _orderedAssemblies = [];
  private readonly Dictionary<ushort, (uint PayloadProtocolIdentifier, byte[] Payload)> _orderedCompleted = [];
  private readonly List<SctpMessageAssembly> _unorderedAssemblies = [];

  private ushort _nextSsn;

  // The payload bytes held for messages that are not delivered yet.
  public int BufferedBytes { get; private set; }

  // RFC 3758 section 3.6 drops a partially reassembled message that still misses a TSN at or below
  // the new cumulative point, because the sender will never send that TSN again.
  public void DropAssembliesMissingAtOrBelow(uint tsn)
  {
    foreach (var entry in _orderedAssemblies.Where(pair => pair.Value.IsMissingAtOrBelow(tsn)).ToList())
    {
      BufferedBytes -= entry.Value.BufferedBytes;
      _orderedAssemblies.Remove(entry.Key);
    }

    for (var index = _unorderedAssemblies.Count - 1; index >= 0; index--)
    {
      var assembly = _unorderedAssemblies[index];
      if (!assembly.IsMissingAtOrBelow(tsn))
      {
        continue;
      }

      BufferedBytes -= assembly.BufferedBytes;
      _unorderedAssemblies.RemoveAt(index);
    }
  }

  // RFC 3758 section 3.6 makes every message at or below the forwarded stream sequence number
  // available at once and moves the delivery point past it.
  public void ReleaseThrough(ushort streamId, ushort streamSequenceNumber, List<SctpReceivedMessage> delivered)
  {
    if (!SctpStreamSequence.IsLessOrEqual(_nextSsn, streamSequenceNumber))
    {
      return;
    }

    // The serial comparison bounds the walk to half the sequence space.
    var steps = (ushort)(streamSequenceNumber - _nextSsn);
    for (var index = 0; index <= steps; index++)
    {
      if (_orderedAssemblies.Remove(_nextSsn, out var assembly))
      {
        BufferedBytes -= assembly.BufferedBytes;
      }

      if (_orderedCompleted.Remove(_nextSsn, out var message))
      {
        BufferedBytes -= message.Payload.Length;
        delivered.Add(new SctpReceivedMessage(streamId, message.PayloadProtocolIdentifier, message.Payload));
      }

      _nextSsn = unchecked((ushort)(_nextSsn + 1));
    }

    while (_orderedCompleted.Remove(_nextSsn, out var message))
    {
      BufferedBytes -= message.Payload.Length;
      delivered.Add(new SctpReceivedMessage(streamId, message.PayloadProtocolIdentifier, message.Payload));
      _nextSsn = unchecked((ushort)(_nextSsn + 1));
    }
  }

  // Adds one fragment and appends every message that became deliverable. A false result means the
  // fragment could not be placed, and the caller must leave its TSN unacknowledged so that the
  // peer sends it again.
  public bool TryAccept(ushort streamId, SctpDataChunk chunk, List<SctpReceivedMessage> delivered)
  {
    return chunk.Unordered
        ? TryAcceptUnordered(streamId, chunk, delivered)
        : TryAcceptOrdered(streamId, chunk, delivered);
  }

  private bool TryAcceptOrdered(ushort streamId, SctpDataChunk chunk, List<SctpReceivedMessage> delivered)
  {
    var ssn = chunk.StreamSequenceNumber;

    // RFC 9260 section 6.2 detects a repeated chunk by its TSN, which the receive window already
    // did. A stream sequence number that looks behind the delivery point on a new TSN is either a
    // sender that broke the rule against reusing one, or one that is more than half the sequence
    // space ahead, and holding the message for ordering is right in both cases.
    if (!_orderedAssemblies.TryGetValue(ssn, out var assembly))
    {
      assembly = new SctpMessageAssembly();
      _orderedAssemblies[ssn] = assembly;
    }

    if (!assembly.TryAdd(chunk.Tsn, chunk.Beginning, chunk.Ending, chunk.Payload))
    {
      return false;
    }

    BufferedBytes += chunk.Payload.Length;
    if (!assembly.IsComplete)
    {
      return true;
    }

    _orderedAssemblies.Remove(ssn);
    if (_orderedCompleted.Remove(ssn, out var superseded))
    {
      // A second completed message at one stream sequence number replaces the first, and the bytes
      // the count holds for the one being dropped have to come back off it.
      BufferedBytes -= superseded.Payload.Length;
    }

    _orderedCompleted[ssn] = (chunk.PayloadProtocolIdentifier, assembly.Reassemble());

    // RFC 9260 section 6.6 holds an ordered message until every earlier one has been delivered.
    while (_orderedCompleted.Remove(_nextSsn, out var message))
    {
      BufferedBytes -= message.Payload.Length;
      delivered.Add(new SctpReceivedMessage(streamId, message.PayloadProtocolIdentifier, message.Payload));
      _nextSsn = unchecked((ushort)(_nextSsn + 1));
    }

    return true;
  }

  private bool TryAcceptUnordered(ushort streamId, SctpDataChunk chunk, List<SctpReceivedMessage> delivered)
  {
    SctpMessageAssembly? assembly = null;
    if (chunk.Beginning)
    {
      assembly = new SctpMessageAssembly();
      _unorderedAssemblies.Add(assembly);
    }
    else
    {
      // An unordered fragment carries no stream sequence number, so it can only be placed behind
      // the fragment that precedes it in the same message.
      var predecessor = unchecked(chunk.Tsn - 1);
      foreach (var candidate in _unorderedAssemblies)
      {
        if (!candidate.HasEnding && candidate.LastTsn == predecessor)
        {
          assembly = candidate;
          break;
        }
      }

      if (assembly is null)
      {
        return false;
      }
    }

    if (!assembly.TryAdd(chunk.Tsn, chunk.Beginning, chunk.Ending, chunk.Payload))
    {
      return false;
    }

    BufferedBytes += chunk.Payload.Length;
    if (!assembly.IsComplete)
    {
      return true;
    }

    _unorderedAssemblies.Remove(assembly);
    var payload = assembly.Reassemble();

    // RFC 9260 section 6.6 dispatches an unordered message as soon as it is reassembled.
    BufferedBytes -= payload.Length;
    delivered.Add(new SctpReceivedMessage(streamId, chunk.PayloadProtocolIdentifier, payload));
    return true;
  }
}
