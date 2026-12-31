using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Models;

namespace SptIl2CppDoctor.Core.Analysis;

public static class InteropFinder
{
    public const int DefaultLimit = 25;

    public static bool TryParseRva(string raw, out ulong rva)
    {
        rva = 0;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var span = raw.AsSpan().Trim();

        if (span.StartsWith("GameAssembly.dll+", StringComparison.OrdinalIgnoreCase))
        {
            span = span["GameAssembly.dll+".Length..].Trim();
        }
        else if (span.StartsWith("GameAssembly+", StringComparison.OrdinalIgnoreCase))
        {
            span = span["GameAssembly+".Length..].Trim();
        }

        if (span.StartsWith("sub_", StringComparison.OrdinalIgnoreCase))
        {
            span = span[4..];
        }
        else if (span.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            span = span[2..];
        }

        if (span.IsEmpty)
        {
            return false;
        }

        foreach (var ch in span)
        {
            if (!char.IsAsciiHexDigit(ch))
            {
                return false;
            }
        }

        return ulong.TryParse(span, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rva);
    }

    public static FindReport FindTypes(
        string query,
        string spt5Dir,
        int limit = DefaultLimit,
        IEnumerable<string>? additionalDirectories = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        ArgumentException.ThrowIfNullOrWhiteSpace(spt5Dir);
        if (limit < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), limit, "Limit must be >= 0.");
        }

        using var universe = InteropUniverse.Open(spt5Dir, additionalDirectories, loadNativeMaps: false);
        return FindTypes(query, universe, limit);
    }

    public static FindReport FindTypes(
        string query,
        InteropUniverse universe,
        int limit = DefaultLimit)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        ArgumentNullException.ThrowIfNull(universe);
        if (limit < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), limit, "Limit must be >= 0.");
        }

        var trimmed = query.Trim();
        if (!universe.Capabilities.InteropAssembliesLoaded)
        {
            return new FindReport(
                Mode: FindMode.TypeSearch,
                Query: query,
                Found: false,
                Capabilities: universe.Capabilities,
                TotalMatches: 0,
                ReturnedMatches: 0,
                OmittedByLimit: 0,
                Types: [],
                Notes: "No SPT 5.0 interop assemblies were loaded; point --spt-dir at a valid SPT root or BepInEx/interop directory.",
                UpstreamBaseline: universe.UpstreamBaseline);
        }

        var scored = new List<(int Rank, int AsmPriority, FoundTypeMatch Match)>();
        foreach (var (shortName, filePath) in universe.EnumerateInteropAssemblyFiles())
        {
            ScanAssemblyTypesWithObfuscatedNames(filePath, shortName, trimmed, scored);
        }

        var ordered = scored
            .OrderBy(static x => x.Rank)
            .ThenBy(static x => x.AsmPriority)
            .ThenBy(static x => x.Match.FullName.Length)
            .ThenBy(static x => x.Match.FullName, StringComparer.Ordinal)
            .ThenBy(static x => x.Match.AssemblyName, StringComparer.OrdinalIgnoreCase)
            .Select(static x => x.Match)
            .ToArray();

        var total = ordered.Length;
        var returned = limit == 0
            ? []
            : ordered.Length > limit
                ? ordered.Take(limit).ToArray()
                : ordered;
        var omitted = total - returned.Length;

        var notes = total == 0
            ? $"No types or [ObfuscatedName] attributes matched '{trimmed}' across loaded SPT 5.0 interop assemblies."
            : string.Empty;

        return new FindReport(
            Mode: FindMode.TypeSearch,
            Query: query,
            Found: total > 0,
            Capabilities: universe.Capabilities,
            TotalMatches: total,
            ReturnedMatches: returned.Length,
            OmittedByLimit: omitted,
            Types: returned,
            Notes: notes,
            UpstreamBaseline: universe.UpstreamBaseline);
    }

    public static FindReport FindByRva(
        string rawRva,
        string spt5Dir,
        int limit = DefaultLimit,
        IEnumerable<string>? additionalDirectories = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rawRva);
        ArgumentException.ThrowIfNullOrWhiteSpace(spt5Dir);
        if (limit < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), limit, "Limit must be >= 0.");
        }

        using var universe = InteropUniverse.Open(spt5Dir, additionalDirectories, loadNativeMaps: true);
        return FindByRva(rawRva, universe, limit);
    }

    public static FindReport FindByRva(
        string rawRva,
        InteropUniverse universe,
        int limit = DefaultLimit)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rawRva);
        ArgumentNullException.ThrowIfNull(universe);
        if (limit < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), limit, "Limit must be >= 0.");
        }

        if (!TryParseRva(rawRva, out var parsedUlong))
        {
            throw new ArgumentException(
                $"Invalid RVA '{rawRva}'. Expected hex offset such as '0x1A2B30', '1A2B30', 'sub_1A2B30', or 'GameAssembly.dll+0x1A2B30'.",
                nameof(rawRva));
        }

        var queriedHex = string.Create(CultureInfo.InvariantCulture, $"0x{parsedUlong:X}");

        if (parsedUlong > uint.MaxValue)
        {
            return new FindReport(
                Mode: FindMode.RvaLookup,
                Query: rawRva,
                Found: false,
                Capabilities: universe.Capabilities,
                TotalMatches: 0,
                ReturnedMatches: 0,
                OmittedByLimit: 0,
                RvaLookup: new FindRvaLookupResult(
                    QueriedRva: queriedHex,
                    MatchKind: RvaMatchKind.None,
                    ResolvedRva: null,
                    OffsetFromStart: null,
                    PdataBegin: null,
                    PdataEnd: null,
                    HasPdataUnwindEntry: null,
                    IsPdataLeaf: false,
                    NativeSubroutine: null,
                    SharedRvaCount: 0,
                    Methods: []),
                Notes: $"Address {queriedHex} exceeds 32-bit RVA range (0xFFFFFFFF) and looks like an absolute virtual address (e.g. 0x7FF...) rather than a module-relative RVA. Subtract the GameAssembly.dll base address and retry.",
                UpstreamBaseline: universe.UpstreamBaseline);
        }

        if (parsedUlong == 0)
        {
            return new FindReport(
                Mode: FindMode.RvaLookup,
                Query: rawRva,
                Found: false,
                Capabilities: universe.Capabilities,
                TotalMatches: 0,
                ReturnedMatches: 0,
                OmittedByLimit: 0,
                RvaLookup: new FindRvaLookupResult(
                    QueriedRva: queriedHex,
                    MatchKind: RvaMatchKind.None,
                    ResolvedRva: null,
                    OffsetFromStart: null,
                    PdataBegin: null,
                    PdataEnd: null,
                    HasPdataUnwindEntry: null,
                    IsPdataLeaf: false,
                    NativeSubroutine: null,
                    SharedRvaCount: 0,
                    Methods: []),
                Notes: "RVA 0x0 is not a valid native function address.",
                UpstreamBaseline: universe.UpstreamBaseline);
        }

        var rva = (long)parsedUlong;
        var db = universe.MethodAddressDb;
        var pdata = universe.PdataIndex;
        var hasPdataTable = pdata.IsAvailable;
        var inPdata = pdata.TryGetFunctionRange(rva, out var pBegin, out var pEnd, out var pPrimaryBegin);
        var isChained = inPdata && pPrimaryBegin != pBegin;
        bool? hasPdataEntry = hasPdataTable ? inPdata : null;
        var isLeaf = hasPdataEntry == false;

        if (db is null)
        {
            if (inPdata)
            {
                long? offset = rva >= pPrimaryBegin ? rva - pPrimaryBegin : null;
                var subName = string.Create(CultureInfo.InvariantCulture, $"sub_{pPrimaryBegin:X}");
                var subDisplay = offset is > 0
                    ? string.Create(CultureInfo.InvariantCulture, $"{subName}+0x{offset.Value:X}")
                    : subName;
                var noDbNote = isChained
                    ? $"Located .pdata function {subDisplay} via chained .pdata chunk [{FormatHex(pBegin)}, {FormatHex(pEnd)}), but MethodAddressToToken.db was not loaded so managed method mapping could not be checked."
                    : $"Located .pdata function {subDisplay} ([{FormatHex(pBegin)}, {FormatHex(pEnd)})), but MethodAddressToToken.db was not loaded so managed method mapping could not be checked.";
                return new FindReport(
                    Mode: FindMode.RvaLookup,
                    Query: rawRva,
                    Found: true,
                    Capabilities: universe.Capabilities,
                    TotalMatches: 0,
                    ReturnedMatches: 0,
                    OmittedByLimit: 0,
                    RvaLookup: new FindRvaLookupResult(
                        QueriedRva: queriedHex,
                        MatchKind: RvaMatchKind.NativeSubroutine,
                        ResolvedRva: FormatHex(pPrimaryBegin),
                        OffsetFromStart: offset,
                        PdataBegin: FormatHex(pBegin),
                        PdataEnd: FormatHex(pEnd),
                        HasPdataUnwindEntry: true,
                        IsPdataLeaf: false,
                        NativeSubroutine: subName,
                        SharedRvaCount: 0,
                        Methods: []),
                    Notes: noDbNote,
                    UpstreamBaseline: universe.UpstreamBaseline);
            }

            return new FindReport(
                Mode: FindMode.RvaLookup,
                Query: rawRva,
                Found: false,
                Capabilities: universe.Capabilities,
                TotalMatches: 0,
                ReturnedMatches: 0,
                OmittedByLimit: 0,
                RvaLookup: new FindRvaLookupResult(
                    QueriedRva: queriedHex,
                    MatchKind: RvaMatchKind.None,
                    ResolvedRva: null,
                    OffsetFromStart: null,
                    PdataBegin: null,
                    PdataEnd: null,
                    HasPdataUnwindEntry: hasPdataEntry,
                    IsPdataLeaf: isLeaf,
                    NativeSubroutine: null,
                    SharedRvaCount: 0,
                    Methods: []),
                Notes: "MethodAddressToToken.db was not loaded; point --spt-dir at a full SPT 5.0 install directory containing BepInEx/interop/MethodAddressToToken.db.",
                UpstreamBaseline: universe.UpstreamBaseline);
        }

        // 1. Exact MethodAddressDb hit at rva
        var exactCount = db.GetSharedCount(rva);
        if (exactCount > 0)
        {
            var entries = limit > 0 ? db.GetSharers(rva, maxResults: limit) : [];
            var methods = ResolveMatchedMethods(entries, universe, isLeaf);
            var omitted = exactCount - methods.Count;
            var exactNote = isLeaf
                ? $"Exact match at {queriedHex} (absent from GameAssembly.dll .pdata — leaf function)."
                : string.Empty;

            return new FindReport(
                Mode: FindMode.RvaLookup,
                Query: rawRva,
                Found: true,
                Capabilities: universe.Capabilities,
                TotalMatches: exactCount,
                ReturnedMatches: methods.Count,
                OmittedByLimit: omitted,
                RvaLookup: new FindRvaLookupResult(
                    QueriedRva: queriedHex,
                    MatchKind: RvaMatchKind.Exact,
                    ResolvedRva: queriedHex,
                    OffsetFromStart: 0,
                    PdataBegin: inPdata ? FormatHex(pBegin) : null,
                    PdataEnd: inPdata ? FormatHex(pEnd) : null,
                    HasPdataUnwindEntry: hasPdataEntry,
                    IsPdataLeaf: isLeaf,
                    NativeSubroutine: null,
                    SharedRvaCount: exactCount,
                    Methods: methods),
                Notes: exactNote,
                UpstreamBaseline: universe.UpstreamBaseline);
        }

        // 2 & 3. Interior RVA inside a .pdata [begin, end) function range (unwinding UNW_FLAG_CHAININFO to primaryBegin)
        if (inPdata)
        {
            long? offsetFromStart = rva >= pPrimaryBegin ? rva - pPrimaryBegin : null;
            var beginCount = db.GetSharedCount(pPrimaryBegin);
            if (beginCount > 0)
            {
                var entries = limit > 0 ? db.GetSharers(pPrimaryBegin, maxResults: limit) : [];
                var methods = ResolveMatchedMethods(entries, universe, isPdataLeaf: false);
                var omitted = beginCount - methods.Count;
                var startNote = isChained
                    ? offsetFromStart.HasValue
                        ? string.Create(
                            CultureInfo.InvariantCulture,
                            $"Interior RVA {queriedHex} resolves to primary .pdata function start {FormatHex(pPrimaryBegin)}+0x{offsetFromStart.Value:X} via chained .pdata chunk [{FormatHex(pBegin)}, {FormatHex(pEnd)}).")
                        : string.Create(
                            CultureInfo.InvariantCulture,
                            $"Interior RVA {queriedHex} resolves to primary .pdata function start {FormatHex(pPrimaryBegin)} via chained .pdata chunk [{FormatHex(pBegin)}, {FormatHex(pEnd)}) (cold chunk precedes primary function start).")
                    : string.Create(
                        CultureInfo.InvariantCulture,
                        $"Interior RVA {queriedHex} resolves to .pdata function start {FormatHex(pBegin)}+0x{offsetFromStart!.Value:X} ([{FormatHex(pBegin)}, {FormatHex(pEnd)})).");

                return new FindReport(
                    Mode: FindMode.RvaLookup,
                    Query: rawRva,
                    Found: true,
                    Capabilities: universe.Capabilities,
                    TotalMatches: beginCount,
                    ReturnedMatches: methods.Count,
                    OmittedByLimit: omitted,
                    RvaLookup: new FindRvaLookupResult(
                        QueriedRva: queriedHex,
                        MatchKind: RvaMatchKind.PdataFunctionStart,
                        ResolvedRva: FormatHex(pPrimaryBegin),
                        OffsetFromStart: offsetFromStart,
                        PdataBegin: FormatHex(pBegin),
                        PdataEnd: FormatHex(pEnd),
                        HasPdataUnwindEntry: true,
                        IsPdataLeaf: false,
                        NativeSubroutine: null,
                        SharedRvaCount: beginCount,
                        Methods: methods),
                    Notes: startNote,
                    UpstreamBaseline: universe.UpstreamBaseline);
            }

            // Native C++ subroutine inside .pdata with no MethodAddressToToken.db entry at primaryBegin:
            // NEVER falsely attribute to an earlier managed method whose .pdata range already ended!
            var subLabel = string.Create(CultureInfo.InvariantCulture, $"sub_{pPrimaryBegin:X}");
            var subWithOffset = offsetFromStart is > 0
                ? string.Create(CultureInfo.InvariantCulture, $"{subLabel}+0x{offsetFromStart.Value:X}")
                : subLabel;
            var nativeNote = isChained
                ? $"Native C++ subroutine {subWithOffset} (chained .pdata chunk [{FormatHex(pBegin)}, {FormatHex(pEnd)}) in GameAssembly.dll .pdata) has no managed MethodAddressToToken.db mapping at primary function start {FormatHex(pPrimaryBegin)}."
                : $"Native C++ subroutine {subWithOffset} ([{FormatHex(pBegin)}, {FormatHex(pEnd)}) in GameAssembly.dll .pdata) has no managed MethodAddressToToken.db mapping at function start {FormatHex(pBegin)}.";

            return new FindReport(
                Mode: FindMode.RvaLookup,
                Query: rawRva,
                Found: true,
                Capabilities: universe.Capabilities,
                TotalMatches: 0,
                ReturnedMatches: 0,
                OmittedByLimit: 0,
                RvaLookup: new FindRvaLookupResult(
                    QueriedRva: queriedHex,
                    MatchKind: RvaMatchKind.NativeSubroutine,
                    ResolvedRva: FormatHex(pPrimaryBegin),
                    OffsetFromStart: offsetFromStart,
                    PdataBegin: FormatHex(pBegin),
                    PdataEnd: FormatHex(pEnd),
                    HasPdataUnwindEntry: true,
                    IsPdataLeaf: false,
                    NativeSubroutine: subLabel,
                    SharedRvaCount: 0,
                    Methods: []),
                Notes: nativeNote,
                UpstreamBaseline: universe.UpstreamBaseline);
        }

        // 4. ApproximateFloor: .pdata unavailable OR RVA has no .pdata entry (leaf function)
        if (db.TryFindFloorRva(rva, out var floorRva))
        {
            // When .pdata is available and a .pdata function [precBegin, precEnd) already ended in (floorRva, rva],
            // floorRva has provably terminated before rva — never falsely attribute rva to that earlier managed method!
            if (hasPdataTable &&
                pdata.TryGetPrecedingFunctionRange(rva, out var precBegin, out var precEnd) &&
                precEnd > floorRva)
            {
                var endedNote = precBegin <= floorRva
                    ? string.Create(
                        CultureInfo.InvariantCulture,
                        $"No exact or .pdata-bounded match for {queriedHex}: nearest preceding mapped method at {FormatHex(floorRva)} already ended at .pdata boundary {FormatHex(precEnd)} (unmapped native leaf helper or padding).")
                    : string.Create(
                        CultureInfo.InvariantCulture,
                        $"No exact or .pdata-bounded match for {queriedHex}: native .pdata function [{FormatHex(precBegin)}, {FormatHex(precEnd)}) lies after preceding mapped method {FormatHex(floorRva)} (unmapped native leaf helper or padding).");

                return new FindReport(
                    Mode: FindMode.RvaLookup,
                    Query: rawRva,
                    Found: false,
                    Capabilities: universe.Capabilities,
                    TotalMatches: 0,
                    ReturnedMatches: 0,
                    OmittedByLimit: 0,
                    RvaLookup: new FindRvaLookupResult(
                        QueriedRva: queriedHex,
                        MatchKind: RvaMatchKind.None,
                        ResolvedRva: null,
                        OffsetFromStart: null,
                        PdataBegin: null,
                        PdataEnd: null,
                        HasPdataUnwindEntry: false,
                        IsPdataLeaf: true,
                        NativeSubroutine: null,
                        SharedRvaCount: 0,
                        Methods: []),
                    Notes: endedNote,
                    UpstreamBaseline: universe.UpstreamBaseline);
            }

            var offset = rva - floorRva;
            var floorCount = db.GetSharedCount(floorRva);
            var entries = limit > 0 ? db.GetSharers(floorRva, maxResults: limit) : [];
            var floorHasPdata = hasPdataTable ? pdata.Contains(floorRva) : (bool?)null;
            var floorIsLeaf = floorHasPdata == false;
            var methods = ResolveMatchedMethods(entries, universe, floorIsLeaf);
            var omitted = floorCount - methods.Count;

            var reason = hasPdataTable
                ? "RVA has no GameAssembly.dll .pdata unwind entry (possible leaf function)"
                : "GameAssembly.dll .pdata is unavailable";
            var approxNote = string.Create(
                CultureInfo.InvariantCulture,
                $"Approximate floor match ({reason}): nearest preceding mapped method starts at {FormatHex(floorRva)} (+0x{offset:X}). Verify disassembly before attributing crash offset {queriedHex}.");

            return new FindReport(
                Mode: FindMode.RvaLookup,
                Query: rawRva,
                Found: true,
                Capabilities: universe.Capabilities,
                TotalMatches: floorCount,
                ReturnedMatches: methods.Count,
                OmittedByLimit: omitted,
                RvaLookup: new FindRvaLookupResult(
                    QueriedRva: queriedHex,
                    MatchKind: RvaMatchKind.ApproximateFloor,
                    ResolvedRva: FormatHex(floorRva),
                    OffsetFromStart: offset,
                    PdataBegin: null,
                    PdataEnd: null,
                    HasPdataUnwindEntry: hasPdataEntry,
                    IsPdataLeaf: isLeaf,
                    NativeSubroutine: null,
                    SharedRvaCount: floorCount,
                    Methods: methods),
                Notes: approxNote,
                UpstreamBaseline: universe.UpstreamBaseline);
        }

        return new FindReport(
            Mode: FindMode.RvaLookup,
            Query: rawRva,
            Found: false,
            Capabilities: universe.Capabilities,
            TotalMatches: 0,
            ReturnedMatches: 0,
            OmittedByLimit: 0,
            RvaLookup: new FindRvaLookupResult(
                QueriedRva: queriedHex,
                MatchKind: RvaMatchKind.None,
                ResolvedRva: null,
                OffsetFromStart: null,
                PdataBegin: null,
                PdataEnd: null,
                HasPdataUnwindEntry: hasPdataEntry,
                IsPdataLeaf: isLeaf,
                NativeSubroutine: null,
                SharedRvaCount: 0,
                Methods: []),
            Notes: $"No MethodAddressToToken.db or .pdata entry found at or before {queriedHex}.",
            UpstreamBaseline: universe.UpstreamBaseline);
    }

    private static List<FoundRvaMethodMatch> ResolveMatchedMethods(
        IReadOnlyList<MethodAddressEntry> entries,
        InteropUniverse universe,
        bool isPdataLeaf)
    {
        if (entries.Count == 0)
        {
            return [];
        }

        var results = new List<FoundRvaMethodMatch>(entries.Count);
        foreach (var entry in entries)
        {
            var tokenHex = string.Create(CultureInfo.InvariantCulture, $"0x{entry.MetadataToken:X8}");
            var rvaHex = FormatHex(entry.Rva);
            var asm = universe.TryGetAssembly(entry.ShortAssemblyName);
            var method = asm?.FindMethodByMetadataToken(entry.MetadataToken);

            if (method is not null)
            {
                results.Add(new FoundRvaMethodMatch(
                    AssemblyName: asm!.ShortAssemblyName,
                    DeclaringType: method.DeclaringType.FullName,
                    MethodName: method.Name,
                    Signature: FormatMethodSignature(method),
                    MetadataToken: tokenHex,
                    Rva: rvaHex,
                    IsPdataLeaf: isPdataLeaf));
            }
            else
            {
                results.Add(new FoundRvaMethodMatch(
                    AssemblyName: entry.ShortAssemblyName,
                    DeclaringType: "<unresolved>",
                    MethodName: tokenHex,
                    Signature: $"{entry.ShortAssemblyName}!{tokenHex}",
                    MetadataToken: tokenHex,
                    Rva: rvaHex,
                    IsPdataLeaf: isPdataLeaf));
            }
        }

        return results;
    }

    private static void ScanAssemblyTypesWithObfuscatedNames(
        string filePath,
        string fallbackShortName,
        string query,
        List<(int Rank, int AsmPriority, FoundTypeMatch Match)> destination)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var pe = new PEReader(fs);
            if (!pe.HasMetadata)
            {
                return;
            }

            var mr = pe.GetMetadataReader();
            var shortName = mr.IsAssembly
                ? MethodAddressDb.NormalizeShortAssemblyName(mr.GetString(mr.GetAssemblyDefinition().Name))
                : fallbackShortName;

            var obfCtorHandles = FindObfuscatedNameCtorHandles(mr);
            Dictionary<TypeDefinitionHandle, string>? obfByType = null;
            if (obfCtorHandles.Count > 0)
            {
                foreach (var caHandle in mr.CustomAttributes)
                {
                    var ca = mr.GetCustomAttribute(caHandle);
                    if (ca.Parent.Kind != HandleKind.TypeDefinition || !obfCtorHandles.Contains(ca.Constructor))
                    {
                        continue;
                    }

                    if (TryDecodeSingleStringAttribute(mr, ca.Value, out var obfName) &&
                        !string.IsNullOrWhiteSpace(obfName))
                    {
                        obfByType ??= [];
                        obfByType[(TypeDefinitionHandle)ca.Parent] = obfName;
                    }
                }
            }

            var asmPriority = string.Equals(shortName, "Assembly-CSharp", StringComparison.OrdinalIgnoreCase)
                ? 0
                : 1;

            foreach (var tdHandle in mr.TypeDefinitions)
            {
                var td = mr.GetTypeDefinition(tdHandle);
                var simpleName = mr.GetString(td.Name);
                if (simpleName == "<Module>")
                {
                    continue;
                }

                var isNested = !td.GetDeclaringType().IsNil;
                string fullName;
                if (isNested)
                {
                    fullName = MetadataNameHelper.GetTypeDefinitionFullName(mr, tdHandle);
                }
                else
                {
                    var ns = mr.GetString(td.Namespace);
                    fullName = string.IsNullOrEmpty(ns) ? simpleName : $"{ns}.{simpleName}";
                }

                string? obfName = null;
                obfByType?.TryGetValue(tdHandle, out obfName);

                var matchesFullName = fullName.Contains(query, StringComparison.OrdinalIgnoreCase);
                var matchesObf = obfName is not null && obfName.Contains(query, StringComparison.OrdinalIgnoreCase);
                if (!matchesFullName && !matchesObf)
                {
                    continue;
                }

                var matchedOn = (matchesFullName, matchesObf) switch
                {
                    (true, true) => "FullName+ObfuscatedName",
                    (false, true) => "ObfuscatedName",
                    _ => "FullName",
                };

                var rank = ComputeMatchRank(fullName, simpleName, obfName, query);
                var effectiveAsmPriority = asmPriority == 0
                    ? 0
                    : fullName.StartsWith("EFT.", StringComparison.Ordinal)
                        ? 1
                        : 2;

                var typeKind = ClassifyTypeKindFromMetadata(mr, td);
                destination.Add((
                    rank,
                    effectiveAsmPriority,
                    new FoundTypeMatch(
                        AssemblyName: shortName,
                        FullName: fullName,
                        ObfuscatedName: obfName,
                        TypeKind: typeKind,
                        MatchedOn: matchedOn)));
            }
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or InvalidDataException)
        {
            // Ignore unreadable non-managed DLLs in interop directory
        }
    }

    private static HashSet<EntityHandle> FindObfuscatedNameCtorHandles(MetadataReader mr)
    {
        var handles = new HashSet<EntityHandle>();

        foreach (var memRefHandle in mr.MemberReferences)
        {
            var memRef = mr.GetMemberReference(memRefHandle);
            if (!mr.StringComparer.Equals(memRef.Name, ".ctor"))
            {
                continue;
            }

            string? attrName = memRef.Parent.Kind switch
            {
                HandleKind.TypeReference => mr.GetString(mr.GetTypeReference((TypeReferenceHandle)memRef.Parent).Name),
                HandleKind.TypeDefinition => mr.GetString(mr.GetTypeDefinition((TypeDefinitionHandle)memRef.Parent).Name),
                _ => null,
            };

            if (string.Equals(attrName, "ObfuscatedNameAttribute", StringComparison.Ordinal))
            {
                handles.Add(memRefHandle);
            }
        }

        // Also handle same-assembly ObfuscatedNameAttribute definition (e.g. synthetic test assemblies)
        foreach (var tdHandle in mr.TypeDefinitions)
        {
            var td = mr.GetTypeDefinition(tdHandle);
            if (!mr.StringComparer.Equals(td.Name, "ObfuscatedNameAttribute"))
            {
                continue;
            }

            foreach (var mdHandle in td.GetMethods())
            {
                var md = mr.GetMethodDefinition(mdHandle);
                if (mr.StringComparer.Equals(md.Name, ".ctor"))
                {
                    handles.Add(mdHandle);
                }
            }
        }

        return handles;
    }

    private static bool TryDecodeSingleStringAttribute(MetadataReader mr, BlobHandle blobHandle, out string? value)
    {
        value = null;
        if (blobHandle.IsNil)
        {
            return false;
        }

        var reader = mr.GetBlobReader(blobHandle);
        if (reader.RemainingBytes < 3 || reader.ReadUInt16() != 0x0001)
        {
            return false;
        }

        try
        {
            value = reader.ReadSerializedString();
            return true;
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }

    private static string ClassifyTypeKindFromMetadata(MetadataReader mr, TypeDefinition td)
    {
        if ((td.Attributes & TypeAttributes.ClassSemanticsMask) == TypeAttributes.Interface)
        {
            return "Interface";
        }

        var baseName = GetBaseTypeFullName(mr, td.BaseType);
        return baseName switch
        {
            "System.Enum" => "Enum",
            "System.ValueType" => "Struct",
            "System.MulticastDelegate" or "System.Delegate" => "Delegate",
            _ => ((td.Attributes & TypeAttributes.Abstract) != 0 && (td.Attributes & TypeAttributes.Sealed) != 0)
                ? "StaticClass"
                : "Class",
        };
    }

    private static string? GetBaseTypeFullName(MetadataReader mr, EntityHandle baseHandle)
    {
        if (baseHandle.IsNil)
        {
            return null;
        }

        return baseHandle.Kind switch
        {
            HandleKind.TypeReference => CombineNsAndName(
                mr.GetString(mr.GetTypeReference((TypeReferenceHandle)baseHandle).Namespace),
                mr.GetString(mr.GetTypeReference((TypeReferenceHandle)baseHandle).Name)),
            HandleKind.TypeDefinition => CombineNsAndName(
                mr.GetString(mr.GetTypeDefinition((TypeDefinitionHandle)baseHandle).Namespace),
                mr.GetString(mr.GetTypeDefinition((TypeDefinitionHandle)baseHandle).Name)),
            _ => null,
        };
    }

    private static string CombineNsAndName(string ns, string name) =>
        string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";

    private static int ComputeMatchRank(string fullName, string simpleName, string? obfName, string query)
    {
        if (string.Equals(fullName, query, StringComparison.OrdinalIgnoreCase) ||
            (obfName is not null && string.Equals(obfName, query, StringComparison.OrdinalIgnoreCase)))
        {
            return 0;
        }

        if (string.Equals(simpleName, query, StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }

        if (simpleName.StartsWith(query, StringComparison.OrdinalIgnoreCase) ||
            (obfName is not null && obfName.StartsWith(query, StringComparison.OrdinalIgnoreCase)))
        {
            return 2;
        }

        if (simpleName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            (obfName is not null && obfName.Contains(query, StringComparison.OrdinalIgnoreCase)))
        {
            return 3;
        }

        return 4;
    }

    private static string FormatHex(long value) =>
        string.Create(CultureInfo.InvariantCulture, $"0x{value:X}");

    private static string FormatMethodSignature(IndexedMethod method)
    {
        var prefixParts = new List<string>(3);
        if (method.IsStatic)
        {
            prefixParts.Add("static");
        }
        else if (method.IsAbstract)
        {
            prefixParts.Add("abstract");
        }
        else if (method.IsVirtual)
        {
            prefixParts.Add("virtual");
        }

        var genericSuffix = method.GenericArity > 0
            ? string.Create(CultureInfo.InvariantCulture, $"<{string.Join(", ", Enumerable.Range(0, method.GenericArity).Select(static i => $"T{i}"))}>")
            : string.Empty;

        var paramList = string.Join(
            ", ",
            method.Parameters.Select(static p => $"{p.Type.ToDisplayString()} {p.Name}"));

        var modifiers = prefixParts.Count > 0 ? $"{string.Join(' ', prefixParts)} " : string.Empty;
        return $"{modifiers}{method.ReturnType.ToDisplayString()} {method.Name}{genericSuffix}({paramList})";
    }
}
