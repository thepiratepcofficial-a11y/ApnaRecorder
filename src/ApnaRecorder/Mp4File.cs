using System.Buffers.Binary;

namespace ApnaRecorder;

/// <summary>
/// Reads a few facts from MP4 files: the H.264 header, and where the key frames are. Parts that begin
/// at a key frame can be copied into a new video without calculating them again.
/// </summary>
public static class Mp4File
{
    private static byte[]? Moov(string path)
    {
        using var file = File.OpenRead(path);
        var head = new byte[16];
        while (file.Position + 8 <= file.Length)
        {
            long start = file.Position;
            file.ReadExactly(head, 0, 8);
            long size = BinaryPrimitives.ReadUInt32BigEndian(head);
            if (size == 1) { file.ReadExactly(head, 8, 8); size = BinaryPrimitives.ReadInt64BigEndian(head.AsSpan(8)); }
            if (size == 0) size = file.Length - start;
            if (size < 8) break;
            if (head.AsSpan(4, 4).SequenceEqual("moov"u8))
            {
                if (size > 200_000_000) break;
                var moov = new byte[size];
                file.Position = start;
                file.ReadExactly(moov, 0, moov.Length);
                return moov;
            }
            file.Position = start + size;
        }
        return null;
    }

    /// <summary>The H.264 header. Parts can only be joined when it is the same. Empty when there is none.</summary>
    public static byte[] AvcConfig(string path)
    {
        if (Moov(path) is not { } moov) return Array.Empty<byte>();
        int at = moov.AsSpan().IndexOf("avcC"u8);
        if (at < 4) return Array.Empty<byte>();
        int length = BinaryPrimitives.ReadInt32BigEndian(moov.AsSpan(at - 4));
        return moov.AsSpan(at, Math.Clamp(length - 4, 0, moov.Length - at)).ToArray();
    }

    /// <summary>
    /// True when two parts can be played one after the other with the header of the first. Besides the same bytes, two things may differ:
    /// the notes for the player at the end (colours, speed, buffer) and the level, because neither is used to decode a picture.
    /// </summary>
    public static bool SameDecoding(byte[] a, byte[] b)
    {
        if (a.AsSpan().SequenceEqual(b)) return true;
        try { return Essence(a) is { Length: > 0 } x && x == Essence(b); } catch { return false; }
    }

    private static string Essence(byte[] avcC)
    {
        // "avcC", version, profile, compatibility, level, size of lengths, number of SPS, length, SPS, number of PPS, length, PPS
        int at = 4 + 4;
        int lengths = avcC[at++] & 3, count = avcC[at++] & 31, size = avcC[at] << 8 | avcC[at + 1];
        if (count != 1) return "";
        var sps = avcC.AsSpan(at + 2, size).ToArray();
        at += 2 + size;
        if (avcC[at++] != 1) return "";
        size = avcC[at] << 8 | avcC[at + 1];
        var pps = Convert.ToHexString(avcC, at + 2, size);

        var bytes = new List<byte>();
        for (int i = 0; i < sps.Length; i++) if (i < 2 || sps[i] != 3 || sps[i - 1] != 0 || sps[i - 2] != 0) bytes.Add(sps[i]);
        int bit = 8; // after the type
        int Bit() { int v = bytes[bit >> 3] >> (7 - (bit & 7)) & 1; bit++; return v; }
        int Bits(int n) { int v = 0; while (n-- > 0) v = v << 1 | Bit(); return v; }
        int Number() { int zeros = 0; while (Bit() == 0) if (++zeros > 31) throw new InvalidDataException(); return (1 << zeros) - 1 + Bits(zeros); }
        var all = new System.Text.StringBuilder();
        void Add(int v) => all.Append(v).Append(' ');
        int profile = Bits(8);
        Add(profile);
        Bits(16); // compatibility and level
        Add(Number());
        if (profile is 100 or 110 or 122 or 244)
        {
            int colours = Number();
            Add(colours);
            if (colours == 3) Add(Bit());
            Add(Number()); Add(Number()); Add(Bit());
            if (Bit() != 0) return ""; // own scaling tables: not from our encoders
        }
        Add(Number()); // frame numbers
        int order = Number();
        Add(order);
        if (order == 0) Add(Number()); else if (order == 1) return "";
        Add(Number()); Add(Bit()); Add(Number()); Add(Number()); // reference pictures, gaps, size
        int frames = Bit();
        Add(frames);
        if (frames == 0) Add(Bit());
        Add(Bit());
        int cut = Bit();
        Add(cut);
        if (cut == 1) for (int i = 0; i < 4; i++) Add(Number());
        return $"{lengths} {all}{pps}";
    }

    /// <summary>
    /// Numbers of the key frames, when the video has a steady frame rate, starts at zero and its pictures
    /// are stored in the order they are shown. Null for all other videos; those are calculated again.
    /// </summary>
    public static List<int>? KeyFrames(string path, double fps)
    {
        try
        {
            if (Moov(path) is not { } moov) return null;
            foreach (var trak in Children(moov, 8, moov.Length).Where(b => b.Type == "trak"))
            {
                var mdia = Find(moov, trak, "mdia");
                if (mdia == null || Find(moov, mdia.Value, "hdlr") is not { } hdlr || Text(moov, hdlr.From + 8) != "vide") continue;
                if (Find(moov, mdia.Value, "mdhd") is not { } mdhd || Find(moov, mdia.Value, "minf") is not { } minf ||
                    Find(moov, minf, "stbl") is not { } stbl || Find(moov, stbl, "stts") is not { } stts) return null;
                if (moov.AsSpan(stbl.From, stbl.To - stbl.From).IndexOf("avcC"u8) < 0 || Find(moov, stbl, "ctts") != null) return null;
                double scale = Number(moov, mdhd.From + (moov[mdhd.From] == 1 ? 20 : 12));
                if (Find(moov, trak, "edts") is { } edts && Find(moov, edts, "elst") is { } elst)
                {
                    // Only "play everything from the start" is accepted.
                    if (moov[elst.From] != 0 || Number(moov, elst.From + 4) != 1 || Number(moov, elst.From + 12) != 0) return null;
                }
                double time = 0;
                int frame = 0;
                uint entries = Number(moov, stts.From + 4);
                for (int i = 0; i < entries; i++)
                {
                    uint count = Number(moov, stts.From + 8 + i * 8), delta = Number(moov, stts.From + 12 + i * 8);
                    for (uint n = 0; n < count; n++, frame++, time += delta)
                        if (Math.Abs(time / scale * fps - frame) > 0.2) return null;
                }
                if (Find(moov, stbl, "stss") is not { } stss) return null; // every picture is a key frame: not a recording of this app
                var keys = new List<int>();
                uint number = Number(moov, stss.From + 4);
                for (int i = 0; i < number; i++) keys.Add((int)Number(moov, stss.From + 8 + i * 4) - 1);
                keys.Add(frame); // end of the video
                return keys;
            }
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or IndexOutOfRangeException) { /* damaged or unusual file */ }
        return null;
    }

    private static uint Number(byte[] data, int at) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at));
    private static string Text(byte[] data, int at) => System.Text.Encoding.ASCII.GetString(data, at, 4);

    private static IEnumerable<(string Type, int From, int To)> Children(byte[] data, int from, int to)
    {
        while (from + 8 <= to)
        {
            long size = Number(data, from);
            if (size < 8 || from + size > to) yield break;
            yield return (Text(data, from + 4), from + 8, (int)(from + size));
            from += (int)size;
        }
    }

    private static (string Type, int From, int To)? Find(byte[] data, (string, int From, int To) parent, string type)
    {
        foreach (var box in Children(data, parent.From, parent.To)) if (box.Type == type) return box;
        return null;
    }
}
