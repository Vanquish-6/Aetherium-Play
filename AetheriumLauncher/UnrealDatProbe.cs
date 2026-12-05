using System.Buffers.Binary;
using System.Security.Cryptography;

namespace AcLegacyLauncher;

internal readonly record struct UnrealDatInspection(long? Bytes, uint? Iteration, bool? HasIntroArt, string? Problem)
{
    internal bool IsReadable => Problem is null;

    internal string Describe()
    {
        var parts = new List<string> { Problem ?? "readable" };
        if (Bytes is { } length) parts.Add($"{length} bytes");
        if (Iteration is { } revision) parts.Add($"revision {revision}");
        if (HasIntroArt is { } present)
            parts.Add($"IntroUI record 0x{UnrealDatProbe.IntroArtId:X8} {(present ? "present" : "missing")}");
        return string.Join(", ", parts);
    }
}

internal static class UnrealDatProbe
{
    internal const uint IntroArtId = 0x06001924;
    private const int HeaderOffset = 0x12c;
    private const int HeaderSize = 32;
    private const uint HeaderMagic = 0x5442;
    private const uint InvalidPointer = 0xcdcdcdcdu;
    private const uint MaxBlockSize = 1024 * 1024;
    private const int BranchCount = 62;
    private const int EntrySize = 12;
    private const int EntriesOffset = (BranchCount + 1) * sizeof(uint);
    private const int NodeSize = EntriesOffset + (BranchCount - 1) * EntrySize;
    private const int MaxTreeDepth = 128;
    private const uint PatchMagic = 0x4c434341;
    private const int PatchHeaderSize = 16;
    private const int BaselineDigestSize = 20;

    internal static UnrealDatInspection Inspect(string path, bool findIntroArt = false)
    {
        long? length = null;
        uint? iteration = null;
        try
        {
            using var stream = OpenForInspection(path);
            length = stream.Length;
            var header = ReadHeader(stream);
            iteration = header.Iteration;
            bool? contains = findIntroArt ? ContainsIntroArt(stream, header) : null;
            return new(length, iteration, contains, null);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(length, iteration, null, "missing");
        }
        catch (InvalidDataException error)
        {
            return new(length, iteration, null, error.Message);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new(length, iteration, null, $"read failed ({error.GetType().Name}, 0x{error.HResult:X8})");
        }
    }

    internal static DatHeader ReadHeader(FileStream stream)
    {
        if (stream.Length < HeaderOffset + HeaderSize)
            throw new InvalidDataException("file is too short for the DAT header");
        Span<byte> header = stackalloc byte[HeaderSize];
        stream.Position = HeaderOffset;
        stream.ReadExactly(header);
        var magic = ReadWord(header);
        var blockSize = ReadWord(header[4..]);
        var logicalSize = ReadWord(header[8..]);
        var iteration = ReadWord(header[12..]);
        var root = ReadWord(header[28..]);
        if (magic != HeaderMagic)
            throw new InvalidDataException($"unexpected DAT magic 0x{magic:X8}");
        if (blockSize is <= sizeof(uint) or > MaxBlockSize || (blockSize & (blockSize - 1)) != 0)
            throw new InvalidDataException($"invalid DAT block size {blockSize}");
        if (logicalSize < HeaderOffset + HeaderSize || logicalSize > stream.Length)
            throw new InvalidDataException($"DAT header declares {logicalSize} bytes but file has {stream.Length}");
        if (!IsBlockPointer(root, logicalSize))
            throw new InvalidDataException($"invalid DAT directory root 0x{root:X8}");
        return new(blockSize, logicalSize, iteration, root);
    }

    private static bool ContainsIntroArt(FileStream stream, DatHeader header)
    {
        var visitedNodes = new HashSet<uint>();
        var node = header.Root;
        Span<byte> bytes = stackalloc byte[NodeSize];
        for (var depth = 0; depth < MaxTreeDepth; depth++)
        {
            if (!visitedNodes.Add(node)) throw new InvalidDataException("DAT directory has a node cycle");
            ReadNode(stream, header, node, bytes);
            var count = ReadWord(bytes[(BranchCount * sizeof(uint))..]);
            if (count >= BranchCount) throw new InvalidDataException($"invalid DAT directory entry count {count}");
            var child = 0;
            uint previous = 0;
            bool found = false;
            for (var index = 0; index < count; index++)
            {
                var entry = bytes[(EntriesOffset + index * EntrySize)..];
                var id = ReadWord(entry);
                if (index != 0 && id <= previous) throw new InvalidDataException("DAT directory has unsorted record IDs");
                previous = id;
                if (id < IntroArtId) child++;
                if (id != IntroArtId) continue;
                var offset = ReadWord(entry[4..]);
                var size = ReadWord(entry[8..]);
                if (size == 0 || size > header.LogicalSize || !IsBlockPointer(offset, header.LogicalSize))
                    throw new InvalidDataException($"invalid directory entry for IntroUI record 0x{IntroArtId:X8}");
                found = true;
            }
            if (found) return true;
            if (ReadWord(bytes) is 0 or InvalidPointer) return false;
            node = ReadWord(bytes[(child * sizeof(uint))..]);
        }
        throw new InvalidDataException("DAT directory exceeded the lookup depth");
    }

    private static void ReadNode(FileStream stream, DatHeader header, uint offset, Span<byte> node)
    {
        Span<byte> nextPointer = stackalloc byte[sizeof(uint)];
        var visitedBlocks = new HashSet<uint>();
        while (!node.IsEmpty)
        {
            var count = Math.Min(node.Length, (int)header.BlockSize - sizeof(uint));
            if (!IsBlockPointer(offset, header.LogicalSize) || offset + (long)count + sizeof(uint) > header.LogicalSize)
                throw new InvalidDataException($"DAT directory block 0x{offset:X8} is outside the archive");
            if (!visitedBlocks.Add(offset)) throw new InvalidDataException("DAT directory has a block chain cycle");
            stream.Position = offset;
            stream.ReadExactly(nextPointer);
            stream.ReadExactly(node[..count]);
            offset = ReadWord(nextPointer);
            node = node[count..];
        }
    }

    internal static UnrealDatInspection InspectPatch(string datPath, bool findIntroArt = false, bool verifyBaseline = false)
    {
        long? length = null;
        uint? iteration = null;
        try
        {
            using var stream = OpenForInspection(Path.ChangeExtension(datPath, ".clidat"));
            length = stream.Length;
            Span<byte> header = stackalloc byte[PatchHeaderSize];
            stream.ReadExactly(header);
            var version = ReadWord(header[4..]);
            iteration = ReadWord(header[8..]);
            var count = ReadWord(header[12..]);
            if (ReadWord(header) != PatchMagic || version is not (1 or 2))
                throw new InvalidDataException("unrecognized client patch header");

            Span<byte> baseline = stackalloc byte[BaselineDigestSize];
            if (version == 2) stream.ReadExactly(baseline);
            if (count > (stream.Length - stream.Position) / (2 * sizeof(uint)))
                throw new InvalidDataException("client patch has an invalid record count");
            bool? contains = null;
            if (verifyBaseline || findIntroArt)
            {
                var hasIntroArt = ValidatePatchRecords(stream, count);
                if (findIntroArt) contains = hasIntroArt;
            }
            if (version == 2 && (verifyBaseline || contains == true))
            {
                if (!File.Exists(datPath)) return new(length, iteration, null, "client patch has no base DAT to check");
                using var source = OpenForInspection(datPath);
                if (!baseline.SequenceEqual(SHA1.HashData(source)))
                    return new(length, iteration, findIntroArt ? false : null, "client patch belongs to a different base DAT");
            }
            return new(length, iteration, contains, null);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(length, iteration, null, "missing");
        }
        catch (InvalidDataException error)
        {
            return new(length, iteration, null, error.Message);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new(length, iteration, null, $"read failed ({error.GetType().Name}, 0x{error.HResult:X8})");
        }
    }

    private static bool ValidatePatchRecords(FileStream stream, uint count)
    {
        Span<byte> entry = stackalloc byte[2 * sizeof(uint)];
        var seen = new HashSet<uint>();
        bool contains = false;
        for (uint index = 0; index < count; index++)
        {
            stream.ReadExactly(entry);
            var recordId = ReadWord(entry);
            var size = ReadWord(entry[4..]);
            if (recordId == 0 || !seen.Add(recordId))
                throw new InvalidDataException($"client patch has an invalid or duplicate record ID 0x{recordId:X8}");
            if (size > stream.Length - stream.Position)
                throw new InvalidDataException($"client patch record 0x{recordId:X8} extends past the end of the file");
            if (recordId == IntroArtId && size != 0) contains = true;
            stream.Position += size;
        }
        if (stream.Position != stream.Length)
            throw new InvalidDataException("client patch has unexpected trailing bytes");
        return contains;
    }

    private static FileStream OpenForInspection(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static bool IsBlockPointer(uint offset, uint length) =>
        offset is not (0 or InvalidPointer) && offset + (long)sizeof(uint) <= length;

    private static uint ReadWord(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32LittleEndian(bytes);

    internal readonly record struct DatHeader(uint BlockSize, uint LogicalSize, uint Iteration, uint Root);
}
