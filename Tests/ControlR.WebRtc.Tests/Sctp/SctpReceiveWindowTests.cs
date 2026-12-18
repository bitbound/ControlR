using ControlR.WebRtc.Sctp;

namespace ControlR.WebRtc.Tests.Sctp;

public class SctpReceiveWindowTests
{
  [Fact]
  public void AddDuplicate_WhenManyDuplicatesArrive_KeepsTheListBounded()
  {
    var window = new SctpReceiveWindow(100, 8);
    for (var index = 0; index < 100; index++)
    {
      window.AddDuplicate(100);
    }

    Assert.Equal(32, window.DuplicateTsns.Count);
  }

  [Fact]
  public void CanRecord_WhenTheOutOfOrderListIsFull_AcceptsOnlyTheNextExpectedTsn()
  {
    var window = new SctpReceiveWindow(100, 2);
    window.Record(102);
    window.Record(103);

    Assert.False(window.CanRecord(104));
    Assert.True(window.CanRecord(100));
  }

  [Fact]
  public void CumulativeTsnAck_BeforeAnyDataArrives_IsThePeerInitialTsnMinusOne()
  {
    // RFC 9260 section 3.3.4 sets the cumulative point there while no DATA chunk has arrived.
    var window = new SctpReceiveWindow(100, 8);

    Assert.Equal(99u, window.CumulativeTsnAck);
    Assert.True(window.IsReceived(99));
    Assert.False(window.IsReceived(100));
  }

  [Fact]
  public void GetGapAckBlocks_WhenARunCrossesTheWidestOffset_StopsTheRunAtTheFieldWidth()
  {
    // RFC 9260 section 3.3.4 gives the end offset sixteen bits, so a run cannot report past 65535.
    var window = new SctpReceiveWindow(100, 8);
    for (var offset = 65535u; offset <= 65542u; offset++)
    {
      window.Record(unchecked(99u + offset));
    }

    Assert.Equal([new SctpGapAckBlock(65535, 65535)], window.GetGapAckBlocks(8));
  }

  [Fact]
  public void GetGapAckBlocks_WhenOnlyOneBlockFits_ReportsTheLowestOne()
  {
    // RFC 9260 section 6.7 leaves the higher TSNs unacknowledged when the blocks do not all fit.
    var window = new SctpReceiveWindow(101, 8);
    window.Record(102);
    window.Record(105);

    Assert.Equal([new SctpGapAckBlock(2, 2)], window.GetGapAckBlocks(1));
  }

  [Fact]
  public void GetGapAckBlocks_WhenTsnsArriveOutOfOrder_ReportsTheBlocksOfTheRfc9260Example()
  {
    // RFC 9260 section 3.3.4 builds its example from TSNs 10 to 12, 14, 15, and 17, which gives a
    // cumulative point of 12 and the two blocks below.
    var window = new SctpReceiveWindow(10, 8);
    foreach (var tsn in new uint[] { 10, 11, 12, 14, 15, 17 })
    {
      window.Record(tsn);
    }

    Assert.Equal(12u, window.CumulativeTsnAck);
    Assert.Equal([new SctpGapAckBlock(2, 3), new SctpGapAckBlock(5, 5)], window.GetGapAckBlocks(8));
  }

  [Fact]
  public void GetGapAckBlocks_WhenTwoRunsArePresent_ReportsThemFromTheLowestTsnUp()
  {
    var window = new SctpReceiveWindow(101, 8);
    window.Record(102);
    window.Record(103);
    window.Record(105);

    Assert.Equal([new SctpGapAckBlock(2, 3), new SctpGapAckBlock(5, 5)], window.GetGapAckBlocks(8));
  }

  [Fact]
  public void Record_WhenTheNextTsnArrives_AdvancesTheCumulativePoint()
  {
    var window = new SctpReceiveWindow(100, 8);

    window.Record(100);

    Assert.Equal(100u, window.CumulativeTsnAck);
    Assert.Empty(window.GetGapAckBlocks(8));
  }

  [Fact]
  public void Record_WhenTheOffsetIsWiderThanAGapAckBlock_KeepsItWithoutReportingIt()
  {
    // RFC 9260 section 6.7 leaves a TSN unacknowledged when its offset does not fit a gap block.
    var window = new SctpReceiveWindow(100, 8);
    window.Record(66_000);

    Assert.Equal(99u, window.CumulativeTsnAck);
    Assert.Empty(window.GetGapAckBlocks(8));
    Assert.True(window.IsReceived(66_000));
  }

  [Fact]
  public void Record_WhenTheRunBecomesContiguous_AdvancesPastEveryTsnInIt()
  {
    var window = new SctpReceiveWindow(10, 8);
    window.Record(10);
    window.Record(12);
    window.Record(11);

    Assert.Equal(12u, window.CumulativeTsnAck);
    Assert.Empty(window.GetGapAckBlocks(8));
  }
}
