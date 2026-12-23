using System.Globalization;
using Microsoft.CodeAnalysis;
using SptIl2CppDoctor.Analyzers.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Analyzers.Tests;

public sealed class Il2CppTaskAwaitAnalyzerTests
{
    internal const string Il2CppTaskStubSource = """
        using System;
        using System.Runtime.CompilerServices;
        using Il2CppInterop.Runtime.InteropTypes;

        namespace Il2CppSystem.Runtime.CompilerServices
        {
            public sealed class TaskAwaiter : Il2CppSystem.ValueType, INotifyCompletion
            {
                public TaskAwaiter(IntPtr ptr) : base(ptr) { }
                public bool IsCompleted => true;
                public void OnCompleted(System.Action continuation) => continuation();
                public void GetResult() { }
            }

            public sealed class TaskAwaiter<TResult> : Il2CppSystem.ValueType, INotifyCompletion
            {
                public TaskAwaiter(IntPtr ptr) : base(ptr) { }
                public bool IsCompleted => true;
                public void OnCompleted(System.Action continuation) => continuation();
                public TResult GetResult() => default!;
            }

            public sealed class ConfiguredTaskAwaitable : Il2CppSystem.ValueType
            {
                public ConfiguredTaskAwaitable(IntPtr ptr) : base(ptr) { }
                public ConfiguredTaskAwaiter GetAwaiter() => new ConfiguredTaskAwaiter(IntPtr.Zero);

                public sealed class ConfiguredTaskAwaiter : Il2CppSystem.ValueType, INotifyCompletion
                {
                    public ConfiguredTaskAwaiter(IntPtr ptr) : base(ptr) { }
                    public bool IsCompleted => true;
                    public void OnCompleted(System.Action continuation) => continuation();
                    public void GetResult() { }
                }
            }

            public sealed class ConfiguredTaskAwaitable<TResult> : Il2CppSystem.ValueType
            {
                public ConfiguredTaskAwaitable(IntPtr ptr) : base(ptr) { }
                public ConfiguredTaskAwaiter GetAwaiter() => new ConfiguredTaskAwaiter(IntPtr.Zero);

                public sealed class ConfiguredTaskAwaiter : Il2CppSystem.ValueType, INotifyCompletion
                {
                    public ConfiguredTaskAwaiter(IntPtr ptr) : base(ptr) { }
                    public bool IsCompleted => true;
                    public void OnCompleted(System.Action continuation) => continuation();
                    public TResult GetResult() => default!;
                }
            }
        }

        namespace Il2CppSystem.Threading.Tasks
        {
            public class Task : Il2CppSystem.Object
            {
                public Task(IntPtr ptr) : base(ptr) { }
                public Il2CppSystem.Runtime.CompilerServices.TaskAwaiter GetAwaiter() =>
                    new Il2CppSystem.Runtime.CompilerServices.TaskAwaiter(IntPtr.Zero);
                public Il2CppSystem.Runtime.CompilerServices.ConfiguredTaskAwaitable ConfigureAwait(bool continueOnCapturedContext) =>
                    new Il2CppSystem.Runtime.CompilerServices.ConfiguredTaskAwaitable(IntPtr.Zero);
            }

            public class Task<TResult> : Task
            {
                public Task(IntPtr ptr) : base(ptr) { }
                public new Il2CppSystem.Runtime.CompilerServices.TaskAwaiter<TResult> GetAwaiter() =>
                    new Il2CppSystem.Runtime.CompilerServices.TaskAwaiter<TResult>(IntPtr.Zero);
                public new Il2CppSystem.Runtime.CompilerServices.ConfiguredTaskAwaitable<TResult> ConfigureAwait(bool continueOnCapturedContext) =>
                    new Il2CppSystem.Runtime.CompilerServices.ConfiguredTaskAwaitable<TResult>(IntPtr.Zero);
            }
        }

        namespace SPTushonka.Reflection.Il2Cpp
        {
            public static class Il2CppTaskExtensions
            {
                public static System.Threading.Tasks.Task AsManaged(this Il2CppSystem.Threading.Tasks.Task task) =>
                    System.Threading.Tasks.Task.CompletedTask;

                public static System.Threading.Tasks.Task<T> AsManaged<T>(this Il2CppSystem.Threading.Tasks.Task<T> task) =>
                    System.Threading.Tasks.Task.FromResult(default(T)!);
            }
        }

        namespace Diz.Jobs
        {
            public interface IJobAwaitable
            {
                JobAwaiter GetAwaiter();
            }

            public readonly struct JobAwaiter : INotifyCompletion
            {
                public bool IsCompleted => true;
                public void OnCompleted(System.Action continuation) => continuation();
                public void GetResult() { }
            }
        }
        """;

    internal static readonly Lazy<PortableExecutableReference> Il2CppTaskStubRef = new(() =>
        AnalyzerTestHarness.CompileInteropStubReference("Il2CppTaskStubs", Il2CppTaskStubSource));

    [Fact]
    public async Task Flags_BareAwait_OnIl2CppTask_GenericTask_AndConfiguredTaskAwaitables()
    {
        const string source = """
            using System.Threading.Tasks;

            namespace SampleMod;

            public static class NetworkOps
            {
                public static async Task RunAll(
                    Il2CppSystem.Threading.Tasks.Task untypedTask,
                    Il2CppSystem.Threading.Tasks.Task<int> typedTask)
                {
                    await untypedTask;
                    var value = await typedTask;
                    await untypedTask.ConfigureAwait(false);
                    var configuredValue = await typedTask.ConfigureAwait(true);
                    await RunConstrained(untypedTask);
                    _ = value + configuredValue;
                }

                public static async Task RunConstrained<T>(T constrainedTask)
                    where T : Il2CppSystem.Threading.Tasks.Task
                {
                    await constrainedTask;
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [Il2CppTaskStubRef.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppTaskAwaitAnalyzer()]);

        var sptil023 = diagnostics.Where(static d => d.Id == "SPTIL023").ToArray();
        Assert.Equal(5, sptil023.Length);
        Assert.All(sptil023, static d => Assert.Equal(DiagnosticSeverity.Warning, d.Severity));
        Assert.Contains(sptil023, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains(".AsManaged()", StringComparison.Ordinal));
        Assert.Contains(sptil023, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains(".ConfigureAwait", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Ignores_AsManaged_ManagedTasks_ValueTask_Yield_AndCustomAwaitables()
    {
        const string source = """
            using System.Threading.Tasks;
            using Diz.Jobs;
            using SPTushonka.Reflection.Il2Cpp;

            namespace SampleMod;

            public static class SafeOps
            {
                public static async Task RunSafe(
                    Il2CppSystem.Threading.Tasks.Task untypedTask,
                    Il2CppSystem.Threading.Tasks.Task<int> typedTask,
                    IJobAwaitable job)
                {
                    await untypedTask.AsManaged();
                    var v1 = await typedTask.AsManaged();
                    await untypedTask.AsManaged().ConfigureAwait(false);
                    var v2 = await typedTask.AsManaged().ConfigureAwait(false);

                    await Task.CompletedTask;
                    var v3 = await Task.FromResult(42);
                    await Task.CompletedTask.ConfigureAwait(false);
                    await new ValueTask(Task.CompletedTask);
                    await Task.Yield();
                    await job;

                    _ = v1 + v2 + v3;
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [Il2CppTaskStubRef.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppTaskAwaitAnalyzer()]);

        Assert.DoesNotContain(diagnostics, static d => d.Id == "SPTIL023");
    }

    [Fact]
    public async Task Skips_InsideSptushonkaIl2CppTaskExtensions_AndNonIl2CppProjects()
    {
        const string insideExtensionsSource = """
            using System.Threading.Tasks;

            namespace SPTushonka.Reflection.Il2Cpp
            {
                public static class Il2CppTaskExtensions
                {
                    public static async Task Bridge(Il2CppSystem.Threading.Tasks.Task task)
                    {
                        await task;
                        Func<Task> nested = async () => await task;
                        await nested();
                    }
                }
            }
            """;

        // Compile without Il2CppTaskStubRef's Il2CppTaskExtensions collision by checking inside compilation directly
        var extCompilation = AnalyzerTestHarness.CreateModCompilation(
            "using System;\n" + insideExtensionsSource,
            includeBepInExIl2Cpp: true,
            extraReferences: [Il2CppTaskStubRef.Value]);

        var extDiagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            extCompilation,
            [new Il2CppTaskAwaitAnalyzer()]);
        Assert.DoesNotContain(extDiagnostics, static d => d.Id == "SPTIL023");

        const string nonIl2CppSource = """
            using System.Threading.Tasks;

            namespace NonIl2CppMod;

            public static class Ops
            {
                public static async Task Run(Il2CppSystem.Threading.Tasks.Task task) => await task;
            }
            """;

        var nonIl2CppCompilation = AnalyzerTestHarness.CreateModCompilation(
            nonIl2CppSource,
            includeBepInExIl2Cpp: false,
            extraReferences: [Il2CppTaskStubRef.Value]);

        var nonIl2CppDiagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            nonIl2CppCompilation,
            [new Il2CppTaskAwaitAnalyzer()]);
        Assert.DoesNotContain(nonIl2CppDiagnostics, static d => d.Id == "SPTIL023");
    }

    [Theory]
    [InlineData("auto", false)]
    [InlineData("auto", true)]
    [InlineData("full", true)]
    [InlineData("defer", true)]
    public async Task StaysActive_AcrossAllCoexistenceModes(string mode, bool includeUpstreamGameClass)
    {
        const string source = """
            using System.Threading.Tasks;

            namespace SampleMod;

            public static class Ops
            {
                public static async Task Run(Il2CppSystem.Threading.Tasks.Task task) => await task;
            }
            """;

        var sources = includeUpstreamGameClass
            ? new[] { source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource }
            : new[] { source };

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            sources,
            includeBepInExIl2Cpp: true,
            extraReferences: [Il2CppTaskStubRef.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppTaskAwaitAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions(mode));

        Assert.Single(diagnostics, static d => d.Id == "SPTIL023");
    }
}
