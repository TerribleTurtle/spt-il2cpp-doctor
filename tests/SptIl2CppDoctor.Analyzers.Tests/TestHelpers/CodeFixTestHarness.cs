using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace SptIl2CppDoctor.Analyzers.Tests.TestHelpers;

internal static class CodeFixTestHarness
{
    public static async Task<string> ApplySingleFixAsync(
        string source,
        DiagnosticAnalyzer analyzer,
        CodeFixProvider fixProvider,
        IEnumerable<MetadataReference>? extraReferences = null,
        int diagnosticIndex = 0,
        int expectedRemainingAnalyzerDiagnostics = 0,
        IReadOnlyDictionary<string, string>? globalOptions = null,
        IReadOnlyList<string>? extraSources = null)
    {
        IReadOnlyList<string> allSources = extraSources is { Count: > 0 }
            ? [source, .. extraSources]
            : [source];
        using var workspace = CreateWorkspace(allSources, extraReferences, globalOptions, out var projectId, out var documentIds);
        var solution = workspace.CurrentSolution;
        var project = solution.GetProject(projectId)!;
        var document = solution.GetDocument(documentIds[0])!;

        var initialCompilation = (CSharpCompilation)(await project.GetCompilationAsync().ConfigureAwait(false))!;
        AssertZeroSyntaxDiagnostics(initialCompilation, "before CodeFix");

        var initialAnalyzerDiagnostics = (await AnalyzerTestHarness.RunAnalyzersAsync(
                initialCompilation,
                [analyzer],
                globalOptions: globalOptions).ConfigureAwait(false))
            .Where(d => fixProvider.FixableDiagnosticIds.Contains(d.Id))
            .OrderBy(static d => d.Location.SourceSpan.Start)
            .ToArray();

        Assert.True(
            initialAnalyzerDiagnostics.Length > diagnosticIndex,
            $"Expected at least {diagnosticIndex + 1} fixable diagnostic(s) for [{string.Join(", ", fixProvider.FixableDiagnosticIds)}], found {initialAnalyzerDiagnostics.Length}.");

        var targetDiagnostic = initialAnalyzerDiagnostics[diagnosticIndex];
        var actions = new List<CodeAction>();
        var context = new CodeFixContext(
            document,
            targetDiagnostic,
            (action, _) => actions.Add(action),
            CancellationToken.None);

        await fixProvider.RegisterCodeFixesAsync(context).ConfigureAwait(false);
        var codeAction = Assert.Single(actions);
        Assert.False(string.IsNullOrWhiteSpace(codeAction.Title));
        Assert.False(string.IsNullOrWhiteSpace(codeAction.EquivalenceKey));

        await ApplyCodeActionAsync(workspace, codeAction).ConfigureAwait(false);

        var updatedProject = workspace.CurrentSolution.GetProject(projectId)!;
        var updatedDocument = workspace.CurrentSolution.GetDocument(documentIds[0])!;
        var updatedText = (await updatedDocument.GetTextAsync().ConfigureAwait(false)).ToString();

        var updatedCompilation = (CSharpCompilation)(await updatedProject.GetCompilationAsync().ConfigureAwait(false))!;
        AssertZeroCompilerDiagnostics(updatedCompilation, $"after single CodeFix '{codeAction.Title}':\n{updatedText}");

        var postAnalyzerDiagnostics = (await AnalyzerTestHarness.RunAnalyzersAsync(
                updatedCompilation,
                [analyzer],
                globalOptions: globalOptions).ConfigureAwait(false))
            .Where(d => fixProvider.FixableDiagnosticIds.Contains(d.Id))
            .ToArray();
        Assert.Equal(expectedRemainingAnalyzerDiagnostics, postAnalyzerDiagnostics.Length);

        return updatedText;
    }

    public static async Task<List<CodeAction>> GetRegisteredCodeActionsAsync(
        string source,
        DiagnosticAnalyzer analyzer,
        CodeFixProvider fixProvider,
        IEnumerable<MetadataReference>? extraReferences = null,
        int diagnosticIndex = 0,
        IReadOnlyDictionary<string, string>? globalOptions = null,
        IReadOnlyList<string>? extraSources = null)
    {
        IReadOnlyList<string> allSources = extraSources is { Count: > 0 }
            ? [source, .. extraSources]
            : [source];
        using var workspace = CreateWorkspace(allSources, extraReferences, globalOptions, out var projectId, out var documentIds);
        var project = workspace.CurrentSolution.GetProject(projectId)!;
        var document = workspace.CurrentSolution.GetDocument(documentIds[0])!;

        var compilation = (CSharpCompilation)(await project.GetCompilationAsync().ConfigureAwait(false))!;
        AssertZeroSyntaxDiagnostics(compilation, "before CodeFix check");

        var diagnostics = (await AnalyzerTestHarness.RunAnalyzersAsync(
                compilation,
                [analyzer],
                globalOptions: globalOptions).ConfigureAwait(false))
            .Where(d => fixProvider.FixableDiagnosticIds.Contains(d.Id))
            .OrderBy(static d => d.Location.SourceSpan.Start)
            .ToArray();

        Assert.True(diagnostics.Length > diagnosticIndex);
        var actions = new List<CodeAction>();
        var context = new CodeFixContext(
            document,
            diagnostics[diagnosticIndex],
            (action, _) => actions.Add(action),
            CancellationToken.None);

        await fixProvider.RegisterCodeFixesAsync(context).ConfigureAwait(false);
        return actions;
    }

    public static async Task<(Diagnostic[] FixableDiagnostics, List<CodeAction> OfferedActions)> ProbeOfferedFixesAsync(
        IReadOnlyList<string> sources,
        DiagnosticAnalyzer analyzer,
        CodeFixProvider fixProvider,
        IEnumerable<MetadataReference>? extraReferences = null,
        IReadOnlyDictionary<string, string>? globalOptions = null)
    {
        using var workspace = CreateWorkspace(sources, extraReferences, globalOptions, out var projectId, out _);
        var project = workspace.CurrentSolution.GetProject(projectId)!;
        var compilation = (CSharpCompilation)(await project.GetCompilationAsync().ConfigureAwait(false))!;
        AssertZeroSyntaxDiagnostics(compilation, "before ProbeOfferedFixesAsync");

        var diagnostics = (await AnalyzerTestHarness.RunAnalyzersAsync(
                compilation,
                [analyzer],
                globalOptions: globalOptions).ConfigureAwait(false))
            .Where(d => fixProvider.FixableDiagnosticIds.Contains(d.Id))
            .OrderBy(static d => d.Location.SourceSpan.Start)
            .ToArray();

        var actions = new List<CodeAction>();
        foreach (var diagnostic in diagnostics)
        {
            var doc = workspace.CurrentSolution.GetDocument(diagnostic.Location.SourceTree);
            if (doc is null)
            {
                continue;
            }

            var context = new CodeFixContext(
                doc,
                diagnostic,
                (action, _) => actions.Add(action),
                CancellationToken.None);
            await fixProvider.RegisterCodeFixesAsync(context).ConfigureAwait(false);
        }

        return (diagnostics, actions);
    }

    public static async Task<string> ApplyBatchFixAllAsync(
        string source,
        DiagnosticAnalyzer analyzer,
        CodeFixProvider fixProvider,
        IEnumerable<MetadataReference>? extraReferences = null,
        int expectedInitialDiagnostics = -1,
        IReadOnlyDictionary<string, string>? globalOptions = null)
    {
        var results = await ApplyBatchFixAllMultiDocumentAsync(
            [source],
            analyzer,
            fixProvider,
            FixAllScope.Document,
            extraReferences,
            expectedInitialDiagnostics,
            globalOptions).ConfigureAwait(false);

        return Assert.Single(results);
    }

    public static async Task<IReadOnlyList<string>> ApplyBatchFixAllMultiDocumentAsync(
        IReadOnlyList<string> sources,
        DiagnosticAnalyzer analyzer,
        CodeFixProvider fixProvider,
        FixAllScope scope = FixAllScope.Solution,
        IEnumerable<MetadataReference>? extraReferences = null,
        int expectedInitialDiagnostics = -1,
        IReadOnlyDictionary<string, string>? globalOptions = null)
    {
        var fixAllProvider = fixProvider.GetFixAllProvider();
        Assert.Same(WellKnownFixAllProviders.BatchFixer, fixAllProvider);

        using var workspace = CreateWorkspace(sources, extraReferences, globalOptions, out var projectId, out var documentIds);
        var project = workspace.CurrentSolution.GetProject(projectId)!;

        var initialCompilation = (CSharpCompilation)(await project.GetCompilationAsync().ConfigureAwait(false))!;
        AssertZeroSyntaxDiagnostics(initialCompilation, "before BatchFixer");

        var initialDiagnostics = (await AnalyzerTestHarness.RunAnalyzersAsync(
                initialCompilation,
                [analyzer],
                globalOptions: globalOptions).ConfigureAwait(false))
            .Where(d => fixProvider.FixableDiagnosticIds.Contains(d.Id))
            .OrderBy(static d => d.Location.SourceTree?.FilePath, StringComparer.Ordinal)
            .ThenBy(static d => d.Location.SourceSpan.Start)
            .ToArray();

        if (expectedInitialDiagnostics >= 0)
        {
            Assert.Equal(expectedInitialDiagnostics, initialDiagnostics.Length);
        }
        else
        {
            Assert.True(initialDiagnostics.Length >= 2, $"BatchFixer test expected >= 2 initial diagnostics, found {initialDiagnostics.Length}.");
        }

        var triggerDiag = initialDiagnostics[0];
        var triggerDoc = workspace.CurrentSolution.GetDocument(triggerDiag.Location.SourceTree)!;
        var seedActions = new List<CodeAction>();
        await fixProvider.RegisterCodeFixesAsync(
            new CodeFixContext(triggerDoc, triggerDiag, (a, _) => seedActions.Add(a), CancellationToken.None)).ConfigureAwait(false);
        var seedAction = Assert.Single(seedActions);
        Assert.False(string.IsNullOrWhiteSpace(seedAction.EquivalenceKey));

        var diagnosticProvider = new AnalyzerFixAllDiagnosticProvider(analyzer, fixProvider.FixableDiagnosticIds, globalOptions);
        var fixAllContext = new FixAllContext(
            triggerDoc,
            fixProvider,
            scope,
            seedAction.EquivalenceKey!,
            fixProvider.FixableDiagnosticIds,
            diagnosticProvider,
            CancellationToken.None);

        var fixAllAction = await fixAllProvider!.GetFixAsync(fixAllContext).ConfigureAwait(false);
        Assert.NotNull(fixAllAction);

        await ApplyCodeActionAsync(workspace, fixAllAction!).ConfigureAwait(false);

        var updatedProject = workspace.CurrentSolution.GetProject(projectId)!;
        var updatedTexts = new List<string>(documentIds.Count);
        foreach (var docId in documentIds)
        {
            var doc = workspace.CurrentSolution.GetDocument(docId)!;
            updatedTexts.Add((await doc.GetTextAsync().ConfigureAwait(false)).ToString());
        }

        var updatedCompilation = (CSharpCompilation)(await updatedProject.GetCompilationAsync().ConfigureAwait(false))!;
        AssertZeroCompilerDiagnostics(
            updatedCompilation,
            $"after BatchFixer ({scope}):\n{string.Join("\n--- NEXT DOC ---\n", updatedTexts)}");

        var postDiagnostics = (await AnalyzerTestHarness.RunAnalyzersAsync(
                updatedCompilation,
                [analyzer],
                globalOptions: globalOptions).ConfigureAwait(false))
            .Where(d => fixProvider.FixableDiagnosticIds.Contains(d.Id))
            .ToArray();
        Assert.True(
            postDiagnostics.Length == 0,
            $"Remaining diagnostics after BatchFixer ({scope}):{Environment.NewLine}{string.Join(Environment.NewLine, postDiagnostics)}{Environment.NewLine}--- FIXED SOURCE ---{Environment.NewLine}{string.Join("\n--- NEXT DOC ---\n", updatedTexts)}");

        return updatedTexts;
    }

    private static AdhocWorkspace CreateWorkspace(
        IReadOnlyList<string> sources,
        IEnumerable<MetadataReference>? extraReferences,
        IReadOnlyDictionary<string, string>? globalOptions,
        out ProjectId projectId,
        out IReadOnlyList<DocumentId> documentIds)
    {
        var templateCompilation = AnalyzerTestHarness.CreateModCompilation(
            string.Empty,
            includeBepInExIl2Cpp: true,
            extraReferences: extraReferences);

        var workspace = new AdhocWorkspace();
        projectId = ProjectId.CreateNewId(debugName: "SampleClientMod");
        var compilationOptions = new CSharpCompilationOptions(
            OutputKind.DynamicallyLinkedLibrary,
            nullableContextOptions: NullableContextOptions.Enable);
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);

        var projectInfo = ProjectInfo.Create(
            projectId,
            VersionStamp.Create(),
            name: "SampleClientMod",
            assemblyName: "SampleClientMod",
            language: LanguageNames.CSharp,
            parseOptions: parseOptions,
            compilationOptions: compilationOptions,
            metadataReferences: templateCompilation.References);

        if (globalOptions is { Count: > 0 })
        {
            var sb = new StringBuilder();
            sb.AppendLine("is_global = true");
            foreach (var kvp in globalOptions)
            {
                sb.Append(kvp.Key).Append(" = ").AppendLine(kvp.Value);
            }

            var configDocInfo = DocumentInfo.Create(
                DocumentId.CreateNewId(projectId, debugName: ".globalconfig"),
                name: ".globalconfig",
                loader: TextLoader.From(TextAndVersion.Create(SourceText.From(sb.ToString()), VersionStamp.Create())),
                filePath: "/.globalconfig");
            projectInfo = projectInfo.WithAnalyzerConfigDocuments([configDocInfo]);
        }

        workspace.AddProject(projectInfo);

        var ids = new List<DocumentId>(sources.Count);
        for (var i = 0; i < sources.Count; i++)
        {
            var fileName = $"Source{i}.cs";
            var doc = workspace.AddDocument(projectId, fileName, SourceText.From(sources[i]));
            ids.Add(doc.Id);
        }

        documentIds = ids;
        return workspace;
    }

    private static async Task ApplyCodeActionAsync(AdhocWorkspace workspace, CodeAction codeAction)
    {
        var operations = await codeAction.GetOperationsAsync(CancellationToken.None).ConfigureAwait(false);
        var applyOp = Assert.Single(operations.OfType<ApplyChangesOperation>());
        Assert.True(workspace.TryApplyChanges(applyOp.ChangedSolution), "Workspace failed to apply CodeAction solution changes.");
    }

    private static void AssertZeroSyntaxDiagnostics(CSharpCompilation compilation, string stage)
    {
        var syntaxIssues = compilation.SyntaxTrees
            .SelectMany(static t => t.GetDiagnostics())
            .Where(static d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)
            .ToArray();

        Assert.True(
            syntaxIssues.Length == 0,
            $"Unexpected C# syntax errors/warnings {stage}:{Environment.NewLine}{string.Join(Environment.NewLine, syntaxIssues)}");
    }

    private static void AssertZeroCompilerDiagnostics(CSharpCompilation compilation, string stage)
    {
        var issues = compilation.GetDiagnostics()
            .Where(static d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)
            .ToArray();

        Assert.True(
            issues.Length == 0,
            $"Unexpected C# compiler errors/warnings {stage}:{Environment.NewLine}{string.Join(Environment.NewLine, issues)}");
    }

    private sealed class AnalyzerFixAllDiagnosticProvider : FixAllContext.DiagnosticProvider
    {
        private readonly DiagnosticAnalyzer _analyzer;
        private readonly ImmutableHashSet<string> _fixableIds;
        private readonly IReadOnlyDictionary<string, string>? _globalOptions;

        public AnalyzerFixAllDiagnosticProvider(
            DiagnosticAnalyzer analyzer,
            ImmutableArray<string> fixableIds,
            IReadOnlyDictionary<string, string>? globalOptions)
        {
            _analyzer = analyzer;
            _fixableIds = fixableIds.ToImmutableHashSet(StringComparer.Ordinal);
            _globalOptions = globalOptions;
        }

        public override async Task<IEnumerable<Diagnostic>> GetDocumentDiagnosticsAsync(Document document, CancellationToken cancellationToken)
        {
            var syntaxTree = await document.GetSyntaxTreeAsync(cancellationToken).ConfigureAwait(false);
            if (syntaxTree is null)
            {
                return [];
            }

            var all = await GetProjectDiagnosticsInternalAsync(document.Project, includeDocumentLocations: true).ConfigureAwait(false);
            return all.Where(d => d.Location.SourceTree == syntaxTree);
        }

        public override async Task<IEnumerable<Diagnostic>> GetProjectDiagnosticsAsync(Project project, CancellationToken cancellationToken)
        {
            return await GetProjectDiagnosticsInternalAsync(project, includeDocumentLocations: false).ConfigureAwait(false);
        }

        public override async Task<IEnumerable<Diagnostic>> GetAllDiagnosticsAsync(Project project, CancellationToken cancellationToken)
        {
            return await GetProjectDiagnosticsInternalAsync(project, includeDocumentLocations: true).ConfigureAwait(false);
        }

        private async Task<ImmutableArray<Diagnostic>> GetProjectDiagnosticsInternalAsync(Project project, bool includeDocumentLocations)
        {
            var compilation = (CSharpCompilation)(await project.GetCompilationAsync().ConfigureAwait(false))!;
            var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
                compilation,
                [_analyzer],
                globalOptions: _globalOptions).ConfigureAwait(false);
            return diags
                .Where(d => _fixableIds.Contains(d.Id) &&
                            (includeDocumentLocations ? d.Location.IsInSource : !d.Location.IsInSource))
                .ToImmutableArray();
        }
    }
}
