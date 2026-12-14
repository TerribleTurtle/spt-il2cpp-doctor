using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using SptIl2CppDoctor.Core.Models;

namespace SptIl2CppDoctor.Core.Metadata;

internal sealed record PinnedBaselineComponent(
    string PackageId,
    string LocalRelativePath,
    string BaselineVersion);

public static class UpstreamBaselineChecker
{
    internal const string EmbeddedBaselineResourceName = "SptIl2CppDoctor.Core.upstream-baseline.json";

    private static readonly string[] CheckedPackageIds =
    [
        "Il2CppInterop.Runtime",
        "BepInEx.Unity.IL2CPP",
    ];

    private static readonly Lazy<PinnedBaselineComponent[]> EmbeddedPinnedComponents = new(
        LoadEmbeddedBaseline,
        LazyThreadSafetyMode.ExecutionAndPublication);

    internal static IReadOnlyList<PinnedBaselineComponent> PinnedComponents => EmbeddedPinnedComponents.Value;

    public static UpstreamBaselineDrift CheckDirectory(string? spt5Dir) =>
        CheckDirectory(spt5Dir, PinnedComponents);

    internal static UpstreamBaselineDrift CheckDirectory(
        string? spt5Dir,
        IReadOnlyList<PinnedBaselineComponent> pinnedComponents)
    {
        ArgumentNullException.ThrowIfNull(pinnedComponents);

        if (string.IsNullOrWhiteSpace(spt5Dir) ||
            !Directory.Exists(spt5Dir) ||
            pinnedComponents.Count == 0)
        {
            return UpstreamBaselineDrift.Empty;
        }

        List<UpstreamBaselineComponentDrift>? drifted = null;

        foreach (var pinned in pinnedComponents)
        {
            if (string.IsNullOrWhiteSpace(pinned.LocalRelativePath) ||
                string.IsNullOrWhiteSpace(pinned.BaselineVersion))
            {
                continue;
            }

            var dllPath = CombineRelativePath(spt5Dir, pinned.LocalRelativePath);
            if (!File.Exists(dllPath))
            {
                continue;
            }

            if (!TryReadAssemblyInformationalVersion(dllPath, out var rawInformationalVersion) ||
                string.IsNullOrWhiteSpace(rawInformationalVersion))
            {
                continue;
            }

            var localSemVer = StripBuildMetadata(rawInformationalVersion);
            var baselineSemVer = StripBuildMetadata(pinned.BaselineVersion);
            if (!TryCompareSemVer(localSemVer, baselineSemVer, out var comparison) || comparison == 0)
            {
                continue;
            }

            var relation = comparison < 0
                ? UpstreamVersionRelation.OlderThanBaseline
                : UpstreamVersionRelation.NewerThanBaseline;

            drifted ??= new List<UpstreamBaselineComponentDrift>(pinnedComponents.Count);
            drifted.Add(new UpstreamBaselineComponentDrift(
                PackageId: pinned.PackageId,
                LocalRelativePath: pinned.LocalRelativePath,
                BaselineVersion: baselineSemVer,
                LocalVersion: localSemVer,
                Relation: relation));
        }

        return drifted is { Count: > 0 }
            ? new UpstreamBaselineDrift(drifted)
            : UpstreamBaselineDrift.Empty;
    }

    internal static bool TryReadAssemblyInformationalVersion(string dllPath, out string? informationalVersion)
    {
        informationalVersion = null;
        if (string.IsNullOrWhiteSpace(dllPath) || !File.Exists(dllPath))
        {
            return false;
        }

        try
        {
            using var fs = new FileStream(dllPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var fileLength = fs.Length;
            if (fileLength < 64)
            {
                return false;
            }

            using var peReader = new PEReader(fs);
            if (!peReader.HasMetadata || peReader.PEHeaders.CorHeader is not { } corHeader)
            {
                return false;
            }

            foreach (var section in peReader.PEHeaders.SectionHeaders)
            {
                if (section.SizeOfRawData > 0 &&
                    (section.PointerToRawData < 0 || (long)section.PointerToRawData + section.SizeOfRawData > fileLength))
                {
                    return false;
                }
            }

            var metaDir = corHeader.MetadataDirectory;
            if (metaDir.Size <= 0 ||
                !peReader.PEHeaders.TryGetDirectoryOffset(metaDir, out var metaOffset) ||
                metaOffset < 0 ||
                (long)metaOffset + metaDir.Size > fileLength)
            {
                return false;
            }

            var mr = peReader.GetMetadataReader();
            if (!mr.IsAssembly)
            {
                return false;
            }

            foreach (var caHandle in mr.GetAssemblyDefinition().GetCustomAttributes())
            {
                var ca = mr.GetCustomAttribute(caHandle);
                if (!IsAssemblyInformationalVersionAttribute(mr, ca.Constructor))
                {
                    continue;
                }

                if (TryDecodeSingleStringAttribute(mr, ca.Value, out var value) &&
                    !string.IsNullOrWhiteSpace(value))
                {
                    informationalVersion = value.Trim();
                    return true;
                }
            }

            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidDataException)
        {
            return false;
        }
    }

    public static bool TryCompareSemVer(string? left, string? right, out int comparison)
    {
        comparison = 0;
        if (!TryParseSemVer(left, out var parsedLeft) || !TryParseSemVer(right, out var parsedRight))
        {
            return false;
        }

        comparison = CompareParsedSemVer(parsedLeft, parsedRight);
        return true;
    }

    private static PinnedBaselineComponent[] LoadEmbeddedBaseline()
    {
        using var stream = typeof(UpstreamBaselineChecker).Assembly
            .GetManifestResourceStream(EmbeddedBaselineResourceName)
            ?? throw new InvalidOperationException(
                $"Embedded upstream baseline resource '{EmbeddedBaselineResourceName}' was not found.");

        using var doc = JsonDocument.Parse(stream);
        if (!doc.RootElement.TryGetProperty("nuget", out var nuget) ||
            !nuget.TryGetProperty("packages", out var packages) ||
            packages.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Embedded upstream-baseline.json is missing 'nuget.packages' array.");
        }

        var byId = new Dictionary<string, PinnedBaselineComponent>(StringComparer.OrdinalIgnoreCase);
        foreach (var pkg in packages.EnumerateArray())
        {
            var id = pkg.TryGetProperty("id", out var idProp) ? idProp.GetString() : null;
            var latestVersion = pkg.TryGetProperty("latestVersion", out var verProp) ? verProp.GetString() : null;
            var localRelPath = pkg.TryGetProperty("localRelativePath", out var relProp) ? relProp.GetString() : null;

            if (string.IsNullOrWhiteSpace(id) ||
                string.IsNullOrWhiteSpace(latestVersion) ||
                string.IsNullOrWhiteSpace(localRelPath))
            {
                continue;
            }

            byId[id.Trim()] = new PinnedBaselineComponent(
                PackageId: id.Trim(),
                LocalRelativePath: localRelPath.Trim(),
                BaselineVersion: latestVersion.Trim());
        }

        var ordered = new List<PinnedBaselineComponent>(CheckedPackageIds.Length);
        foreach (var packageId in CheckedPackageIds)
        {
            if (byId.TryGetValue(packageId, out var component))
            {
                ordered.Add(component);
            }
        }

        return [.. ordered];
    }

    private static string CombineRelativePath(string rootDir, string relativePath)
    {
        var segments = relativePath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        var current = rootDir;
        foreach (var seg in segments)
        {
            current = Path.Combine(current, seg);
        }

        return current;
    }

    private static bool IsAssemblyInformationalVersionAttribute(MetadataReader mr, EntityHandle constructorHandle)
    {
        string? ns = null;
        string? name = null;

        if (constructorHandle.Kind == HandleKind.MemberReference)
        {
            var ctorRef = mr.GetMemberReference((MemberReferenceHandle)constructorHandle);
            if (ctorRef.Parent.Kind == HandleKind.TypeReference)
            {
                var tr = mr.GetTypeReference((TypeReferenceHandle)ctorRef.Parent);
                ns = mr.GetString(tr.Namespace);
                name = mr.GetString(tr.Name);
            }
            else if (ctorRef.Parent.Kind == HandleKind.TypeDefinition)
            {
                var td = mr.GetTypeDefinition((TypeDefinitionHandle)ctorRef.Parent);
                ns = mr.GetString(td.Namespace);
                name = mr.GetString(td.Name);
            }
        }
        else if (constructorHandle.Kind == HandleKind.MethodDefinition)
        {
            var ctorDef = mr.GetMethodDefinition((MethodDefinitionHandle)constructorHandle);
            var declType = ctorDef.GetDeclaringType();
            if (!declType.IsNil)
            {
                var td = mr.GetTypeDefinition(declType);
                ns = mr.GetString(td.Namespace);
                name = mr.GetString(td.Name);
            }
        }

        return string.Equals(name, "AssemblyInformationalVersionAttribute", StringComparison.Ordinal) &&
               string.Equals(ns, "System.Reflection", StringComparison.Ordinal);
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

    private static string StripBuildMetadata(string rawVersion)
    {
        var trimmed = rawVersion.Trim();
        var plusIdx = trimmed.IndexOf('+', StringComparison.Ordinal);
        return plusIdx >= 0 ? trimmed[..plusIdx].Trim() : trimmed;
    }

    private readonly record struct ParsedSemVer(
        int Major,
        int Minor,
        int Patch,
        string[]? PreReleaseIdentifiers);

    private static bool TryParseSemVer(string? raw, out ParsedSemVer parsed)
    {
        parsed = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var withoutBuild = StripBuildMetadata(raw);
        if (string.IsNullOrEmpty(withoutBuild))
        {
            return false;
        }

        string corePart;
        string? preReleasePart = null;
        var dashIdx = withoutBuild.IndexOf('-', StringComparison.Ordinal);
        if (dashIdx >= 0)
        {
            corePart = withoutBuild[..dashIdx];
            preReleasePart = withoutBuild[(dashIdx + 1)..];
            if (string.IsNullOrEmpty(preReleasePart))
            {
                return false;
            }
        }
        else
        {
            corePart = withoutBuild;
        }

        var coreSegments = corePart.Split('.');
        if (coreSegments.Length != 3 ||
            !TryParseNonNegativeInt(coreSegments[0], out var major) ||
            !TryParseNonNegativeInt(coreSegments[1], out var minor) ||
            !TryParseNonNegativeInt(coreSegments[2], out var patch))
        {
            return false;
        }

        string[]? preReleaseIds = null;
        if (preReleasePart is not null)
        {
            preReleaseIds = preReleasePart.Split('.');
            foreach (var id in preReleaseIds)
            {
                if (string.IsNullOrEmpty(id))
                {
                    return false;
                }

                foreach (var ch in id)
                {
                    if (!char.IsAsciiLetterOrDigit(ch) && ch != '-')
                    {
                        return false;
                    }
                }
            }
        }

        parsed = new ParsedSemVer(major, minor, patch, preReleaseIds);
        return true;
    }

    private static bool TryParseNonNegativeInt(string segment, out int value)
    {
        value = 0;
        if (string.IsNullOrEmpty(segment))
        {
            return false;
        }

        foreach (var ch in segment)
        {
            if (!char.IsAsciiDigit(ch))
            {
                return false;
            }
        }

        return int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static int CompareParsedSemVer(ParsedSemVer left, ParsedSemVer right)
    {
        var cmp = left.Major.CompareTo(right.Major);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = left.Minor.CompareTo(right.Minor);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = left.Patch.CompareTo(right.Patch);
        if (cmp != 0)
        {
            return cmp;
        }

        var leftPre = left.PreReleaseIdentifiers;
        var rightPre = right.PreReleaseIdentifiers;

        if (leftPre is null && rightPre is null)
        {
            return 0;
        }

        if (leftPre is null)
        {
            return 1;
        }

        if (rightPre is null)
        {
            return -1;
        }

        var minLen = Math.Min(leftPre.Length, rightPre.Length);
        for (var i = 0; i < minLen; i++)
        {
            var lId = leftPre[i];
            var rId = rightPre[i];
            var lNumeric = IsAllAsciiDigits(lId);
            var rNumeric = IsAllAsciiDigits(rId);

            if (lNumeric && rNumeric)
            {
                cmp = CompareNumericIdentifiers(lId, rId);
            }
            else if (lNumeric != rNumeric)
            {
                cmp = lNumeric ? -1 : 1;
            }
            else
            {
                cmp = string.CompareOrdinal(lId, rId);
            }

            if (cmp != 0)
            {
                return cmp;
            }
        }

        return leftPre.Length.CompareTo(rightPre.Length);
    }

    private static bool IsAllAsciiDigits(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        foreach (var ch in value)
        {
            if (!char.IsAsciiDigit(ch))
            {
                return false;
            }
        }

        return true;
    }

    private static int CompareNumericIdentifiers(string left, string right)
    {
        var leftTrimmed = left.AsSpan().TrimStart('0');
        var rightTrimmed = right.AsSpan().TrimStart('0');

        var lenCmp = leftTrimmed.Length.CompareTo(rightTrimmed.Length);
        return lenCmp != 0 ? lenCmp : leftTrimmed.SequenceCompareTo(rightTrimmed);
    }
}
