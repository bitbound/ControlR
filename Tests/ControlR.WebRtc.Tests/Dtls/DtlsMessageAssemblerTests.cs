using ControlR.WebRtc.Dtls;

namespace ControlR.WebRtc.Tests.Dtls;

public class DtlsMessageAssemblerTests
{
  [OptInFact("ControlR_RunWebRtcTests")]
  public void Add_WhenAFragmentRunsPastItsMessageLength_ReportsInvalid()
  {
    var assembler = new DtlsMessageAssembler();

    Assert.Equal(DtlsAssemblyResult.Invalid, assembler.Add(Fragment(DtlsHandshakeType.Finished, 0, [1, 2, 3], 1, 3, 0)));
    Assert.Equal(DtlsAssemblyResult.Invalid, assembler.Add(Fragment(DtlsHandshakeType.Finished, 0, [1], 0, 1 << 17, 0)));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Add_WhenFragmentsArriveInOrder_YieldsTheWholeMessageOnce()
  {
    var assembler = new DtlsMessageAssembler();
    var first = Fragment(DtlsHandshakeType.Certificate, 0, body: [1, 2, 3], offset: 0, total: 5, recordSequence: 10);
    var last = Fragment(DtlsHandshakeType.Certificate, 0, body: [4, 5], offset: 3, total: 5, recordSequence: 11);

    Assert.Equal(DtlsAssemblyResult.Pending, assembler.Add(first));
    Assert.Equal(DtlsAssemblyResult.Delivered, assembler.Add(last));
    Assert.True(assembler.TryTakeReady(out var message));
    Assert.Equal(DtlsHandshakeType.Certificate, message.Type);
    Assert.Equal(0, message.MessageSequence);
    Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, message.Body.ToArray());
    Assert.Equal(10ul, message.RecordSequence);
    Assert.False(assembler.TryTakeReady(out _));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Add_WhenFragmentsOverlapAndArriveOutOfOrder_ReassemblesEachByteOnce()
  {
    var assembler = new DtlsMessageAssembler();

    // RFC 6347 section 4.2.3 lets a retransmission use smaller fragments that overlap the first.
    Assert.Equal(DtlsAssemblyResult.Pending, assembler.Add(Fragment(DtlsHandshakeType.ServerHello, 0, [3, 4], 2, 5, 1)));
    Assert.Equal(DtlsAssemblyResult.Pending, assembler.Add(Fragment(DtlsHandshakeType.ServerHello, 0, [1, 2, 3], 0, 5, 2)));
    Assert.Equal(DtlsAssemblyResult.Delivered, assembler.Add(Fragment(DtlsHandshakeType.ServerHello, 0, [5], 4, 5, 3)));

    // A late overlap adds nothing, and the message stays ready to take.
    Assert.Equal(DtlsAssemblyResult.Delivered, assembler.Add(Fragment(DtlsHandshakeType.ServerHello, 0, [4, 5], 3, 5, 4)));

    Assert.True(assembler.TryTakeReady(out var message));
    Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, message.Body.ToArray());
    Assert.Equal(1ul, message.RecordSequence);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Add_WhenTheSequenceIsBelowTheNextExpected_ReportsADuplicate()
  {
    var assembler = new DtlsMessageAssembler();
    _ = assembler.Add(Fragment(DtlsHandshakeType.ServerHelloDone, 0, [], 0, 0, 0));
    Assert.True(assembler.TryTakeReady(out _));

    Assert.Equal(DtlsAssemblyResult.Duplicate, assembler.Add(Fragment(DtlsHandshakeType.ServerHelloDone, 0, [], 0, 0, 1)));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Reset_DropsBufferedMessagesAndStartsAtTheGivenSequence()
  {
    var assembler = new DtlsMessageAssembler();
    _ = assembler.Add(Fragment(DtlsHandshakeType.ServerHello, 0, [1], 0, 1, 0));
    Assert.True(assembler.TryTakeReady(out _));
    _ = assembler.Add(Fragment(DtlsHandshakeType.ServerHello, 1, [2], 0, 1, 0));

    // A repeated cookie answer makes the client expect the server to number from 5 again.
    assembler.Reset(5);

    Assert.Equal(DtlsAssemblyResult.Duplicate, assembler.Add(Fragment(DtlsHandshakeType.ServerHello, 1, [2], 0, 1, 0)));
    Assert.Equal(DtlsAssemblyResult.Pending, assembler.Add(Fragment(DtlsHandshakeType.ServerHello, 6, [6], 0, 1, 0)));
    Assert.Equal(DtlsAssemblyResult.Delivered, assembler.Add(Fragment(DtlsHandshakeType.ServerHello, 5, [5], 0, 1, 0)));
    Assert.True(assembler.TryTakeReady(out var fifth));
    Assert.True(assembler.TryTakeReady(out var sixth));
    Assert.Equal(new byte[] { 5, 6 }, new[] { fifth.Body.Span[0], sixth.Body.Span[0] });
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryTakeReady_WhenLaterMessagesWereBuffered_ReleasesThemOnceTheGapFills()
  {
    var assembler = new DtlsMessageAssembler();

    // The server's flight arrives with its first message last.
    Assert.Equal(DtlsAssemblyResult.Pending, assembler.Add(Fragment(DtlsHandshakeType.Certificate, 2, [9], 0, 1, 3)));
    Assert.Equal(DtlsAssemblyResult.Pending, assembler.Add(Fragment(DtlsHandshakeType.ServerHello, 1, [8], 0, 1, 2)));
    Assert.Equal(DtlsAssemblyResult.Delivered, assembler.Add(Fragment(DtlsHandshakeType.ClientHello, 0, [7], 0, 1, 1)));

    Assert.True(assembler.TryTakeReady(out var hello));
    Assert.True(assembler.TryTakeReady(out var serverHello));
    Assert.True(assembler.TryTakeReady(out var certificate));
    Assert.False(assembler.TryTakeReady(out _));
    Assert.Equal(new byte[] { 7, 8, 9 }, new[] { hello.Body.Span[0], serverHello.Body.Span[0], certificate.Body.Span[0] });
  }

  private static DtlsHandshakeFragment Fragment(DtlsHandshakeType type, ushort sequence, byte[] body, int offset, int total, ulong recordSequence)
  {
    return new DtlsHandshakeFragment(type, total, sequence, offset, body, recordSequence);
  }
}
