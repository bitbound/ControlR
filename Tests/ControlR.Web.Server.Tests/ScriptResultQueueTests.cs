using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;
using ControlR.Web.Server.Services.Scripts;

namespace ControlR.Web.Server.Tests;

/// <summary>
///   Pins the backpressure that keeps a fleet-wide result burst from exhausting the node. Unlike a beat,
///   a refused result is retryable, so the drop counter records refusals the intake turns into 429s rather
///   than lost output. The byte budget is the bound that matters because a result carries output text.
/// </summary>
public class ScriptResultQueueTests
{
  [Fact]
  public void DequeueBatch_StopsAtTheRequestedCountAndLeavesTheRest()
  {
    var queue = new ScriptResultQueue();
    var runId = Guid.NewGuid();

    for (var i = 0; i < 3; i++)
    {
      Assert.True(queue.TryEnqueue(CreateItem(runId, Guid.NewGuid(), "output")));
    }

    var batch = queue.DequeueBatch(2);
    Assert.Equal(2, batch.Count);
    Assert.Equal(1, queue.Count);
    Assert.Single(queue.DequeueBatch(10));
    Assert.Equal(0, queue.Count);
  }

  [Fact]
  public void TryEnqueue_AtByteBudget_RefusesTheResultAndCountsIt()
  {
    // Each item estimates its output length plus a fixed overhead, so two fit under this budget and the
    // third crosses it. A count-only bound would let fat results pile up past the memory this exists to cap.
    var queue = new ScriptResultQueue(maxBytes: 1000);
    var runId = Guid.NewGuid();

    Assert.True(queue.TryEnqueue(CreateItem(runId, Guid.NewGuid(), new string('x', 100))));
    Assert.True(queue.TryEnqueue(CreateItem(runId, Guid.NewGuid(), new string('x', 100))));
    Assert.False(queue.TryEnqueue(CreateItem(runId, Guid.NewGuid(), new string('x', 100))));

    Assert.Equal(2, queue.Count);
    Assert.Equal(1, queue.DroppedCount);
  }

  [Fact]
  public void TryEnqueue_ReplacingAPendingResultDoesNotConsumeAnotherSlot()
  {
    var queue = new ScriptResultQueue(maxItems: 1);
    var runId = Guid.NewGuid();
    var deviceId = Guid.NewGuid();

    Assert.True(queue.TryEnqueue(CreateItem(runId, deviceId, "first")));
    Assert.True(queue.TryEnqueue(CreateItem(runId, deviceId, "second")));

    // A retry of the same run and device folds into the slot it already holds rather than being refused.
    Assert.Equal(1, queue.Count);
    Assert.Equal(0, queue.DroppedCount);
    Assert.Equal("second", Assert.Single(queue.DequeueBatch(10)).Dto.Stdout);
  }

  private static ScriptResultBatchItem CreateItem(Guid runId, Guid deviceId, string stdout)
  {
    var dto = new ScriptResultRequestDto(deviceId, runId, Guid.NewGuid(), 0, stdout, false, string.Empty, false, false);
    return new ScriptResultBatchItem(dto, Guid.NewGuid());
  }
}