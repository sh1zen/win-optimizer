using System.Buffers.Binary;
using System.Buffers.Text;
using static WinOptimizer.Infrastructure.Features.Disks.RecoveryBinary;

namespace WinOptimizer.Infrastructure.Features.Disks;

internal enum SignatureFormat { Unknown, Jpeg, Png, Gif, Pdf, Zip, Wave, Rtf }

/// <summary>Validates a file's framing and returns its extent within a contiguous candidate.</summary>
internal static class SignatureFormats
{
    private static readonly uint[] PngCrcTable = CreateCrcTable();

    public static SignatureFormat Identify(ReadOnlySpan<byte> header)
    {
        return header[0] switch
        {
            0xFF when header[1] == 0xD8 && header[2] == 0xFF => SignatureFormat.Jpeg,
            0x89 when header[1..8].SequenceEqual("PNG\r\n\x1A\n"u8) => SignatureFormat.Png,
            (byte)'G' when header.StartsWith("GIF87a"u8) || header.StartsWith("GIF89a"u8) => SignatureFormat.Gif,
            (byte)'%' when header.StartsWith("%PDF-"u8) && header[5] is (byte)'1' or (byte)'2' &&
                header[6] == '.' && IsDigit(header[7]) && header[8] is 10 or 13 => SignatureFormat.Pdf,
            (byte)'P' when header.StartsWith("PK\x03\x04"u8) && U16(header, 4) is >= 10 and <= 63 => SignatureFormat.Zip,
            (byte)'R' when header.StartsWith("RIFF"u8) && header[8..12].SequenceEqual("WAVE"u8) => SignatureFormat.Wave,
            (byte)'{' when header.StartsWith("{\\rtf1"u8) && !IsDigit(header[6]) && !IsAsciiLetter(header[6]) =>
                SignatureFormat.Rtf,
            _ => SignatureFormat.Unknown
        };
    }

    public static (long Length, string Extension)? Measure(SignatureFormat format, SignatureInput input)
    {
        if (format == SignatureFormat.Zip) return ZipSignature.Measure(input);
        var (length, extension) = format switch
        {
            SignatureFormat.Jpeg => (JpegLength(input), "jpg"),
            SignatureFormat.Png => (PngLength(input), "png"),
            SignatureFormat.Gif => (GifLength(input), "gif"),
            SignatureFormat.Pdf => (PdfLength(input), "pdf"),
            SignatureFormat.Wave => (WaveLength(input), "wav"),
            SignatureFormat.Rtf => (RtfLength(input), "rtf"),
            _ => (0L, "")
        };
        return length > 0 ? (length, extension) : null;
    }

    private static long JpegLength(SignatureInput input)
    {
        long position = 2;
        var hasFrame = false;
        var inScan = false;
        var hasImageData = false;
        while (position < input.Length)
        {
            var marker = inScan ? input.Find(position, [0xFF]) : position;
            if (marker < 0 || input.Read(marker, 1) is not [0xFF]) return 0;
            if (inScan && marker > position) hasImageData = true;
            position = marker + 1;
            ReadOnlySpan<byte> code;
            do { code = input.Read(position++, 1); }
            while (!code.IsEmpty && code[0] == 0xFF);
            if (code.IsEmpty) return 0;
            var type = code[0];
            if (inScan && type == 0) { hasImageData = true; continue; }
            if (inScan && type is >= 0xD0 and <= 0xD7) continue;
            if (type == 0xD9) return hasImageData ? position : 0;
            if (type < 0xC0 || type is >= 0xD0 and <= 0xD8) return 0;

            var segment = input.Read(position, 2);
            if (segment.IsEmpty) return 0;
            var size = BinaryPrimitives.ReadUInt16BigEndian(segment);
            if (size < 2 || position > input.Length - size) return 0;
            if (type is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                var frame = input.Read(position + 2, 6);
                if (size < 11 || frame.IsEmpty || BinaryPrimitives.ReadUInt16BigEndian(frame[3..]) == 0 ||
                    frame[5] == 0 || size != 8 + 3 * frame[5]) return 0;
                hasFrame = true;
            }
            inScan = type == 0xDA;
            if (inScan)
            {
                var components = input.Read(position + 2, 1);
                if (!hasFrame || components.IsEmpty || components[0] is < 1 or > 4 || size != 6 + 2 * components[0])
                    return 0;
            }
            position += size;
        }
        return 0;
    }

    private static long PngLength(SignatureInput input)
    {
        var header = input.Read(8, 21);
        if (header.IsEmpty || BinaryPrimitives.ReadUInt32BigEndian(header) != 13 || !header[4..8].SequenceEqual("IHDR"u8) ||
            BinaryPrimitives.ReadUInt32BigEndian(header[8..]) is 0 or > int.MaxValue ||
            BinaryPrimitives.ReadUInt32BigEndian(header[12..]) is 0 or > int.MaxValue ||
            header[18] != 0 || header[19] != 0 || header[20] > 1) return 0;

        var hasData = false;
        for (long position = 8; position <= input.Length - 12;)
        {
            var chunk = input.Read(position, 8);
            var length = BinaryPrimitives.ReadUInt32BigEndian(chunk);
            if (length > input.Length - position - 12) return 0;
            var end = chunk[4..].SequenceEqual("IEND"u8);
            if (chunk[4..].SequenceEqual("IDAT"u8) && length > 0) hasData = true;
            var crc = uint.MaxValue;
            for (long read = position + 4, remaining = length + 4L; remaining > 0;)
            {
                var count = (int)Math.Min(64 * 1024, remaining);
                foreach (var value in input.Read(read, count))
                    crc = (crc >> 8) ^ PngCrcTable[(byte)(crc ^ value)];
                read += count;
                remaining -= count;
            }
            if (~crc != BinaryPrimitives.ReadUInt32BigEndian(input.Read(position + length + 8, 4))) return 0;
            position += length + 12L;
            if (end) return length == 0 && hasData ? position : 0;
        }
        return 0;
    }

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (var index = 0; index < table.Length; index++)
        {
            var crc = (uint)index;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            table[index] = crc;
        }
        return table;
    }

    private static long GifLength(SignatureInput input)
    {
        var screen = input.Read(6, 7);
        if (screen.IsEmpty || U16(screen, 0) == 0 || U16(screen, 2) == 0) return 0;
        long position = 13 + GifPaletteSize(screen[4]);
        var hasImage = false;
        while (position < input.Length)
        {
            var block = input.Read(position++, 1)[0];
            if (block == 0x3B) return hasImage ? position : 0;
            if (block == 0x2C)
            {
                var frame = input.Read(position, 9);
                if (frame.IsEmpty || U16(frame, 4) == 0 || U16(frame, 6) == 0) return 0;
                position += 9 + GifPaletteSize(frame[8]);
                var codeSize = input.Read(position++, 1);
                if (codeSize.IsEmpty || codeSize[0] is < 2 or > 8) return 0;
                var data = input.Read(position, 1);
                if (data.IsEmpty || data[0] == 0) return 0;
                hasImage = true;
            }
            else if (block == 0x21) position++;
            else return 0;

            // Both the image data and the extensions store data in length-prefixed sub-blocks.
            int count;
            do
            {
                var prefix = input.Read(position++, 1);
                if (prefix.IsEmpty) return 0;
                count = prefix[0];
                position += count;
            }
            while (count != 0);
        }
        return 0;
    }

    private static int GifPaletteSize(byte flags) => (flags & 0x80) != 0 ? 3 << ((flags & 7) + 1) : 0;

    private static long PdfLength(SignatureInput input)
    {
        for (long position = 8; (position = input.Find(position, "%%EOF"u8)) >= 0; position += 5)
        {
            var prefixSize = (int)Math.Min(position, 64);
            var prefix = input.Read(position - prefixSize, prefixSize);
            var startXref = prefix.LastIndexOf("startxref"u8);
            if (startXref < 0) continue;
            var number = TrimPdfSpace(prefix[(startXref + 9)..]);
            if (!Utf8Parser.TryParse(number, out long xref, out var consumed) || consumed != number.Length ||
                xref < 9 || xref >= position - prefixSize + startXref) continue;
            var target = input.Read(xref, (int)Math.Min(512, position - xref));
            if (!target.StartsWith("xref"u8) && !(IsDigit(target[0]) && target.IndexOf(" obj"u8) > 0 &&
                target.IndexOf("/Type"u8) > 0 && target.IndexOf("/XRef"u8) > 0)) continue;
            var ending = input.Read(position + 5, (int)Math.Min(2, input.Length - position - 5));
            if (ending.StartsWith("\r\n"u8)) return position + 7;
            if (ending.StartsWith("\n"u8) || ending.StartsWith("\r"u8)) return position + 6;
            if (ending.IsEmpty || ending[0] == 0) return position + 5;
        }
        return 0;
    }

    private static ReadOnlySpan<byte> TrimPdfSpace(ReadOnlySpan<byte> text)
    {
        while (!text.IsEmpty && text[0] is 9 or 10 or 12 or 13 or 32) text = text[1..];
        while (!text.IsEmpty && text[^1] is 9 or 10 or 12 or 13 or 32) text = text[..^1];
        return text;
    }

    private static bool IsDigit(byte value) => value is >= (byte)'0' and <= (byte)'9';

    private static long RtfLength(SignatureInput input)
    {
        long depth = 1;
        long position = 6;
        while ((position = input.FindAny(position, (byte)'{', (byte)'}', (byte)'\\')) >= 0)
        {
            switch (input.Read(position++, 1)[0])
            {
                case (byte)'{':
                    depth++;
                    break;
                case (byte)'}':
                    if (--depth == 0) return position;
                    break;
                default:
                    var control = input.Read(position, (int)Math.Min(24, input.Length - position));
                    if (control.IsEmpty) return 0;
                    if (control[0] == '\'')
                    {
                        if (control.Length < 3 || !IsHex(control[1]) || !IsHex(control[2])) return 0;
                        position += 3;
                    }
                    else if (control.Length > 3 && control.StartsWith("bin"u8) && !IsAsciiLetter(control[3]))
                    {
                        if (!Utf8Parser.TryParse(control[3..], out long length, out var digits) || length < 0) return 0;
                        position += 3 + digits;
                        if (input.Read(position, 1) is [32]) position++;
                        if (length > input.Length - position) return 0;
                        position += length;
                    }
                    else position++;
                    break;
            }
        }
        return 0;
    }

    private static bool IsAsciiLetter(byte value) => (value | 32) is >= 'a' and <= 'z';
    private static bool IsHex(byte value) => IsDigit(value) || (value | 32) is >= 'a' and <= 'f';

    private static long WaveLength(SignatureInput input)
    {
        var length = U32(input.Read(0, 12), 4) + 8L;
        if (length > input.Length || length < 44) return 0;
        var hasFormat = false;
        var hasData = false;
        long position = 12;
        while (position <= length - 8)
        {
            var chunk = input.Read(position, 8);
            var size = U32(chunk, 4);
            var next = position + 8 + size + (size & 1);
            if (next > length) return 0;
            if (chunk.StartsWith("fmt "u8))
            {
                if (size < 16) return 0;
                var format = input.Read(position + 8, 16);
                if (U16(format, 0) == 0 || U16(format, 2) == 0 || U32(format, 4) == 0 || U16(format, 12) == 0) return 0;
                hasFormat = true;
            }
            else if (chunk.StartsWith("data"u8) && size > 0 && hasFormat) hasData = true;
            position = next;
        }
        return position == length && hasData ? length : 0;
    }
}
