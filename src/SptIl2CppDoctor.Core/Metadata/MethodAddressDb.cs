using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;

namespace SptIl2CppDoctor.Core.Metadata;

public readonly record struct MethodAddressEntry(
    string ShortAssemblyName,
    int MetadataToken,
    long Rva);

public sealed class MethodAddressDb
{
    public const int ExpectedMagic = 0x4D544D55; // "UMTM"
    public const int ExpectedVersion = 1;
    private const int HeaderSize = 20;

    private readonly string[] _shortAssemblyNames;
    private readonly Dictionary<string, List<int>> _assemblyIndicesByName;
    private readonly long[] _rvas;
    private readonly int[] _tokens;
    private readonly int[] _assemblyIds;
    private readonly ConcurrentDictionary<string, Dictionary<int, long>> _tokenToRvaByAssembly =
        new(StringComparer.OrdinalIgnoreCase);

    private MethodAddressDb(
        string[] shortAssemblyNames,
        long[] rvas,
        int[] tokens,
        int[] assemblyIds,
        int uniqueRvaCount,
        int sharedRvaCount)
    {
        _shortAssemblyNames = shortAssemblyNames;
        _rvas = rvas;
        _tokens = tokens;
        _assemblyIds = assemblyIds;
        UniqueRvaCount = uniqueRvaCount;
        SharedRvaCount = sharedRvaCount;

        _assemblyIndicesByName = new Dictionary<string, List<int>>(shortAssemblyNames.Length, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < shortAssemblyNames.Length; i++)
        {
            var shortName = shortAssemblyNames[i];
            if (!_assemblyIndicesByName.TryGetValue(shortName, out var list))
            {
                list = [];
                _assemblyIndicesByName[shortName] = list;
            }
            list.Add(i);
        }
    }

    public int AssemblyCount => _shortAssemblyNames.Length;
    public int MethodCount => _rvas.Length;
    public int UniqueRvaCount { get; }
    public int SharedRvaCount { get; }

    public static MethodAddressDb Load(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var bytes = File.ReadAllBytes(filePath);
        return Parse(bytes);
    }

    public static MethodAddressDb Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize)
        {
            throw new InvalidDataException($"MethodAddressToToken.db is truncated ({data.Length} bytes < {HeaderSize}).");
        }

        var magic = BinaryPrimitives.ReadInt32LittleEndian(data[..4]);
        if (magic != ExpectedMagic)
        {
            throw new InvalidDataException($"Invalid MethodAddressToToken.db magic 0x{magic:X8}; expected 0x{ExpectedMagic:X8}.");
        }

        var version = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(4, 4));
        if (version != ExpectedVersion)
        {
            throw new InvalidDataException($"Unsupported MethodAddressToToken.db version {version}; expected {ExpectedVersion}.");
        }

        var numAssemblies = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(8, 4));
        var numMethods = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(12, 4));
        var dataOffset = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(16, 4));

        if (numAssemblies < 0 || numMethods < 0 || dataOffset < HeaderSize)
        {
            throw new InvalidDataException("MethodAddressToToken.db header contains negative counts or invalid DataOffset.");
        }

        var requiredEnd = (long)dataOffset + ((long)numMethods * 16L);
        if (requiredEnd > data.Length)
        {
            throw new InvalidDataException(
                $"MethodAddressToToken.db payload truncated: needs {requiredEnd} bytes, got {data.Length}.");
        }

        var shortNames = new string[numAssemblies];
        var cursor = HeaderSize;
        for (var i = 0; i < numAssemblies; i++)
        {
            var rawName = ReadSevenBitPrefixedUtf8String(data, ref cursor, dataOffset);
            shortNames[i] = NormalizeShortAssemblyName(rawName);
        }

        var rvas = new long[numMethods];
        var tokens = new int[numMethods];
        var assemblyIds = new int[numMethods];

        var rvaSpan = data.Slice(dataOffset, numMethods * 8);
        var valSpan = data.Slice(dataOffset + (numMethods * 8), numMethods * 8);
        var isSorted = true;
        var prevRva = long.MinValue;

        for (var i = 0; i < numMethods; i++)
        {
            var rva = BinaryPrimitives.ReadInt64LittleEndian(rvaSpan.Slice(i * 8, 8));
            var token = BinaryPrimitives.ReadInt32LittleEndian(valSpan.Slice(i * 8, 4));
            var asmId = BinaryPrimitives.ReadInt32LittleEndian(valSpan.Slice((i * 8) + 4, 4));
            if ((uint)asmId >= (uint)numAssemblies)
            {
                throw new InvalidDataException($"MethodAddressToToken.db entry {i} references out-of-range assembly index {asmId}.");
            }

            if (rva < prevRva)
            {
                isSorted = false;
            }
            prevRva = rva;

            rvas[i] = rva;
            tokens[i] = token;
            assemblyIds[i] = asmId;
        }

        if (!isSorted)
        {
            var order = Enumerable.Range(0, numMethods).ToArray();
            Array.Sort(order, (a, b) => rvas[a].CompareTo(rvas[b]));
            var sortedRvas = new long[numMethods];
            var sortedTokens = new int[numMethods];
            var sortedAsmIds = new int[numMethods];
            for (var i = 0; i < numMethods; i++)
            {
                var idx = order[i];
                sortedRvas[i] = rvas[idx];
                sortedTokens[i] = tokens[idx];
                sortedAsmIds[i] = assemblyIds[idx];
            }
            rvas = sortedRvas;
            tokens = sortedTokens;
            assemblyIds = sortedAsmIds;
        }

        var uniqueRvas = 0;
        var sharedRvas = 0;
        var idxCursor = 0;
        while (idxCursor < numMethods)
        {
            var runStart = idxCursor;
            var current = rvas[idxCursor];
            idxCursor++;
            while (idxCursor < numMethods && rvas[idxCursor] == current)
            {
                idxCursor++;
            }

            uniqueRvas++;
            if (idxCursor - runStart > 1)
            {
                sharedRvas++;
            }
        }

        return new MethodAddressDb(shortNames, rvas, tokens, assemblyIds, uniqueRvas, sharedRvas);
    }

    public static string NormalizeShortAssemblyName(string assemblyName)
    {
        ArgumentNullException.ThrowIfNull(assemblyName);
        var commaIndex = assemblyName.IndexOf(',', StringComparison.Ordinal);
        var slice = commaIndex >= 0 ? assemblyName.AsSpan(0, commaIndex) : assemblyName.AsSpan();
        slice = slice.Trim();
        if (slice.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            slice = slice[..^4];
        }
        return slice.ToString();
    }

    public bool TryGetRva(string shortAssemblyName, int metadataToken, out long rva)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(shortAssemblyName);
        var normalized = NormalizeShortAssemblyName(shortAssemblyName);
        if (!_assemblyIndicesByName.ContainsKey(normalized))
        {
            rva = 0;
            return false;
        }

        var tokenMap = _tokenToRvaByAssembly.GetOrAdd(normalized, BuildTokenMapForAssembly);
        return tokenMap.TryGetValue(metadataToken, out rva);
    }

    public int GetSharedCount(long rva)
    {
        if (rva <= 0 || _rvas.Length == 0)
        {
            return 0;
        }

        var (start, end) = FindEqualRange(rva);
        return end - start;
    }

    public IReadOnlyList<MethodAddressEntry> GetSharers(long rva, int maxResults = 5)
    {
        if (rva <= 0 || maxResults <= 0 || _rvas.Length == 0)
        {
            return [];
        }

        var (start, end) = FindEqualRange(rva);
        var count = Math.Min(maxResults, end - start);
        if (count <= 0)
        {
            return [];
        }

        var results = new List<MethodAddressEntry>(count);
        for (var i = 0; i < count; i++)
        {
            var idx = start + i;
            results.Add(new MethodAddressEntry(
                _shortAssemblyNames[_assemblyIds[idx]],
                _tokens[idx],
                _rvas[idx]));
        }

        return results;
    }

    public bool TryFindFloorRva(long rva, out long floorRva)
    {
        floorRva = 0;
        if (rva <= 0 || _rvas.Length == 0)
        {
            return false;
        }

        var low = 0;
        var high = _rvas.Length - 1;
        var candidate = -1;

        while (low <= high)
        {
            var mid = low + ((high - low) >> 1);
            if (_rvas[mid] <= rva)
            {
                candidate = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        if (candidate < 0 || _rvas[candidate] <= 0)
        {
            return false;
        }

        floorRva = _rvas[candidate];
        return true;
    }

    private Dictionary<int, long> BuildTokenMapForAssembly(string normalizedShortName)
    {
        var matchingIds = _assemblyIndicesByName[normalizedShortName];
        var singleId = matchingIds.Count == 1 ? matchingIds[0] : -1;
        var idSet = singleId >= 0 ? null : new HashSet<int>(matchingIds);
        var map = new Dictionary<int, long>();

        for (var i = 0; i < _assemblyIds.Length; i++)
        {
            var asmId = _assemblyIds[i];
            if (singleId >= 0 ? asmId == singleId : idSet!.Contains(asmId))
            {
                map.TryAdd(_tokens[i], _rvas[i]);
            }
        }

        return map;
    }

    private (int Start, int End) FindEqualRange(long rva)
    {
        var low = 0;
        var high = _rvas.Length;
        while (low < high)
        {
            var mid = low + ((high - low) >> 1);
            if (_rvas[mid] < rva)
            {
                low = mid + 1;
            }
            else
            {
                high = mid;
            }
        }

        if (low >= _rvas.Length || _rvas[low] != rva)
        {
            return (0, 0);
        }

        var start = low;
        var hi2 = _rvas.Length;
        while (low < hi2)
        {
            var mid = low + ((hi2 - low) >> 1);
            if (_rvas[mid] <= rva)
            {
                low = mid + 1;
            }
            else
            {
                hi2 = mid;
            }
        }

        return (start, low);
    }

    private static string ReadSevenBitPrefixedUtf8String(ReadOnlySpan<byte> data, ref int cursor, int limit)
    {
        var byteLength = 0;
        var shift = 0;
        while (true)
        {
            if (shift >= 35 || cursor >= limit)
            {
                throw new InvalidDataException("Corrupt 7-bit encoded string length in MethodAddressToToken.db.");
            }

            var b = data[cursor++];
            byteLength |= (b & 0x7F) << shift;
            if ((b & 0x80) == 0)
            {
                break;
            }
            shift += 7;
        }

        if (byteLength < 0 || cursor + byteLength > limit)
        {
            throw new InvalidDataException("Assembly display name extends past DataOffset in MethodAddressToToken.db.");
        }

        var str = Encoding.UTF8.GetString(data.Slice(cursor, byteLength));
        cursor += byteLength;
        return str;
    }
}
