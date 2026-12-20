using System.Collections.Concurrent;
using ControlR.WebRtc.DataChannels;
using ControlR.WebRtc.Dtls;
using ControlR.WebRtc.Sctp;
using ControlR.WebRtc.Tests.Dtls;

namespace ControlR.WebRtc.Tests.DataChannels;

// Two SCTP transports over an in-memory datagram channel open a data channel with DCEP and carry
// messages across it.
public class RTCSctpTransportTests
{
  private static readonly TimeSpan _retransmissionTimeout = TimeSpan.FromMilliseconds(100);
  private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task ConnectAsync_WhenTheAssociationIsEstablished_ReportsTheChannelLimit()
  {
    await using var pair = TestPair.Create();

    await pair.ConnectAsync();

    Assert.Equal(RTCSctpTransportState.Connected, pair.Client.State);
    Assert.Equal((ushort)65535, pair.Client.MaxChannels);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task CreateDataChannel_BeforeTheTransportIsConnected_Throws()
  {
    await using var pair = TestPair.Create();

    Assert.Equal(RTCSctpTransportState.Connecting, pair.Client.State);
    Assert.Null(pair.Client.MaxChannels);
    Assert.Throws<InvalidOperationException>(() => pair.Client.CreateDataChannel("chat"));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task CreateDataChannel_UsesTheStreamIdentifierParityOfTheDtlsRole()
  {
    // RFC 8832 section 6 gives the DTLS client the even identifiers and the server the odd ones.
    await using var pair = TestPair.Create();
    await pair.ConnectAsync();
    var serverChannels = new ConcurrentQueue<RTCDataChannel>();
    pair.Server.DataChannelReceived += channel => serverChannels.Enqueue(channel);

    var first = pair.Client.CreateDataChannel("one");
    var second = pair.Client.CreateDataChannel("two");
    var third = pair.Server.CreateDataChannel("three");

    Assert.Equal(0, first.Id);
    Assert.Equal(2, second.Id);
    Assert.Equal(1, third.Id);
    await WaitUntilAsync(() => serverChannels.Count == 2, _wait);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task CreateDataChannel_WhenBothReliabilityLimitsAreSet_Throws()
  {
    // The W3C createDataChannel throws a TypeError when both limits are set.
    await using var pair = TestPair.Create();
    await pair.ConnectAsync();

    Assert.Throws<ArgumentException>(() => pair.Client.CreateDataChannel(new DataChannelOptions
    {
      Label = "chat",
      MaxPacketLifeTime = 100,
      MaxRetransmits = 3,
    }));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task CreateDataChannel_WhenBothTransportsAreConnected_OpensTheSameChannelOnBothSides()
  {
    await using var pair = TestPair.Create();
    await pair.ConnectAsync();
    var received = new TaskCompletionSource<RTCDataChannel>(TaskCreationOptions.RunContinuationsAsynchronously);
    pair.Server.DataChannelReceived += channel => received.TrySetResult(channel);

    var client = pair.Client.CreateDataChannel("chat", "json");

    var server = await received.Task.WaitAsync(_wait, TestContext.Current.CancellationToken);
    Assert.Equal("chat", server.Label);
    Assert.Equal("json", server.Protocol);
    Assert.Equal(client.Id, server.Id);
    Assert.Equal(RTCDataChannelState.Open, server.ReadyState);
    await WaitUntilAsync(() => client.ReadyState == RTCDataChannelState.Open, _wait);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task CreateDataChannel_WhenNegotiatedWithoutAnIdentifier_Throws()
  {
    await using var pair = TestPair.Create();
    await pair.ConnectAsync();

    Assert.Throws<ArgumentException>(() => pair.Client.CreateDataChannel(new DataChannelOptions
    {
      Label = "negotiated",
      Negotiated = true,
    }));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task CreateDataChannel_WhenNegotiated_IsOpenAtOnceOnTheGivenIdentifier()
  {
    // A negotiated channel sends no DATA_CHANNEL_OPEN, so it carries no parity rule and needs no
    // acknowledgement before it opens.
    await using var pair = TestPair.Create();
    await pair.ConnectAsync();

    var channel = pair.Client.CreateDataChannel(new DataChannelOptions
    {
      Label = "negotiated",
      Negotiated = true,
      Id = 4,
    });

    Assert.Equal(RTCDataChannelState.Open, channel.ReadyState);
    Assert.Equal(4, channel.Id);
    Assert.True(channel.Negotiated);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task CreateDataChannel_WhenNoProtocolIsGiven_LeavesTheProtocolEmpty()
  {
    await using var pair = TestPair.Create();
    await pair.ConnectAsync();
    var received = new TaskCompletionSource<RTCDataChannel>(TaskCreationOptions.RunContinuationsAsynchronously);
    pair.Server.DataChannelReceived += channel => received.TrySetResult(channel);

    var client = pair.Client.CreateDataChannel("plain");

    var server = await received.Task.WaitAsync(_wait, TestContext.Current.CancellationToken);
    Assert.Equal(string.Empty, server.Protocol);
    Assert.Equal(string.Empty, client.Protocol);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task CreateDataChannel_WithARetransmitLimit_OpensAPartiallyReliableChannelOnBothSides()
  {
    // RFC 8832 section 5.1 carries the retransmission count in the reliability parameter.
    await using var pair = TestPair.Create();
    await pair.ConnectAsync();
    var received = new TaskCompletionSource<RTCDataChannel>(TaskCreationOptions.RunContinuationsAsynchronously);
    pair.Server.DataChannelReceived += channel => received.TrySetResult(channel);

    var client = pair.Client.CreateDataChannel(new DataChannelOptions
    {
      Label = "partial",
      Ordered = false,
      MaxRetransmits = 3,
    });

    var server = await received.Task.WaitAsync(_wait, TestContext.Current.CancellationToken);
    Assert.False(client.Ordered);
    Assert.Equal((ushort)3, client.MaxRetransmits);
    Assert.Null(client.MaxPacketLifeTime);
    Assert.False(server.Ordered);
    Assert.Equal((ushort)3, server.MaxRetransmits);
    Assert.Null(server.MaxPacketLifeTime);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task CreateDataChannel_WithATimedLimit_OpensAPartiallyReliableChannelOnBothSides()
  {
    // RFC 8832 section 5.1 carries the lifetime in milliseconds in the reliability parameter.
    await using var pair = TestPair.Create();
    await pair.ConnectAsync();
    var received = new TaskCompletionSource<RTCDataChannel>(TaskCreationOptions.RunContinuationsAsynchronously);
    pair.Server.DataChannelReceived += channel => received.TrySetResult(channel);

    var client = pair.Client.CreateDataChannel(new DataChannelOptions
    {
      Label = "timed",
      MaxPacketLifeTime = 250,
    });

    var server = await received.Task.WaitAsync(_wait, TestContext.Current.CancellationToken);
    Assert.True(client.Ordered);
    Assert.Equal((ushort)250, client.MaxPacketLifeTime);
    Assert.Null(client.MaxRetransmits);
    Assert.Equal((ushort)250, server.MaxPacketLifeTime);
    Assert.Null(server.MaxRetransmits);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task DisposeAsync_WhenAChannelIsOpen_ClosesTheChannelsAndTheTransport()
  {
    await using var pair = TestPair.Create();
    await pair.ConnectAsync();
    var (client, server) = await OpenChannelAsync(pair);
    var clientClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var serverClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    client.Closed += () => clientClosed.TrySetResult();
    server.Closed += () => serverClosed.TrySetResult();

    await pair.Client.DisposeAsync();

    await clientClosed.Task.WaitAsync(_wait, TestContext.Current.CancellationToken);
    await serverClosed.Task.WaitAsync(_wait, TestContext.Current.CancellationToken);
    Assert.Equal(RTCDataChannelState.Closed, client.ReadyState);
    Assert.Equal(RTCDataChannelState.Closed, server.ReadyState);
    Assert.Equal(RTCSctpTransportState.Closed, pair.Server.State);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_WhenTheAssociationRefusesTheMessage_LeavesTheBufferedAmountAlone()
  {
    // The W3C algorithm raises the buffered amount only once the transport has taken the data.
    var (leftChannel, rightChannel) = PipeDatagramTransport.CreatePair();
    await using var association = new SctpAssociation(leftChannel, 5000, 5000, 1100, 1024 * 1024, _retransmissionTimeout);
    var channel = new RTCDataChannel(association, 0, new DataChannelOptions { Label = "chat" }, 65536, RTCDataChannelState.Open);

    Assert.Throws<InvalidOperationException>(() => channel.Send(new byte[6]));

    Assert.Equal(0, channel.BufferedAmount);
    leftChannel.Dispose();
    rightChannel.Dispose();
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_WhenTheChannelIsOpen_CarriesBinaryAndTextMessagesBothWays()
  {
    await using var pair = TestPair.Create();
    await pair.ConnectAsync();
    var (client, server) = await OpenChannelAsync(pair);
    var clientReceived = new ConcurrentQueue<RTCDataChannelMessage>();
    var serverReceived = new ConcurrentQueue<RTCDataChannelMessage>();
    client.MessageReceived += message => clientReceived.Enqueue(message);
    server.MessageReceived += message => serverReceived.Enqueue(message);

    client.Send(new byte[] { 1, 2, 3 });
    client.Send("hello");
    server.Send(new byte[] { 9 });

    await WaitUntilAsync(() => clientReceived.Count == 1 && serverReceived.Count == 2, _wait);
    var binary = serverReceived.First();
    Assert.False(binary.IsText);
    Assert.Equal(new byte[] { 1, 2, 3 }, binary.Data.ToArray());
    var text = serverReceived.Last();
    Assert.True(text.IsText);
    Assert.Equal("hello", text.GetText());
    Assert.Equal(new byte[] { 9 }, clientReceived.Single().Data.ToArray());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_WhenTheChannelIsStillConnecting_Throws()
  {
    await using var pair = TestPair.Create();
    await pair.ConnectAsync();
    pair.ServerChannel.Drop = _ => true;

    var channel = pair.Client.CreateDataChannel("chat");

    Assert.Equal(RTCDataChannelState.Connecting, channel.ReadyState);
    Assert.Throws<InvalidOperationException>(() => channel.Send(new byte[] { 1 }));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_WhenTheControlMessageWasAcknowledged_LeavesNoBufferedAmountBehind()
  {
    // The W3C bufferedAmount counts the application data queued with send(), so the control
    // message that opened the channel stays out of it.
    await using var pair = TestPair.Create();
    await pair.ConnectAsync();
    var (client, server) = await OpenChannelAsync(pair);
    var received = new ConcurrentQueue<RTCDataChannelMessage>();
    server.MessageReceived += message => received.Enqueue(message);

    client.Send(new byte[10]);

    await WaitUntilAsync(() => received.Count == 1 && client.BufferedAmount == 0, _wait);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_WhenTheMessageIsEmpty_DeliversAnEmptyMessage()
  {
    // RFC 8831 section 6.6 sends one zero byte under an empty identifier, because SCTP carries no
    // empty user message.
    await using var pair = TestPair.Create();
    await pair.ConnectAsync();
    var (client, server) = await OpenChannelAsync(pair);
    var serverReceived = new ConcurrentQueue<RTCDataChannelMessage>();
    server.MessageReceived += message => serverReceived.Enqueue(message);

    client.Send(ReadOnlyMemory<byte>.Empty);
    client.Send(string.Empty);

    await WaitUntilAsync(() => serverReceived.Count == 2, _wait);
    var messages = serverReceived.ToArray();
    Assert.False(messages[0].IsText);
    Assert.True(messages[0].Data.IsEmpty);
    Assert.True(messages[1].IsText);
    Assert.Equal(string.Empty, messages[1].GetText());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_WhenTheMessageIsEmpty_LeavesTheBufferedAmountAtZero()
  {
    // The W3C bufferedAmount counts application bytes, and an empty message queues none.
    await using var pair = TestPair.Create();
    await pair.ConnectAsync();
    var (client, server) = await OpenChannelAsync(pair);
    var received = new ConcurrentQueue<RTCDataChannelMessage>();
    server.MessageReceived += message => received.Enqueue(message);

    client.Send(ReadOnlyMemory<byte>.Empty);

    Assert.Equal(0, client.BufferedAmount);
    await WaitUntilAsync(() => received.Count == 1, _wait);
    Assert.Equal(0, client.BufferedAmount);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_WhenTheMessageIsLargerThanOneChunk_FragmentsAndReassemblesIt()
  {
    await using var pair = TestPair.Create();
    await pair.ConnectAsync();
    var (client, server) = await OpenChannelAsync(pair);
    var serverReceived = new ConcurrentQueue<RTCDataChannelMessage>();
    server.MessageReceived += message => serverReceived.Enqueue(message);
    var payload = new byte[40_000];
    Random.Shared.NextBytes(payload);

    client.Send(payload);

    await WaitUntilAsync(() => serverReceived.Count == 1, _wait);
    Assert.Equal(payload, serverReceived.Single().Data.ToArray());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_WhenTheMessageIsLargerThanTheMaximum_Throws()
  {
    await using var pair = TestPair.Create();
    await pair.ConnectAsync();
    var (client, _) = await OpenChannelAsync(pair);

    Assert.Equal(65536u, pair.Client.MaximumMessageSize);
    Assert.Throws<ArgumentOutOfRangeException>(() => client.Send(new byte[65537]));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_WhenThePeerAcknowledgesTheData_ReportsTheBufferedAmountAndFiresTheLowEvent()
  {
    // The W3C bufferedAmount counts the application bytes the transport still holds, and the
    // bufferedamountlow event fires when it falls from above the threshold to at or below it.
    await using var pair = TestPair.Create();
    await pair.ConnectAsync();
    var (client, _) = await OpenChannelAsync(pair);
    var low = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    client.BufferedAmountLow += () => low.TrySetResult();
    client.BufferedAmountLowThreshold = 0;
    pair.ClientChannel.Drop = _ => true;

    client.Send(new byte[100]);

    // Nothing reaches the peer, so the association still holds the message.
    Assert.Equal(100, client.BufferedAmount);
    Assert.False(low.Task.IsCompleted);

    pair.ClientChannel.Drop = null;

    await low.Task.WaitAsync(_wait, TestContext.Current.CancellationToken);
    Assert.Equal(0, client.BufferedAmount);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_WhenTheSendQueueIsFull_ThrowsAndLeavesTheBufferedAmountAlone()
  {
    // Both browser engines reject a send that would push bufferedAmount past the send-queue limit,
    // so the producer can wait for the queue to drain and try the same bytes again.
    await using var pair = TestPair.Create();
    await pair.ConnectAsync();
    var (client, _) = await OpenChannelAsync(pair);
    pair.ClientChannel.Drop = _ => true;
    var block = new byte[65536];

    for (var sent = 0; sent < RTCDataChannel.MaxSendQueueSize / block.Length; sent++)
    {
      client.Send(block);
    }

    Assert.Equal(RTCDataChannel.MaxSendQueueSize, client.BufferedAmount);
    Assert.Throws<RTCDataChannelSendQueueFullException>(() => client.Send(block));
    Assert.Equal(RTCDataChannel.MaxSendQueueSize, client.BufferedAmount);

    // The shutdown at disposal delivers what is still queued, so it would wait out its whole
    // timeout while the channel is dropping.
    pair.ClientChannel.Drop = null;
  }

  private static async Task<(RTCDataChannel Client, RTCDataChannel Server)> OpenChannelAsync(TestPair pair)
  {
    var received = new TaskCompletionSource<RTCDataChannel>(TaskCreationOptions.RunContinuationsAsynchronously);
    pair.Server.DataChannelReceived += channel => received.TrySetResult(channel);
    var client = pair.Client.CreateDataChannel("chat");
    var server = await received.Task.WaitAsync(_wait, TestContext.Current.CancellationToken);
    await WaitUntilAsync(() => client.ReadyState == RTCDataChannelState.Open, _wait);
    return (client, server);
  }

  private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
  {
    var deadline = DateTimeOffset.UtcNow + timeout;
    while (!condition() && DateTimeOffset.UtcNow < deadline)
    {
      await Task.Delay(20, TestContext.Current.CancellationToken);
    }

    Assert.True(condition(), "The condition was not met before the timeout.");
  }

  private sealed class TestPair : IAsyncDisposable
  {
    private TestPair(RTCSctpTransport client, RTCSctpTransport server, PipeDatagramTransport clientChannel, PipeDatagramTransport serverChannel)
    {
      Client = client;
      Server = server;
      ClientChannel = clientChannel;
      ServerChannel = serverChannel;
    }

    public RTCSctpTransport Client { get; }

    public PipeDatagramTransport ClientChannel { get; }

    public RTCSctpTransport Server { get; }

    public PipeDatagramTransport ServerChannel { get; }

    public static TestPair Create()
    {
      var (clientChannel, serverChannel) = PipeDatagramTransport.CreatePair();
      var client = new RTCSctpTransport(DtlsRole.Client, clientChannel, 5000, 5000, 1100, 1024 * 1024, _retransmissionTimeout, 65536);
      var server = new RTCSctpTransport(DtlsRole.Server, serverChannel, 5000, 5000, 1100, 1024 * 1024, _retransmissionTimeout, 65536);
      return new TestPair(client, server, clientChannel, serverChannel);
    }

    public async Task ConnectAsync()
    {
      var token = TestContext.Current.CancellationToken;
      await Task.WhenAll(Client.ConnectAsync(token), Server.ConnectAsync(token));
    }

    public async ValueTask DisposeAsync()
    {
      await Client.DisposeAsync();
      await Server.DisposeAsync();
      ClientChannel.Dispose();
      ServerChannel.Dispose();
    }
  }
}
