using System.Buffers.Binary;
using System.IO.Compression;

namespace SnatchIt.Core.Imaging;

/// <summary>
/// Minimal, dependency-free PNG reader/writer for 8-bit images.
/// The Windows app uses WIC for display, but exporters and tests need a portable codec.
/// </summary>
public static class PngCodec
{
    private static readonly byte[] Signature = { 137, 80, 78, 71, 13, 10, 26, 10 };

    public static byte[] Encode(PixelBuffer img, CompressionLevel level = CompressionLevel.Optimal)
    {
        using var ms = new MemoryStream();
        Encode(img, ms, level);
        return ms.ToArray();
    }

    public static void Encode(PixelBuffer img, Stream output, CompressionLevel level = CompressionLevel.Optimal)
    {
        bool opaque = IsOpaque(img);
        int bpp = opaque ? 3 : 4;
        output.Write(Signature);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, img.Width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr[4..], img.Height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = (byte)(opaque ? 2 : 6); // RGB or RGBA
        ihdr[10] = 0; ihdr[11] = 0; ihdr[12] = 0;
        WriteChunk(output, "IHDR", ihdr);

        using var idat = new MemoryStream();
        using (var z = new ZLibStream(idat, level, leaveOpen: true))
        {
            int rowLen = img.Width * bpp;
            var prev = new byte[rowLen];
            var cur = new byte[rowLen];
            var filtered = new byte[rowLen + 1];
            var best = new byte[rowLen + 1];
            for (int y = 0; y < img.Height; y++)
            {
                var src = img.RowReadOnly(y);
                for (int x = 0, o = 0; x < img.Width; x++)
                {
                    int i = x * 4;
                    cur[o++] = src[i + 2]; cur[o++] = src[i + 1]; cur[o++] = src[i];
                    if (!opaque) cur[o++] = src[i + 3];
                }
                // Pick the filter with the smallest sum of absolute values (standard heuristic).
                long bestScore = long.MaxValue;
                for (byte f = 0; f <= 4; f++)
                {
                    filtered[0] = f;
                    long score = 0;
                    for (int i = 0; i < rowLen; i++)
                    {
                        int a = i >= bpp ? cur[i - bpp] : 0, b = prev[i], c = i >= bpp ? prev[i - bpp] : 0;
                        byte v = f switch
                        {
                            0 => cur[i],
                            1 => (byte)(cur[i] - a),
                            2 => (byte)(cur[i] - b),
                            3 => (byte)(cur[i] - ((a + b) >> 1)),
                            _ => (byte)(cur[i] - Paeth(a, b, c)),
                        };
                        filtered[i + 1] = v;
                        score += (sbyte)v < 0 ? -(sbyte)v : (sbyte)v;
                        if (score >= bestScore) break;
                    }
                    if (score < bestScore) { bestScore = score; Buffer.BlockCopy(filtered, 0, best, 0, rowLen + 1); }
                }
                z.Write(best, 0, rowLen + 1);
                (prev, cur) = (cur, prev);
            }
        }
        WriteChunk(output, "IDAT", idat.ToArray());
        WriteChunk(output, "IEND", ReadOnlySpan<byte>.Empty);
    }

    /// <summary>Reads width/height from the IHDR chunk without decoding.</summary>
    public static (int Width, int Height) ReadSize(ReadOnlySpan<byte> png)
    {
        if (png.Length < 24 || !png[..8].SequenceEqual(Signature)) throw new InvalidDataException("Not a PNG file.");
        return (BinaryPrimitives.ReadInt32BigEndian(png[16..]), BinaryPrimitives.ReadInt32BigEndian(png[20..]));
    }

    public static bool IsPng(ReadOnlySpan<byte> data) => data.Length >= 8 && data[..8].SequenceEqual(Signature);

    public static PixelBuffer Decode(byte[] png)
    {
        if (!IsPng(png)) throw new InvalidDataException("Not a PNG file.");
        int pos = 8;
        int width = 0, height = 0, bitDepth = 0, colorType = 0, interlace = 0;
        byte[]? palette = null; byte[]? trns = null;
        using var idat = new MemoryStream();
        while (pos + 8 <= png.Length)
        {
            int len = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(pos));
            string type = System.Text.Encoding.ASCII.GetString(png, pos + 4, 4);
            var data = png.AsSpan(pos + 8, len);
            switch (type)
            {
                case "IHDR":
                    width = BinaryPrimitives.ReadInt32BigEndian(data);
                    height = BinaryPrimitives.ReadInt32BigEndian(data[4..]);
                    bitDepth = data[8]; colorType = data[9]; interlace = data[12];
                    break;
                case "PLTE": palette = data.ToArray(); break;
                case "tRNS": trns = data.ToArray(); break;
                case "IDAT": idat.Write(data); break;
            }
            pos += 12 + len;
            if (type == "IEND") break;
        }
        if (bitDepth != 8) throw new NotSupportedException($"PNG bit depth {bitDepth} is not supported.");
        if (interlace != 0) throw new NotSupportedException("Interlaced PNG is not supported.");
        int channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => throw new NotSupportedException($"PNG color type {colorType}") };
        int rowLen = width * channels;
        var raw = new byte[(rowLen + 1) * height];
        idat.Position = 0;
        using (var z = new ZLibStream(idat, CompressionMode.Decompress))
        {
            int read = 0;
            while (read < raw.Length)
            {
                int n = z.Read(raw, read, raw.Length - read);
                if (n == 0) throw new InvalidDataException("Truncated PNG data.");
                read += n;
            }
        }

        var img = new PixelBuffer(width, height);
        var prev = new byte[rowLen];
        var cur = new byte[rowLen];
        for (int y = 0; y < height; y++)
        {
            int f = raw[y * (rowLen + 1)];
            var src = raw.AsSpan(y * (rowLen + 1) + 1, rowLen);
            for (int i = 0; i < rowLen; i++)
            {
                int a = i >= channels ? cur[i - channels] : 0, b = prev[i], c = i >= channels ? prev[i - channels] : 0;
                cur[i] = f switch
                {
                    0 => src[i],
                    1 => (byte)(src[i] + a),
                    2 => (byte)(src[i] + b),
                    3 => (byte)(src[i] + ((a + b) >> 1)),
                    4 => (byte)(src[i] + Paeth(a, b, c)),
                    _ => throw new InvalidDataException($"Bad PNG filter {f}"),
                };
            }
            var dst = img.Row(y);
            for (int x = 0; x < width; x++)
            {
                byte r, g, bb, al = 255;
                switch (colorType)
                {
                    case 0: r = g = bb = cur[x]; break;
                    case 4: r = g = bb = cur[x * 2]; al = cur[x * 2 + 1]; break;
                    case 2: r = cur[x * 3]; g = cur[x * 3 + 1]; bb = cur[x * 3 + 2]; break;
                    case 3:
                        int idx = cur[x];
                        r = palette![idx * 3]; g = palette[idx * 3 + 1]; bb = palette[idx * 3 + 2];
                        if (trns != null && idx < trns.Length) al = trns[idx];
                        break;
                    default: r = cur[x * 4]; g = cur[x * 4 + 1]; bb = cur[x * 4 + 2]; al = cur[x * 4 + 3]; break;
                }
                dst[x * 4] = bb; dst[x * 4 + 1] = g; dst[x * 4 + 2] = r; dst[x * 4 + 3] = al;
            }
            (prev, cur) = (cur, prev);
        }
        return img;
    }

    private static bool IsOpaque(PixelBuffer img)
    {
        var d = img.Data;
        for (int i = 3; i < img.Width * img.Height * 4; i += 4) if (d[i] != 255) return false;
        return true;
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private static void WriteChunk(Stream s, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> hdr = stackalloc byte[8];
        BinaryPrimitives.WriteInt32BigEndian(hdr, data.Length);
        System.Text.Encoding.ASCII.GetBytes(type, hdr[4..]);
        s.Write(hdr);
        s.Write(data);
        uint crc = Crc32(hdr[4..], 0xFFFFFFFF);
        crc = Crc32(data, crc) ^ 0xFFFFFFFF;
        Span<byte> c = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(c, crc);
        s.Write(c);
    }

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }

    private static uint Crc32(ReadOnlySpan<byte> data, uint crc)
    {
        foreach (var b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }
}
