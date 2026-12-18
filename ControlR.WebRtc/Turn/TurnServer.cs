using System.Net;

namespace ControlR.WebRtc.Turn;

// One TURN server over UDP. The long-term credential of RFC 8489 section 10.2 is a username
// and a password, both or neither, and a server without them accepts an unauthenticated Allocate.
public sealed record TurnServer(IPEndPoint EndPoint, string? Username = null, string? Password = null);
