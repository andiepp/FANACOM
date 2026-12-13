using System.Buffers.Binary;

namespace AnalogComputer.Engine;

/// <summary>What the board says about itself (command 0x01).</summary>
public sealed record BoardInfo(uint Id, uint WrapperVersion, uint ClockHz, uint Firmware, int CaptureSamples, int MaxPayload)
{
    public const uint ExpectedId = 0x46414E41;   // "FANA"
    public string FirmwareText => $"{Firmware >> 16}.{Firmware & 0xFFFF}";
}

public sealed class BoardException(string message) : Exception(message);

/// <summary>
/// The protocol of the board's ARM program (design 5) over a byte stream, usually the USB serial port.
/// A message: 0xA5, command, length (2), payload, CRC-16/CCITT-FALSE (2) over command, length and
/// payload; little-endian. Every command is answered with the command | 0x80 and a status byte first.
/// One command at a time: a BoardLink is not for several threads at once.
/// </summary>
public sealed class BoardLink(Stream stream) : IDisposable
{
    public const byte Sof = 0xA5;
    public const byte Hello = 0x01, Write = 0x02, Read = 0x03, ReadBlockCmd = 0x04, Reset = 0x05, WriteBlockCmd = 0x06, ReadRangesCmd = 0x07;

    /// <summary>The serial port's speed the ARM program sets.</summary>
    public const int Baud = 921_600;

    private int maxPayload = 4096;     // until the board says more

    public BoardInfo? Info { get; private set; }

    public BoardInfo Connect()
    {
        var p = Transact(Hello, []);
        if (p.Length < 20)
            throw new BoardException("short answer to hello");
        var info = new BoardInfo(
            BinaryPrimitives.ReadUInt32LittleEndian(p), BinaryPrimitives.ReadUInt32LittleEndian(p[4..]),
            BinaryPrimitives.ReadUInt32LittleEndian(p[8..]), BinaryPrimitives.ReadUInt32LittleEndian(p[12..]),
            BinaryPrimitives.ReadUInt16LittleEndian(p[16..]), BinaryPrimitives.ReadUInt16LittleEndian(p[18..]));
        if (info.Id != BoardInfo.ExpectedId)
            throw new BoardException($"not a FANACOM board (id {info.Id:X8})");
        maxPayload = Math.Min(info.MaxPayload, 60_000);
        Info = info;
        return info;
    }

    public void ResetEngine() => Transact(Reset, []);

    /// <summary>Sends the writes in order; runs of consecutive addresses with 32-bit data go as blocks.</summary>
    public void WriteAll(IReadOnlyList<HardwareWrite> writes)
    {
        var single = new List<byte>();
        var w = new byte[10];
        int k = 0;
        while (k < writes.Count)
        {
            int run = 1;
            while (k + run < writes.Count && writes[k + run].Address == writes[k].Address + run
                   && writes[k + run].Data <= uint.MaxValue && (run + 1) * 4 + 2 <= maxPayload)
                run++;
            if (run >= 4 && writes[k].Data <= uint.MaxValue)
            {
                Flush(single);
                var b = new byte[2 + 4 * run];
                BinaryPrimitives.WriteUInt16LittleEndian(b, (ushort)writes[k].Address);
                for (int i = 0; i < run; i++)
                    BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(2 + 4 * i), (uint)writes[k + i].Data);
                Transact(WriteBlockCmd, b);
                k += run;
                continue;
            }
            BinaryPrimitives.WriteUInt16LittleEndian(w, (ushort)writes[k].Address);
            BinaryPrimitives.WriteUInt64LittleEndian(w.AsSpan(2), writes[k].Data);
            single.AddRange(w);
            if (single.Count + 10 > maxPayload)
                Flush(single);
            k++;
        }
        Flush(single);
    }

    public void WriteOne(int address, ulong data) => WriteAll([new HardwareWrite(address, data)]);

    private void Flush(List<byte> single)
    {
        if (single.Count == 0)
            return;
        Transact(Write, [.. single]);
        single.Clear();
    }

    /// <summary>64-bit reads of any addresses.</summary>
    public ulong[] ReadAll(IReadOnlyList<int> addresses)
    {
        var result = new ulong[addresses.Count];
        int per = (maxPayload - 1) / 8;
        for (int start = 0; start < addresses.Count; start += per)
        {
            int n = Math.Min(per, addresses.Count - start);
            var b = new byte[2 * n];
            for (int i = 0; i < n; i++)
                BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(2 * i), (ushort)addresses[start + i]);
            var p = Transact(Read, b);
            if (p.Length != 8 * n)
                throw new BoardException("wrong length of a read answer");
            for (int i = 0; i < n; i++)
                result[start + i] = BinaryPrimitives.ReadUInt64LittleEndian(p[(8 * i)..]);
        }
        return result;
    }

    public ulong ReadOne(int address) => ReadAll([address])[0];

    /// <summary>The low 32 bits of count consecutive addresses (values, peaks, capture data).</summary>
    public uint[] ReadBlock(int address, int count)
    {
        var result = new uint[count];
        int per = (maxPayload - 1) / 4;
        for (int start = 0; start < count; start += per)
        {
            int n = Math.Min(per, count - start);
            var b = new byte[4];
            BinaryPrimitives.WriteUInt16LittleEndian(b, (ushort)(address + start));
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(2), (ushort)n);
            var p = Transact(ReadBlockCmd, b);
            if (p.Length != 4 * n)
                throw new BoardException("wrong length of a block answer");
            for (int i = 0; i < n; i++)
                result[start + i] = BinaryPrimitives.ReadUInt32LittleEndian(p[(4 * i)..]);
        }
        return result;
    }

    /// <summary>The low 32 bits of several address ranges in one command (a display poll); as many words as the board takes in one answer.</summary>
    public uint[] ReadRanges(IReadOnlyList<(int Address, int Count)> ranges)
    {
        int total = ranges.Sum(r => r.Count);
        if (total * 4 + 1 > maxPayload)
            throw new BoardException($"{total} words do not fit one answer");
        var b = new byte[4 * ranges.Count];
        for (int i = 0; i < ranges.Count; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(4 * i), (ushort)ranges[i].Address);
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(4 * i + 2), (ushort)ranges[i].Count);
        }
        var p = Transact(ReadRangesCmd, b);
        if (p.Length != 4 * total)
            throw new BoardException("wrong length of a ranges answer");
        var result = new uint[total];
        for (int i = 0; i < total; i++)
            result[i] = BinaryPrimitives.ReadUInt32LittleEndian(p[(4 * i)..]);
        return result;
    }

    /// <summary>Words that fit one answer of ReadRanges.</summary>
    public int MaxWords => (maxPayload - 1) / 4;

    /// <summary>One command and its answer; returns the answer's payload after the status byte.</summary>
    public ReadOnlySpan<byte> Transact(byte command, byte[] payload)
    {
        var m = new byte[payload.Length + 6];
        m[0] = Sof;
        m[1] = command;
        BinaryPrimitives.WriteUInt16LittleEndian(m.AsSpan(2), (ushort)payload.Length);
        payload.CopyTo(m, 4);
        BinaryPrimitives.WriteUInt16LittleEndian(m.AsSpan(4 + payload.Length), Crc16(m.AsSpan(1, payload.Length + 3)));
        stream.Write(m);
        stream.Flush();

        // the answer
        int b;
        while ((b = ReadByte()) != Sof) { }
        var head = new byte[3];
        ReadExactly(head);
        int len = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(1));
        var body = new byte[len + 2];
        ReadExactly(body);
        var all = new byte[3 + len];
        head.CopyTo(all, 0);
        Array.Copy(body, 0, all, 3, len);
        if (Crc16(all) != BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(len)))
            throw new BoardException("answer with a wrong CRC");
        if (head[0] != (command | 0x80))
            throw new BoardException($"answer to command {head[0] & 0x7F:X2}, expected {command:X2}");
        if (len < 1)
            throw new BoardException("answer without status");
        if (body[0] != 0)
            throw new BoardException(body[0] switch
            {
                1 => "the board saw a wrong CRC",
                2 => $"the board does not know command {command:X2}",
                3 => "the board refused the length",
                4 => "the board refused the address",
                _ => $"status {body[0]}",
            });
        return body.AsSpan(1, len - 1);
    }

    private int ReadByte()
    {
        int b = stream.ReadByte();
        if (b < 0)
            throw new BoardException("the board closed the connection");
        return b;
    }

    private void ReadExactly(byte[] buffer)
    {
        int got = 0;
        while (got < buffer.Length)
        {
            int n = stream.Read(buffer, got, buffer.Length - got);
            if (n <= 0)
                throw new BoardException("the board closed the connection");
            got += n;
        }
    }

    public static ushort Crc16(ReadOnlySpan<byte> data)
    {
        ushort c = 0xFFFF;
        foreach (byte d in data)
        {
            c ^= (ushort)(d << 8);
            for (int k = 0; k < 8; k++)
                c = (c & 0x8000) != 0 ? (ushort)((c << 1) ^ 0x1021) : (ushort)(c << 1);
        }
        return c;
    }

    public void Dispose() => stream.Dispose();
}
