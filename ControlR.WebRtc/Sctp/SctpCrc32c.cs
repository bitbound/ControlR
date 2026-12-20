namespace ControlR.WebRtc.Sctp;

// CRC-32c as RFC 9260 section 6.8 and Appendix A define it for the SCTP checksum.
internal static class SctpCrc32c
{
  // The reflected form of the Castagnoli polynomial 0x1EDC6F41 that Appendix A names.
  private const uint Polynomial = 0x82F63B78;

  private static readonly uint[] _table = BuildTable();

  // Returns the CRC of the bytes, with the register seeded and complemented as Appendix A specifies.
  public static uint Compute(ReadOnlySpan<byte> data)
  {
    return ~Update(0xFFFFFFFF, data);
  }

  // Returns the CRC of a whole SCTP packet with its checksum field taken as zero, which is what
  // section 6.8 has both the sender and the receiver compute.
  public static uint ComputePacket(ReadOnlySpan<byte> packet)
  {
    if (packet.Length < SctpPacketCodec.HeaderLength)
    {
      throw new ArgumentException("An SCTP packet is at least twelve bytes long.", nameof(packet));
    }

    Span<byte> zeroedChecksum = stackalloc byte[4];
    var crc = Update(0xFFFFFFFF, packet[..SctpPacketCodec.ChecksumOffset]);
    crc = Update(crc, zeroedChecksum);
    crc = Update(crc, packet[(SctpPacketCodec.ChecksumOffset + 4)..]);
    return ~crc;
  }

  private static uint[] BuildTable()
  {
    var table = new uint[256];
    for (var index = 0; index < table.Length; index++)
    {
      var entry = (uint)index;
      for (var bit = 0; bit < 8; bit++)
      {
        entry = (entry & 1) != 0 ? (entry >> 1) ^ Polynomial : entry >> 1;
      }

      table[index] = entry;
    }

    return table;
  }

  private static uint Update(uint crc, ReadOnlySpan<byte> data)
  {
    foreach (var value in data)
    {
      crc = (crc >> 8) ^ _table[(crc ^ value) & 0xFF];
    }

    return crc;
  }
}
