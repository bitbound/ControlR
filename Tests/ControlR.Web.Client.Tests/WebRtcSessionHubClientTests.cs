using Bitbound.SimpleMessenger;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Libraries.Messenger.Extensions.Messages;
using ControlR.Web.Client.Services;

namespace ControlR.Web.Client.Tests;

// The offer and answer events would otherwise arrive as the same message type, so the client
// normalizes the kind it received each event on.
public class WebRtcSessionHubClientTests
{
  [Theory]
  [InlineData("OFFER", "offer")]
  [InlineData("answer", "answer")]
  public async Task ReceiveSdp_DeliversTheTypeOfTheEventThatArrived(string sentType, string expected)
  {
    var messenger = new WeakReferenceMessenger();
    var client = new WebRtcSessionHubClient(messenger);
    DtoReceivedMessage<WebRtcSdpMessageDto>? received = null;
    messenger.Register<DtoReceivedMessage<WebRtcSdpMessageDto>>(
      this,
      (_, message) =>
      {
        received = message;
        return Task.CompletedTask;
      });

    try
    {
      var message = new WebRtcSdpMessageDto("session-1", sentType, "v=0");
      if (expected == "offer")
      {
        await client.ReceiveSdpOffer(message);
      }
      else
      {
        await client.ReceiveSdpAnswer(message);
      }

      Assert.NotNull(received);
      Assert.Equal(expected, received.Dto.Type);
    }
    finally
    {
      messenger.UnregisterAll(this);
    }
  }
}
