using SptIl2CppDoctor.Core.Models;

namespace SptIl2CppDoctor.Core.Formatting;

public static class TextReportRenderer
{
    private const string AnsiReset = "\u001b[0m";
    private const string AnsiBold = "\u001b[1m";
    private const string AnsiDim = "\u001b[2m";
    private const string AnsiRed = "\u001b[31m";
    private const string AnsiGreen = "\u001b[32m";
    private const string AnsiYellow = "\u001b[33m";
    private const string AnsiCyan = "\u001b[36m";

    public static bool ShouldUseAnsiColor(
        TextWriter writer,
        bool? isLiveConsoleOut = null,
        bool? isOutputRedirected = null,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        ArgumentNullException.ThrowIfNull(writer);

        var liveOut = isLiveConsoleOut ?? ReferenceEquals(writer, Console.Out);
        if (!liveOut)
        {
            return false;
        }

        var redirected = isOutputRedirected ?? Console.IsOutputRedirected;
        if (redirected)
        {
            return false;
        }

        var getEnv = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        if (!string.IsNullOrEmpty(getEnv("NO_COLOR")))
        {
            return false;
        }

        if (string.Equals(getEnv("TERM"), "dumb", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    public static void Render(
        DoctorReport report,
        TextWriter writer,
        bool full = false,
        string? baseDirectory = null,
        bool? useAnsi = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        var ansi = useAnsi ?? ShouldUseAnsiColor(writer);
        var rootDir = ReportFormatter.ResolveEffectiveRootDirectory(report, baseDirectory);

        writer.WriteLine(Style($"spt-il2cpp-doctor v{report.ToolVersion} :: {report.Command}", AnsiBold, ansi));
        writer.WriteLine($"Scanned targets: {report.ScannedAssemblies.Count}");
        var (checkScope, isDegradedScope) = ReportFormatter.BuildCheckScopeSummary(report);
        writer.WriteLine($"Check scope: {Style(checkScope, AnsiYellow, ansi && isDegradedScope)}");

        if (ReportFormatter.BuildUpstreamBaselineNotice(report.UpstreamBaseline) is { } baselineNotice)
        {
            writer.WriteLine($"Upstream baseline: {Style(baselineNotice, AnsiYellow, ansi)}");
        }

        foreach (var freshnessNotice in report.FreshnessNotices)
        {
            writer.WriteLine($"Notice: {Style(freshnessNotice, AnsiYellow, ansi)}");
        }

        if (report.PatchResolution is { } pr)
        {
            writer.WriteLine($"Patch resolution: {ReportFormatter.BuildPatchResolutionSummary(pr, report.Capabilities)}");
        }

        writer.WriteLine(
            $"Summary: errors={report.ErrorCount}, warnings={report.WarningCount}, info={report.InfoCount} | " +
            $"ConfirmedTrap={report.ConfirmedTrapCount}, ApiDiffHandoff={report.ApiDiffHandoffCount}, ManualCheck={report.ManualCheckCount}");

        if (ReportFormatter.BuildMultiAssemblySummaryLine(report) is { } assemblySummary)
        {
            writer.WriteLine($"Assemblies: {assemblySummary}");
        }

        if (ReportFormatter.BuildTopRulesSummary(report) is { } rulesSummary)
        {
            writer.WriteLine($"Rules: {rulesSummary}");
        }

        if (report.BaselinedDiagnosticsCount > 0)
        {
            writer.WriteLine(
                Style($"Baseline: {report.BaselinedDiagnosticsCount} existing diagnostic(s) suppressed by --baseline.", AnsiDim, ansi));
        }

        if (report.SuppressedInSourceCount > 0)
        {
            writer.WriteLine(
                Style($"Suppressed in source: {report.SuppressedInSourceCount} diagnostic(s) waived via #pragma/[SuppressMessage].", AnsiDim, ansi));
        }

        if (report.FilteredOutDiagnostics > 0 && (report.Diagnostics.Count > 0 || report.OmittedDiagnostics > 0))
        {
            writer.WriteLine(
                Style($"Filter: {report.FilteredOutDiagnostics} other diagnostic(s) hidden by --certainty/--rule/--exclude-rule.", AnsiDim, ansi));
        }

        if (report.Diagnostics.Count == 0)
        {
            if (report.OmittedDiagnostics > 0)
            {
                writer.WriteLine(
                    $"0 of {report.TotalDiagnostics} matching diagnostic(s) shown (--limit 0 summary-only; {report.OmittedDiagnostics} omitted).");
            }
            else if (report.FilteredOutDiagnostics > 0)
            {
                writer.WriteLine(
                    $"0 matching diagnostic(s) shown ({report.FilteredOutDiagnostics} other diagnostic(s) hidden by --certainty/--rule/--exclude-rule).");
            }
            else if (report.BaselinedDiagnosticsCount > 0)
            {
                writer.WriteLine(
                    $"0 new diagnostic(s) ({report.BaselinedDiagnosticsCount} existing diagnostic(s) matched --baseline).");
            }
            else
            {
                writer.WriteLine("No diagnostics reported.");
            }
        }
        else
        {
            foreach (var certainty in ReportFormatter.DisplayCertaintyOrder)
            {
                var group = report.Diagnostics
                    .Where(d => d.Certainty == certainty)
                    .ToList();
                if (group.Count == 0)
                {
                    continue;
                }

                writer.WriteLine();
                var heading = $"=== {ReportFormatter.GetCertaintyHeadingTitle(certainty)} ({group.Count}) ===";
                writer.WriteLine(Style(heading, GetCertaintyAnsiColor(certainty), ansi));

                var cap = !full && certainty == DiagnosticCertainty.ApiDiffHandoff
                    ? ReportFormatter.DefaultApiDiffHandoffCap
                    : group.Count;
                var visibleCount = Math.Min(cap, group.Count);

                for (var i = 0; i < visibleCount; i++)
                {
                    if (i > 0)
                    {
                        writer.WriteLine();
                    }

                    var d = group[i];
                    var source = ReportFormatter.FormatSymbol(d.SourceType, d.SourceMember);
                    var target = ReportFormatter.FormatSymbol(d.TargetType, d.TargetMember, d.TargetAssembly);
                    var context = ReportFormatter.BuildContextLabel(d.AssemblyName, source, target);

                    var badge = Style($"[{d.Severity}][{d.Certainty}] {d.RuleId}", GetSeverityAnsiColor(d.Severity), ansi);
                    writer.WriteLine($"{badge}: {d.Message} ({context})");

                    if (ReportFormatter.FormatClickableLocation(d, rootDir) is { } location)
                    {
                        writer.WriteLine($"  {Style($"at {location}", AnsiDim, ansi)}");
                    }

                    if (!string.IsNullOrWhiteSpace(d.RecommendedFix))
                    {
                        writer.WriteLine($"  {Style("Fix:", AnsiGreen, ansi)} {d.RecommendedFix}");
                    }
                }

                if (visibleCount < group.Count)
                {
                    var omitted = group.Skip(visibleCount).ToList();
                    var ruleCounts = ReportFormatter.BuildOmittedPerRuleSummary(omitted);
                    writer.WriteLine(
                        $"  ... {omitted.Count} more ApiDiffHandoff diagnostic(s) omitted ({ruleCounts}); " +
                        "pass --full or --format json to view all.");
                }
            }

            if (report.OmittedDiagnostics > 0)
            {
                writer.WriteLine();
                writer.WriteLine(
                    $"Showing {report.ReturnedDiagnostics} of {report.TotalDiagnostics} matching diagnostic(s) " +
                    $"(--limit omitted {report.OmittedDiagnostics} diagnostic(s)).");
            }
        }

        var (status, next) = ReportFormatter.BuildStatusAndNextFooter(report);
        writer.WriteLine();
        var isCautionClean = report.TotalDiagnostics == 0 && (report.FilteredOutDiagnostics > 0 || isDegradedScope);
        var statusColor = report.ConfirmedTrapCount > 0
            ? AnsiRed
            : report.ApiDiffHandoffCount > 0 || isCautionClean
                ? AnsiYellow
                : AnsiGreen;
        writer.WriteLine($"{Style("Status:", statusColor, ansi)} {status}");
        writer.WriteLine($"{Style("Next:", AnsiCyan, ansi)} {next}");
        if (report.Diagnostics.Count > 0)
        {
            var sampleRuleId = report.Diagnostics[0].RuleId;
            writer.WriteLine(Style($"Tip: run 'spt-il2cpp-doctor explain {sampleRuleId}' for Before/After C# fix guidance.", AnsiDim, ansi));
        }
    }

    private static string Style(string text, string ansiCode, bool enabled) =>
        enabled ? $"{ansiCode}{text}{AnsiReset}" : text;

    private static string GetSeverityAnsiColor(DiagnosticSeverity severity) =>
        severity switch
        {
            DiagnosticSeverity.Error => AnsiRed,
            DiagnosticSeverity.Warning => AnsiYellow,
            _ => AnsiCyan,
        };

    private static string GetCertaintyAnsiColor(DiagnosticCertainty certainty) =>
        certainty switch
        {
            DiagnosticCertainty.ConfirmedTrap => AnsiRed,
            DiagnosticCertainty.ApiDiffHandoff => AnsiYellow,
            _ => AnsiCyan,
        };
}
