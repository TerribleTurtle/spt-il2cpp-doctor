using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection.Metadata;
using SptIl2CppDoctor.Core.Models;

namespace SptIl2CppDoctor.Core.Metadata;

public enum AssemblyOriginTier
{
    ExtraOrPlugin = 0,
    BepInExCore = 1,
    Interop = 2,
}

public sealed class InteropUniverse : IDisposable
{
    private sealed record RegisteredAssemblyPath(
        string ShortName,
        string FilePath,
        AssemblyOriginTier Tier);

    private readonly Dictionary<string, RegisteredAssemblyPath> _pathsByShortName =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RegisteredAssemblyPath> _interopPathsByShortName =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly List<RegisteredAssemblyPath> _priorityPaths = [];
    private readonly ConcurrentDictionary<string, InteropAssemblyIndex?> _loadedAssemblies =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<(string Assembly, string Type), bool> _il2CppTypeMemo = new();
    private readonly ConcurrentDictionary<(string Assembly, string Type), bool> _valueTypeMemo = new();
    private readonly ConcurrentDictionary<(string Assembly, string Type), bool> _unityMessageHostMemo = new();
    private readonly object _fullTypeDirectoryLock = new();
    private Dictionary<string, string>? _interopTypeToAssemblyMap;
    private Dictionary<string, string>? _suggestionTypeToAssemblyMap;

    private InteropUniverse(
        MethodAddressDb? methodAddressDb,
        PdataIndex pdataIndex,
        List<RegisteredAssemblyPath> priorityPaths,
        UpstreamBaselineDrift? upstreamBaseline,
        SptInstallKind detectedInstallKind = SptInstallKind.Unknown)
    {
        MethodAddressDb = methodAddressDb;
        PdataIndex = pdataIndex;
        UpstreamBaseline = upstreamBaseline;

        foreach (var item in priorityPaths
                     .Where(static p => p.Tier == AssemblyOriginTier.Interop)
                     .OrderBy(static p => p.ShortName, StringComparer.OrdinalIgnoreCase))
        {
            _interopPathsByShortName.TryAdd(item.ShortName, item);
        }

        // Preserve Interop > BepInExCore > ExtraOrPlugin precedence so plugin/core DLLs never shadow Interop entries,
        // while keeping _priorityPaths ordered by Tier for fast non-colliding plugin/core lookup.
        foreach (var item in priorityPaths
                     .OrderByDescending(static p => p.Tier)
                     .ThenBy(static p => p.ShortName, StringComparer.OrdinalIgnoreCase))
        {
            if (_pathsByShortName.TryAdd(item.ShortName, item))
            {
                _priorityPaths.Add(item);
            }
        }

        _priorityPaths.Sort(static (a, b) =>
        {
            var tierCmp = a.Tier.CompareTo(b.Tier);
            return tierCmp != 0
                ? tierCmp
                : StringComparer.OrdinalIgnoreCase.Compare(a.ShortName, b.ShortName);
        });

        var hasInterop = _interopPathsByShortName.Count > 0 ||
                         _pathsByShortName.ContainsKey("Assembly-CSharp");

        var refStubsOnly = false;
        if (hasInterop && TryGetAssembly("Assembly-CSharp") is { } acs)
        {
            refStubsOnly = acs.IsReferenceAssembly;
        }

        Capabilities = new ScanCapabilities(
            InteropAssembliesLoaded: hasInterop,
            ReferenceStubsOnly: refStubsOnly,
            MethodAddressDbLoaded: methodAddressDb is not null,
            PdataLoaded: pdataIndex.IsAvailable,
            DetectedInstallKind: hasInterop ? SptInstallKind.Spt5Il2Cpp : detectedInstallKind);
    }

    public MethodAddressDb? MethodAddressDb { get; }
    public PdataIndex PdataIndex { get; }
    public ScanCapabilities Capabilities { get; }
    public UpstreamBaselineDrift? UpstreamBaseline { get; }

    public static InteropUniverse Open(
        string? spt5Dir,
        IEnumerable<string>? additionalDirectories = null,
        bool loadNativeMaps = true)
    {
        var discovered = new List<RegisteredAssemblyPath>();
        MethodAddressDb? methodDb = null;
        var pdata = PdataIndex.Empty;
        UpstreamBaselineDrift? upstreamBaseline = null;
        var detectedInstallKind = SptInstallKind.Unknown;

        if (additionalDirectories is not null)
        {
            foreach (var extraDir in additionalDirectories)
            {
                if (!string.IsNullOrWhiteSpace(extraDir) && Directory.Exists(extraDir))
                {
                    CollectDlls(extraDir, SearchOption.TopDirectoryOnly, AssemblyOriginTier.ExtraOrPlugin, discovered);
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(spt5Dir))
        {
            if (!Directory.Exists(spt5Dir))
            {
                throw new DirectoryNotFoundException($"SPT 5.0 directory does not exist: '{spt5Dir}'.");
            }

            var trimmedSptDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(spt5Dir));
            var initialParent = Path.GetDirectoryName(trimmedSptDir);

            // Normalize '--spt-dir .../BepInEx' up to its SPT root when it contains interop/core/plugins or parent holds GameAssembly.dll
            if (initialParent is not null &&
                Path.GetFileName(trimmedSptDir).Equals("BepInEx", StringComparison.OrdinalIgnoreCase) &&
                (Directory.Exists(Path.Combine(trimmedSptDir, "interop")) ||
                 Directory.Exists(Path.Combine(trimmedSptDir, "core")) ||
                 Directory.Exists(Path.Combine(trimmedSptDir, "plugins")) ||
                 File.Exists(Path.Combine(initialParent, "GameAssembly.dll"))))
            {
                trimmedSptDir = Path.TrimEndingDirectorySeparator(initialParent);
            }

            var parent1 = Path.GetDirectoryName(trimmedSptDir);
            var parent2 = parent1 is not null ? Path.GetDirectoryName(parent1) : null;
            var isDirectBepInExInteropDir =
                Path.GetFileName(trimmedSptDir).Equals("interop", StringComparison.OrdinalIgnoreCase) &&
                parent1 is not null &&
                Path.GetFileName(parent1).Equals("BepInEx", StringComparison.OrdinalIgnoreCase);

            var hasGameAssemblyAtRoot = File.Exists(Path.Combine(trimmedSptDir, "GameAssembly.dll"));
            var hasMonoManagedDir = Directory.Exists(Path.Combine(trimmedSptDir, "EscapeFromTarkov_Data", "Managed"));
            if (hasMonoManagedDir && !hasGameAssemblyAtRoot)
            {
                detectedInstallKind = SptInstallKind.Spt4Mono;
            }
            else if (hasGameAssemblyAtRoot && !Directory.Exists(Path.Combine(trimmedSptDir, "BepInEx", "interop")))
            {
                detectedInstallKind = SptInstallKind.UnlaunchedSpt5Il2Cpp;
            }

            upstreamBaseline = UpstreamBaselineChecker.CheckDirectory(trimmedSptDir);
            if (!upstreamBaseline.HasDrift && isDirectBepInExInteropDir && parent2 is not null)
            {
                upstreamBaseline = UpstreamBaselineChecker.CheckDirectory(parent2);
            }

            var bepInExDir = Path.Combine(trimmedSptDir, "BepInEx");
            var pluginsDir = Path.Combine(bepInExDir, "plugins");
            var coreDir = Path.Combine(bepInExDir, "core");
            var interopDir = Path.Combine(bepInExDir, "interop");

            if (Directory.Exists(pluginsDir))
            {
                CollectDlls(pluginsDir, SearchOption.AllDirectories, AssemblyOriginTier.ExtraOrPlugin, discovered);
            }

            if (Directory.Exists(coreDir))
            {
                CollectDlls(coreDir, SearchOption.TopDirectoryOnly, AssemblyOriginTier.BepInExCore, discovered);
            }

            if (Directory.Exists(interopDir))
            {
                CollectDlls(interopDir, SearchOption.TopDirectoryOnly, AssemblyOriginTier.Interop, discovered);
            }
            else if (!Directory.Exists(bepInExDir))
            {
                // Supports pointing --spt-dir directly at an interop folder or NuGet GameLibs ref/net10.0 directory,
                // while never mistaking an unlaunched SPT root (which has BepInEx/ without BepInEx/interop/) for interop DLLs.
                CollectDlls(trimmedSptDir, SearchOption.TopDirectoryOnly, AssemblyOriginTier.Interop, discovered);

                if (isDirectBepInExInteropDir && parent1 is not null)
                {
                    var siblingCore = Path.Combine(parent1, "core");
                    if (Directory.Exists(siblingCore))
                    {
                        CollectDlls(siblingCore, SearchOption.TopDirectoryOnly, AssemblyOriginTier.BepInExCore, discovered);
                    }
                }
            }

            if (loadNativeMaps)
            {
                var dbPath = File.Exists(Path.Combine(interopDir, "MethodAddressToToken.db"))
                    ? Path.Combine(interopDir, "MethodAddressToToken.db")
                    : Path.Combine(trimmedSptDir, "MethodAddressToToken.db");
                if (File.Exists(dbPath))
                {
                    try
                    {
                        methodDb = MethodAddressDb.Load(dbPath);
                    }
                    catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
                    {
                        methodDb = null;
                    }
                }

                string? gameAssemblyPath = null;
                if (File.Exists(Path.Combine(trimmedSptDir, "GameAssembly.dll")))
                {
                    gameAssemblyPath = Path.Combine(trimmedSptDir, "GameAssembly.dll");
                }
                else if (parent1 is not null && File.Exists(Path.Combine(parent1, "GameAssembly.dll")))
                {
                    gameAssemblyPath = Path.Combine(parent1, "GameAssembly.dll");
                }
                else if (parent2 is not null && File.Exists(Path.Combine(parent2, "GameAssembly.dll")))
                {
                    gameAssemblyPath = Path.Combine(parent2, "GameAssembly.dll");
                }

                if (gameAssemblyPath is not null)
                {
                    try
                    {
                        pdata = PdataIndex.Load(gameAssemblyPath);
                    }
                    catch (Exception ex) when (ex is BadImageFormatException or InvalidDataException or IOException or UnauthorizedAccessException)
                    {
                        pdata = PdataIndex.Empty;
                    }
                }
            }
        }

        return new InteropUniverse(methodDb, pdata, discovered, upstreamBaseline, detectedInstallKind);
    }

    public static InteropUniverse OpenSpt4(
        string spt4Dir,
        IEnumerable<string>? additionalDirectories = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(spt4Dir);
        if (!Directory.Exists(spt4Dir))
        {
            throw new DirectoryNotFoundException($"SPT 4.1 directory does not exist: '{spt4Dir}'.");
        }

        var discovered = new List<RegisteredAssemblyPath>();
        if (additionalDirectories is not null)
        {
            foreach (var extraDir in additionalDirectories)
            {
                if (!string.IsNullOrWhiteSpace(extraDir) && Directory.Exists(extraDir))
                {
                    CollectDlls(extraDir, SearchOption.TopDirectoryOnly, AssemblyOriginTier.ExtraOrPlugin, discovered);
                }
            }
        }

        var pluginsDir = Path.Combine(spt4Dir, "BepInEx", "plugins");
        var coreDir = Path.Combine(spt4Dir, "BepInEx", "core");
        var managedFullDir = Path.Combine(spt4Dir, "EscapeFromTarkov_Data", "Managed");
        var managedShortDir = Path.Combine(spt4Dir, "Managed");

        if (Directory.Exists(pluginsDir))
        {
            CollectDlls(pluginsDir, SearchOption.AllDirectories, AssemblyOriginTier.ExtraOrPlugin, discovered);
        }

        if (Directory.Exists(coreDir))
        {
            CollectDlls(coreDir, SearchOption.TopDirectoryOnly, AssemblyOriginTier.BepInExCore, discovered);
        }

        if (Directory.Exists(managedFullDir))
        {
            CollectDlls(managedFullDir, SearchOption.TopDirectoryOnly, AssemblyOriginTier.Interop, discovered);
        }
        else if (Directory.Exists(managedShortDir))
        {
            CollectDlls(managedShortDir, SearchOption.TopDirectoryOnly, AssemblyOriginTier.Interop, discovered);
        }
        else
        {
            CollectDlls(spt4Dir, SearchOption.TopDirectoryOnly, AssemblyOriginTier.Interop, discovered);
        }

        return new InteropUniverse(methodAddressDb: null, PdataIndex.Empty, discovered, upstreamBaseline: null);
    }

    public IReadOnlyCollection<string> InteropAssemblyShortNames => _interopPathsByShortName.Keys;

    internal IReadOnlyList<(string ShortName, string FilePath)> EnumerateInteropAssemblyFiles() =>
        _interopPathsByShortName.Values
            .OrderBy(static r => r.ShortName, StringComparer.OrdinalIgnoreCase)
            .Select(static r => (r.ShortName, r.FilePath))
            .ToArray();

    public bool HasRegisteredAssembly(string shortAssemblyName) =>
        _pathsByShortName.ContainsKey(MethodAddressDb.NormalizeShortAssemblyName(shortAssemblyName));

    public bool HasInteropAssembly(string shortAssemblyName) =>
        !string.IsNullOrWhiteSpace(shortAssemblyName) &&
        _interopPathsByShortName.ContainsKey(MethodAddressDb.NormalizeShortAssemblyName(shortAssemblyName));

    public bool TryGetInteropAssemblyPath(string shortAssemblyName, [NotNullWhen(true)] out string? filePath)
    {
        if (!string.IsNullOrWhiteSpace(shortAssemblyName) &&
            _interopPathsByShortName.TryGetValue(MethodAddressDb.NormalizeShortAssemblyName(shortAssemblyName), out var reg))
        {
            filePath = reg.FilePath;
            return true;
        }

        filePath = null;
        return false;
    }

    public AssemblyOriginTier? GetAssemblyTier(string shortAssemblyName) =>
        _pathsByShortName.TryGetValue(MethodAddressDb.NormalizeShortAssemblyName(shortAssemblyName), out var reg)
            ? reg.Tier
            : null;

    public InteropAssemblyIndex? TryGetAssembly(string shortAssemblyName)
    {
        if (string.IsNullOrWhiteSpace(shortAssemblyName))
        {
            return null;
        }

        var normalized = MethodAddressDb.NormalizeShortAssemblyName(shortAssemblyName);
        if (!_pathsByShortName.TryGetValue(normalized, out var reg))
        {
            return null;
        }

        return _loadedAssemblies.GetOrAdd(normalized, _ =>
        {
            try
            {
                return InteropAssemblyIndex.Load(reg.FilePath);
            }
            catch (Exception ex) when (ex is InvalidDataException or BadImageFormatException or IOException)
            {
                return null;
            }
        });
    }

    public IndexedType? ResolveType(
        string? assemblyHint,
        string typeFullName,
        out InteropAssemblyIndex? definingAssembly)
    {
        definingAssembly = null;
        if (string.IsNullOrWhiteSpace(typeFullName))
        {
            return null;
        }

        // 1. Direct assembly hint lookup (O(1)), following ECMA-335 TypeForwardedTo if present
        if (!string.IsNullOrWhiteSpace(assemblyHint))
        {
            var hintedAsm = TryGetAssembly(assemblyHint);
            if (hintedAsm is not null)
            {
                if (hintedAsm.FindType(typeFullName) is { } directHit)
                {
                    definingAssembly = hintedAsm;
                    return directHit;
                }

                if (hintedAsm.TryGetForwardedAssembly(typeFullName, out var forwardedAsmName))
                {
                    var forwardedAsm = TryGetAssembly(forwardedAsmName);
                    if (forwardedAsm?.FindType(typeFullName) is { } forwardedHit)
                    {
                        definingAssembly = forwardedAsm;
                        return forwardedHit;
                    }
                }
            }
        }

        // 2. Priority check: BepInEx/plugins and BepInEx/core BEFORE full interop directory scan
        foreach (var reg in _priorityPaths)
        {
            if (reg.Tier == AssemblyOriginTier.Interop)
            {
                continue;
            }

            var asm = TryGetAssembly(reg.ShortName);
            if (asm?.FindType(typeFullName) is { } pluginOrCoreHit)
            {
                definingAssembly = asm;
                return pluginOrCoreHit;
            }
        }

        // 3. Check Assembly-CSharp + primary Unity/Il2Cpp modules first
        ReadOnlySpan<string> hotInteropAssemblies =
        [
            "Assembly-CSharp",
            "Il2Cppmscorlib",
            "Il2CppSystem",
            "Il2CppSystem.Core",
            "UnityEngine.CoreModule",
            "UnityEngine.PhysicsModule",
            "Comfort",
        ];

        foreach (var hot in hotInteropAssemblies)
        {
            var asm = TryGetAssembly(hot);
            if (asm?.FindType(typeFullName) is { } hotHit)
            {
                definingAssembly = asm;
                return hotHit;
            }
        }

        // 4. Lazy full interop type directory for split/moved 5.0 assemblies (PlayerEnums, Diz.*, etc.)
        var directory = GetOrBuildInteropTypeDirectory();
        var topLevelKey = ExtractTopLevelLookupKey(typeFullName);
        if (directory.TryGetValue(typeFullName, out var mappedAsmName) ||
            directory.TryGetValue(topLevelKey, out mappedAsmName))
        {
            var asm = TryGetAssembly(mappedAsmName);
            if (asm?.FindType(typeFullName) is { } splitHit)
            {
                definingAssembly = asm;
                return splitHit;
            }
        }

        return null;
    }

    public IReadOnlyList<string> SuggestSimilarTypeNames(string queryTypePart, int maxResults = 5)
    {
        if (string.IsNullOrWhiteSpace(queryTypePart) || maxResults <= 0 || !Capabilities.InteropAssembliesLoaded)
        {
            return [];
        }

        var trimmed = queryTypePart.Trim().Replace('/', '+');
        var dotAliasQuery = trimmed.Replace('+', '.');
        var dottedSuffix = "." + trimmed;
        var plusSuffix = "+" + trimmed;
        var dotAliasSuffix = "." + dotAliasQuery;
        var queryHasBacktick = trimmed.Contains('`', StringComparison.Ordinal);
        var directory = GetOrBuildSuggestionTypeDirectory();

        var scored = new List<(int Rank, int AssemblyPriority, string FullName)>();
        foreach (var (fullName, shortAssemblyName) in directory)
        {
            var hasNestedPlus = fullName.Contains('+', StringComparison.Ordinal);
            var dotAliasFullName = hasNestedPlus ? fullName.Replace('+', '.') : fullName;

            var rank = ScoreTypeSuggestionCandidate(
                fullName,
                dotAliasFullName,
                hasNestedPlus,
                trimmed,
                dotAliasQuery,
                dottedSuffix,
                plusSuffix,
                dotAliasSuffix,
                rankOffset: 0);

            if (rank < 0 && !queryHasBacktick && fullName.Contains('`', StringComparison.Ordinal))
            {
                var arityStrippedFullName = StripGenericArityBackticks(fullName);
                var arityStrippedDotAlias = hasNestedPlus
                    ? arityStrippedFullName.Replace('+', '.')
                    : arityStrippedFullName;
                rank = ScoreTypeSuggestionCandidate(
                    arityStrippedFullName,
                    arityStrippedDotAlias,
                    hasNestedPlus,
                    trimmed,
                    dotAliasQuery,
                    dottedSuffix,
                    plusSuffix,
                    dotAliasSuffix,
                    rankOffset: 4);

                if (rank < 0)
                {
                    var droppedBacktickFullName = fullName.Replace("`", string.Empty, StringComparison.Ordinal);
                    var droppedBacktickDotAlias = hasNestedPlus
                        ? droppedBacktickFullName.Replace('+', '.')
                        : droppedBacktickFullName;
                    rank = ScoreTypeSuggestionCandidate(
                        droppedBacktickFullName,
                        droppedBacktickDotAlias,
                        hasNestedPlus,
                        trimmed,
                        dotAliasQuery,
                        dottedSuffix,
                        plusSuffix,
                        dotAliasSuffix,
                        rankOffset: 8);
                }
            }

            if (rank < 0)
            {
                continue;
            }

            var assemblyPriority = string.Equals(shortAssemblyName, "Assembly-CSharp", StringComparison.OrdinalIgnoreCase)
                ? 0
                : fullName.StartsWith("EFT.", StringComparison.Ordinal)
                    ? 1
                    : 2;

            scored.Add((rank, assemblyPriority, fullName));
        }

        if (scored.Count == 0)
        {
            return [];
        }

        return scored
            .OrderBy(static s => s.Rank)
            .ThenBy(static s => s.AssemblyPriority)
            .ThenBy(static s => s.FullName.Length)
            .ThenBy(static s => s.FullName, StringComparer.Ordinal)
            .Select(static s => s.FullName)
            .Distinct(StringComparer.Ordinal)
            .Take(maxResults)
            .ToArray();
    }

    private static int ScoreTypeSuggestionCandidate(
        string candidateFullName,
        string candidateDotAlias,
        bool hasNestedPlus,
        string query,
        string dotAliasQuery,
        string dottedSuffix,
        string plusSuffix,
        string dotAliasSuffix,
        int rankOffset)
    {
        if (string.Equals(candidateFullName, query, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(candidateDotAlias, dotAliasQuery, StringComparison.OrdinalIgnoreCase))
        {
            return rankOffset;
        }

        var lastSep = candidateFullName.LastIndexOfAny(['.', '+']);
        var leaf = lastSep >= 0 && lastSep + 1 < candidateFullName.Length
            ? candidateFullName[(lastSep + 1)..]
            : candidateFullName;

        if (string.Equals(leaf, query, StringComparison.OrdinalIgnoreCase))
        {
            return rankOffset + (hasNestedPlus ? 2 : 1);
        }

        if (candidateFullName.EndsWith(dottedSuffix, StringComparison.OrdinalIgnoreCase) ||
            candidateFullName.EndsWith(plusSuffix, StringComparison.OrdinalIgnoreCase) ||
            candidateDotAlias.EndsWith(dotAliasSuffix, StringComparison.OrdinalIgnoreCase))
        {
            return rankOffset + 3;
        }

        return -1;
    }

    internal static string StripGenericArityBackticks(string name)
    {
        if (!name.Contains('`', StringComparison.Ordinal))
        {
            return name;
        }

        var sb = new System.Text.StringBuilder(name.Length);
        for (var i = 0; i < name.Length; i++)
        {
            if (name[i] == '`')
            {
                while (i + 1 < name.Length && char.IsAsciiDigit(name[i + 1]))
                {
                    i++;
                }

                continue;
            }

            sb.Append(name[i]);
        }

        return sb.ToString();
    }

    public bool IsIl2CppObjectType(IndexedType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return IsIl2CppObjectType(type.Assembly.ShortAssemblyName, type.FullName);
    }

    public bool IsIl2CppObjectType(string? assemblyHint, string typeFullName)
    {
        if (typeFullName is "Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase"
            or "Il2CppInterop.Runtime.InteropTypes.IIl2CppObjectBase"
            or "Il2CppSystem.Object"
            or "Il2CppSystem.ValueType")
        {
            return true;
        }

        if (typeFullName.StartsWith("Il2CppInterop.Runtime.InteropTypes.Arrays.", StringComparison.Ordinal))
        {
            return true;
        }

        var key = (assemblyHint ?? string.Empty, typeFullName);
        if (_il2CppTypeMemo.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var resolved = ResolveType(assemblyHint, typeFullName, out _);
        bool result;
        if (resolved is not null)
        {
            result = resolved.BaseType?.FullName is "System.ValueType" or "System.Enum"
                ? false
                : ComputeIsIl2CppObjectType(assemblyHint, typeFullName, depth: 0);
        }
        else
        {
            result = typeFullName.StartsWith("Il2CppSystem.", StringComparison.Ordinal);
        }

        _il2CppTypeMemo[key] = result;
        return result;
    }

    public bool IsClrValueType(TypeSig sig)
    {
        ArgumentNullException.ThrowIfNull(sig);
        sig = sig.UnwrapByRef();

        if (sig.Kind == TypeSigKind.Array)
        {
            return false;
        }

        if (sig.IsValueTypeHint)
        {
            return true;
        }

        if (sig.Kind == TypeSigKind.Primitive)
        {
            return sig.FullName is not ("System.String" or "System.Object" or "System.Void");
        }

        if (sig.FullName is "System.Boolean" or "System.Byte" or "System.SByte" or "System.Char"
            or "System.Int16" or "System.UInt16" or "System.Int32" or "System.UInt32"
            or "System.Int64" or "System.UInt64" or "System.Single" or "System.Double"
            or "System.IntPtr" or "System.UIntPtr" or "System.Guid" or "System.DateTime"
            or "System.TimeSpan" or "System.Decimal" ||
            sig.FullName.StartsWith("System.ValueTuple", StringComparison.Ordinal) ||
            sig.FullName.StartsWith("System.Nullable`1", StringComparison.Ordinal))
        {
            return true;
        }

        var key = (sig.AssemblyName ?? string.Empty, sig.FullName);
        if (_valueTypeMemo.TryGetValue(key, out var cached))
        {
            return cached;
        }

        // Resolve first so Il2CppSystem.* blittable structs (Guid, DateTime) and enums (StringComparison)
        // whose BaseType is System.ValueType / System.Enum are recognized as CLR value types, while
        // non-blittable Il2CppSystem.ValueType heap-box wrappers (and unresolved Il2CppSystem.* refs) return false.
        var resolved = ResolveType(sig.AssemblyName, sig.FullName, out _);
        var isVal = resolved is not null
            ? resolved.BaseType?.FullName is "System.ValueType" or "System.Enum"
            : false;
        _valueTypeMemo[key] = isVal;
        return isVal;
    }

    public bool IsUnityEngineMessageHost(IndexedType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        var key = (type.Assembly.ShortAssemblyName, type.FullName);
        if (_unityMessageHostMemo.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var cur = type;
        var depth = 0;
        var result = false;
        while (cur is not null && depth++ < 24)
        {
            if (cur.FullName is "UnityEngine.MonoBehaviour"
                or "UnityEngine.ScriptableObject"
                or "UnityEngine.StateMachineBehaviour")
            {
                result = true;
                break;
            }

            if (cur.BaseType is null)
            {
                break;
            }

            cur = ResolveType(cur.BaseType.AssemblyName, cur.BaseType.FullName, out _);
        }

        _unityMessageHostMemo[key] = result;
        return result;
    }

    public bool AreTypesAssignableOrCompatibleForPatch(TypeSig declared, TypeSig expected)
    {
        ArgumentNullException.ThrowIfNull(declared);
        ArgumentNullException.ThrowIfNull(expected);

        declared = declared.UnwrapByRef();
        expected = expected.UnwrapByRef();

        // System.Object and System.IntPtr can accept any IL2CPP pointer/wrapper (PatchSignatureCheck.cs:88)
        if (declared.FullName is "System.Object" or "System.IntPtr")
        {
            return true;
        }

        // System.String <-> System.String (Il2CppDetourMethodPatcher converts IL2CPP strings to managed string)
        if (declared.FullName == expected.FullName &&
            !IsMismatchBetweenBclAndIl2Cpp(declared, expected))
        {
            if (declared.Kind != TypeSigKind.GenericInstantiation ||
                expected.Kind != TypeSigKind.GenericInstantiation)
            {
                return true;
            }

            if (declared.GenericArguments is { } dArgs &&
                expected.GenericArguments is { } eArgs &&
                dArgs.Count == eArgs.Count)
            {
                var isCovariantInterface = declared.FullName is
                    "System.Collections.Generic.IEnumerable`1" or
                    "System.Collections.Generic.IEnumerator`1" or
                    "System.Collections.Generic.IReadOnlyCollection`1" or
                    "System.Collections.Generic.IReadOnlyList`1" or
                    "Il2CppSystem.Collections.Generic.IEnumerable`1" or
                    "Il2CppSystem.Collections.Generic.IEnumerator`1" or
                    "Il2CppSystem.Collections.Generic.IReadOnlyCollection`1" or
                    "Il2CppSystem.Collections.Generic.IReadOnlyList`1";

                var allMatch = true;
                for (var i = 0; i < dArgs.Count; i++)
                {
                    var argOk = isCovariantInterface
                        ? AreTypesAssignableOrCompatibleForPatch(dArgs[i], eArgs[i])
                        : AreInvariantGenericTypeArgumentsCompatible(dArgs[i], eArgs[i]);
                    if (!argOk)
                    {
                        allMatch = false;
                        break;
                    }
                }
                if (allMatch)
                {
                    return true;
                }
            }

            // Same invariant generic type definition with incompatible type arguments (e.g. List<object> vs List<Item>)
            // is NEVER assignable in CLR — do not fall through to IsSubtypeOrImplements which checks raw type name!
            return false;
        }

        // Two CLR value types (e.g., enum / blittable struct stand-in) read identical bytes (PatchSignatureCheck.cs:91)
        if (IsClrValueType(declared) && IsClrValueType(expected))
        {
            return true;
        }

        // Unresolved open generic parameters (!0 / !!0)
        if (declared.Kind is TypeSigKind.TypeParameter or TypeSigKind.MethodParameter ||
            expected.Kind is TypeSigKind.TypeParameter or TypeSigKind.MethodParameter)
        {
            return true;
        }

        // Check inheritance / interface assignability in either direction (PatchSignatureCheck.cs:89)
        return IsSubtypeOrImplements(declared, expected) || IsSubtypeOrImplements(expected, declared);
    }

    private static bool AreInvariantGenericTypeArgumentsCompatible(TypeSig declaredArg, TypeSig expectedArg)
    {
        declaredArg = declaredArg.UnwrapByRef();
        expectedArg = expectedArg.UnwrapByRef();

        if (declaredArg.Kind is TypeSigKind.TypeParameter or TypeSigKind.MethodParameter ||
            expectedArg.Kind is TypeSigKind.TypeParameter or TypeSigKind.MethodParameter)
        {
            return true;
        }

        if (!string.Equals(declaredArg.FullName, expectedArg.FullName, StringComparison.Ordinal) ||
            IsMismatchBetweenBclAndIl2Cpp(declaredArg, expectedArg))
        {
            return false;
        }

        if (declaredArg.Kind == TypeSigKind.Array && expectedArg.Kind == TypeSigKind.Array &&
            declaredArg.ElementType is not null && expectedArg.ElementType is not null)
        {
            return AreInvariantGenericTypeArgumentsCompatible(declaredArg.ElementType, expectedArg.ElementType);
        }

        if (declaredArg.Kind == TypeSigKind.GenericInstantiation &&
            expectedArg.Kind == TypeSigKind.GenericInstantiation &&
            declaredArg.GenericArguments is { } dArgs &&
            expectedArg.GenericArguments is { } eArgs)
        {
            if (dArgs.Count != eArgs.Count)
            {
                return false;
            }

            for (var i = 0; i < dArgs.Count; i++)
            {
                if (!AreInvariantGenericTypeArgumentsCompatible(dArgs[i], eArgs[i]))
                {
                    return false;
                }
            }
        }

        return true;
    }

    public string FormatSharerDescription(MethodAddressEntry entry)
    {
        var asm = TryGetAssembly(entry.ShortAssemblyName);
        var method = asm?.FindMethodByMetadataToken(entry.MetadataToken);
        if (method is not null)
        {
            return $"{method.DeclaringType.FullName}.{method.Name}";
        }

        return $"{entry.ShortAssemblyName}!0x{entry.MetadataToken:X8}";
    }

    public void Dispose()
    {
        foreach (var kv in _loadedAssemblies)
        {
            kv.Value?.Dispose();
        }
        _loadedAssemblies.Clear();
    }

    private bool ComputeIsIl2CppObjectType(string? assemblyHint, string typeFullName, int depth)
    {
        if (depth > 24)
        {
            return false;
        }

        var resolved = ResolveType(assemblyHint, typeFullName, out var defAsm);
        if (resolved is null)
        {
            return false;
        }

        if (resolved.IsInterface)
        {
            if (defAsm is not null && GetAssemblyTier(defAsm.ShortAssemblyName) == AssemblyOriginTier.Interop)
            {
                return true;
            }

            foreach (var iface in resolved.Interfaces)
            {
                if (iface.FullName is "Il2CppInterop.Runtime.InteropTypes.IIl2CppObjectBase" ||
                    ComputeIsIl2CppObjectType(iface.AssemblyName, iface.FullName, depth + 1))
                {
                    return true;
                }
            }
            return false;
        }

        if (resolved.BaseType is null)
        {
            return false;
        }

        if (resolved.BaseType.FullName is "Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase"
            or "Il2CppSystem.Object"
            or "Il2CppSystem.ValueType")
        {
            return true;
        }

        return ComputeIsIl2CppObjectType(resolved.BaseType.AssemblyName, resolved.BaseType.FullName, depth + 1);
    }

    private bool IsSubtypeOrImplements(TypeSig sub, TypeSig super, int depth = 0)
    {
        if (depth > 24)
        {
            return false;
        }

        if (sub.FullName == super.FullName &&
            !IsMismatchBetweenBclAndIl2Cpp(sub, super))
        {
            return true;
        }

        var resolvedSub = ResolveType(sub.AssemblyName, sub.FullName, out _);
        if (resolvedSub is null)
        {
            return false;
        }

        IReadOnlyList<TypeSig>? subTypeArgs = sub.GenericArguments;

        if (resolvedSub.BaseType is not null)
        {
            var substitutedBase = resolvedSub.BaseType.Substitute(subTypeArgs, null);
            if (IsSubtypeOrImplements(substitutedBase, super, depth + 1))
            {
                return true;
            }
        }

        foreach (var iface in resolvedSub.Interfaces)
        {
            var substitutedIface = iface.Substitute(subTypeArgs, null);
            if (IsSubtypeOrImplements(substitutedIface, super, depth + 1))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsMismatchBetweenBclAndIl2Cpp(TypeSig a, TypeSig b)
    {
        var aIsIl2Cpp = a.FullName.StartsWith("Il2Cpp", StringComparison.Ordinal) ||
                        (a.AssemblyName?.StartsWith("Il2Cpp", StringComparison.OrdinalIgnoreCase) ?? false);
        var bIsIl2Cpp = b.FullName.StartsWith("Il2Cpp", StringComparison.Ordinal) ||
                        (b.AssemblyName?.StartsWith("Il2Cpp", StringComparison.OrdinalIgnoreCase) ?? false);
        return aIsIl2Cpp != bIsIl2Cpp;
    }

    private Dictionary<string, string> GetOrBuildInteropTypeDirectory()
    {
        if (_interopTypeToAssemblyMap is not null)
        {
            return _interopTypeToAssemblyMap;
        }

        lock (_fullTypeDirectoryLock)
        {
            return _interopTypeToAssemblyMap ??= BuildInteropTypeDirectory(includeNested: false);
        }
    }

    private Dictionary<string, string> GetOrBuildSuggestionTypeDirectory()
    {
        if (_suggestionTypeToAssemblyMap is not null)
        {
            return _suggestionTypeToAssemblyMap;
        }

        lock (_fullTypeDirectoryLock)
        {
            return _suggestionTypeToAssemblyMap ??= BuildInteropTypeDirectory(includeNested: true);
        }
    }

    private Dictionary<string, string> BuildInteropTypeDirectory(bool includeNested)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var reg in _interopPathsByShortName.Values)
        {
            // If already loaded into memory, reuse its type dictionary directly
            if (_loadedAssemblies.TryGetValue(reg.ShortName, out var loaded) && loaded is not null)
            {
                foreach (var typeName in loaded.AllTypeFullNames)
                {
                    map.TryAdd(typeName, loaded.ShortAssemblyName);
                }
                continue;
            }

            // Otherwise scan TypeDefinition names directly from the PE metadata stream without decoding attributes
            ScanTypeNamesOnly(reg.FilePath, reg.ShortName, map, includeNested);
        }

        return map;
    }

    private static void ScanTypeNamesOnly(
        string filePath,
        string fallbackShortName,
        Dictionary<string, string> map,
        bool includeNested)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var pe = new System.Reflection.PortableExecutable.PEReader(fs);
            if (!pe.HasMetadata)
            {
                return;
            }

            var mr = pe.GetMetadataReader();
            var shortName = mr.IsAssembly
                ? MethodAddressDb.NormalizeShortAssemblyName(mr.GetString(mr.GetAssemblyDefinition().Name))
                : fallbackShortName;

            foreach (var tdHandle in mr.TypeDefinitions)
            {
                var td = mr.GetTypeDefinition(tdHandle);
                var isNested = !td.GetDeclaringType().IsNil;
                if (isNested && !includeNested)
                {
                    continue;
                }

                var name = mr.GetString(td.Name);
                if (name == "<Module>")
                {
                    continue;
                }

                string fullName;
                if (isNested)
                {
                    fullName = MetadataNameHelper.GetTypeDefinitionFullName(mr, tdHandle);
                }
                else
                {
                    var ns = mr.GetString(td.Namespace);
                    fullName = string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
                }

                map.TryAdd(fullName, shortName);
            }
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or InvalidDataException)
        {
            // Ignore unreadable non-managed DLLs in interop directory
        }
    }

    private static string ExtractTopLevelLookupKey(string fullName)
    {
        var plusIdx = fullName.IndexOf('+', StringComparison.Ordinal);
        return plusIdx >= 0 ? fullName[..plusIdx] : fullName;
    }

    private static void CollectDlls(
        string directory,
        SearchOption searchOption,
        AssemblyOriginTier tier,
        List<RegisteredAssemblyPath> destination)
    {
        foreach (var file in Directory.EnumerateFiles(directory, "*.dll", searchOption))
        {
            var shortName = Path.GetFileNameWithoutExtension(file);
            if (string.IsNullOrWhiteSpace(shortName) || !HasEcma335Metadata(file))
            {
                continue;
            }
            destination.Add(new RegisteredAssemblyPath(shortName, file, tier));
        }
    }

    private static bool HasEcma335Metadata(string filePath)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (fs.Length < 64)
            {
                return false;
            }

            using var pe = new System.Reflection.PortableExecutable.PEReader(fs);
            return pe.HasMetadata;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidDataException)
        {
            return false;
        }
    }
}
