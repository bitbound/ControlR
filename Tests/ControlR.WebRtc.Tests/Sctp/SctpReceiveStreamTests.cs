using ControlR.WebRtc.Sctp;

namespace ControlR.WebRtc.Tests.Sctp;

public class SctpReceiveStreamTests
{
  [OptInFact("ControlR_RunWebRtcTests")]
  public void DropAssembliesMissingAtOrBelow_WhenAnAssemblyMissesACoveredTsn_DropsItAndFreesItsBytes()
  {
    // RFC 3758 section 3.6 removes a partially reassembled message that still misses a TSN at or
    // below the new cumulative point, because the sender will never send that TSN again.
    var stream = new SctpReceiveStream();
    var delivered = new List<SctpReceivedMessage>();
    Assert.True(stream.TryAccept(0, Fragment(10, ssn: 0, beginning: true, ending: false, payload: [1, 2]), delivered));
    Assert.True(stream.TryAccept(0, Fragment(12, ssn: 0, beginning: false, ending: true, payload: [5]), delivered));
    Assert.Equal(3, stream.BufferedBytes);

    // The gap sits above a point at 10, so the message can still complete.
    stream.DropAssembliesMissingAtOrBelow(10);
    Assert.Equal(3, stream.BufferedBytes);

    stream.DropAssembliesMissingAtOrBelow(11);

    Assert.Equal(0, stream.BufferedBytes);
    Assert.Empty(delivered);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void ReleaseThrough_WhenMessagesAreStrandedBehindAnAbandonedOne_DeliversAndDropsThem()
  {
    // RFC 3758 section 3.6 makes every message at or below the forwarded stream sequence number
    // available at once and moves the delivery point past it.
    var stream = new SctpReceiveStream();
    var delivered = new List<SctpReceivedMessage>();
    Assert.True(stream.TryAccept(0, Fragment(10, ssn: 0, beginning: true, ending: false, payload: [1]), delivered));
    Assert.True(stream.TryAccept(0, Fragment(12, ssn: 1, true, true, payload: [2]), delivered));
    Assert.Equal(2, stream.BufferedBytes);

    stream.ReleaseThrough(0, 0, delivered);

    Assert.Equal([2], delivered.Select(message => message.Payload.Span[0]));
    Assert.Equal(0, stream.BufferedBytes);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryAccept_WhenAFragmentIsMissing_HoldsTheMessageAndItsBytes()
  {
    var stream = new SctpReceiveStream();
    var delivered = new List<SctpReceivedMessage>();

    Assert.True(stream.TryAccept(0, Fragment(10, ssn: 0, beginning: true, ending: false, payload: [1, 2]), delivered));
    Assert.True(stream.TryAccept(0, Fragment(12, ssn: 0, beginning: false, ending: true, payload: [5]), delivered));

    Assert.Empty(delivered);
    Assert.Equal(3, stream.BufferedBytes);

    Assert.True(stream.TryAccept(0, Fragment(11, ssn: 0, beginning: false, ending: false, payload: [3, 4]), delivered));
    Assert.Single(delivered);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryAccept_WhenAMessageIsFragmented_ReassemblesItOnceEveryFragmentArrived()
  {
    // RFC 9260 section 3.3.1 marks the fragments with the beginning and ending bits.
    var stream = new SctpReceiveStream();
    var delivered = new List<SctpReceivedMessage>();

    Assert.True(stream.TryAccept(0, Fragment(10, ssn: 0, beginning: true, ending: false, payload: [1, 2]), delivered));
    Assert.Empty(delivered);
    Assert.True(stream.TryAccept(0, Fragment(11, ssn: 0, beginning: false, ending: false, payload: [3, 4]), delivered));
    Assert.Empty(delivered);
    Assert.True(stream.TryAccept(0, Fragment(12, ssn: 0, beginning: false, ending: true, payload: [5]), delivered));

    var message = Assert.Single(delivered);
    Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, message.Payload.ToArray());
    Assert.Equal(0, stream.BufferedBytes);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryAccept_WhenAMessageIsMoreThanHalfTheSequenceSpaceAhead_HoldsItInsteadOfDroppingIt()
  {
    // RFC 9260 section 6.6 holds a message until every earlier one is delivered. A stream
    // sequence number that looks behind the delivery point on a new TSN must not make the stream
    // discard it, or the stream stalls for good once a gap outlives half the sequence space.
    var stream = new SctpReceiveStream();
    var delivered = new List<SctpReceivedMessage>();
    for (ushort ssn = 1; ssn <= 40_000; ssn++)
    {
      Assert.True(stream.TryAccept(0, Fragment((uint)ssn, ssn, true, true, payload: [1]), delivered));
    }

    Assert.Empty(delivered);
    Assert.Equal(40_000, stream.BufferedBytes);

    Assert.True(stream.TryAccept(0, Fragment(0, 0, true, true, payload: [1]), delivered));

    Assert.Equal(40_001, delivered.Count);
    Assert.Equal(0, stream.BufferedBytes);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryAccept_WhenAMessageIsUnordered_DeliversItWithoutWaitingForItsPredecessor()
  {
    // RFC 9260 section 6.6 dispatches an unordered message as soon as it is reassembled.
    var stream = new SctpReceiveStream();
    var delivered = new List<SctpReceivedMessage>();

    Assert.True(stream.TryAccept(0, Fragment(1, ssn: 0, true, true, unordered: true, payload: [7]), delivered));

    Assert.Single(delivered);
    Assert.Equal(new byte[] { 7 }, delivered[0].Payload.ToArray());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryAccept_WhenAnOrderedMessageArrivesEarly_HoldsItUntilItsPredecessor()
  {
    // RFC 9260 section 6.6 holds an ordered message until every earlier one has been delivered.
    var stream = new SctpReceiveStream();
    var delivered = new List<SctpReceivedMessage>();

    Assert.True(stream.TryAccept(0, Fragment(1, ssn: 1, true, true, payload: [2]), delivered));
    Assert.Empty(delivered);
    Assert.Equal(1, stream.BufferedBytes);

    Assert.True(stream.TryAccept(0, Fragment(2, ssn: 0, true, true, payload: [1]), delivered));
    Assert.Equal([1, 2], delivered.Select(message => message.Payload.Span[0]));
    Assert.Equal(0, stream.BufferedBytes);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryAccept_WhenAnUnorderedFragmentArrivesBeforeItsBeginning_ReturnsFalse()
  {
    // The fragment cannot be placed, so the caller leaves its TSN unacknowledged and the peer
    // sends it again behind the fragment it belongs to.
    var stream = new SctpReceiveStream();
    var delivered = new List<SctpReceivedMessage>();

    Assert.False(stream.TryAccept(0, Fragment(11, ssn: 0, beginning: false, ending: true, unordered: true, payload: [2]), delivered));
    Assert.Empty(delivered);
    Assert.Equal(0, stream.BufferedBytes);

    Assert.True(stream.TryAccept(0, Fragment(10, ssn: 0, beginning: true, ending: false, unordered: true, payload: [1]), delivered));
    Assert.True(stream.TryAccept(0, Fragment(11, ssn: 0, beginning: false, ending: true, unordered: true, payload: [2]), delivered));
    Assert.Equal(new byte[] { 1, 2 }, Assert.Single(delivered).Payload.ToArray());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryAccept_WhenOneStreamSequenceNumberCarriesSeveralMessages_CountsOnlyTheOneItHolds()
  {
    // RFC 9260 section 6.5 forbids reusing a stream sequence number, so a peer that does cannot be
    // served, but the bytes behind the message it displaces have to leave the count. They feed the
    // advertised receive window, so holding them shrinks that window with nothing to free them.
    var stream = new SctpReceiveStream();
    var delivered = new List<SctpReceivedMessage>();

    Assert.True(stream.TryAccept(0, Fragment(1, ssn: 0, true, true, payload: [1]), delivered));
    Assert.Single(delivered);

    for (uint tsn = 2; tsn <= 6; tsn++)
    {
      Assert.True(stream.TryAccept(0, Fragment(tsn, ssn: 0, true, true, payload: [1]), delivered));
    }

    Assert.Single(delivered);
    Assert.Equal(1, stream.BufferedBytes);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryAccept_WhenOrderedMessagesArriveInOrder_DeliversThemInOrder()
  {
    var stream = new SctpReceiveStream();
    var delivered = new List<SctpReceivedMessage>();

    Assert.True(stream.TryAccept(3, Fragment(1, ssn: 0, true, true, payload: [1]), delivered));
    Assert.True(stream.TryAccept(3, Fragment(2, ssn: 1, true, true, payload: [2]), delivered));

    Assert.Equal([1, 2], delivered.Select(message => message.Payload.Span[0]));
    Assert.Equal(0, stream.BufferedBytes);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryAccept_WhenTheFragmentsOfOneMessageAreNotSequential_HoldsTheMessage()
  {
    // RFC 9260 section 3.3.1 requires strictly sequential TSNs inside one message, so a gap the
    // peer never fills keeps the message from completing.
    var stream = new SctpReceiveStream();
    var delivered = new List<SctpReceivedMessage>();

    Assert.True(stream.TryAccept(0, Fragment(10, ssn: 0, beginning: true, ending: false, payload: [1]), delivered));
    Assert.True(stream.TryAccept(0, Fragment(12, ssn: 0, beginning: false, ending: true, payload: [2]), delivered));

    Assert.Empty(delivered);
    Assert.Equal(2, stream.BufferedBytes);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryAccept_WhenTheStreamSequenceNumberWraps_DeliversInOrder()
  {
    // RFC 9260 section 6.5 sets the next stream sequence number to zero after 65535.
    var stream = new SctpReceiveStream();
    var delivered = new List<SctpReceivedMessage>();
    for (ushort ssn = 0; ssn < ushort.MaxValue; ssn++)
    {
      Assert.True(stream.TryAccept(0, Fragment((uint)(ssn + 1), ssn, true, true, payload: [1]), delivered));
    }

    Assert.Equal(ushort.MaxValue, delivered.Count);
    delivered.Clear();

    Assert.True(stream.TryAccept(0, Fragment(65_536, 65535, true, true, payload: [2]), delivered));
    Assert.True(stream.TryAccept(0, Fragment(65_537, 0, true, true, payload: [3]), delivered));

    Assert.Equal([2, 3], delivered.Select(message => message.Payload.Span[0]));
  }

  private static SctpDataChunk Fragment(uint tsn, ushort ssn, bool beginning, bool ending, bool unordered = false, byte[]? payload = null)
  {
    var flags = (byte)((beginning ? SctpDataChunk.BeginningFlag : 0)
        | (ending ? SctpDataChunk.EndingFlag : 0)
        | (unordered ? SctpDataChunk.UnorderedFlag : 0));
    return new SctpDataChunk(tsn, 0, ssn, 53, payload ?? [], flags);
  }
}
