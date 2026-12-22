# WebRTC chat example

Three surfaces exchanging chat over peer-to-peer WebRTC DataChannels through the
`ControlR.WebRtc` facade, proving browser interoperability before any ControlR feature
depends on it.

- `WebRtcChat.SignalingServer` — ASP.NET Core app that hosts the browser page and does
  WebSocket signaling. Test plumbing, not production signaling.
- `WebRtcChat.Desktop` — Avalonia MVVM desktop peer.
- `WebRtcChat.ConsolePeer` — headless peer for scripted runs.
- `ChatClient.cs`, with `ChatEnvelope.cs`, `ChatJson.cs`, `ChatPeerInfo.cs`, and `PeerInfo.cs`, is the shared mesh engine compiled into all three.

The joiner sends the offer to every peer already in the room, so a pair never races for
the initiator role. The offerer opens its DataChannel once the connection reports
Connected, because this facade creates channels only on a Connected connection. After
the handshake the server carries nothing; chat bytes travel peer to peer.

## Run it

Start the signaling server (serves the browser page too):

```bash
dotnet run --project Examples/ControlR.WebRtcChatExample/WebRtcChat.SignalingServer
```

Open <http://localhost:5199>, fill in the fields, and connect. Launch one or more desktop
peers from an IDE or:

```bash
dotnet run --project Examples/ControlR.WebRtcChatExample/WebRtcChat.Desktop
```

The desktop app remembers the connection and ICE fields in `%LOCALAPPDATA%\ControlR.WebRtcChatExample\settings.json`, written on each Connect. The browser page remembers the same fields in `localStorage`. The `Use` checkbox on desktop and `Use TURN` on the browser take TURN out of the configuration without deleting the saved credential.

Console peer, for scripted or headless runs:

```bash
dotnet run --project Examples/ControlR.WebRtcChatExample/WebRtcChat.ConsolePeer -- \
  --name console-a --loopback
```

Console peer flags: `--server <ws uri>` (default `ws://localhost:5199/ws`), `--room`,
`--name`, `--say <text>` sends after peers open, `--expect <n>` waits for n room members,
`--loopback` includes loopback ICE candidates (same-machine peers), `--turn <uri>` with
`--turn-user` and `--turn-pass`.

## Chrome and mDNS

Chrome hides LAN host candidates as mDNS `.local` names, and this facade accepts only
literal addresses (RFC 8839). A Chrome peer whose only candidate is `.local` completes
ICE locally but never reaches DTLS with a .NET peer. Launch Chrome with
`--disable-features=WebRtcHideLocalIpsWithMdns`, or set the same in
`chrome://flags/#webrtc-hide-local-ips-with-mdns`. A TURN server works around it without the flag.

Whether you hit it depends on who joined last. The late joiner sends the offers and becomes the controlling agent, which nominates the pair, so it must be able to reach the other side's candidates. A .NET peer that joined last cannot reach a Chrome peer that offers only `.local` host candidates, and a public server-reflexive address needs NAT hairpinning on most home routers, so that direction fails even though the other direction (browser joining last) connects fine. Use the flag above, or keep TURN enabled so relay candidates exist for both directions.

Peers on one machine need `--loopback` on the .NET side (loopback candidates are off by
default) and the browser flag above, or the pair has no shared candidate.

## Wiring it into the ControlR server

The library has no caller in the ControlR server or clients. [SERVER-WIRING.md](SERVER-WIRING.md) carries the complete integration that was built for it, with the hub, the ICE servers endpoint, and the client and API client pieces, so it can be added later without being designed again.
