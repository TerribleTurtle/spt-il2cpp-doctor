using System.Buffers.Binary;
using System.Reflection.PortableExecutable;

namespace SptIl2CppDoctor.Core.Metadata;

public sealed class PdataIndex
{
    private const int RuntimeFunctionEntrySize = 12;

    public static PdataIndex Empty { get; } = new([], isAvailable: false);

    private readonly (uint Begin, uint End)[] _ranges;

    private PdataIndex((uint Begin, uint End)[] ranges, bool isAvailable)
    {
        _ranges = ranges;
        IsAvailable = isAvailable;
    }

    public bool IsAvailable { get; }
    public int EntryCount => _ranges.Length;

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

        var bytes = sectionData.GetContent(0, entryCount * RuntimeFunctionEntrySize).AsSpan();
        var list = new List<(uint Begin, uint End)>(entryCount);
        var isSorted = true;
        var prevBegin = 0u;

        for (var i = 0; i < entryCount; i++)
        {
            var slice = bytes.Slice(i * RuntimeFunctionEntrySize, RuntimeFunctionEntrySize);
            var begin = BinaryPrimitives.ReadUInt32LittleEndian(slice[..4]);
            var end = BinaryPrimitives.ReadUInt32LittleEndian(slice.Slice(4, 4));
            if (begin == 0 || end <= begin)
            {
                continue;
            }

            if (begin < prevBegin)
            {
                isSorted = false;
            }
            prevBegin = begin;
            list.Add((begin, end));
        }

        var arr = list.ToArray();
        if (!isSorted)
        {
            Array.Sort(arr, static (a, b) => a.Begin.CompareTo(b.Begin));
        }

        return new PdataIndex(arr, isAvailable: true);
    }

    public bool Contains(long rva) => TryGetFunctionRange(rva, out _, out _);

    public bool TryGetFunctionRange(long rva, out uint begin, out uint end)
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

        if (candidate >= 0 && target < _ranges[candidate].End)
        {
            begin = _ranges[candidate].Begin;
            end = _ranges[candidate].End;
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
}
