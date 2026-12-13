using System.Buffers.Binary;
using AnalogComputer.Engine;

namespace AnalogComputer.Engine.Tests;

/// <summary>The board protocol (design 5) against a fake board that answers as the ARM program does.</summary>
public class BoardLinkTests
{
    /// <summary>The ARM program's protocol over a register store: engine address -> 64-bit word.</summary>
    private sealed class FakeBoard : Stream
    {
        public readonly Dictionary<int, ulong> Registers = [];
        public readonly List<byte> Commands = [];
        public bool CorruptNextAnswer;
        private readonly Queue<byte> answer = new();
        private readonly List<byte> request = [];

        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = 0;
            while (n < count && answer.Count > 0)
                buffer[offset + n++] = answer.Dequeue();
            return n;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            request.AddRange(buffer.AsSpan(offset, count).ToArray());
            while (request.Count >= 6)
            {
                int len = request[2] | request[3] << 8;
                if (request.Count < len + 6)
                    return;
                var m = request.GetRange(0, len + 6).ToArray();
                request.RemoveRange(0, len + 6);
                Execute(m);
            }
        }

        private void Execute(byte[] m)
        {
            Assert.Equal(BoardLink.Sof, m[0]);
            int len = m[2] | m[3] << 8;
            Assert.Equal(BoardLink.Crc16(m.AsSpan(1, len + 3)), BinaryPrimitives.ReadUInt16LittleEndian(m.AsSpan(4 + len)));
            byte cmd = m[1];
            Commands.Add(cmd);
            var p = m.AsSpan(4, len);
            var o = new List<byte> { 0 };
            void Put32(uint v) { for (int k = 0; k < 4; k++) o.Add((byte)(v >> 8 * k)); }
            ulong Get(int a) => Registers.GetValueOrDefault(a);
            switch (cmd)
            {
                case BoardLink.Hello:
                    Put32(BoardInfo.ExpectedId); Put32(0x10000); Put32(200_000_000); Put32(0x10000);
                    o.AddRange([0x00, 0x10, 0xE8, 0xFD]);      // 4096 samples, payload 65000
                    break;
                case BoardLink.Write:
                    for (int k = 0; k < len; k += 10)
                        Registers[BinaryPrimitives.ReadUInt16LittleEndian(p[k..])] = BinaryPrimitives.ReadUInt64LittleEndian(p[(k + 2)..]);
                    break;
                case BoardLink.WriteBlockCmd:
                {
                    int a = BinaryPrimitives.ReadUInt16LittleEndian(p);
                    for (int k = 2; k < len; k += 4)
                        Registers[a++] = BinaryPrimitives.ReadUInt32LittleEndian(p[k..]);
                    break;
                }
                case BoardLink.Read:
                    for (int k = 0; k < len; k += 2)
                    {
                        ulong v = Get(BinaryPrimitives.ReadUInt16LittleEndian(p[k..]));
                        Put32((uint)v); Put32((uint)(v >> 32));
                    }
                    break;
                case BoardLink.ReadBlockCmd:
                {
                    int a = BinaryPrimitives.ReadUInt16LittleEndian(p), n = BinaryPrimitives.ReadUInt16LittleEndian(p[2..]);
                    for (int i = 0; i < n; i++)
                        Put32((uint)Get(a + i));
                    break;
                }
                case BoardLink.ReadRangesCmd:
                    for (int k = 0; k < len; k += 4)
                    {
                        int a = BinaryPrimitives.ReadUInt16LittleEndian(p[k..]), n = BinaryPrimitives.ReadUInt16LittleEndian(p[(k + 2)..]);
                        for (int i = 0; i < n; i++)
                            Put32((uint)Get(a + i));
                    }
                    break;
                case BoardLink.Reset:
                    break;
                default:
                    o[0] = 2;
                    break;
            }
            var a2 = new List<byte> { BoardLink.Sof, (byte)(cmd | 0x80), (byte)o.Count, (byte)(o.Count >> 8) };
            a2.AddRange(o);
            ushort crc = BoardLink.Crc16(a2.ToArray().AsSpan(1));
            if (CorruptNextAnswer)
            {
                crc ^= 1;
                CorruptNextAnswer = false;
            }
            a2.Add((byte)crc);
            a2.Add((byte)(crc >> 8));
            foreach (byte b in a2)
                answer.Enqueue(b);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    [Fact]
    public void CrcIsCcittFalse() => Assert.Equal(0x29B1, BoardLink.Crc16("123456789"u8));

    [Fact]
    public void HelloIdentifiesTheBoard()
    {
        var link = new BoardLink(new FakeBoard());
        var info = link.Connect();
        Assert.Equal(200_000_000u, info.ClockHz);
        Assert.Equal(4096, info.CaptureSamples);
        Assert.Equal("1.0", info.FirmwareText);
    }

    [Fact]
    public void WritesAndReadsComeBack()
    {
        var fake = new FakeBoard();
        var link = new BoardLink(fake);
        link.Connect();
        // a function table (consecutive, 32 bits: blocks), a 64-bit word and a few scattered writes
        var writes = new List<HardwareWrite>();
        for (int k = 0; k <= 1024; k++)
            writes.Add(new(HardwareImage.Function + k, (ulong)(k * 12345)));
        writes.Add(new(HardwareImage.Gain, 0x0000_0ABC_DEF0_1234));
        writes.Add(new(HardwareImage.Mode, 1));
        writes.Add(new(HardwareImage.Period, 200));
        link.WriteAll(writes);
        Assert.Contains(BoardLink.WriteBlockCmd, fake.Commands);
        foreach (var w in writes)
            Assert.Equal(w.Data, fake.Registers[w.Address]);
        Assert.Equal(0x0000_0ABC_DEF0_1234UL, link.ReadOne(HardwareImage.Gain));
        var block = link.ReadBlock(HardwareImage.Function, 1025);
        Assert.Equal(1024u * 12345, block[1024]);
        var r = link.ReadRanges([(HardwareImage.Mode, 1), (HardwareImage.Function + 10, 3), (HardwareImage.Period, 1)]);
        Assert.Equal([1u, 123450u, 135795u, 148140u, 200u], r);
    }

    [Fact]
    public void LargeTransfersAreSplit()
    {
        var fake = new FakeBoard();
        var link = new BoardLink(fake);          // before hello: 4096-byte messages
        var writes = Enumerable.Range(0, 3000).Select(k => new HardwareWrite(2 * k, 1UL << 40 | (uint)k)).ToList();
        link.WriteAll(writes);
        Assert.True(fake.Commands.Count(c => c == BoardLink.Write) > 1);
        var back = link.ReadAll([.. writes.Select(w => w.Address)]);
        Assert.Equal(writes.Select(w => w.Data), back);
    }

    [Fact]
    public void BadAnswersAndRefusalsThrow()
    {
        var fake = new FakeBoard();
        var link = new BoardLink(fake);
        link.Connect();
        fake.CorruptNextAnswer = true;
        Assert.Throws<BoardException>(() => link.ReadOne(0));
        var e = Assert.Throws<BoardException>(() => link.Transact(0x55, []));
        Assert.Contains("does not know", e.Message);
    }
}
