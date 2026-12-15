using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace SptIl2CppDoctor.Analyzers;

internal enum CoexistenceMode
{
    Auto = 0,
    Full = 1,
    Defer = 2,
}

internal static class CoexistencePolicy
{
    public const string CoexistenceModeBuildProperty = "build_property.SptIl2CppDoctorCoexistenceMode";
    public const string UpstreamGameClassAttributeMetadataName = "SPTushonka.GameClasses.GameClassAttribute";

    public static CoexistenceMode ResolveMode(AnalyzerOptions? options)
    {
        if (options?.AnalyzerConfigOptionsProvider?.GlobalOptions is { } globalOptions &&
            globalOptions.TryGetValue(CoexistenceModeBuildProperty, out var rawValue) &&
            !string.IsNullOrWhiteSpace(rawValue))
        {
            var trimmed = rawValue.Trim();
            if (string.Equals(trimmed, "full", StringComparison.OrdinalIgnoreCase))
            {
                return CoexistenceMode.Full;
            }

            if (string.Equals(trimmed, "defer", StringComparison.OrdinalIgnoreCase))
            {
                return CoexistenceMode.Defer;
            }

            if (string.Equals(trimmed, "auto", StringComparison.OrdinalIgnoreCase))
            {
                return CoexistenceMode.Auto;
            }
        }

        return CoexistenceMode.Auto;
    }

    public static bool ShouldDeferOverlappingRules(Compilation compilation, AnalyzerOptions? options)
    {
        if (compilation is null)
        {
            throw new ArgumentNullException(nameof(compilation));
        }

        return ResolveMode(options) switch
        {
            CoexistenceMode.Full => false,
            CoexistenceMode.Defer => true,
            _ => compilation.GetTypeByMetadataName(UpstreamGameClassAttributeMetadataName) is not null,
        };
    }

    public static bool ShouldDeferOverlappingRules(CompilationStartAnalysisContext context)
    {
        if (context is null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        return ShouldDeferOverlappingRules(context.Compilation, context.Options);
    }
}
