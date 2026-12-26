using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace SptIl2CppDoctor.Core.Tests.TestHelpers;

internal static class SyntheticAssemblyCompiler
{
    private static readonly Lazy<IReadOnlyList<MetadataReference>> CoreBclReferences = new(() =>
    {
        var trusted = (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string) ?? string.Empty;
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "System.Runtime.dll",
            "System.Private.CoreLib.dll",
            "System.Console.dll",
            "System.Collections.dll",
            "System.Linq.dll",
            "System.Reflection.dll",
            "netstandard.dll",
        };

        var refs = new List<MetadataReference>();
        foreach (var path in trusted.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (wanted.Contains(Path.GetFileName(path)))
            {
                refs.Add(MetadataReference.CreateFromFile(path));
            }
        }
        return refs;
    });

    public static byte[] CompileToBytes(
        string assemblyName,
        string csharpSource,
        IEnumerable<byte[]>? additionalAssemblyBytes = null,
        bool emitReferenceAssemblyOnly = false,
        ImmutableArray<byte> cryptoPublicKey = default)
    {
        var syntaxTree = CSharpSyntaxTree.ParseText(
            csharpSource,
            new CSharpParseOptions(LanguageVersion.Preview));

        var refs = new List<MetadataReference>(CoreBclReferences.Value);
        if (additionalAssemblyBytes is not null)
        {
            foreach (var dep in additionalAssemblyBytes)
            {
                refs.Add(MetadataReference.CreateFromImage(dep));
            }
        }

        var compilation = CSharpCompilation.Create(
            assemblyName: assemblyName,
            syntaxTrees: [syntaxTree],
            references: refs,
            options: new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                optimizationLevel: OptimizationLevel.Release,
                allowUnsafe: false,
                cryptoPublicKey: cryptoPublicKey,
                publicSign: !cryptoPublicKey.IsDefaultOrEmpty));

        using var peStream = new MemoryStream();
        var emitOptions = emitReferenceAssemblyOnly
            ? new Microsoft.CodeAnalysis.Emit.EmitOptions(metadataOnly: true, includePrivateMembers: false)
            : null;
        var result = compilation.Emit(peStream, options: emitOptions);
        if (!result.Success)
        {
            var errors = string.Join(
                Environment.NewLine,
                result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
            throw new InvalidOperationException($"Failed to compile synthetic assembly '{assemblyName}':{Environment.NewLine}{errors}");
        }

        return peStream.ToArray();
    }

    public static string WriteAssembly(string directory, string assemblyName, string csharpSource, IEnumerable<byte[]>? deps = null)
    {
        Directory.CreateDirectory(directory);
        var bytes = CompileToBytes(assemblyName, csharpSource, deps);
        var path = Path.Combine(directory, $"{assemblyName}.dll");
        File.WriteAllBytes(path, bytes);
        return path;
    }
}
