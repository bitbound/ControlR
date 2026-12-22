namespace ControlR.WebRtc.Sctp;

// The association parameters a state cookie carries. RFC 9260 section 5.1.3 has the cookie hold
// everything the responder needs to create the association, so the responder keeps no state
// until the cookie comes back. Both sides' parameters are in it, because the responder knows the
// initiator's from the INIT chunk it answered.
internal readonly record struct SctpCookieContents(
    uint CreatorTag,
    uint CreatorInitialTsn,
    ushort CreatorOutboundStreams,
    ushort CreatorInboundStreams,
    uint CreatorReceiveWindow,
    ushort CreatorPort,
    uint InitiatorTag,
    uint InitiatorInitialTsn,
    ushort InitiatorOutboundStreams,
    ushort InitiatorInboundStreams,
    uint InitiatorReceiveWindow,
    ushort InitiatorPort,
    long CreatedAtUnixMilliseconds,
    uint LifespanMilliseconds);
