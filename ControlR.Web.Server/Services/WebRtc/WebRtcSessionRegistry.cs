using System.Security.Cryptography;
using System.Text;

namespace ControlR.Web.Server.Services.WebRtc;

/// <summary>
/// The live WebRTC relay sessions on this node. Membership is connection state, not application
/// state: every row is created by a join and destroyed when its connection goes away, the same
/// lifetime as <c>Hub&lt;T&gt;.Items</c>, and it holds nothing durable (a token and connection ids)
/// that could not be rebuilt from the clients themselves. The server runs as a single node today.
/// A horizontal deployment must route both peers of a session to one node, or move this map behind
/// a backplane, because a relay invocation has to reach the peer's connection.
/// </summary>
public sealed class WebRtcSessionRegistry
{
  public const int MaxParticipants = 2;
  public const int MaxSessions = 1_000;

  private const int TokenByteLength = 16;

  private readonly Dictionary<string, HashSet<string>> _connectionsToSessions = new(StringComparer.Ordinal);
  private readonly object _gate = new();
  private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);

  public string? TryGetPeerConnectionId(string sessionId, string connectionId)
  {
    lock (_gate)
    {
      if (!_sessions.TryGetValue(sessionId, out var session) ||
          !session.Participants.ContainsKey(connectionId))
      {
        return null;
      }

      return session.Participants.Keys.FirstOrDefault(id => id != connectionId);
    }
  }

  /// <summary>
  /// Adds the connection to the session, creating the session when it is the first participant.
  /// A later participant must present the token the existing one received. Rejoining with a
  /// connection that is already a participant returns that participant's original token.
  /// </summary>
  public JoinResult TryJoin(string sessionId, string connectionId, string? presentedToken)
  {
    lock (_gate)
    {
      if (_sessions.TryGetValue(sessionId, out var session))
      {
        if (session.Participants.TryGetValue(connectionId, out var existing))
        {
          return new JoinResult(true, existing.Token, null, OperationFailureCode.Unknown);
        }

        if (session.Participants.Count >= MaxParticipants)
        {
          return new JoinResult(
            false,
            null,
            "The session already has two participants.",
            OperationFailureCode.AlreadyExists);
        }

        if (session.Participants.Count == 1 &&
            !TokensMatch(session.Participants.Values.First().Token, presentedToken))
        {
          return new JoinResult(
            false,
            null,
            "The session token is invalid.",
            OperationFailureCode.PermissionDenied);
        }
      }
      else
      {
        if (_sessions.Count >= MaxSessions)
        {
          return new JoinResult(
            false,
            null,
            "The server is at its session limit.",
            OperationFailureCode.Unknown);
        }

        session = new Session(sessionId);
        _sessions[sessionId] = session;
      }

      var token = GenerateToken();
      _ = session.Participants.TryAdd(connectionId, new Participant(token));
      if (!_connectionsToSessions.TryGetValue(connectionId, out var sessionsForConnection))
      {
        sessionsForConnection = [];
        _connectionsToSessions[connectionId] = sessionsForConnection;
      }

      _ = sessionsForConnection.Add(sessionId);
      return new JoinResult(true, token, null, OperationFailureCode.Unknown);
    }
  }

  /// <summary>
  /// Removes one participant. Returns the peer that must be told, when one remains.
  /// </summary>
  public LeaveNote? TryLeave(string sessionId, string connectionId)
  {
    lock (_gate)
    {
      if (!_sessions.TryGetValue(sessionId, out var session) ||
          !session.Participants.ContainsKey(connectionId))
      {
        return null;
      }

      _ = RemoveParticipant(session, connectionId);
      return new LeaveNote(sessionId, session.Participants.Keys.FirstOrDefault());
    }
  }

  /// <summary>
  /// Removes a connection from every session it had joined. Returns one note per session that kept
  /// running, so each remaining peer learns its peer left.
  /// </summary>
  public IReadOnlyList<LeaveNote> TryLeaveAll(string connectionId)
  {
    lock (_gate)
    {
      if (!_connectionsToSessions.TryGetValue(connectionId, out var sessionsForConnection))
      {
        return [];
      }

      List<LeaveNote> notes = [];
      foreach (var sessionId in sessionsForConnection)
      {
        if (!_sessions.TryGetValue(sessionId, out var session))
        {
          continue;
        }

        _ = RemoveParticipant(session, connectionId);
        var peerConnectionId = session.Participants.Keys.FirstOrDefault();
        if (peerConnectionId is not null)
        {
          notes.Add(new LeaveNote(sessionId, peerConnectionId));
        }
      }

      return notes;
    }
  }

  private static string GenerateToken()
  {
    return Convert.ToHexString(RandomNumberGenerator.GetBytes(TokenByteLength)).ToLowerInvariant();
  }

  private static bool TokensMatch(string issuedToken, string? presentedToken)
  {
    if (string.IsNullOrEmpty(presentedToken))
    {
      return false;
    }

    return CryptographicOperations.FixedTimeEquals(
      Encoding.UTF8.GetBytes(issuedToken),
      Encoding.UTF8.GetBytes(presentedToken.Trim().ToLowerInvariant()));
  }

  private bool RemoveParticipant(Session session, string connectionId)
  {
    var removed = session.Participants.Remove(connectionId);
    if (_connectionsToSessions.TryGetValue(connectionId, out var sessionsForConnection))
    {
      _ = sessionsForConnection.Remove(session.SessionId);
      if (sessionsForConnection.Count == 0)
      {
        _ = _connectionsToSessions.Remove(connectionId);
      }
    }

    if (session.Participants.Count == 0)
    {
      _ = _sessions.Remove(session.SessionId);
    }

    return removed;
  }

  public sealed record JoinResult(
    bool Success,
    string? ConnectionToken,
    string? FailureReason,
    OperationFailureCode FailureCode);

  public sealed record LeaveNote(string SessionId, string? PeerConnectionId);

  /// <summary>
  /// The other participant's connection id, or null when the caller is not in the session or the
  /// session has no peer to relay to.
  /// </summary>
  private sealed record Participant(string Token);

  private sealed class Session(string sessionId)
  {
    public Dictionary<string, Participant> Participants { get; } = new(StringComparer.Ordinal);
    public string SessionId { get; } = sessionId;
  }
}
