using ControlR.WebRtc.PeerConnection;
using ControlR.WebRtcChatExample;

var server = GetArg(args, "--server") ?? "ws://localhost:5199/ws";
var room = GetArg(args, "--room") ?? "demo";
var name = GetArg(args, "--name") ?? "peer";
var say = GetArg(args, "--say");
var expect = int.TryParse(GetArg(args, "--expect"), out var parsed) ? parsed : 0;
var turnUrl = GetArg(args, "--turn");
var configuration = new RTCConfiguration
{
  IceServers = turnUrl is null
    ? []
    : [new RTCIceServer([turnUrl], GetArg(args, "--turn-user"), GetArg(args, "--turn-pass"))],
  IncludeLoopbackCandidates = args.Contains("--loopback", StringComparer.Ordinal)
};

await using var client = new ChatClient(new Uri(server), room, name, configuration);

client.ActivityLogged += Console.WriteLine;
client.ChatMessageReceived += (from, text) => Console.WriteLine($"{from}: {text}");

await client.Connect();
Console.WriteLine($"Connected as {client.PeerId}. Type messages, Enter to send. Ctrl+C quits.");

var exit = new ManualResetEventSlim(false);
Console.CancelKeyPress += (_, e) =>
{
  e.Cancel = true;
  exit.Set();
};

_ = Task.Run(async () =>
{
  if (say is not null)
  {
    for (var tick = 0; tick < 300; tick++)
    {
      var peers = client.Peers;
      if (peers.Count >= expect - 1 && peers.All(p => p.IsOpen))
      {
        break;
      }

      await Task.Delay(100);
    }

    client.Send(say);
    Console.WriteLine($"(sent: {say})");
  }

  string? line;
  while ((line = Console.ReadLine()) is not null)
  {
    if (line.Length == 0)
    {
      exit.Set();
      return;
    }

    client.Send(line);
  }

  // stdin closed (piped or redirected). Stay alive so Ctrl+C remains the way to quit.
});

exit.Wait();

static string? GetArg(string[] args, string name)
{
  var index = Array.IndexOf(args, name);
  return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}
