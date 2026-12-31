using System.Buffers.Binary;
using System.Reflection.PortableExecutable;

namespace SptIl2CppDoctor.Core.Metadata;

public sealed class PdataIndex
{
    private const int RuntimeFunctionEntrySize = 12;
    private const int UnwindHeaderSize = 4;
    private const byte UnwFlagChainInfo = 0x4;
    private const int MaxChainDepth = 32;

    public static PdataIndex Empty { get; } = new([], chainedEntryCount: 0, isAvailable: false);

    private readonly (uint Begin, uint End, uint PrimaryBegin)[] _ranges;

    private PdataIndex((uint Begin, uint End, uint PrimaryBegin)[] ranges, int chainedEntryCount, bool isAvailable)
    {
        _ranges = ranges;
        ChainedEntryCount = chainedEntryCount;
        IsAvailable = isAvailable;
    }

    public bool IsAvailable { get; }
    public int EntryCount => _ranges.Length;
    public int ChainedEntryCount { get; }

    public static PdataIndex Load(string gameAssemblyPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameAssemblyPath);
        using var fs = new FileStream(gameAssemblyPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return FromPeStream(fs);
    }

    public static PdataIndex FromPeStream(Stream peStream)
    {
        ArgumentNullException.ThrowIfNull(peStream);
        using var pe = new PEReader(peStream, PEStreamOptions.LeaveOpen);
        var peHeader = pe.PEHeaders.PEHeader;
        if (peHeader is null)
        {
            return Empty;
        }

        var dir = peHeader.ExceptionTableDirectory;
        if (dir.RelativeVirtualAddress <= 0 || dir.Size < RuntimeFunctionEntrySize)
        {
            return Empty;
        }

        var sectionData = pe.GetSectionData(dir.RelativeVirtualAddress);
        if (sectionData.Length < RuntimeFunctionEntrySize)
        {
            return Empty;
        }

        var safeSize = Math.Min(dir.Size, sectionData.Length);
        var entryCount = safeSize / RuntimeFunctionEntrySize;
        if (entryCount <= 0)
        {
            return Empty;
        }

        var sectionHeaders = pe.PEHeaders.SectionHeaders;
        var sectionBlocks = new List<PeSectionBlock>(sectionHeaders.Length);
        foreach (var header in sectionHeaders)
        {
            if (header.VirtualAddress <= 0 || header.SizeOfRawData <= 0)
            {
                continue;
            }

            var block = pe.GetSectionData(header.VirtualAddress);
            if (block.Length > 0)
            {
                sectionBlocks.Add(new PeSectionBlock((uint)header.VirtualAddress, block));
            }
        }

        var sectionsSpan = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(sectionBlocks);
        var bytes = sectionData.GetContent(0, entryCount * RuntimeFunctionEntrySize).AsSpan();
        var list = new List<(uint Begin, uint End, uint PrimaryBegin)>(entryCount);
        var isSorted = true;
        var prevBegin = 0u;
        var chainedCount = 0;

        for (var i = 0; i < entryCount; i++)
        {
            var slice = bytes.Slice(i * RuntimeFunctionEntrySize, RuntimeFunctionEntrySize);
            var begin = BinaryPrimitives.ReadUInt32LittleEndian(slice[..4]);
            var end = BinaryPrimitives.ReadUInt32LittleEndian(slice.Slice(4, 4));
            if (begin == 0 || end <= begin)
            {
                continue;
            }

            var unwindRva = BinaryPrimitives.ReadUInt32LittleEndian(slice.Slice(8, 4));
            var primaryBegin = ResolvePrimaryBegin(sectionsSpan, begin, unwindRva);
            if (primaryBegin != begin)
            {
                chainedCount++;
            }

            if (begin < prevBegin)
            {
                isSorted = false;
            }
            prevBegin = begin;
            list.Add((begin, end, primaryBegin));
        }

        var arr = list.ToArray();
        if (!isSorted)
        {
            Array.Sort(arr, static (a, b) => a.Begin.CompareTo(b.Begin));
        }

        return new PdataIndex(arr, chainedCount, isAvailable: true);
    }

    public bool Contains(long rva) => TryGetFunctionRange(rva, out _, out _, out _);

    public bool TryGetFunctionRange(long rva, out uint begin, out uint end) =>
        TryGetFunctionRange(rva, out begin, out end, out _);

    public bool TryGetFunctionRange(long rva, out uint begin, out uint end, out uint primaryBegin)
    {
        begin = 0;
        end = 0;
        primaryBegin = 0;
        if (!IsAvailable || rva <= 0 || rva > uint.MaxValue || _ranges.Length == 0)
        {
            return false;
        }

        var target = (uint)rva;
        var low = 0;
        var high = _ranges.Length - 1;
        var candidate = -1;

        while (low <= high)
        {
            var mid = low + ((high - low) >> 1);
            if (_ranges[mid].Begin <= target)
            {
                candidate = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        if (candidate >= 0 && target < _ranges[candidate].End)
        {
            begin = _ranges[candidate].Begin;
            end = _ranges[candidate].End;
            primaryBegin = _ranges[candidate].PrimaryBegin;
            return true;
        }

        return false;
    }

    public bool TryGetPrecedingFunctionRange(long rva, out uint begin, out uint end)
    {
        begin = 0;
        end = 0;
        if (!IsAvailable || rva <= 0 || rva > uint.MaxValue || _ranges.Length == 0)
        {
            return false;
        }

        var target = (uint)rva;
        var low = 0;
        var high = _ranges.Length - 1;
        var candidate = -1;

        while (low <= high)
        {
            var mid = low + ((high - low) >> 1);
            if (_ranges[mid].Begin <= target)
            {
                candidate = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        if (candidate >= 0)
        {
            begin = _ranges[candidate].Begin;
            end = _ranges[candidate].End;
            return true;
        }

        return false;
    }

    private static uint ResolvePrimaryBegin(
        ReadOnlySpan<PeSectionBlock> sections,
        uint originalBegin,
        uint initialUnwindRva)
    {
        var currentBegin = originalBegin;
        var currentUnwind = initialUnwindRva & ~1u;
        Span<uint> visited = stackalloc uint[MaxChainDepth + 1];

        for (var depth = 0; depth <= MaxChainDepth; depth++)
        {
            if (currentUnwind == 0)
            {
                return originalBegin;
            }

            for (var v = 0; v < depth; v++)
            {
                if (visited[v] == currentUnwind)
                {
                    return originalBegin;
                }
            }

            visited[depth] = currentUnwind;

            if (!TryReadUnwindHeader(sections, currentUnwind, out var block, out var offset, out var flags, out var countOfCodes))
            {
                return originalBegin;
            }

            if ((flags & UnwFlagChainInfo) == 0)
            {
                return currentBegin;
            }

            if (depth == MaxChainDepth)
            {
                return originalBegin;
            }

            var alignedCodeCount = (countOfCodes + 1) & ~1;
            var chainOffset = UnwindHeaderSize + (alignedCodeCount * 2);
            if (block.Length - offset < chainOffset + RuntimeFunctionEntrySize)
            {
                return originalBegin;
            }

            var chainReader = block.GetReader(offset + chainOffset, RuntimeFunctionEntrySize);
            var parentBegin = chainReader.ReadUInt32();
            var parentEnd = chainReader.ReadUInt32();
            var parentUnwind = chainReader.ReadUInt32();
            if (parentBegin == 0 || parentEnd <= parentBegin)
            {
                return originalBegin;
            }

            currentBegin = parentBegin;
            currentUnwind = parentUnwind & ~1u;
        }

        return originalBegin;
    }

    private static bool TryReadUnwindHeader(
        ReadOnlySpan<PeSectionBlock> sections,
        uint unwindRva,
        out PEMemoryBlock block,
        out int offset,
        out int flags,
        out byte countOfCodes)
    {
        for (var i = 0; i < sections.Length; i++)
        {
            var sec = sections[i];
            if (unwindRva < sec.VirtualAddress)
            {
                continue;
            }

            var rel = unwindRva - sec.VirtualAddress;
            if (rel >= (uint)sec.Block.Length)
            {
                continue;
            }

            var localOffset = (int)rel;
            if (sec.Block.Length - localOffset < UnwindHeaderSize)
            {
                break;
            }

            var reader = sec.Block.GetReader(localOffset, UnwindHeaderSize);
            var versionAndFlags = reader.ReadByte();
            _ = reader.ReadByte(); // SizeOfProlog
            countOfCodes = reader.ReadByte();
            flags = versionAndFlags >> 3;
            block = sec.Block;
            offset = localOffset;
            return true;
        }

        block = default;
        offset = 0;
        flags = 0;
        countOfCodes = 0;
        return false;
    }

    private readonly struct PeSectionBlock(uint virtualAddress, PEMemoryBlock block)
    {
        public uint VirtualAddress { get; } = virtualAddress;
        public PEMemoryBlock Block { get; } = block;
    }
}
