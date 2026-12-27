using SptIl2CppDoctor.Core.Models;

namespace SptIl2CppDoctor.Core.Formatting;

public static class MarkdownReportRenderer
{
    public static void Render(
        DoctorReport report,
        TextWriter writer,
        bool full = false,
        string? baseDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        var rootDir = ReportFormatter.ResolveEffectiveRootDirectory(report, baseDirectory);

        writer.WriteLine($"# spt-il2cpp-doctor Report — `{report.Command}` (`v{report.ToolVersion}`)");
        writer.WriteLine();
        writer.WriteLine($"- **Scanned targets:** {report.ScannedAssemblies.Count}");
        var (checkScope, _) = ReportFormatter.BuildCheckScopeSummary(report);
        writer.WriteLine($"- **Check scope:** {checkScope}");

        if (ReportFormatter.BuildUpstreamBaselineNotice(report.UpstreamBaseline) is { } baselineNotice)
        {
            writer.WriteLine($"- **Upstream baseline:** {baselineNotice}");
        }

        foreach (var freshnessNotice in report.FreshnessNotices)
        {
            writer.WriteLine($"- **Notice:** {freshnessNotice}");
        }

        if (report.PatchResolution is { } pr)
        {
            writer.WriteLine($"- **Patch resolution:** {ReportFormatter.BuildPatchResolutionSummary(pr, report.Capabilities)}");
        }

        writer.WriteLine(
            $"- **Summary:** errors={report.ErrorCount}, warnings={report.WarningCount}, info={report.InfoCount} | " +
            $"ConfirmedTrap={report.ConfirmedTrapCount}, ApiDiffHandoff={report.ApiDiffHandoffCount}, ManualCheck={report.ManualCheckCount}");

        if (ReportFormatter.BuildMultiAssemblySummaryLine(report) is { } assemblySummary)
        {
            writer.WriteLine($"- **Assemblies:** {assemblySummary}");
        }

        if (ReportFormatter.BuildTopRulesSummary(report) is { } rulesSummary)
        {
            writer.WriteLine($"- **Rules:** {rulesSummary}");
        }

        if (report.BaselinedDiagnosticsCount > 0)
        {
            writer.WriteLine(
                $"- **Baseline:** {report.BaselinedDiagnosticsCount} existing diagnostic(s) suppressed by `--baseline`.");
        }

        if (report.SuppressedInSourceCount > 0)
        {
            writer.WriteLine(
                $"- **Suppressed in source:** {report.SuppressedInSourceCount} diagnostic(s) waived via `#pragma`/`[SuppressMessage]`.");
        }

        if (report.FilteredOutDiagnostics > 0 && (report.Diagnostics.Count > 0 || report.OmittedDiagnostics > 0))
        {
            writer.WriteLine(
                $"- **Filter:** {report.FilteredOutDiagnostics} other diagnostic(s) hidden by `--certainty`/`--rule`/`--exclude-rule`.");
        }

        if (report.Diagnostics.Count == 0)
        {
            writer.WriteLine();
            if (report.OmittedDiagnostics > 0)
            {
                writer.WriteLine(
                    $"*0 of {report.TotalDiagnostics} matching diagnostic(s) shown (`--limit 0` summary-only; {report.OmittedDiagnostics} omitted).*");
            }
            else if (report.FilteredOutDiagnostics > 0)
            {
                writer.WriteLine(
                    $"*0 matching diagnostic(s) shown ({report.FilteredOutDiagnostics} other diagnostic(s) hidden by `--certainty`/`--rule`/`--exclude-rule`).*");
            }
            else if (report.BaselinedDiagnosticsCount > 0)
            {
                writer.WriteLine(
                    $"*0 new diagnostic(s) ({report.BaselinedDiagnosticsCount} existing diagnostic(s) matched `--baseline`).*");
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
                writer.WriteLine($"## {ReportFormatter.GetCertaintyHeadingTitle(certainty)} ({group.Count})");
                writer.WriteLine();

                var cap = !full && certainty == DiagnosticCertainty.ApiDiffHandoff
                    ? ReportFormatter.DefaultApiDiffHandoffCap
                    : group.Count;
                var visibleCount = Math.Min(cap, group.Count);

                for (var i = 0; i < visibleCount; i++)
                {
                    var d = group[i];
                    var source = ReportFormatter.FormatSymbol(d.SourceType, d.SourceMember);
                    var target = ReportFormatter.FormatSymbol(d.TargetType, d.TargetMember, d.TargetAssembly);
                    var context = ReportFormatter.BuildContextLabel(d.AssemblyName, source, target);
                    var locationPart = ReportFormatter.FormatClickableLocation(d, rootDir) is { } loc
                        ? $" — `{loc}`"
                        : string.Empty;

                    writer.WriteLine($"- **[{d.Severity}][{d.Certainty}] `{d.RuleId}`**{locationPart} (`{context}`)");
                    writer.WriteLine($"  - {d.Message}");
                    if (!string.IsNullOrWhiteSpace(d.RecommendedFix))
                    {
                        writer.WriteLine($"  - **Fix:** {d.RecommendedFix}");
                    }
                }

                if (visibleCount < group.Count)
                {
                    var omitted = group.Skip(visibleCount).ToList();
                    var ruleCounts = ReportFormatter.BuildOmittedPerRuleSummary(omitted);
                    writer.WriteLine(
                        $"- *... {omitted.Count} more `ApiDiffHandoff` diagnostic(s) omitted ({ruleCounts}); " +
                        "pass `--full` or `--format json` to view all.*");
                }
            }

            if (report.OmittedDiagnostics > 0)
            {
                writer.WriteLine();
                writer.WriteLine(
                    $"*Showing {report.ReturnedDiagnostics} of {report.TotalDiagnostics} matching diagnostic(s) " +
                    $"(`--limit` omitted {report.OmittedDiagnostics} diagnostic(s)).*");
            }
        }

        var (status, next) = ReportFormatter.BuildStatusAndNextFooter(report);
        writer.WriteLine();
        writer.WriteLine($"**Status:** {status}");
        writer.WriteLine($"**Next:** {next}");
        if (report.Diagnostics.Count > 0)
        {
            var sampleRuleId = report.Diagnostics[0].RuleId;
            writer.WriteLine($"> Tip: run `spt-il2cpp-doctor explain {sampleRuleId}` for Before/After C# fix guidance.");
        }
    }
}
