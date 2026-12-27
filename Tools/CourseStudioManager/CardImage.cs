using System.IO.Compression;

namespace DgmCourseStudioManager;

/// <summary>
/// Converts Tools/RenderGlideLineTopDown.cjs's BMP into the selector card PNG. Node gains no PNG writer;
/// the conversion happens here, beside the exe.
///
/// The renderer writes 24-bit BMP: bottom-up BGR rows padded to 4 bytes. PNG is top-up RGB with a zlib
/// stream, so this is a flip, a channel swap, and a deflate - no image library, no third-party dependency.
/// </summary>
public static class CardImage
{
    /// <summary>
    /// Whether a file is a PNG and how big it is, read from the header alone: the signature, an IHDR chunk
    /// with a positive width and height. Enough to refuse a file that is not a picture before it is copied
    /// into the course library as a card.
    /// </summary>
    public static (int Width, int Height)? ReadPngHeader(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read);
        var head = new byte[24];
        if (stream.Read(head) != 24) return null;
        byte[] signature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        for (var index = 0; index < signature.Length; index++) if (head[index] != signature[index]) return null;
        if (head[12] != (byte)'I' || head[13] != (byte)'H' || head[14] != (byte)'D' || head[15] != (byte)'R') return null;
        // PNG's chunk fields are big-endian.
        var width = (head[16] << 24) | (head[17] << 16) | (head[18] << 8) | head[19];
        var height = (head[20] << 24) | (head[21] << 16) | (head[22] << 8) | head[23];
        if (width <= 0 || height <= 0) return null;
        return (width, height);
    }

    public static void BmpToPng(string bmpPath, string pngPath)
    {
        var bytes = File.ReadAllBytes(bmpPath);
        if (bytes.Length < 54 || bytes[0] != (byte)'B' || bytes[1] != (byte)'M')
            throw new InvalidDataException("'" + Path.GetFileName(bmpPath) + "' is not a BMP.");
        var dataOffset = BitConverter.ToInt32(bytes, 10);
        var infoSize = BitConverter.ToInt32(bytes, 14);
        if (infoSize != 40 && infoSize != 12) throw new InvalidDataException("only the classic BMP headers are read; the renderer writes BITMAPINFOHEADER.");
        var width = BitConverter.ToInt32(bytes, 18);
        var height = BitConverter.ToInt32(bytes, 22);
        var bitDepth = BitConverter.ToUInt16(bytes, 28);
        if (width <= 0 || height <= 0) throw new InvalidDataException("the BMP has no size.");
        if (bitDepth != 24 && bitDepth != 32) throw new InvalidDataException("the BMP is " + bitDepth + "-bit; the renderer writes 24-bit.");
        var bytesPerPixel = bitDepth / 8;
        var stride = (width * bytesPerPixel + 3) / 4 * 4;
        if (dataOffset + stride * height > bytes.Length) throw new InvalidDataException("the BMP is shorter than its pixel data.");

        // PNG scanlines: filter byte 0, then RGB, top row first. BMP rows are bottom-up.
        var raw = new byte[height * (1 + width * 3)];
        var cursor = 0;
        for (var row = 0; row < height; row++)
        {
            raw[cursor++] = 0;
            var bmpRow = dataOffset + (height - 1 - row) * stride;
            for (var column = 0; column < width; column++)
            {
                var source = bmpRow + column * bytesPerPixel;
                raw[cursor] = bytes[source + 2];   // R
                raw[cursor + 1] = bytes[source + 1]; // G
                raw[cursor + 2] = bytes[source];     // B
                cursor += 3;
            }
        }

        using var stream = File.Create(pngPath);
        stream.Write(PngSignature);
        // IHDR is 13 bytes: width, height, then five single-byte fields. A 7-int header is the mistake
        // that makes GDI+ refuse the file even though a lenient decoder reads it.
        var header = new byte[13];
        BigEndian(width, height).CopyTo(header, 0);
        header[8] = 8;      // bit depth
        header[9] = 2;      // colour type: truecolour, no alpha
        header[10] = 0;     // compression
        header[11] = 0;     // filter method
        header[12] = 0;     // no interlace
        WriteChunk(stream, "IHDR", header);
        WriteChunk(stream, "IDAT", Zlib(raw));
        WriteChunk(stream, "IEND", Array.Empty<byte>());
    }

    static readonly byte[] PngSignature = { 137, 80, 78, 71, 13, 10, 26, 10 };

    static byte[] BigEndian(params int[] values)
    {
        var bytes = new byte[values.Length * 4];
        for (var index = 0; index < values.Length; index++)
        {
            bytes[index * 4] = (byte)(values[index] >> 24);
            bytes[index * 4 + 1] = (byte)(values[index] >> 16);
            bytes[index * 4 + 2] = (byte)(values[index] >> 8);
            bytes[index * 4 + 3] = (byte)values[index];
        }
        return bytes;
    }

    /// <summary>A zlib stream: the two-byte header, raw deflate, and the Adler-32 checksum of the input.</summary>
    static byte[] Zlib(byte[] data)
    {
        using var buffer = new MemoryStream();
        buffer.WriteByte(0x78);
        buffer.WriteByte(0x01);
        using (var deflate = new DeflateStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write(data, 0, data.Length);
        }
        var adler = Adler32(data);
        buffer.WriteByte((byte)(adler >> 24));
        buffer.WriteByte((byte)(adler >> 16));
        buffer.WriteByte((byte)(adler >> 8));
        buffer.WriteByte((byte)adler);
        return buffer.ToArray();
    }

    static uint Adler32(byte[] data)
    {
        uint a = 1;
        uint b = 0;
        foreach (var value in data)
        {
            a = (a + value) % 65521;
            b = (b + a) % 65521;
        }
        return (b << 16) | a;
    }

    static void WriteChunk(Stream stream, string type, byte[] data)
    {
        var length = BigEndian(data.Length);
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        stream.Write(length);
        stream.Write(typeBytes);
        stream.Write(data);
        stream.Write(BigEndian(unchecked((int)Crc32(typeBytes, data))));
    }

    static readonly uint[] CrcTable = BuildCrcTable();

    static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint index = 0; index < 256; index++)
        {
            var value = index;
            for (var bit = 0; bit < 8; bit++)
                value = (value & 1) != 0 ? (0xEDB88320u ^ (value >> 1)) : value >> 1;
            table[index] = value;
        }
        return table;
    }

    static uint Crc32(byte[] first, byte[] second)
    {
        uint crc = 0xFFFFFFFF;
        foreach (var value in first) crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        foreach (var value in second) crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFF;
    }
}
