using System.Buffers.Binary;
using System.IO.Hashing;

namespace ScanHunter.Core.Export;

/// <summary>印刷したときに実寸になるよう、JPEG・PNG に解像度を書き込む（Skia は書かないため）。</summary>
internal static class ImageDpi
{
    public static byte[] SetJpeg(byte[] jpeg, double dpi)
    {
        var d = (ushort)Math.Round(dpi);
        // 先頭の JFIF ヘッダーがあれば書きかえ、なければ足す
        if (jpeg.Length > 18 && jpeg[2] == 0xFF && jpeg[3] == 0xE0 && jpeg[6] == 'J' && jpeg[7] == 'F' && jpeg[8] == 'I' && jpeg[9] == 'F')
        {
            jpeg[13] = 1;
            BinaryPrimitives.WriteUInt16BigEndian(jpeg.AsSpan(14), d);
            BinaryPrimitives.WriteUInt16BigEndian(jpeg.AsSpan(16), d);
            return jpeg;
        }
        byte[] app0 = [0xFF, 0xE0, 0, 16, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 1, (byte)(d >> 8), (byte)d, (byte)(d >> 8), (byte)d, 0, 0];
        return [.. jpeg[..2], .. app0, .. jpeg[2..]];
    }

    public static byte[] SetPng(byte[] png, double dpi)
    {
        var chunk = new byte[21];
        BinaryPrimitives.WriteUInt32BigEndian(chunk, 9);
        "pHYs"u8.CopyTo(chunk.AsSpan(4));
        var perMeter = (uint)Math.Round(dpi / 0.0254);
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8), perMeter);
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(12), perMeter);
        chunk[16] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(17), Crc32.HashToUInt32(chunk.AsSpan(4, 13)));
        const int afterIhdr = 8 + 25;
        return [.. png[..afterIhdr], .. chunk, .. png[afterIhdr..]];
    }
}
