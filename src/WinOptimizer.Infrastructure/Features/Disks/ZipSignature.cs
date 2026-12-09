using System.IO.Compression;
using System.Text;
using System.Xml;
using static WinOptimizer.Infrastructure.Features.Disks.RecoveryBinary;

namespace WinOptimizer.Infrastructure.Features.Disks;

/// <summary>Measures ZIP containers and identifies document packages from their declared media types.</summary>
internal static class ZipSignature
{
    private const int ManifestLimit = 256 * 1024;
    private const string ContentTypesNamespace = "http://schemas.openxmlformats.org/package/2006/content-types";

    public static (long Length, string Extension)? Measure(SignatureInput input)
    {
        var start = SkipLocalMembers(input);
        for (var footerOffset = start; (footerOffset = input.Find(footerOffset, "PK\x05\x06"u8)) >= 0; footerOffset += 4)
        {
            if (ReadDirectory(input, footerOffset) is { } directory &&
                PackageExtension(input, directory) is { } extension)
                return (directory.ArchiveLength, extension);
        }
        return null;
    }

    private static long SkipLocalMembers(SignatureInput input)
    {
        long offset = 0;
        while (offset <= input.Length - 30)
        {
            var local = input.Read(offset, 30);
            if (!local.StartsWith("PK\x03\x04"u8)) return Math.Max(30, offset);
            if ((U16(local, 6) & 8) != 0) break;
            var nameLength = U16(local, 26);
            var extraLength = U16(local, 28);
            var dataOffset = offset + 30 + nameLength + extraLength;
            long uncompressed = U32(local, 22);
            long compressed = U32(local, 18);
            if (uncompressed == uint.MaxValue || compressed == uint.MaxValue)
            {
                var extra = Zip64Extra(input.Read(offset + 30 + nameLength, extraLength));
                if (!ReadZip64Value(ref extra, ref uncompressed) || !ReadZip64Value(ref extra, ref compressed)) break;
            }
            if (compressed > input.Length - dataOffset) break;
            offset = dataOffset + compressed;
        }
        // A data descriptor can leave the local lengths unknown. Search from
        // the first member that could not be skipped.
        return Math.Max(30, offset);
    }

    private static DirectoryInfo? ReadDirectory(SignatureInput input, long footerOffset)
    {
        var footer = input.Read(footerOffset, 22);
        if (footer.IsEmpty) return null;
        var diskFields = U32(footer, 4);
        long diskEntries = U16(footer, 8);
        long entries = U16(footer, 10);
        long size = U32(footer, 12);
        long start = U32(footer, 16);
        var length = footerOffset + 22 + U16(footer, 20);
        var end = footerOffset;
        var locator = input.Read(footerOffset - 20, 20);
        if (locator.StartsWith("PK\x06\x07"u8))
        {
            if (U32(locator, 4) != 0 || U32(locator, 16) != 1) return null;
            end = I64(locator, 8);
            if (end < 30 || end > footerOffset - 20 - 56) return null;
            var zip64 = input.Read(end, 56);
            if (!zip64.StartsWith("PK\x06\x06"u8) || I64(zip64, 4) != footerOffset - 20 - end - 12 ||
                I64(zip64, 16) != 0) return null;
            diskEntries = I64(zip64, 24);
            entries = I64(zip64, 32);
            size = I64(zip64, 40);
            start = I64(zip64, 48);
        }
        else if (diskFields != 0 || entries == ushort.MaxValue || start == uint.MaxValue || size == uint.MaxValue)
            return null;

        if (length > input.Length || start < 30 || start >= end || size != end - start ||
            entries <= 0 || entries != diskEntries || entries > size / 46)
            return null;
        return new DirectoryInfo(start, end, entries, length);
    }

    private static string? PackageExtension(SignatureInput input, DirectoryInfo directory)
    {
        Member? contentTypes = null;
        string? mimeExtension = null;
        var hasOdfManifest = false;
        var hasEpubContainer = false;
        var hasFirstEntry = false;
        var position = directory.Start;
        for (long index = 0; index < directory.Entries; index++)
        {
            if (position > directory.End - 46) return null;
            var record = input.Read(position, 46);
            if (!record.StartsWith("PK\x01\x02"u8)) return null;
            var flags = U16(record, 8);
            var method = U16(record, 10);
            long compressed = U32(record, 20);
            long uncompressed = U32(record, 24);
            var nameLength = U16(record, 28);
            var extraLength = U16(record, 30);
            var disk = U16(record, 34);
            long localOffset = U32(record, 42);
            var nameOffset = position + 46;
            var next = nameOffset + nameLength + extraLength + U16(record, 32);
            if (nameLength == 0 || next > directory.End || disk is not (0 or ushort.MaxValue)) return null;
            if (uncompressed == uint.MaxValue || compressed == uint.MaxValue || localOffset == uint.MaxValue || disk != 0)
            {
                var extra = Zip64Extra(input.Read(position + 46 + nameLength, extraLength));
                if (!ReadZip64Value(ref extra, ref uncompressed) || !ReadZip64Value(ref extra, ref compressed) ||
                    !ReadZip64Value(ref extra, ref localOffset) ||
                    (disk != 0 && (extra.Length < 4 || U32(extra, 0) != 0))) return null;
            }

            if (localOffset > directory.Start - 30) return null;
            var local = input.Read(localOffset, 30);
            if (!local.StartsWith("PK\x03\x04"u8) || U16(local, 26) != nameLength ||
                U16(local, 6) != flags || U16(local, 8) != method) return null;
            var localExtraLength = U16(local, 28);
            var dataOffset = localOffset + 30 + nameLength + localExtraLength;
            if (compressed > directory.Start - dataOffset) return null;
            position = next;
            if (localOffset == 0) hasFirstEntry = true;

            // Only package metadata needs inspecting. Archive members stay compressed.
            if (nameLength > 22) continue;
            var name = input.Read(nameOffset, nameLength);
            if (name.SequenceEqual("META-INF/manifest.xml"u8)) hasOdfManifest = true;
            else if (name.SequenceEqual("META-INF/container.xml"u8)) hasEpubContainer = true;
            else if (name.SequenceEqual("[Content_Types].xml"u8) && (flags & 1) == 0)
                contentTypes = new Member(dataOffset, compressed, uncompressed, method);
            else if (name.SequenceEqual("mimetype"u8) && localOffset == 0 && method == 0 && (flags & 1) == 0 &&
                localExtraLength == 0 && compressed == uncompressed && compressed is > 0 and <= 128 &&
                input.Read(30, 8).SequenceEqual("mimetype"u8))
                mimeExtension = StoredMimeExtension(input.Read(dataOffset, (int)compressed));
        }
        if (!hasFirstEntry) return null;
        if (position != directory.End)
        {
            var signature = input.Read(position, 6);
            if (!signature.StartsWith("PK\x05\x05"u8) || position + 6 + U16(signature, 4) != directory.End) return null;
        }
        if (mimeExtension is not null && (mimeExtension == "epub" ? hasEpubContainer : hasOdfManifest))
            return mimeExtension;
        return contentTypes is { } manifest ? OfficeExtension(input, manifest) ?? "zip" : "zip";
    }

    private static string? StoredMimeExtension(ReadOnlySpan<byte> mediaType)
    {
        if (mediaType.SequenceEqual("application/epub+zip"u8)) return "epub";
        const string prefix = "application/vnd.oasis.opendocument.";
        if (!mediaType.StartsWith("application/vnd.oasis.opendocument."u8)) return null;
        return Encoding.ASCII.GetString(mediaType[prefix.Length..]) switch
        {
            "text" => "odt",
            "text-template" => "ott",
            "text-master" => "odm",
            "spreadsheet" => "ods",
            "spreadsheet-template" => "ots",
            "presentation" => "odp",
            "presentation-template" => "otp",
            "graphics" => "odg",
            "graphics-template" => "otg",
            "formula" => "odf",
            "base" or "database" => "odb",
            _ => null
        };
    }

    private static string? OfficeExtension(SignatureInput input, Member manifest)
    {
        if (manifest.Compressed is <= 0 or > ManifestLimit || manifest.Uncompressed is <= 0 or > ManifestLimit ||
            manifest.Method is not (0 or 8) || manifest.Method == 0 && manifest.Compressed != manifest.Uncompressed)
            return null;
        var bytes = input.Read(manifest.Offset, (int)manifest.Compressed).ToArray();
        using var stored = new MemoryStream(bytes, writable: false);
        using var inflated = manifest.Method == 8 ? new DeflateStream(stored, CompressionMode.Decompress, leaveOpen: true) : null;
        try
        {
            using var xml = XmlReader.Create(inflated as Stream ?? stored, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = ManifestLimit
            });
            if (xml.MoveToContent() != XmlNodeType.Element || xml.LocalName != "Types" ||
                xml.NamespaceURI != ContentTypesNamespace) return null;
            string? extension = null;
            while (xml.Read())
            {
                if (xml.NodeType != XmlNodeType.Element || xml.Depth != 1 || xml.LocalName != "Override" ||
                    xml.NamespaceURI != ContentTypesNamespace) continue;
                var match = OfficeMediaType(xml.GetAttribute("ContentType"));
                if (match is null) continue;
                if (extension is not null && extension != match) return null;
                extension = match;
            }
            return extension;
        }
        catch (Exception error) when (error is XmlException or InvalidDataException)
        {
            return null;
        }
    }

    private static string? OfficeMediaType(string? type) => type?.ToLowerInvariant() switch
    {
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml" => "docx",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.template.main+xml" => "dotx",
        "application/vnd.ms-word.document.macroenabled.main+xml" => "docm",
        "application/vnd.ms-word.template.macroenabledtemplate.main+xml" => "dotm",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml" => "xlsx",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.template.main+xml" => "xltx",
        "application/vnd.ms-excel.sheet.macroenabled.main+xml" => "xlsm",
        "application/vnd.ms-excel.template.macroenabled.main+xml" => "xltm",
        "application/vnd.ms-excel.sheet.binary.macroenabled.main" => "xlsb",
        "application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml" => "pptx",
        "application/vnd.openxmlformats-officedocument.presentationml.template.main+xml" => "potx",
        "application/vnd.openxmlformats-officedocument.presentationml.slideshow.main+xml" => "ppsx",
        "application/vnd.ms-powerpoint.presentation.macroenabled.main+xml" => "pptm",
        "application/vnd.ms-powerpoint.template.macroenabled.main+xml" => "potm",
        "application/vnd.ms-powerpoint.slideshow.macroenabled.main+xml" => "ppsm",
        _ => null
    };

    private static ReadOnlySpan<byte> Zip64Extra(ReadOnlySpan<byte> extra)
    {
        while (extra.Length >= 4)
        {
            var length = U16(extra, 2);
            if (length > extra.Length - 4) break;
            if (U16(extra, 0) == 1) return extra.Slice(4, length);
            extra = extra[(4 + length)..];
        }
        return [];
    }

    private static bool ReadZip64Value(ref ReadOnlySpan<byte> extra, ref long value)
    {
        if (value != uint.MaxValue) return true;
        if (extra.Length < 8) return false;
        value = I64(extra, 0);
        extra = extra[8..];
        return value >= 0;
    }

    private readonly record struct DirectoryInfo(long Start, long End, long Entries, long ArchiveLength);
    private readonly record struct Member(long Offset, long Compressed, long Uncompressed, ushort Method);
}
