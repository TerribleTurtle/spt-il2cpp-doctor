using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Core.Tests;

public sealed class InteropMetadataIndexTests
{
    [Fact]
    public void InteropAssemblyIndex_DecodesCustomAttributes_ExplicitInterfaceAccessors_AndIlBacking()
    {
        const string source = """
            using System;
            using System.Runtime.CompilerServices;

            namespace Il2CppInterop.Common.Attributes
            {
                [AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor)]
                public sealed class InlinedIntoAttribute : Attribute
                {
                    public InlinedIntoAttribute(string[] callers, int count, int directCalls, string? forwardsTo) { }
                }

                [AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor)]
                public sealed class CallerCountAttribute : Attribute
                {
                    public CallerCountAttribute(int count) { }
                }

                [AttributeUsage(AttributeTargets.All)]
                public sealed class ObfuscatedNameAttribute : Attribute
                {
                    public ObfuscatedNameAttribute(string obfuscatedName) { }
                }
            }

            namespace Il2CppInterop.Runtime.InteropTypes
            {
                public class Il2CppObjectBase
                {
                    public Il2CppObjectBase(IntPtr pointer) { }
                }
            }

            namespace Dissonance
            {
                public interface IDissonancePlayer
                {
                    int Type { get; }
                }
            }

            namespace EFT
            {
                using Il2CppInterop.Common.Attributes;
                using Il2CppInterop.Runtime.InteropTypes;

                public class SamplePlayer : Il2CppObjectBase, Dissonance.IDissonancePlayer
                {
                    private static readonly IntPtr NativeMethodInfoPtr_Jump_Public_Void_0 = new IntPtr(1);
                    private static readonly IntPtr NativeInterfaceMethodInfoPtr_get_Type_Private_Virtual_Final_New_get_Int32_0 = new IntPtr(2);
                    private static readonly IntPtr NativeFieldInfoPtr_Health = new IntPtr(3);
                    private static readonly int NativeFieldOffset_Stamina = 16;

                    public SamplePlayer(IntPtr ptr) : base(ptr) { }

                    [CallerCount(4)]
                    [InlinedInto(new[] { "EFT.GameWorld.Tick()", "EFT.Player.ManualUpdate()" }, 3, 1, null)]
                    public void Jump()
                    {
                        _ = NativeMethodInfoPtr_Jump_Public_Void_0;
                    }

                    [OverloadResolutionPriority(-1)]
                    public void StartTask(Action managedCallback)
                    {
                    }

                    [ObfuscatedName("<Awake>b__22_2")]
                    [CallerCount(0)]
                    public void _Awake_b__22_2()
                    {
                        _ = NativeMethodInfoPtr_Jump_Public_Void_0;
                    }

                    public float Health
                    {
                        get
                        {
                            _ = NativeFieldInfoPtr_Health;
                            return 100f;
                        }
                    }

                    public float Stamina
                    {
                        get
                        {
                            _ = NativeFieldOffset_Stamina;
                            return 50f;
                        }
                    }

                    int Dissonance.IDissonancePlayer.Type
                    {
                        get
                        {
                            _ = NativeInterfaceMethodInfoPtr_get_Type_Private_Virtual_Final_New_get_Int32_0;
                            return 1;
                        }
                    }
                }
            }
            """;

        var peBytes = SyntheticAssemblyCompiler.CompileToBytes("Assembly-CSharp", source);
        using var index = InteropAssemblyIndex.LoadFromBytes("Assembly-CSharp.dll", peBytes);

        Assert.Equal("Assembly-CSharp", index.ShortAssemblyName);
        Assert.Equal(1, index.InlinedIntoCount);
        Assert.Equal(1, index.NegativeOverloadPriorityCount);
        Assert.Equal(2, index.CallerCountAttributeCount);
        Assert.Equal(1, index.ObfuscatedNameCount);

        var playerType = index.FindType("EFT.SamplePlayer");
        Assert.NotNull(playerType);

        var jump = playerType.FindMethods("Jump").Single();
        Assert.NotNull(jump.InlinedInto);
        Assert.Equal(3, jump.InlinedInto.Count);
        Assert.Equal(1, jump.InlinedInto.DirectCalls);
        Assert.Equal(2, jump.InlinedInto.Callers.Count);
        Assert.Equal(4, jump.CallerCount);
        Assert.Equal(Il2CppBackingKind.NativeMethod, index.GetBackingKind(jump));

        var syntheticOverload = playerType.FindMethods("StartTask").Single();
        Assert.True(syntheticOverload.HasNegativeOverloadPriority);

        var lambda = playerType.FindMethodByObfuscatedOrSanitizedName("<Awake>b__22_2");
        Assert.NotNull(lambda);
        Assert.Equal(0, lambda.CallerCount);

        var healthProp = playerType.FindProperty("Health");
        Assert.NotNull(healthProp?.Getter);
        Assert.Equal(Il2CppBackingKind.FieldAccessor, index.GetBackingKind(healthProp.Getter));

        var staminaProp = playerType.FindProperty("Stamina");
        Assert.NotNull(staminaProp?.Getter);
        Assert.Equal(Il2CppBackingKind.FieldAccessor, index.GetBackingKind(staminaProp.Getter));

        // Explicit interface property resolves via PropertyDefinition.GetAccessors() and has NativeInterfaceMethod backing
        var explicitProp = playerType.FindProperty("Dissonance.IDissonancePlayer.Type")
            ?? playerType.FindProperty("Type");
        Assert.NotNull(explicitProp?.Getter);
        Assert.Equal("Dissonance.IDissonancePlayer.get_Type", explicitProp.Getter.Name);
        Assert.Equal(Il2CppBackingKind.NativeInterfaceMethod, index.GetBackingKind(explicitProp.Getter));
    }

    [Fact]
    public void InteropUniverse_PrefersPluginsAndCoreBeforeInterop_AndDegradesCleanlyWithoutSpt5Dir()
    {
        using var emptyUniverse = InteropUniverse.Open(spt5Dir: null, additionalDirectories: []);
        Assert.False(emptyUniverse.Capabilities.InteropAssembliesLoaded);
        Assert.False(emptyUniverse.Capabilities.MethodAddressDbLoaded);
        Assert.False(emptyUniverse.Capabilities.PdataLoaded);

        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_doc_univ_{Guid.NewGuid():N}");
        try
        {
            var pluginsDir = Path.Combine(tempRoot, "BepInEx", "plugins");
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");

            SyntheticAssemblyCompiler.WriteAssembly(
                pluginsDir,
                "ConfigurationManager",
                "namespace ConfigurationManager { public class ConfigurationManager { public void DrawTooltip() { } } }");

            SyntheticAssemblyCompiler.WriteAssembly(
                interopDir,
                "Assembly-CSharp",
                "namespace EFT { public class Player { public void Init() { } } }");

            using var universe = InteropUniverse.Open(tempRoot, additionalDirectories: []);
            Assert.True(universe.Capabilities.InteropAssembliesLoaded);
            Assert.False(universe.Capabilities.MethodAddressDbLoaded);
            Assert.False(universe.Capabilities.PdataLoaded);

            var pluginType = universe.ResolveType(assemblyHint: null, "ConfigurationManager.ConfigurationManager", out var resolvedPluginAsm);
            Assert.NotNull(pluginType);
            Assert.Equal("ConfigurationManager", resolvedPluginAsm?.ShortAssemblyName);

            var gameType = universe.ResolveType(assemblyHint: "Assembly-CSharp", "EFT.Player", out var resolvedGameAsm);
            Assert.NotNull(gameType);
            Assert.Equal("Assembly-CSharp", resolvedGameAsm?.ShortAssemblyName);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
