using System.Buffers.Binary;

namespace AnalogComputer.Engine;

/// <summary>What the board says about itself (command 0x01).</summary>
public sealed record BoardInfo(uint Id, uint WrapperVersion, uint ClockHz, uint Firmware, int CaptureSamples, int MaxPayload, int ProfileId = 0)
{
    public const uint ExpectedId = 0x46414E41;   // "FANA"
    public string FirmwareText => $"{Firmware >> 16}.{Firmware & 0xFFFF}";

    /// <summary>The board, by the hello's 21st byte (design 4.12): 1 the MAX1000; the Arty sends 20 bytes.</summary>
    public BoardProfile Profile => ProfileId == 1 ? BoardProfile.Max1000 : BoardProfile.ArtyZ7;

    /// <summary>The board streams (design 4.11): wrapper 3.0 and firmware 1.1 or later.</summary>
    public bool CanStream => WrapperVersion >= HardwareImage.StreamVersion && Firmware >= HardwareImage.StreamFirmware;

    /// <summary>The firmware keeps a startup patch in the flash (1.1 or later).</summary>
    public bool CanStorePatch => Firmware >= HardwareImage.StreamFirmware;
}

/// <summary>A batch of stream samples (command 0x08): four 16-bit channels each, 1 MU = 16,384.</summary>
public sealed record StreamBatch(int LostInFifo, int LostInRing, short[] A, short[] B, short[] C, short[] D)
{
    public int Count => A.Length;
}

/// <summary>What the flash holds as startup patch (command 0x0A, info).</summary>
public sealed record StartupPatchInfo(bool Stored, int Length, uint Crc);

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
    public const byte Hello = 0x01, Write = 0x02, Read = 0x03, ReadBlockCmd = 0x04, Reset = 0x05, WriteBlockCmd = 0x06, ReadRangesCmd = 0x07,
        StreamCmd = 0x08, StreamStartCmd = 0x09, PatchCmd = 0x0A;

    /// <summary>The serial port's speed the ARM program sets: firmware 1.1 (design 4.11); 1.0 ran at <see cref="LegacyBaud"/>.</summary>
    public const int Baud = 4_000_000;
    public const int LegacyBaud = 921_600;

    /// <summary>The flash address of the startup patch (for the record; the firmware owns it).</summary>
    public const int PatchFlashAddress = 0xF00000;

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
            BinaryPrimitives.ReadUInt16LittleEndian(p[16..]), BinaryPrimitives.ReadUInt16LittleEndian(p[18..]),
            p.Length > 20 ? p[20] : 0);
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

    /// <summary>Starts the stream with a decimation (OP frames per sample; 0 stops it); empties the FIFO and the ring.</summary>
    public void StreamStart(long decimation) =>
        Transact(StreamStartCmd, BitConverter.GetBytes((uint)Math.Clamp(decimation, 0, uint.MaxValue)));

    /// <summary>The stream's samples so far, at most <paramref name="most"/> (0: as many as one answer takes).</summary>
    public StreamBatch StreamRead(int most = 0)
    {
        var b = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(b, (ushort)Math.Clamp(most, 0, 65535));
        var p = Transact(StreamCmd, b);
        if (p.Length < 6)
            throw new BoardException("short stream answer");
        int n = BinaryPrimitives.ReadUInt16LittleEndian(p[4..]);
        if (p.Length != 6 + 8 * n)
            throw new BoardException("wrong length of a stream answer");
        var ch = new short[4][];
        for (int c = 0; c < 4; c++)
            ch[c] = new short[n];
        for (int i = 0; i < n; i++)
            for (int c = 0; c < 4; c++)
                ch[c][i] = BinaryPrimitives.ReadInt16LittleEndian(p[(6 + 8 * i + 2 * c)..]);
        return new StreamBatch(BinaryPrimitives.ReadUInt16LittleEndian(p), BinaryPrimitives.ReadUInt16LittleEndian(p[2..]), ch[0], ch[1], ch[2], ch[3]);
    }

    /// <summary>
    /// Stores engine writes as the board's startup patch (design 4.11): the ARM program runs them at
    /// power-up. Erasing and programming the flash takes up to a few seconds.
    /// </summary>
    public void StoreStartupPatch(IReadOnlyList<HardwareWrite> writes)
    {
        var records = new byte[10 * writes.Count];
        for (int i = 0; i < writes.Count; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(records.AsSpan(10 * i), (ushort)writes[i].Address);
            BinaryPrimitives.WriteUInt64LittleEndian(records.AsSpan(10 * i + 2), writes[i].Data);
        }
        Transact(PatchCmd, [1, .. BitConverter.GetBytes(records.Length)]);
        int chunk = Math.Min(maxPayload - 5, 32_000);
        for (int at = 0; at < records.Length; at += chunk)
        {
            int n = Math.Min(chunk, records.Length - at);
            Transact(PatchCmd, [2, .. BitConverter.GetBytes(at), .. records.AsSpan(at, n)]);
        }
        Slow(() => Transact(PatchCmd, [3, .. BitConverter.GetBytes(Crc32(records))]));
    }

    /// <summary>Erases the startup patch: the board starts in IC with nothing loaded.</summary>
    public void ClearStartupPatch() => Slow(() => Transact(PatchCmd, [4]));

    public StartupPatchInfo ReadStartupPatchInfo()
    {
        var p = Transact(PatchCmd, [5]);
        if (p.Length != 9)
            throw new BoardException("wrong length of a patch info answer");
        return new StartupPatchInfo(p[0] != 0, BinaryPrimitives.ReadInt32LittleEndian(p[1..]), BinaryPrimitives.ReadUInt32LittleEndian(p[5..]));
    }

    /// <summary>Runs the stored startup patch now, as the board does at power-up (after an engine reset).</summary>
    public void RunStartupPatch() => Transact(PatchCmd, [6]);

    /// <summary>A command that waits on the flash: a longer read timeout meanwhile.</summary>
    private void Slow(Action action)
    {
        int old = stream.CanTimeout ? stream.ReadTimeout : -1;
        if (stream.CanTimeout)
            stream.ReadTimeout = Math.Max(old, 30_000);
        try { action(); }
        finally
        {
            if (stream.CanTimeout)
                stream.ReadTimeout = old;
        }
    }

    /// <summary>CRC-32 (IEEE, as the firmware's) of the patch records.</summary>
    public static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint c = 0xFFFFFFFF;
        foreach (byte d in data)
        {
            c ^= d;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? (c >> 1) ^ 0xEDB88320 : c >> 1;
        }
        return ~c;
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
