using System.Reflection.Metadata.Ecma335;
using SptIl2CppDoctor.Core.Analysis;
using SptIl2CppDoctor.Core.Formatting;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Models;
using SptIl2CppDoctor.Core.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Core.Tests;

public sealed class InteropInspectorTests
{
    private const string CommonInteropAttributesAndBaseTypesSource = """
        using System;
        using System.Collections;

        namespace Il2CppInterop.Common.Attributes
        {
            [AttributeUsage(AttributeTargets.Method)]
            public sealed class InlinedIntoAttribute : Attribute
            {
                public InlinedIntoAttribute(string[] callers, int count, int directCalls, string? forwardsTo) { }
            }

            [AttributeUsage(AttributeTargets.Method)]
            public sealed class CallerCountAttribute : Attribute
            {
                public CallerCountAttribute(int count) { }
            }

            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface | AttributeTargets.Enum | AttributeTargets.Method)]
            public sealed class ObfuscatedNameAttribute : Attribute
            {
                public ObfuscatedNameAttribute(string obfuscatedName) { }
            }
        }

        namespace Il2CppInterop.Runtime.InteropTypes
        {
            public interface IIl2CppObjectBase { }

            public class Il2CppObjectBase : IIl2CppObjectBase
            {
                public Il2CppObjectBase(IntPtr ptr) { }
            }
        }

        namespace Il2CppInterop.Runtime.InteropTypes.Arrays
        {
            public class Il2CppReferenceArray<T> : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
            {
                public Il2CppReferenceArray(IntPtr ptr) : base(ptr) { }
            }
        }

        namespace Il2CppSystem
        {
            public class Object : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
            {
                public Object(IntPtr ptr) : base(ptr) { }
            }

            public class ValueType : Object
            {
                public ValueType(IntPtr ptr) : base(ptr) { }
            }

            public class Nullable<T> : ValueType
            {
                public Nullable(IntPtr ptr) : base(ptr) { }
            }

            public class Action : Object
            {
                public Action(IntPtr ptr) : base(ptr) { }
            }

            public class Func<T, TResult> : Object
            {
                public Func(IntPtr ptr) : base(ptr) { }
            }
        }

        namespace Il2CppSystem.Collections
        {
            public interface IEnumerator : Il2CppInterop.Runtime.InteropTypes.IIl2CppObjectBase { }
        }

        namespace UnityEngine
        {
            public struct Vector3
            {
                public float x;
                public float y;
                public float z;
            }

            public struct Bounds
            {
                public Vector3 center;
                public Vector3 extents;
            }

            public class Object : Il2CppSystem.Object
            {
                public Object(IntPtr ptr) : base(ptr) { }
            }

            public class Component : Object
            {
                public Component(IntPtr ptr) : base(ptr) { }
            }

            public class Transform : Component
            {
                private static readonly IntPtr NativeMethodInfoPtr_set_parent = new IntPtr(1);
                public Transform(IntPtr ptr) : base(ptr) { }
                public void set_parent(Transform parent) { _ = NativeMethodInfoPtr_set_parent; }
            }

            public class Behaviour : Component
            {
                public Behaviour(IntPtr ptr) : base(ptr) { }
            }

            public class MonoBehaviour : Behaviour
            {
                private static readonly IntPtr NativeMethodInfoPtr_StartCoroutine = new IntPtr(1);
                public MonoBehaviour(IntPtr ptr) : base(ptr) { }

                public void StartCoroutine(Il2CppSystem.Collections.IEnumerator routine) { _ = NativeMethodInfoPtr_StartCoroutine; }

                [System.Runtime.CompilerServices.OverloadResolutionPriority(-1)]
                public void StartCoroutine(System.Collections.IEnumerator routine) { }
            }
        }
        """;

    [Fact]
    public void Inspect_TypeMetadata_ExposesObfuscatedName_Hierarchy_OriginTier_AndValueTypeBoxStatus()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_inspect_types_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            var pluginDir = Path.Combine(tempRoot, "BepInEx", "plugins", "mymod");
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(pluginDir);

            var coreInteropBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "UnityEngine.CoreModule",
                CommonInteropAttributesAndBaseTypesSource);
            File.WriteAllBytes(Path.Combine(interopDir, "UnityEngine.CoreModule.dll"), coreInteropBytes);

            const string acsSource = """
                using System;
                using Il2CppInterop.Common.Attributes;
                using Il2CppInterop.Runtime.InteropTypes;

                namespace EFT
                {
                    public interface IIdentifiable : IIl2CppObjectBase { }

                    public class MongoID : Il2CppSystem.ValueType, IIdentifiable, IEquatable<MongoID>
                    {
                        private static readonly IntPtr NativeFieldInfoPtr__timeStamp = new IntPtr(1);
                        private static readonly IntPtr NativeMethodInfoPtr_Clone = new IntPtr(2);

                        public MongoID(IntPtr ptr) : base(ptr) { }
                        public uint _timeStamp => _timeStamp_Get();
                        private uint _timeStamp_Get() { _ = NativeFieldInfoPtr__timeStamp; return 0; }
                        public MongoID Clone() { _ = NativeMethodInfoPtr_Clone; return this; }
                        public bool Equals(MongoID? other) => false;
                    }

                    [ObfuscatedName("GClass3921")]
                    public class ObfuscatedController : UnityEngine.MonoBehaviour
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Tick = new IntPtr(3);
                        public ObfuscatedController(IntPtr ptr) : base(ptr) { }

                        [ObfuscatedName("method_14")]
                        [CallerCount(4)]
                        public void Tick() { _ = NativeMethodInfoPtr_Tick; }
                    }
                }
                """;

            var acsBytes = SyntheticAssemblyCompiler.CompileToBytes("Assembly-CSharp", acsSource, [coreInteropBytes]);
            var acsPath = Path.Combine(interopDir, "Assembly-CSharp.dll");
            File.WriteAllBytes(acsPath, acsBytes);

            SyntheticAssemblyCompiler.WriteAssembly(
                pluginDir,
                "SamplePlugin",
                """
                using System;
                namespace SamplePlugin
                {
                    public sealed class CustomHelper : UnityEngine.MonoBehaviour
                    {
                        public CustomHelper(IntPtr ptr) : base(ptr) { }
                        public void Ping() { }
                    }
                }
                """,
                [coreInteropBytes]);

            // 1. IndexedType.ObfuscatedName directly exposed on metadata index
            using (var acsIndex = InteropAssemblyIndex.Load(acsPath))
            {
                var obfType = acsIndex.FindType("EFT.ObfuscatedController");
                Assert.NotNull(obfType);
                Assert.Equal("GClass3921", obfType.ObfuscatedName);

                var mongoType = acsIndex.FindType("EFT.MongoID");
                Assert.NotNull(mongoType);
                Assert.Null(mongoType.ObfuscatedName);
            }

            // 2. Non-blittable Il2CppSystem.ValueType box wrapper (EFT.MongoID)
            var mongoReport = InteropInspector.Inspect("EFT.MongoID", tempRoot);
            Assert.True(mongoReport.Found);
            Assert.Equal(InspectTargetKind.Type, mongoReport.TargetKind);
            Assert.NotNull(mongoReport.Type);
            Assert.Equal("Assembly-CSharp", mongoReport.Type.AssemblyName);
            Assert.Equal(AssemblyOriginTier.Interop, mongoReport.Type.OriginTier);
            Assert.True(mongoReport.Type.IsIl2CppObjectBase);
            Assert.True(mongoReport.Type.IsNonBlittableValueTypeBox);
            Assert.False(mongoReport.Type.IsBlittableClrValueType);
            Assert.True(mongoReport.Type.HasCloneMethod);
            Assert.Contains("Il2CppSystem.ValueType", mongoReport.Type.BaseChain);
            Assert.Contains("Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase", mongoReport.Type.BaseChain);
            Assert.Contains("EFT.IIdentifiable", mongoReport.Type.Interfaces);
            Assert.Contains("System.IEquatable<EFT.MongoID>", mongoReport.Type.Interfaces);

            // 3. Il2CppSystem.Nullable`1 is NOT flagged as a non-blittable struct box wrapper
            var nullableReport = InteropInspector.Inspect("Il2CppSystem.Nullable`1", tempRoot);
            Assert.True(nullableReport.Found);
            Assert.NotNull(nullableReport.Type);
            Assert.True(nullableReport.Type.IsIl2CppObjectBase);
            Assert.False(nullableReport.Type.IsNonBlittableValueTypeBox);

            // 4. Blittable CLR struct (UnityEngine.Vector3)
            var vec3Report = InteropInspector.Inspect("UnityEngine.Vector3", tempRoot);
            Assert.True(vec3Report.Found);
            Assert.NotNull(vec3Report.Type);
            Assert.Equal("Struct", vec3Report.Type.TypeKind);
            Assert.False(vec3Report.Type.IsIl2CppObjectBase);
            Assert.False(vec3Report.Type.IsNonBlittableValueTypeBox);
            Assert.True(vec3Report.Type.IsBlittableClrValueType);

            // 5. Type [ObfuscatedName] + method [ObfuscatedName] + text rendering
            var obfReport = InteropInspector.Inspect("EFT.ObfuscatedController", tempRoot);
            Assert.True(obfReport.Found);
            Assert.NotNull(obfReport.Type);
            Assert.Equal("GClass3921", obfReport.Type.ObfuscatedName);
            var tick = Assert.Single(obfReport.Methods, static m => m.Name == "Tick");
            Assert.Equal("method_14", tick.ObfuscatedName);
            Assert.Equal(4, tick.CallerCount);

            using (var sw = new StringWriter())
            {
                ReportFormatter.Format(obfReport, ReportFormat.Text, sw);
                var text = sw.ToString();
                Assert.Contains("GClass3921", text, StringComparison.Ordinal);
                Assert.Contains("EFT.ObfuscatedController", text, StringComparison.Ordinal);
            }

            // 6. Plugin assembly resolves under ExtraOrPlugin tier
            var pluginReport = InteropInspector.Inspect("SamplePlugin.CustomHelper", tempRoot);
            Assert.True(pluginReport.Found);
            Assert.NotNull(pluginReport.Type);
            Assert.Equal(AssemblyOriginTier.ExtraOrPlugin, pluginReport.Type.OriginTier);

            // 7. Non-hot split interop assembly dot-separated nested type & nested-inside-generic queries
            SyntheticAssemblyCompiler.WriteAssembly(
                interopDir,
                "Diz.Skinning",
                """
                using System;
                using Il2CppInterop.Runtime.InteropTypes;
                namespace Diz.Skinning
                {
                    public class Skeleton : Il2CppObjectBase
                    {
                        public Skeleton(IntPtr p) : base(p) { }
                        public class Bone : Il2CppObjectBase
                        {
                            private static readonly IntPtr NativeMethodInfoPtr_Bind = new IntPtr(1);
                            public Bone(IntPtr p) : base(p) { }
                            public void Bind() { _ = NativeMethodInfoPtr_Bind; }
                        }
                    }

                    public class GenericRig<T> : Il2CppObjectBase
                    {
                        public GenericRig(IntPtr p) : base(p) { }
                        public class Joint<U> : Il2CppObjectBase
                        {
                            private static readonly IntPtr NativeMethodInfoPtr_Snap = new IntPtr(1);
                            public Joint(IntPtr p) : base(p) { }
                            public void Snap() { _ = NativeMethodInfoPtr_Snap; }
                        }
                    }
                }
                """,
                [coreInteropBytes]);

            var splitDotNestedType = InteropInspector.Inspect("Diz.Skinning.Skeleton.Bone", tempRoot);
            Assert.True(splitDotNestedType.Found);
            Assert.Equal(InspectTargetKind.Type, splitDotNestedType.TargetKind);
            Assert.NotNull(splitDotNestedType.Type);
            Assert.Equal("Diz.Skinning", splitDotNestedType.Type.AssemblyName);
            Assert.Equal("Diz.Skinning.Skeleton+Bone", splitDotNestedType.Type.FullName);

            var splitGenericNestedMember = InteropInspector.Inspect("Diz.Skinning.GenericRig<EFT.MongoID>.Joint<int>.Snap", tempRoot);
            Assert.True(splitGenericNestedMember.Found);
            Assert.Equal(InspectTargetKind.Member, splitGenericNestedMember.TargetKind);
            Assert.Equal("Diz.Skinning.GenericRig`1+Joint`1", splitGenericNestedMember.Type?.FullName);
            Assert.Equal("Snap", Assert.Single(splitGenericNestedMember.Methods).Name);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void Inspect_MethodVerdicts_SharedBodyGuardSlotCheck_AndPdataLeafInlining_AreExact()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_inspect_verdicts_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            Directory.CreateDirectory(interopDir);

            var coreBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "UnityEngine.CoreModule",
                CommonInteropAttributesAndBaseTypesSource);
            File.WriteAllBytes(Path.Combine(interopDir, "UnityEngine.CoreModule.dll"), coreBytes);

            var il2CppMscorlibBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2Cppmscorlib",
                """
                using System;
                namespace Il2CppSystem
                {
                    public class String : Il2CppSystem.Object
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_TrimInstance = new IntPtr(1);
                        public String(IntPtr ptr) : base(ptr) { }
                        public void TrimInstance() { _ = NativeMethodInfoPtr_TrimInstance; }
                    }
                }
                """,
                [coreBytes]);
            var il2CppMscorlibPath = Path.Combine(interopDir, "Il2Cppmscorlib.dll");
            File.WriteAllBytes(il2CppMscorlibPath, il2CppMscorlibBytes);

            const string acsSource = """
                using System;
                using Il2CppInterop.Common.Attributes;
                using Il2CppInterop.Runtime.InteropTypes;

                namespace EFT
                {
                    public class Player : UnityEngine.MonoBehaviour
                    {
                        private static readonly IntPtr NativeFieldInfoPtr_Health = new IntPtr(1);
                        private static readonly IntPtr NativeMethodInfoPtr_CleanShoot = new IntPtr(2);
                        private static readonly IntPtr NativeMethodInfoPtr_GuardedSharedA = new IntPtr(3);
                        private static readonly IntPtr NativeMethodInfoPtr_SameClassShared1 = new IntPtr(4);
                        private static readonly IntPtr NativeMethodInfoPtr_SameClassShared2 = new IntPtr(5);
                        private static readonly IntPtr NativeMethodInfoPtr_LeafHelper = new IntPtr(6);
                        private static readonly IntPtr NativeMethodInfoPtr_Update = new IntPtr(7);
                        private static readonly IntPtr NativeMethodInfoPtr_SpawnGeneric = new IntPtr(8);

                        public Player(IntPtr ptr) : base(ptr) { }

                        public float Health
                        {
                            get { _ = NativeFieldInfoPtr_Health; return 100f; }
                            set { _ = NativeFieldInfoPtr_Health; }
                        }

                        [CallerCount(5)]
                        public void CleanShoot(float impulse) { _ = NativeMethodInfoPtr_CleanShoot; }

                        // Shares RVA 0x2000 with LootItem.GuardedSharedB() — disjoint non-generic reference 'this' slot 0!
                        public void GuardedSharedA() { _ = NativeMethodInfoPtr_GuardedSharedA; }

                        // Shares RVA 0x2400 with SameClassShared2() on the SAME class Player — slot 0 cannot distinguish them!
                        public bool SameClassShared1() { _ = NativeMethodInfoPtr_SameClassShared1; return false; }
                        public bool SameClassShared2() { _ = NativeMethodInfoPtr_SameClassShared2; return false; }

                        // Zero-caller leaf function absent from .pdata -> IsPdataInlinedLeaf
                        [CallerCount(0)]
                        public int UnmarkedLeafHelper() { _ = NativeMethodInfoPtr_LeafHelper; return 1; }

                        // Unity message on MonoBehaviour with CallerCount=0 absent from .pdata -> NOT leaf-inlined!
                        [CallerCount(0)]
                        public void Update() { _ = NativeMethodInfoPtr_Update; }

                        public T SpawnGeneric<T>() { _ = NativeMethodInfoPtr_SpawnGeneric; return default!; }
                    }

                    public class LootItem : Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_GuardedSharedB = new IntPtr(1);
                        public LootItem(IntPtr ptr) : base(ptr) { }
                        public void GuardedSharedB() { _ = NativeMethodInfoPtr_GuardedSharedB; }
                    }

                    public static class PrimitiveFoldedMath
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_AddA = new IntPtr(1);
                        private static readonly IntPtr NativeMethodInfoPtr_AddB = new IntPtr(2);
                        private static readonly IntPtr NativeMethodInfoPtr_StrStatic = new IntPtr(3);
                        private static readonly IntPtr NativeMethodInfoPtr_ObjStatic = new IntPtr(4);
                        public static int AddA(int x) { _ = NativeMethodInfoPtr_AddA; return x; }
                        public static int AddB(int x) { _ = NativeMethodInfoPtr_AddB; return x; }
                        public static void AcceptManagedString(string text) { _ = NativeMethodInfoPtr_StrStatic; }
                        public static void AcceptIl2CppObjectBase(Il2CppObjectBase obj) { _ = NativeMethodInfoPtr_ObjStatic; }
                    }

                    public class GenericRefRepo<T> : Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Clear = new IntPtr(1);
                        public GenericRefRepo(IntPtr ptr) : base(ptr) { }
                        public void Clear() { _ = NativeMethodInfoPtr_Clear; }
                    }

                    public class GenericStructRepo<T> : Il2CppObjectBase where T : struct
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Clear = new IntPtr(1);
                        public GenericStructRepo(IntPtr ptr) : base(ptr) { }
                        public void Clear() { _ = NativeMethodInfoPtr_Clear; }
                    }
                }
                """;

            var acsPath = SyntheticAssemblyCompiler.WriteAssembly(interopDir, "Assembly-CSharp", acsSource, [coreBytes]);

            // Look up real emitted MethodDefinition tokens so synthetic MethodAddressToToken.db matches them 1:1
            int tokenCleanShoot;
            int tokenGuardedA;
            int tokenGuardedB;
            int tokenSame1;
            int tokenSame2;
            int tokenAddA;
            int tokenAddB;
            int tokenAcceptStr;
            int tokenAcceptObjBase;
            int tokenIl2CppStrInstance;
            int tokenLeaf;
            int tokenUpdate;

            using (var mscorlibIdx = InteropAssemblyIndex.Load(il2CppMscorlibPath))
            {
                var il2CppStr = mscorlibIdx.FindType("Il2CppSystem.String")!;
                tokenIl2CppStrInstance = Assert.Single(il2CppStr.FindMethods("TrimInstance")).MetadataToken;
            }

            using (var acsIdx = InteropAssemblyIndex.Load(acsPath))
            {
                var player = acsIdx.FindType("EFT.Player")!;
                var loot = acsIdx.FindType("EFT.LootItem")!;
                var math = acsIdx.FindType("EFT.PrimitiveFoldedMath")!;

                tokenCleanShoot = Assert.Single(player.FindMethods("CleanShoot")).MetadataToken;
                tokenGuardedA = Assert.Single(player.FindMethods("GuardedSharedA")).MetadataToken;
                tokenGuardedB = Assert.Single(loot.FindMethods("GuardedSharedB")).MetadataToken;
                tokenSame1 = Assert.Single(player.FindMethods("SameClassShared1")).MetadataToken;
                tokenSame2 = Assert.Single(player.FindMethods("SameClassShared2")).MetadataToken;
                tokenAddA = Assert.Single(math.FindMethods("AddA")).MetadataToken;
                tokenAddB = Assert.Single(math.FindMethods("AddB")).MetadataToken;
                tokenAcceptStr = Assert.Single(math.FindMethods("AcceptManagedString")).MetadataToken;
                tokenAcceptObjBase = Assert.Single(math.FindMethods("AcceptIl2CppObjectBase")).MetadataToken;
                tokenLeaf = Assert.Single(player.FindMethods("UnmarkedLeafHelper")).MetadataToken;
                tokenUpdate = Assert.Single(player.FindMethods("Update")).MetadataToken;
            }

            var dbBytes = MetadataBinaryIndexesTests.BuildSyntheticMethodAddressDb(
                assemblies: ["Assembly-CSharp", "Il2Cppmscorlib"],
                entries:
                [
                    (0x1000L, tokenCleanShoot, 0),
                    (0x2000L, tokenGuardedA, 0),
                    (0x2000L, tokenGuardedB, 0),
                    (0x2400L, tokenSame1, 0),
                    (0x2400L, tokenSame2, 0),
                    (0x3000L, tokenAddA, 0),
                    (0x3000L, tokenAddB, 0),
                    (0x3400L, tokenAcceptStr, 0),
                    (0x3400L, tokenIl2CppStrInstance, 1),
                    (0x3400L, tokenAcceptObjBase, 0),
                    (0x4500L, tokenLeaf, 0),
                    (0x4600L, tokenUpdate, 0),
                ]);
            File.WriteAllBytes(Path.Combine(interopDir, "MethodAddressToToken.db"), dbBytes);

            // .pdata covers 0x1000..0x3100, leaving 0x4500 (UnmarkedLeafHelper) and 0x4600 (Update) outside .pdata
            var pdataPe = MetadataBinaryIndexesTests.BuildSyntheticPe64WithPdata(
                functions:
                [
                    (0x1000u, 0x1040u, 0x7000u),
                    (0x2000u, 0x2040u, 0x7020u),
                    (0x2400u, 0x2440u, 0x7040u),
                    (0x3000u, 0x3040u, 0x7060u),
                ]);
            File.WriteAllBytes(Path.Combine(tempRoot, "GameAssembly.dll"), pdataPe);

            using var universe = InteropUniverse.Open(tempRoot);

            // 1. Clean native method
            var clean = Assert.Single(InteropInspector.Inspect("EFT.Player.CleanShoot", universe).Methods);
            Assert.Equal(PatchabilityVerdict.Patchable, clean.Verdict);
            Assert.Equal(Il2CppBackingKind.NativeMethod, clean.BackingKind);
            Assert.Equal("0x1000", clean.NativeBody.Rva);
            Assert.Equal(1, clean.NativeBody.SharedRvaCount);
            Assert.Equal(SharedBodyGuardStatus.NotShared, clean.NativeBody.SharedBodyGuard);
            Assert.True(clean.NativeBody.HasPdataUnwindEntry);
            Assert.False(clean.NativeBody.IsPdataInlinedLeaf);

            // 2. [OverloadResolutionPriority(-1)] synthetic overload vs native overload
            var startCoroutines = InteropInspector.Inspect("UnityEngine.MonoBehaviour.StartCoroutine", universe).Methods;
            Assert.Equal(2, startCoroutines.Count);
            var syntheticOverload = Assert.Single(startCoroutines, static m => m.HasNegativeOverloadPriority);
            Assert.Equal(PatchabilityVerdict.UnpatchableSyntheticOverload, syntheticOverload.Verdict);
            var nativeOverload = Assert.Single(startCoroutines, static m => !m.HasNegativeOverloadPriority);
            Assert.Equal(PatchabilityVerdict.Patchable, nativeOverload.Verdict);

            // 3. FieldAccessor via property query ("EFT.Player.Health") and direct getter ("EFT.Player.get_Health")
            var propInspect = InteropInspector.Inspect("EFT.Player.Health", universe);
            Assert.True(propInspect.Found);
            Assert.Equal(2, propInspect.Methods.Count);
            Assert.All(propInspect.Methods, static m =>
            {
                Assert.Equal(Il2CppBackingKind.FieldAccessor, m.BackingKind);
                Assert.Equal(PatchabilityVerdict.UnpatchableFieldAccessor, m.Verdict);
            });

            // 4. Shared RVA across disjoint non-generic reference classes -> Win64SlotGuarded
            var guardedShared = Assert.Single(InteropInspector.Inspect("EFT.Player.GuardedSharedA", universe).Methods);
            Assert.Equal(PatchabilityVerdict.SharedNativeBody, guardedShared.Verdict);
            Assert.True(guardedShared.IsSharedNativeBody);
            Assert.Equal(2, guardedShared.NativeBody.SharedRvaCount);
            Assert.Contains("EFT.LootItem.GuardedSharedB", guardedShared.NativeBody.Sharers);
            Assert.Equal(SharedBodyGuardStatus.Win64SlotGuarded, guardedShared.NativeBody.SharedBodyGuard);

            // 5. Shared RVA across two methods on the SAME class -> PartiallyCheckable
            var sameClassShared = Assert.Single(InteropInspector.Inspect("EFT.Player.SameClassShared1", universe).Methods);
            Assert.Equal(PatchabilityVerdict.SharedNativeBody, sameClassShared.Verdict);
            Assert.Equal(SharedBodyGuardStatus.PartiallyCheckable, sameClassShared.NativeBody.SharedBodyGuard);

            // 6. Shared RVA across primitive-only static methods -> Unguarded
            var unguardedShared = Assert.Single(InteropInspector.Inspect("EFT.PrimitiveFoldedMath.AddA", universe).Methods);
            Assert.Equal(PatchabilityVerdict.SharedNativeBody, unguardedShared.Verdict);
            Assert.Equal(SharedBodyGuardStatus.Unguarded, unguardedShared.NativeBody.SharedBodyGuard);

            // 7. Unmarked .pdata leaf function vs Unity message
            var pdataLeaf = Assert.Single(InteropInspector.Inspect("EFT.Player.UnmarkedLeafHelper", universe).Methods);
            Assert.Equal(PatchabilityVerdict.InlinedByCallers, pdataLeaf.Verdict);
            Assert.True(pdataLeaf.IsInlined);
            Assert.False(pdataLeaf.NativeBody.HasPdataUnwindEntry);
            Assert.True(pdataLeaf.NativeBody.IsPdataInlinedLeaf);

            var unityMsg = Assert.Single(InteropInspector.Inspect("EFT.Player.Update", universe).Methods);
            Assert.Equal(PatchabilityVerdict.Patchable, unityMsg.Verdict);
            Assert.False(unityMsg.IsInlined);
            Assert.False(unityMsg.NativeBody.IsPdataInlinedLeaf);

            // 8. Generic method & reference-type generic class vs value-type-constrained generic class
            var genericMethod = Assert.Single(InteropInspector.Inspect("EFT.Player.SpawnGeneric", universe).Methods);
            Assert.Equal(PatchabilityVerdict.GenericSharedBody, genericMethod.Verdict);
            Assert.True(genericMethod.IsGenericSharedBody);

            var refGenericClass = Assert.Single(InteropInspector.Inspect("EFT.GenericRefRepo`1.Clear", universe).Methods);
            Assert.Equal(PatchabilityVerdict.GenericSharedBody, refGenericClass.Verdict);

            var structGenericClass = Assert.Single(InteropInspector.Inspect("EFT.GenericStructRepo`1.Clear", universe).Methods);
            Assert.Equal(PatchabilityVerdict.Patchable, structGenericClass.Verdict);

            // 9. System.String parameter shares native Il2CppString* slot with Il2CppSystem.String 'this' and Il2CppObjectBase -> PartiallyCheckable (NOT false Win64SlotGuarded!)
            var strStaticShared = Assert.Single(InteropInspector.Inspect("EFT.PrimitiveFoldedMath.AcceptManagedString", universe).Methods);
            Assert.Equal(PatchabilityVerdict.SharedNativeBody, strStaticShared.Verdict);
            Assert.Equal(SharedBodyGuardStatus.PartiallyCheckable, strStaticShared.NativeBody.SharedBodyGuard);

            var il2CppStrInstanceShared = Assert.Single(InteropInspector.Inspect("Il2CppSystem.String.TrimInstance", universe).Methods);
            Assert.Equal(PatchabilityVerdict.SharedNativeBody, il2CppStrInstanceShared.Verdict);
            Assert.Equal(SharedBodyGuardStatus.PartiallyCheckable, il2CppStrInstanceShared.NativeBody.SharedBodyGuard);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void Inspect_OneHopCallerParser_ResolvesSubHex_Ctors_ExplicitInterfaces_BracketAwareGenerics_TransitiveTraps_AndAmbiguousOverloads()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_inspect_callers_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            Directory.CreateDirectory(interopDir);

            var coreBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "UnityEngine.CoreModule",
                CommonInteropAttributesAndBaseTypesSource);
            File.WriteAllBytes(Path.Combine(interopDir, "UnityEngine.CoreModule.dll"), coreBytes);

            var il2CppMscorlibBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2Cppmscorlib",
                """
                using System;
                namespace Il2CppSystem
                {
                    public class String : Il2CppSystem.Object
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_TrimInstance = new IntPtr(1);
                        public String(IntPtr ptr) : base(ptr) { }
                        public void TrimInstance() { _ = NativeMethodInfoPtr_TrimInstance; }
                    }
                }
                """,
                [coreBytes]);
            var il2CppMscorlibPath = Path.Combine(interopDir, "Il2Cppmscorlib.dll");
            File.WriteAllBytes(il2CppMscorlibPath, il2CppMscorlibBytes);

            const string acsSource = """
                using System;
                using Il2CppInterop.Common.Attributes;
                using Il2CppInterop.Runtime.InteropTypes;
                using Il2CppInterop.Runtime.InteropTypes.Arrays;

                namespace Alpha
                {
                    public class Packet : Il2CppObjectBase { public Packet(IntPtr p) : base(p) { } }
                }

                namespace Beta
                {
                    public class Packet : Il2CppObjectBase { public Packet(IntPtr p) : base(p) { } }
                }

                namespace Dissonance
                {
                    public interface IDissonancePlayer : IIl2CppObjectBase
                    {
                        void Track(string channel);
                    }
                }

                namespace EFT
                {
                    public class BotOwner : Il2CppObjectBase { public BotOwner(IntPtr p) : base(p) { } }
                    public class AICorePoint : Il2CppObjectBase { public AICorePoint(IntPtr p) : base(p) { } }
                    public interface IEasyAssets : IIl2CppObjectBase { }

                    public class Turnstile : Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Ctor = new IntPtr(1);
                        private static readonly IntPtr NativeMethodInfoPtr_Cctor = new IntPtr(2);

                        static Turnstile() { _ = NativeMethodInfoPtr_Cctor; }
                        public Turnstile(IntPtr ptr) : base(ptr) { }
                        public Turnstile(BotOwner owner, int gateId) : base(IntPtr.Zero) { _ = NativeMethodInfoPtr_Ctor; }
                    }

                    public class InputTree : Il2CppObjectBase, Dissonance.IDissonancePlayer
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Track = new IntPtr(1);
                        public InputTree(IntPtr ptr) : base(ptr) { }

                        void Dissonance.IDissonancePlayer.Track(string channel) { _ = NativeMethodInfoPtr_Track; }
                    }

                    public class AudioMixerFader : Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Fade = new IntPtr(1);
                        public AudioMixerFader(IntPtr ptr) : base(ptr) { }

                        public void StartFade(string key, Il2CppSystem.Func<float, float> curve, ref bool done)
                        {
                            _ = NativeMethodInfoPtr_Fade;
                        }
                    }

                    public class Octree<T> : Il2CppObjectBase
                    {
                        public Octree(IntPtr ptr) : base(ptr) { }

                        public class Node : Il2CppObjectBase
                        {
                            private static readonly IntPtr NativeMethodInfoPtr_Insert = new IntPtr(1);
                            public Node(IntPtr ptr) : base(ptr) { }
                            public void Insert(T item, UnityEngine.Bounds bounds) { _ = NativeMethodInfoPtr_Insert; }
                        }
                    }

                    public static class EasyAssetsExtensions
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_TryGet = new IntPtr(1);
                        public static bool TryGetAsset<TAsset>(IEasyAssets assets, out TAsset result, Il2CppReferenceArray<AICorePoint> points)
                        {
                            _ = NativeMethodInfoPtr_TryGet;
                            result = default!;
                            return false;
                        }
                    }

                    public class OverloadHost : Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_D1 = new IntPtr(1);
                        private static readonly IntPtr NativeMethodInfoPtr_D2 = new IntPtr(2);
                        private static readonly IntPtr NativeMethodInfoPtr_Run = new IntPtr(3);

                        public OverloadHost(IntPtr ptr) : base(ptr) { }

                        // Two genuine native overloads with identical unqualified parameter type name 'Packet'
                        public void Dispatch(Alpha.Packet p) { _ = NativeMethodInfoPtr_D1; }
                        public void Dispatch(Beta.Packet p) { _ = NativeMethodInfoPtr_D2; }

                        // Native overload paired with synthetic [OverloadResolutionPriority(-1)] managed-delegate twin
                        public void RunCallback(Il2CppSystem.Action cb) { _ = NativeMethodInfoPtr_Run; }

                        [System.Runtime.CompilerServices.OverloadResolutionPriority(-1)]
                        public void RunCallback(System.Action cb) { }
                    }

                    public class TransitiveChain : Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Top = new IntPtr(1);
                        private static readonly IntPtr NativeMethodInfoPtr_Mid = new IntPtr(2);
                        private static readonly IntPtr NativeMethodInfoPtr_SharedA = new IntPtr(3);
                        private static readonly IntPtr NativeMethodInfoPtr_SharedB = new IntPtr(4);
                        private static readonly IntPtr NativeMethodInfoPtr_Leaf = new IntPtr(5);
                        private static readonly IntPtr NativeMethodInfoPtr_ForwardStub = new IntPtr(6);

                        public TransitiveChain(IntPtr ptr) : base(ptr) { }

                        public void TopEntryPoint() { _ = NativeMethodInfoPtr_Top; }

                        [InlinedInto(new[] { "EFT.TransitiveChain.TopEntryPoint()" }, 1, 0, null)]
                        public void MidInlinedCaller() { _ = NativeMethodInfoPtr_Mid; }

                        public void SharedCallerA() { _ = NativeMethodInfoPtr_SharedA; }
                        public void SharedCallerB() { _ = NativeMethodInfoPtr_SharedB; }

                        [InlinedInto(
                            new[]
                            {
                                "sub_1060F40",
                                "EFT.Turnstile..ctor(BotOwner, Int32)",
                                "EFT.Turnstile..cctor()",
                                "EFT.InputTree.Dissonance.IDissonancePlayer.Track(String)",
                                "EFT.AudioMixerFader.StartFade(String, Func`2<System.Single, System.Single>, Boolean&)",
                                "EFT.Octree`1+Node.Insert(!0, Bounds)",
                                "EFT.EasyAssetsExtensions.TryGetAsset(IEasyAssets, !!0&, Il2CppReferenceArray`1<EFT.AICorePoint>)",
                                "EFT.OverloadHost.Dispatch(Packet)",
                                "EFT.OverloadHost.RunCallback(Action)",
                                "EFT.TransitiveChain.MidInlinedCaller()",
                                "EFT.TransitiveChain.SharedCallerA()",
                            },
                            11,
                            0,
                            null)]
                        public bool ComplexInlinedTarget() { _ = NativeMethodInfoPtr_Leaf; return true; }

                        [InlinedInto(new string[0], 0, 0, "UnityEngine.Transform.set_parent(Transform)")]
                        public void EngineForwardingStub() { _ = NativeMethodInfoPtr_ForwardStub; }
                    }
                }
                """;

            var acsPath = SyntheticAssemblyCompiler.WriteAssembly(interopDir, "Assembly-CSharp", acsSource, [coreBytes]);

            int tokenSharedA;
            int tokenSharedB;
            using (var acsIdx = InteropAssemblyIndex.Load(acsPath))
            {
                var chain = acsIdx.FindType("EFT.TransitiveChain")!;
                tokenSharedA = Assert.Single(chain.FindMethods("SharedCallerA")).MetadataToken;
                tokenSharedB = Assert.Single(chain.FindMethods("SharedCallerB")).MetadataToken;
            }

            var dbBytes = MetadataBinaryIndexesTests.BuildSyntheticMethodAddressDb(
                assemblies: ["Assembly-CSharp"],
                entries:
                [
                    (0x5000L, tokenSharedA, 0),
                    (0x5000L, tokenSharedB, 0),
                ]);
            File.WriteAllBytes(Path.Combine(interopDir, "MethodAddressToToken.db"), dbBytes);

            var report = InteropInspector.Inspect("EFT.TransitiveChain.ComplexInlinedTarget", tempRoot);
            Assert.True(report.Found);
            Assert.Equal(InspectTargetKind.Member, report.TargetKind);
            Assert.Equal(1, report.AmbiguousCallerCount);

            var method = Assert.Single(report.Methods);
            Assert.Equal(PatchabilityVerdict.InlinedByCallers, method.Verdict);
            Assert.Equal(11, method.OneHopCallers.Count);

            // (a) sub_<HEX>
            var subCaller = method.OneHopCallers[0];
            Assert.Equal(CallerResolutionStatus.NativeSubroutine, subCaller.Status);
            Assert.False(subCaller.AmbiguousOverload);
            Assert.Equal("0x1060F40", subCaller.NativeRva);
            Assert.Empty(subCaller.Candidates);

            // (b) ..ctor and ..cctor
            var ctorCaller = method.OneHopCallers[1];
            Assert.Equal(CallerResolutionStatus.Resolved, ctorCaller.Status);
            var ctorCand = Assert.Single(ctorCaller.Candidates);
            Assert.Equal("EFT.Turnstile", ctorCand.DeclaringType);
            Assert.Equal(".ctor", ctorCand.MethodName);

            var cctorCaller = method.OneHopCallers[2];
            Assert.Equal(CallerResolutionStatus.Resolved, cctorCaller.Status);
            Assert.Equal(".cctor", Assert.Single(cctorCaller.Candidates).MethodName);

            // (c) Dotted explicit-interface method
            var explicitIfaceCaller = method.OneHopCallers[3];
            Assert.Equal(CallerResolutionStatus.Resolved, explicitIfaceCaller.Status);
            var explicitCand = Assert.Single(explicitIfaceCaller.Candidates);
            Assert.Equal("EFT.InputTree", explicitCand.DeclaringType);
            Assert.Equal("Dissonance.IDissonancePlayer.Track", explicitCand.MethodName);

            // (d) Bracket-aware multi-arg generic + byref + nested generic !0 + generic method !!0&
            var faderCaller = method.OneHopCallers[4];
            Assert.Equal(CallerResolutionStatus.Resolved, faderCaller.Status);
            Assert.Equal("StartFade", Assert.Single(faderCaller.Candidates).MethodName);

            var octreeCaller = method.OneHopCallers[5];
            Assert.Equal(CallerResolutionStatus.Resolved, octreeCaller.Status);
            var octreeCand = Assert.Single(octreeCaller.Candidates);
            Assert.Equal("EFT.Octree`1+Node", octreeCand.DeclaringType);
            Assert.Equal("Insert", octreeCand.MethodName);

            var tryGetCaller = method.OneHopCallers[6];
            Assert.Equal(CallerResolutionStatus.Resolved, tryGetCaller.Status);
            Assert.Equal("TryGetAsset", Assert.Single(tryGetCaller.Candidates).MethodName);

            // Ambiguous short parameter names ('Alpha.Packet' vs 'Beta.Packet') -> report BOTH with ambiguousOverload: true
            var ambiguousCaller = method.OneHopCallers[7];
            Assert.Equal(CallerResolutionStatus.AmbiguousOverload, ambiguousCaller.Status);
            Assert.True(ambiguousCaller.AmbiguousOverload);
            Assert.Equal(2, ambiguousCaller.Candidates.Count);
            Assert.Contains(ambiguousCaller.Candidates, static c => c.Signature.Contains("Alpha.Packet", StringComparison.Ordinal));
            Assert.Contains(ambiguousCaller.Candidates, static c => c.Signature.Contains("Beta.Packet", StringComparison.Ordinal));

            // Synthetic [OverloadResolutionPriority(-1)] twin does NOT cause false ambiguity on native caller strings
            var callbackCaller = method.OneHopCallers[8];
            Assert.Equal(CallerResolutionStatus.Resolved, callbackCaller.Status);
            Assert.False(callbackCaller.AmbiguousOverload);
            var callbackCand = Assert.Single(callbackCaller.Candidates);
            Assert.Contains("Il2CppSystem.Action", callbackCand.Signature, StringComparison.Ordinal);

            // Transitive AOT-inlined caller & transitive shared-RVA caller flagged
            var midCaller = method.OneHopCallers[9];
            Assert.Equal(CallerResolutionStatus.Resolved, midCaller.Status);
            var midCand = Assert.Single(midCaller.Candidates);
            Assert.True(midCand.IsInlined);
            Assert.Equal(PatchabilityVerdict.InlinedByCallers, midCand.Verdict);

            var sharedCaller = method.OneHopCallers[10];
            Assert.Equal(CallerResolutionStatus.Resolved, sharedCaller.Status);
            var sharedCand = Assert.Single(sharedCaller.Candidates);
            Assert.True(sharedCand.IsSharedNativeBody);
            Assert.Equal(2, sharedCand.SharedRvaCount);
            Assert.Equal(PatchabilityVerdict.SharedNativeBody, sharedCand.Verdict);

            // ForwardsTo resolution + global engine/BCL flag
            var forwardReport = InteropInspector.Inspect("EFT.TransitiveChain.EngineForwardingStub", tempRoot);
            var forwardMethod = Assert.Single(forwardReport.Methods);
            var forwardHop = Assert.Single(forwardMethod.OneHopCallers);
            Assert.Equal(CallerRelationKind.ForwardsTo, forwardHop.Relation);
            Assert.True(forwardHop.IsGlobalEngineOrBcl);
            Assert.Equal(CallerResolutionStatus.Resolved, forwardHop.Status);
            Assert.Equal("UnityEngine.Transform", Assert.Single(forwardHop.Candidates).DeclaringType);

            // Parameter-filtered user query directly accepts PassSptInlineMarks caller strings
            var filteredCtor = InteropInspector.Inspect("EFT.Turnstile..ctor(BotOwner, Int32)", tempRoot);
            Assert.True(filteredCtor.Found);
            var singleCtor = Assert.Single(filteredCtor.Methods);
            Assert.Equal(".ctor", singleCtor.Name);
            Assert.Contains("EFT.BotOwner", singleCtor.Signature, StringComparison.Ordinal);

            // Missing member on existing type keeps Type populated with Found=false; missing type sets Type=null with Found=false
            var missingMember = InteropInspector.Inspect("EFT.Turnstile.NoSuchMethod", tempRoot);
            Assert.False(missingMember.Found);
            Assert.Equal(InspectTargetKind.Member, missingMember.TargetKind);
            Assert.NotNull(missingMember.Type);
            Assert.Empty(missingMember.Methods);

            var missingType = InteropInspector.Inspect("NoSuchNamespace.NoSuchType", tempRoot);
            Assert.False(missingType.Found);
            Assert.Equal(InspectTargetKind.NotFound, missingType.TargetKind);
            Assert.Null(missingType.Type);
            Assert.Empty(missingType.Methods);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void Inspect_TypeFiltering_LimitSlicing_MemberExemption_AndPlainEnglishCheckScope_AreExact()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_inspect_slice_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            Directory.CreateDirectory(interopDir);

            var coreBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "UnityEngine.CoreModule",
                CommonInteropAttributesAndBaseTypesSource);
            File.WriteAllBytes(Path.Combine(interopDir, "UnityEngine.CoreModule.dll"), coreBytes);

            const string acsSource = """
                using System;
                using Il2CppInterop.Runtime.InteropTypes;

                namespace EFT
                {
                    public class SamplePlayer : UnityEngine.MonoBehaviour
                    {
                        private static readonly IntPtr NativeFieldInfoPtr_Health = new IntPtr(1);
                        private static readonly IntPtr NativeFieldInfoPtr_Stamina = new IntPtr(2);
                        private static readonly IntPtr NativeMethodInfoPtr_Move = new IntPtr(3);
                        private static readonly IntPtr NativeMethodInfoPtr_Shoot = new IntPtr(4);
                        private static readonly IntPtr NativeMethodInfoPtr_Reload = new IntPtr(5);

                        public SamplePlayer(IntPtr ptr) : base(ptr) { }

                        public float Health
                        {
                            get { _ = NativeFieldInfoPtr_Health; return 100f; }
                            set { _ = NativeFieldInfoPtr_Health; }
                        }

                        public float Stamina
                        {
                            get { _ = NativeFieldInfoPtr_Stamina; return 100f; }
                            set { _ = NativeFieldInfoPtr_Stamina; }
                        }

                        public void Move() { _ = NativeMethodInfoPtr_Move; }
                        public void Shoot() { _ = NativeMethodInfoPtr_Shoot; }
                        public void Reload() { _ = NativeMethodInfoPtr_Reload; }
                    }
                }
                """;

            SyntheticAssemblyCompiler.WriteAssembly(interopDir, "Assembly-CSharp", acsSource, [coreBytes]);

            using var universe = InteropUniverse.Open(tempRoot);

            // 1. Whole-type query with includeFieldAccessors=true returns every method including the 4 field accessors
            var fullType = InteropInspector.Inspect("EFT.SamplePlayer", universe, includeFieldAccessors: true);
            Assert.True(fullType.Found);
            Assert.Equal(InspectTargetKind.Type, fullType.TargetKind);
            Assert.Equal(0, fullType.OmittedFieldAccessors);
            Assert.Equal(0, fullType.OmittedByLimit);
            Assert.Equal(fullType.TotalMethods, fullType.ReturnedMethods);
            var fieldAccessorTotal = fullType.Methods.Count(static m => m.Verdict == PatchabilityVerdict.UnpatchableFieldAccessor);
            Assert.Equal(4, fieldAccessorTotal);

            // 2. Default whole-type query hides UnpatchableFieldAccessor while preserving full TotalMethods & UnpatchableCount
            var defaultType = InteropInspector.Inspect("EFT.SamplePlayer", universe);
            Assert.True(defaultType.Found);
            Assert.Equal(fullType.TotalMethods, defaultType.TotalMethods);
            Assert.Equal(fullType.UnpatchableCount, defaultType.UnpatchableCount);
            Assert.Equal(fullType.PatchableCount, defaultType.PatchableCount);
            Assert.Equal(4, defaultType.OmittedFieldAccessors);
            Assert.Equal(0, defaultType.OmittedByLimit);
            Assert.Equal(fullType.TotalMethods - 4, defaultType.ReturnedMethods);
            Assert.DoesNotContain(defaultType.Methods, static m => m.Verdict == PatchabilityVerdict.UnpatchableFieldAccessor);

            using (var sw = new StringWriter())
            {
                ReportFormatter.Format(defaultType, ReportFormat.Text, sw);
                var text = sw.ToString();
                Assert.Contains("Check scope: Partial SPT 5.0 checks", text, StringComparison.Ordinal);
                Assert.DoesNotContain("Capabilities:", text, StringComparison.Ordinal);
                Assert.DoesNotContain("interop=", text, StringComparison.Ordinal);
                Assert.Contains("4 unpatchable field accessor(s) hidden by default", text, StringComparison.Ordinal);
                Assert.Contains("--include-field-accessors", text, StringComparison.Ordinal);
            }

            // 3. Whole-type query with --limit 2 combines field-accessor filtering + limit slicing
            var limitedType = InteropInspector.Inspect("EFT.SamplePlayer", universe, limit: 2);
            Assert.Equal(fullType.TotalMethods, limitedType.TotalMethods);
            Assert.Equal(2, limitedType.ReturnedMethods);
            Assert.Equal(4, limitedType.OmittedFieldAccessors);
            Assert.Equal(fullType.TotalMethods - 4 - 2, limitedType.OmittedByLimit);
            Assert.Equal(limitedType.TotalMethods, limitedType.ReturnedMethods + limitedType.OmittedFieldAccessors + limitedType.OmittedByLimit);

            using (var sw = new StringWriter())
            {
                ReportFormatter.Format(limitedType, ReportFormat.Text, sw);
                var text = sw.ToString();
                Assert.Contains($"Showing 2 of {fullType.TotalMethods} method(s)", text, StringComparison.Ordinal);
                Assert.Contains("4 unpatchable field accessor(s) hidden by default", text, StringComparison.Ordinal);
                Assert.Contains("omitted by --limit", text, StringComparison.Ordinal);
            }

            // 4. --limit 0 summary-only (both default filtered and includeFieldAccessors=true)
            var limitZeroFiltered = InteropInspector.Inspect("EFT.SamplePlayer", universe, limit: 0);
            Assert.Equal(fullType.TotalMethods, limitZeroFiltered.TotalMethods);
            Assert.Equal(0, limitZeroFiltered.ReturnedMethods);
            Assert.Equal(4, limitZeroFiltered.OmittedFieldAccessors);
            Assert.Equal(fullType.TotalMethods - 4, limitZeroFiltered.OmittedByLimit);
            Assert.Empty(limitZeroFiltered.Methods);

            var limitZeroAll = InteropInspector.Inspect("EFT.SamplePlayer", universe, limit: 0, includeFieldAccessors: true);
            Assert.Equal(fullType.TotalMethods, limitZeroAll.TotalMethods);
            Assert.Equal(0, limitZeroAll.ReturnedMethods);
            Assert.Equal(0, limitZeroAll.OmittedFieldAccessors);
            Assert.Equal(fullType.TotalMethods, limitZeroAll.OmittedByLimit);

            using (var sw = new StringWriter())
            {
                ReportFormatter.Format(limitZeroAll, ReportFormat.Text, sw);
                var text = sw.ToString();
                Assert.Contains("--limit 0 summary-only", text, StringComparison.Ordinal);
                Assert.Contains($"{fullType.TotalMethods} omitted", text, StringComparison.Ordinal);
            }

            // 5. Explicit Member query NEVER filters UnpatchableFieldAccessor even with default includeFieldAccessors=false
            var memberHealth = InteropInspector.Inspect("EFT.SamplePlayer.Health", universe);
            Assert.True(memberHealth.Found);
            Assert.Equal(InspectTargetKind.Member, memberHealth.TargetKind);
            Assert.Equal(2, memberHealth.TotalMethods);
            Assert.Equal(2, memberHealth.ReturnedMethods);
            Assert.Equal(0, memberHealth.OmittedFieldAccessors);
            Assert.Equal(0, memberHealth.OmittedByLimit);
            Assert.All(memberHealth.Methods, static m => Assert.Equal(PatchabilityVerdict.UnpatchableFieldAccessor, m.Verdict));

            // Member query still honors --limit without hiding field accessors
            var memberHealthLimited = InteropInspector.Inspect("EFT.SamplePlayer.Health", universe, limit: 1);
            Assert.Equal(2, memberHealthLimited.TotalMethods);
            Assert.Equal(1, memberHealthLimited.ReturnedMethods);
            Assert.Equal(0, memberHealthLimited.OmittedFieldAccessors);
            Assert.Equal(1, memberHealthLimited.OmittedByLimit);

            // 6. Negative limit throws loudly
            Assert.Throws<ArgumentOutOfRangeException>(() => InteropInspector.Inspect("EFT.SamplePlayer", universe, limit: -1));
            Assert.Throws<ArgumentOutOfRangeException>(() => fullType.Slice(limit: -1));

            // 7. Plain-English Check scope header covers full, partial, ref-stubs, and degraded capability combinations
            var fullCapReport = new InspectReport(
                Query: "EFT.SamplePlayer",
                Found: false,
                TargetKind: InspectTargetKind.NotFound,
                Capabilities: new ScanCapabilities(true, false, true, true),
                Type: null,
                Methods: []);
            var degradedCapReport = new InspectReport(
                Query: "EFT.SamplePlayer",
                Found: false,
                TargetKind: InspectTargetKind.NotFound,
                Capabilities: new ScanCapabilities(false, false, false, false),
                Type: null,
                Methods: []);
            var refStubCapReport = new InspectReport(
                Query: "EFT.SamplePlayer",
                Found: false,
                TargetKind: InspectTargetKind.NotFound,
                Capabilities: new ScanCapabilities(true, true, false, false),
                Type: null,
                Methods: []);

            using (var sw = new StringWriter())
            {
                ReportFormatter.Format(fullCapReport, ReportFormat.Text, sw);
                Assert.Contains("Check scope: Full SPT 5.0 checks (interop DLLs, MethodAddressToToken.db, and GameAssembly.dll .pdata).", sw.ToString(), StringComparison.Ordinal);
                Assert.DoesNotContain("Capabilities:", sw.ToString(), StringComparison.Ordinal);
            }

            using (var sw = new StringWriter())
            {
                ReportFormatter.Format(degradedCapReport, ReportFormat.Text, sw);
                Assert.Contains("Check scope: Degraded", sw.ToString(), StringComparison.Ordinal);
            }

            using (var sw = new StringWriter())
            {
                ReportFormatter.Format(refStubCapReport, ReportFormat.Text, sw);
                Assert.Contains("Check scope: Partial SPT 5.0 checks (reference stubs only", sw.ToString(), StringComparison.Ordinal);
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void Inspect_NotFoundShortTypeName_SuggestsQualifiedCandidates_AndSupportsAnsiVerdictColors()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_inspect_ux_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            Directory.CreateDirectory(interopDir);

            SyntheticAssemblyCompiler.WriteAssembly(
                interopDir,
                "Assembly-CSharp",
                CommonInteropAttributesAndBaseTypesSource +
                """
                namespace EFT
                {
                    public class SamplePlayer : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_HealthyMethod = new IntPtr(1);
                        private static readonly IntPtr NativeMethodInfoPtr_InlinedMethod = new IntPtr(2);

                        public SamplePlayer(IntPtr p) : base(p) { }
                        [Il2CppInterop.Common.Attributes.CallerCount(2)]
                        public void HealthyMethod() { _ = NativeMethodInfoPtr_HealthyMethod; }

                        [Il2CppInterop.Common.Attributes.CallerCount(0)]
                        [Il2CppInterop.Common.Attributes.InlinedInto(new[] { "EFT.SamplePlayer.HealthyMethod()" }, 1, 0, null)]
                        public void InlinedMethod() { _ = NativeMethodInfoPtr_InlinedMethod; }
                    }
                }
                """);

            using var universe = InteropUniverse.Open(tempRoot, loadNativeMaps: false);

            // 1. Short unqualified type name suggests full namespace-qualified type in Notes
            var shortTypeMiss = InteropInspector.Inspect("SamplePlayer", universe);
            Assert.False(shortTypeMiss.Found);
            Assert.NotNull(shortTypeMiss.Notes);
            Assert.Contains("Did you mean:", shortTypeMiss.Notes, StringComparison.Ordinal);
            Assert.Contains("EFT.SamplePlayer", shortTypeMiss.Notes, StringComparison.Ordinal);

            // 2. Short unqualified Type.Member query suggests full Type.Member candidate in Notes
            var shortMemberMiss = InteropInspector.Inspect("SamplePlayer.HealthyMethod", universe);
            Assert.False(shortMemberMiss.Found);
            Assert.NotNull(shortMemberMiss.Notes);
            Assert.Contains("Did you mean:", shortMemberMiss.Notes, StringComparison.Ordinal);
            Assert.Contains("EFT.SamplePlayer.HealthyMethod", shortMemberMiss.Notes, StringComparison.Ordinal);

            // 3. InspectReportRenderer emits ANSI verdict colors only when useAnsi is enabled (zero ANSI on plain StringWriter)
            var foundReport = InteropInspector.Inspect("EFT.SamplePlayer", universe);
            Assert.True(foundReport.Found);

            using (var plainWriter = new StringWriter())
            {
                InspectReportRenderer.RenderText(foundReport, plainWriter);
                Assert.DoesNotContain("\u001b[", plainWriter.ToString(), StringComparison.Ordinal);
            }

            using (var ansiWriter = new StringWriter())
            {
                InspectReportRenderer.RenderText(foundReport, ansiWriter, useAnsi: true);
                var ansi = ansiWriter.ToString();
                Assert.Contains("\u001b[32m[Patchable]\u001b[0m", ansi, StringComparison.Ordinal);
                Assert.Contains("\u001b[31m[InlinedByCallers]\u001b[0m", ansi, StringComparison.Ordinal);
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void Inspect_NotFoundSuggestions_NeverFabricateMissingMembers_SupportCtors_AndFindNestedPlusLeaves()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_inspect_suggest_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            Directory.CreateDirectory(interopDir);

            SyntheticAssemblyCompiler.WriteAssembly(
                interopDir,
                "Assembly-CSharp",
                CommonInteropAttributesAndBaseTypesSource +
                """
                namespace EFT
                {
                    public class SamplePlayer : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Cctor = new IntPtr(1);
                        private static readonly IntPtr NativeMethodInfoPtr_HealthyMethod = new IntPtr(2);

                        static SamplePlayer() { _ = NativeMethodInfoPtr_Cctor; }
                        public SamplePlayer(IntPtr p) : base(p) { }
                        public void HealthyMethod() { _ = NativeMethodInfoPtr_HealthyMethod; }

                        public class HotNestedController : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
                        {
                            public HotNestedController(IntPtr p) : base(p) { }
                        }
                    }
                }
                """);

            SyntheticAssemblyCompiler.WriteAssembly(
                interopDir,
                "SplitUiAssembly",
                CommonInteropAttributesAndBaseTypesSource +
                """
                namespace EFT.UI
                {
                    public class TransferItemsScreen : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
                    {
                        public TransferItemsScreen(IntPtr p) : base(p) { }

                        public class TransferItemsScreenController : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
                        {
                            public TransferItemsScreenController(IntPtr p) : base(p) { }
                        }
                    }
                }
                """);

            using var universe = InteropUniverse.Open(tempRoot, loadNativeMaps: false);

            // 1. Missing member on unqualified type suggests the real type, never fabricated Type.DoesNotExist
            var missingMember = InteropInspector.Inspect("SamplePlayer.DoesNotExist", universe);
            Assert.False(missingMember.Found);
            Assert.NotNull(missingMember.Notes);
            Assert.Contains("EFT.SamplePlayer", missingMember.Notes, StringComparison.Ordinal);
            Assert.DoesNotContain("EFT.SamplePlayer.DoesNotExist", missingMember.Notes, StringComparison.Ordinal);

            // 2. Mismatched overload params suggests the verified member without the broken parameter tail
            var badOverload = InteropInspector.Inspect("SamplePlayer.HealthyMethod(Int32)", universe);
            Assert.False(badOverload.Found);
            Assert.NotNull(badOverload.Notes);
            Assert.Contains("Did you mean: EFT.SamplePlayer.HealthyMethod?", badOverload.Notes, StringComparison.Ordinal);
            Assert.DoesNotContain("EFT.SamplePlayer.HealthyMethod(Int32)", badOverload.Notes, StringComparison.Ordinal);

            // 3. Explicit ..ctor and ..cctor suggestions preserve double-dot syntax and re-query cleanly
            var ctorMiss = InteropInspector.Inspect("SamplePlayer..ctor", universe);
            Assert.False(ctorMiss.Found);
            Assert.NotNull(ctorMiss.Notes);
            Assert.Contains("Did you mean: EFT.SamplePlayer..ctor?", ctorMiss.Notes, StringComparison.Ordinal);
            Assert.True(InteropInspector.Inspect("EFT.SamplePlayer..ctor", universe).Found);

            var cctorMiss = InteropInspector.Inspect("SamplePlayer..cctor", universe);
            Assert.False(cctorMiss.Found);
            Assert.NotNull(cctorMiss.Notes);
            Assert.Contains("Did you mean: EFT.SamplePlayer..cctor?", cctorMiss.Notes, StringComparison.Ordinal);
            Assert.True(InteropInspector.Inspect("EFT.SamplePlayer..cctor", universe).Found);

            // 4. Nested '+' leaf queries work for both hot Assembly-CSharp and unloaded split assemblies
            var hotNestedLeaf = InteropInspector.Inspect("HotNestedController", universe);
            Assert.False(hotNestedLeaf.Found);
            Assert.Contains("EFT.SamplePlayer+HotNestedController", hotNestedLeaf.Notes!, StringComparison.Ordinal);

            var splitNestedLeaf = InteropInspector.Inspect("TransferItemsScreenController", universe);
            Assert.False(splitNestedLeaf.Found);
            Assert.Contains("EFT.UI.TransferItemsScreen+TransferItemsScreenController", splitNestedLeaf.Notes!, StringComparison.Ordinal);

            // 5. Outer.Inner (dot-alias) and Outer+Inner suffix queries suggest canonical Namespace.Outer+Inner
            var dotAliasSuffix = InteropInspector.Inspect("TransferItemsScreen.TransferItemsScreenController", universe);
            Assert.False(dotAliasSuffix.Found);
            Assert.Contains("EFT.UI.TransferItemsScreen+TransferItemsScreenController", dotAliasSuffix.Notes!, StringComparison.Ordinal);

            var plusSuffix = InteropInspector.Inspect("TransferItemsScreen+TransferItemsScreenController", universe);
            Assert.False(plusSuffix.Found);
            Assert.Contains("EFT.UI.TransferItemsScreen+TransferItemsScreenController", plusSuffix.Notes!, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void Inspect_GenericArityHints_HandleBareNames_ShortAngleGenerics_AndPowerShellDroppedBackticks()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_inspect_generic_hints_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            Directory.CreateDirectory(interopDir);

            SyntheticAssemblyCompiler.WriteAssembly(
                interopDir,
                "Assembly-CSharp",
                CommonInteropAttributesAndBaseTypesSource +
                """
                namespace EFT.HealthSystem
                {
                    public class BaseHealthController<T> : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_DoWork = new IntPtr(1);
                        public BaseHealthController(IntPtr p) : base(p) { }
                        public void DoWork() { _ = NativeMethodInfoPtr_DoWork; }

                        public class BodyPartHealHelper : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
                        {
                            private static readonly IntPtr NativeMethodInfoPtr_Heal = new IntPtr(2);
                            public BodyPartHealHelper(IntPtr p) : base(p) { }
                            public void Heal() { _ = NativeMethodInfoPtr_Heal; }
                        }
                    }
                }
                """);

            using var universe = InteropUniverse.Open(tempRoot, loadNativeMaps: false);

            // 1. Bare generic name without arity suffix matches EFT.HealthSystem.BaseHealthController`1 without PowerShell tip
            var bareGeneric = InteropInspector.Inspect("BaseHealthController", universe);
            Assert.False(bareGeneric.Found);
            Assert.NotNull(bareGeneric.Notes);
            Assert.Contains("EFT.HealthSystem.BaseHealthController`1", bareGeneric.Notes, StringComparison.Ordinal);
            Assert.DoesNotContain("Tip: in PowerShell", bareGeneric.Notes, StringComparison.Ordinal);

            // 2. Short C# <T> nested generic syntax matches EFT.HealthSystem.BaseHealthController`1+BodyPartHealHelper
            var shortAngleNested = InteropInspector.Inspect("BaseHealthController<T>+BodyPartHealHelper", universe);
            Assert.False(shortAngleNested.Found);
            Assert.NotNull(shortAngleNested.Notes);
            Assert.Contains("EFT.HealthSystem.BaseHealthController`1+BodyPartHealHelper", shortAngleNested.Notes, StringComparison.Ordinal);
            Assert.DoesNotContain("Tip: in PowerShell", shortAngleNested.Notes, StringComparison.Ordinal);

            // 3. Short C# <T> nested generic + member query matches verified member
            var shortAngleMember = InteropInspector.Inspect("BaseHealthController<T>+BodyPartHealHelper.Heal", universe);
            Assert.False(shortAngleMember.Found);
            Assert.NotNull(shortAngleMember.Notes);
            Assert.Contains("EFT.HealthSystem.BaseHealthController`1+BodyPartHealHelper.Heal", shortAngleMember.Notes, StringComparison.Ordinal);

            // 4. PowerShell dropped-backtick queries suggest canonical backtick type AND append single-quote/<T> tip
            var droppedOuter = InteropInspector.Inspect("BaseHealthController1", universe);
            Assert.False(droppedOuter.Found);
            Assert.NotNull(droppedOuter.Notes);
            Assert.Contains("EFT.HealthSystem.BaseHealthController`1", droppedOuter.Notes, StringComparison.Ordinal);
            Assert.Contains("Tip: in PowerShell", droppedOuter.Notes, StringComparison.Ordinal);
            Assert.Contains("single-quote", droppedOuter.Notes, StringComparison.Ordinal);
            Assert.Contains("<T>", droppedOuter.Notes, StringComparison.Ordinal);

            var droppedNested = InteropInspector.Inspect("BaseHealthController1+BodyPartHealHelper", universe);
            Assert.False(droppedNested.Found);
            Assert.NotNull(droppedNested.Notes);
            Assert.Contains("EFT.HealthSystem.BaseHealthController`1+BodyPartHealHelper", droppedNested.Notes, StringComparison.Ordinal);
            Assert.Contains("Tip: in PowerShell", droppedNested.Notes, StringComparison.Ordinal);

            var droppedQualifiedNested = InteropInspector.Inspect("EFT.HealthSystem.BaseHealthController1+BodyPartHealHelper", universe);
            Assert.False(droppedQualifiedNested.Found);
            Assert.NotNull(droppedQualifiedNested.Notes);
            Assert.Contains("EFT.HealthSystem.BaseHealthController`1+BodyPartHealHelper", droppedQualifiedNested.Notes, StringComparison.Ordinal);
            Assert.Contains("Tip: in PowerShell", droppedQualifiedNested.Notes, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void Inspect_MembersOptIn_DecodesPropertiesAndNonPlumbingFields_WhileKeepingDefaultOutputUnchanged()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_inspect_members_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            Directory.CreateDirectory(interopDir);

            SyntheticAssemblyCompiler.WriteAssembly(
                interopDir,
                "Assembly-CSharp",
                CommonInteropAttributesAndBaseTypesSource +
                """
                namespace EFT.HealthSystem
                {
                    public class ActiveHealthController : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeFieldInfoPtr__health = new IntPtr(1);
                        private static readonly int NativeFieldOffset__health = 16;
                        private static readonly IntPtr NativeMethodInfoPtr_get_IsAlive = new IntPtr(2);
                        private static readonly IntPtr NativeInterfaceMethodInfoPtr_Tick = new IntPtr(3);
                        private static readonly IntPtr NativeDirectCallPtr_Tick = new IntPtr(4);

                        public const int MaxBodyParts = 7;
                        public static readonly string DefaultTag = "active";
                        public float RawScale;
                        private int _managedCounter;

                        public ActiveHealthController(IntPtr p) : base(p) { }

                        public float Health
                        {
                            get { _ = NativeFieldInfoPtr__health; return 100f; }
                            set { _ = NativeFieldInfoPtr__health; }
                        }

                        public bool IsAlive
                        {
                            get { _ = NativeMethodInfoPtr_get_IsAlive; return true; }
                        }

                        public static int InstanceCount
                        {
                            get { _ = NativeMethodInfoPtr_get_IsAlive; return 1; }
                        }

                        public void Tick() { _ = NativeInterfaceMethodInfoPtr_Tick; _ = NativeDirectCallPtr_Tick; _ = NativeFieldOffset__health; _ = _managedCounter; }
                    }
                }
                """);

            using var universe = InteropUniverse.Open(tempRoot, loadNativeMaps: false);

            // 1. Default inspect (includeMembers: false) omits Properties/Fields in model, text, and JSON
            var defaultReport = InteropInspector.Inspect("EFT.HealthSystem.ActiveHealthController", universe);
            Assert.True(defaultReport.Found);
            Assert.Null(defaultReport.Properties);
            Assert.Null(defaultReport.Fields);

            using (var sw = new StringWriter())
            {
                ReportFormatter.Format(defaultReport, ReportFormat.Text, sw);
                var defaultText = sw.ToString();
                Assert.DoesNotContain("Properties (", defaultText, StringComparison.Ordinal);
                Assert.DoesNotContain("Fields (", defaultText, StringComparison.Ordinal);
            }

            using (var sw = new StringWriter())
            {
                ReportFormatter.Format(defaultReport, ReportFormat.Json, sw);
                using var defaultDoc = System.Text.Json.JsonDocument.Parse(sw.ToString());
                Assert.False(defaultDoc.RootElement.TryGetProperty("properties", out _));
                Assert.False(defaultDoc.RootElement.TryGetProperty("fields", out _));
            }

            // 2. Opt-in inspect --members includes grouped properties & non-plumbing CLR fields, filtering all 5 Native* plumbing prefixes
            var membersReport = InteropInspector.Inspect(
                "EFT.HealthSystem.ActiveHealthController",
                universe,
                limit: 0,
                includeMembers: true);
            Assert.True(membersReport.Found);
            Assert.NotNull(membersReport.Properties);
            Assert.NotNull(membersReport.Fields);
            Assert.Empty(membersReport.Methods);

            Assert.Equal(3, membersReport.Properties.Count);
            var healthProp = Assert.Single(membersReport.Properties, static p => p.Name == "Health");
            Assert.Equal("System.Single", healthProp.Type);
            Assert.True(healthProp.HasGetter);
            Assert.True(healthProp.HasSetter);
            Assert.False(healthProp.IsStatic);
            Assert.Equal(Il2CppBackingKind.FieldAccessor, healthProp.BackingKind);

            var aliveProp = Assert.Single(membersReport.Properties, static p => p.Name == "IsAlive");
            Assert.Equal("System.Boolean", aliveProp.Type);
            Assert.True(aliveProp.HasGetter);
            Assert.False(aliveProp.HasSetter);
            Assert.Equal(Il2CppBackingKind.NativeMethod, aliveProp.BackingKind);

            var countProp = Assert.Single(membersReport.Properties, static p => p.Name == "InstanceCount");
            Assert.True(countProp.IsStatic);

            Assert.Equal(4, membersReport.Fields.Count);
            Assert.DoesNotContain(membersReport.Fields, static f => f.Name.StartsWith("NativeFieldInfoPtr_", StringComparison.Ordinal));
            Assert.DoesNotContain(membersReport.Fields, static f => f.Name.StartsWith("NativeFieldOffset_", StringComparison.Ordinal));
            Assert.DoesNotContain(membersReport.Fields, static f => f.Name.StartsWith("NativeMethodInfoPtr_", StringComparison.Ordinal));
            Assert.DoesNotContain(membersReport.Fields, static f => f.Name.StartsWith("NativeInterfaceMethodInfoPtr_", StringComparison.Ordinal));
            Assert.DoesNotContain(membersReport.Fields, static f => f.Name.StartsWith("NativeDirectCallPtr_", StringComparison.Ordinal));

            var constField = Assert.Single(membersReport.Fields, static f => f.Name == "MaxBodyParts");
            Assert.Equal("System.Int32", constField.Type);
            Assert.True(constField.IsLiteral);
            Assert.True(constField.IsStatic);
            Assert.True(constField.IsPublic);

            var readonlyField = Assert.Single(membersReport.Fields, static f => f.Name == "DefaultTag");
            Assert.True(readonlyField.IsStatic);
            Assert.True(readonlyField.IsInitOnly);
            Assert.True(readonlyField.IsPublic);

            var privateField = Assert.Single(membersReport.Fields, static f => f.Name == "_managedCounter");
            Assert.False(privateField.IsPublic);
            Assert.False(privateField.IsStatic);

            using (var sw = new StringWriter())
            {
                ReportFormatter.Format(membersReport, ReportFormat.Text, sw);
                var text = sw.ToString();
                Assert.Contains("Properties (3):", text, StringComparison.Ordinal);
                Assert.Contains("System.Single Health { get; set; } [FieldAccessor]", text, StringComparison.Ordinal);
                Assert.Contains("System.Boolean IsAlive { get; } [NativeMethod]", text, StringComparison.Ordinal);
                Assert.Contains("static System.Int32 InstanceCount { get; } [NativeMethod]", text, StringComparison.Ordinal);
                Assert.Contains("Fields (4):", text, StringComparison.Ordinal);
                Assert.Contains("public const System.Int32 MaxBodyParts", text, StringComparison.Ordinal);
                Assert.Contains("public static readonly System.String DefaultTag", text, StringComparison.Ordinal);
                Assert.DoesNotContain("NativeFieldInfoPtr_", text, StringComparison.Ordinal);
            }

            using (var sw = new StringWriter())
            {
                ReportFormatter.Format(membersReport, ReportFormat.Json, sw);
                using var doc = System.Text.Json.JsonDocument.Parse(sw.ToString());
                Assert.Equal(3, doc.RootElement.GetProperty("properties").GetArrayLength());
                Assert.Equal(4, doc.RootElement.GetProperty("fields").GetArrayLength());
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void InspectReportRenderer_StylesAmbiguousOverloadTagAndCandidateVerdictsWhenAnsiEnabled()
    {
        var report = new InspectReport(
            Query: "EFT.Host.Target",
            Found: true,
            TargetKind: InspectTargetKind.Member,
            Capabilities: new ScanCapabilities(true, false, true, true),
            Type: new InspectedTypeInfo(
                AssemblyName: "Assembly-CSharp",
                AssemblyPath: @"D:\SPT5.0\BepInEx\interop\Assembly-CSharp.dll",
                OriginTier: AssemblyOriginTier.Interop,
                IsReferenceAssembly: false,
                FullName: "EFT.Host",
                MetadataToken: "0x02000010",
                TypeKind: "Class",
                IsAbstract: false,
                IsSealed: false,
                GenericArity: 0,
                ObfuscatedName: null,
                BaseChain: ["Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase"],
                Interfaces: [],
                IsIl2CppObjectBase: true,
                IsNonBlittableValueTypeBox: false,
                IsBlittableClrValueType: false,
                HasCloneMethod: false,
                FieldCount: 0,
                PropertyCount: 0,
                MethodCount: 1),
            Methods:
            [
                new InspectedMethodInfo(
                    Name: "Target",
                    Signature: "Void Target()",
                    MetadataToken: "0x06000020",
                    ObfuscatedName: null,
                    IsStatic: false,
                    IsVirtual: false,
                    IsAbstract: false,
                    IsConstructor: false,
                    GenericArity: 0,
                    BackingKind: Il2CppBackingKind.NativeMethod,
                    HasNegativeOverloadPriority: false,
                    CallerCount: 0,
                    InlinedInto: new InspectedInlinedIntoInfo(1, 0, ["EFT.OverloadHost.Dispatch(Packet)"], null),
                    NativeBody: new InspectedNativeBodyInfo("0x1000", 1, [], SharedBodyGuardStatus.NotShared, true, false),
                    IsInlined: true,
                    IsSharedNativeBody: false,
                    IsGenericSharedBody: false,
                    Verdict: PatchabilityVerdict.InlinedByCallers,
                    PatchNotes: [],
                    OneHopCallers:
                    [
                        new InspectedCallerResolution(
                            RawDescription: "EFT.OverloadHost.Dispatch(Packet)",
                            Relation: CallerRelationKind.InlinedCaller,
                            Status: CallerResolutionStatus.AmbiguousOverload,
                            AmbiguousOverload: true,
                            IsGlobalEngineOrBcl: false,
                            NativeRva: null,
                            Candidates:
                            [
                                new InspectedCallerCandidate(
                                    AssemblyName: "Assembly-CSharp",
                                    DeclaringType: "EFT.OverloadHost",
                                    MethodName: "Dispatch",
                                    Signature: "Void Dispatch(Alpha.Packet)",
                                    MetadataToken: "0x06000021",
                                    BackingKind: Il2CppBackingKind.NativeMethod,
                                    NativeRva: "0x2000",
                                    SharedRvaCount: 1,
                                    SharedBodyGuard: SharedBodyGuardStatus.NotShared,
                                    CallerCount: 2,
                                    IsInlined: false,
                                    InlinedCallerCount: 0,
                                    DirectCalls: null,
                                    IsPdataInlinedLeaf: false,
                                    IsSharedNativeBody: false,
                                    IsGenericSharedBody: false,
                                    Verdict: PatchabilityVerdict.Patchable),
                                new InspectedCallerCandidate(
                                    AssemblyName: "Assembly-CSharp",
                                    DeclaringType: "EFT.OverloadHost",
                                    MethodName: "Dispatch",
                                    Signature: "Void Dispatch(Beta.Packet)",
                                    MetadataToken: "0x06000022",
                                    BackingKind: Il2CppBackingKind.NativeMethod,
                                    NativeRva: "0x2010",
                                    SharedRvaCount: 2,
                                    SharedBodyGuard: SharedBodyGuardStatus.Unguarded,
                                    CallerCount: 1,
                                    IsInlined: false,
                                    InlinedCallerCount: 0,
                                    DirectCalls: null,
                                    IsPdataInlinedLeaf: false,
                                    IsSharedNativeBody: true,
                                    IsGenericSharedBody: false,
                                    Verdict: PatchabilityVerdict.SharedNativeBody),
                            ],
                            Notes: string.Empty),
                    ]),
            ]);

        using (var plainWriter = new StringWriter())
        {
            InspectReportRenderer.RenderText(report, plainWriter);
            var plain = plainWriter.ToString();
            Assert.DoesNotContain("\u001b[", plain, StringComparison.Ordinal);
            Assert.Contains("[AMBIGUOUS OVERLOAD]", plain, StringComparison.Ordinal);
            Assert.Contains("* [Patchable]", plain, StringComparison.Ordinal);
            Assert.Contains("* [SharedNativeBody]", plain, StringComparison.Ordinal);
        }

        using (var ansiWriter = new StringWriter())
        {
            InspectReportRenderer.RenderText(report, ansiWriter, useAnsi: true);
            var ansi = ansiWriter.ToString();
            Assert.Contains("\u001b[33m[AMBIGUOUS OVERLOAD]\u001b[0m", ansi, StringComparison.Ordinal);
            Assert.Contains("* \u001b[32m[Patchable]\u001b[0m", ansi, StringComparison.Ordinal);
            Assert.Contains("* \u001b[33m[SharedNativeBody]\u001b[0m", ansi, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Inspect_InheritedMemberMiss_ParamMismatchOverloads_AndCopyPasteNormalization_WorkDeterministically()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_inspect_w1_norm_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            Directory.CreateDirectory(interopDir);

            var coreBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "UnityEngine.CoreModule",
                CommonInteropAttributesAndBaseTypesSource);
            File.WriteAllBytes(Path.Combine(interopDir, "UnityEngine.CoreModule.dll"), coreBytes);

            const string acsSource = """
                using System;
                using Il2CppInterop.Runtime.InteropTypes;

                namespace EFT
                {
                    public class BaseFighter : Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_TakeDamage = new IntPtr(1);
                        private static readonly IntPtr NativeMethodInfoPtr_Heal = new IntPtr(2);
                        public BaseFighter(IntPtr ptr) : base(ptr) { }
                        public void TakeDamage(float amount) { _ = NativeMethodInfoPtr_TakeDamage; }
                        public void Heal(int hp) { _ = NativeMethodInfoPtr_Heal; }
                    }

                    public class DerivedFighter : BaseFighter
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Ctor = new IntPtr(1);
                        private static readonly IntPtr NativeMethodInfoPtr_Fire = new IntPtr(2);
                        private static readonly IntPtr NativeMethodInfoPtr_Fire2 = new IntPtr(3);
                        private static readonly IntPtr NativeMethodInfoPtr_Fire3 = new IntPtr(4);
                        private static readonly IntPtr NativeMethodInfoPtr_Fire4 = new IntPtr(5);
                        private static readonly IntPtr NativeMethodInfoPtr_Fire5 = new IntPtr(6);
                        private static readonly IntPtr NativeMethodInfoPtr_Fire6 = new IntPtr(7);

                        public DerivedFighter(IntPtr ptr) : base(ptr) { }
                        public DerivedFighter(int id) : base(IntPtr.Zero) { _ = NativeMethodInfoPtr_Ctor; }

                        public void Fire(int a) { _ = NativeMethodInfoPtr_Fire; }
                        public void Fire(int a, int b) { _ = NativeMethodInfoPtr_Fire2; }
                        public void Fire(string tag) { _ = NativeMethodInfoPtr_Fire3; }
                        public void Fire(float speed) { _ = NativeMethodInfoPtr_Fire4; }
                        public void Fire(bool burst) { _ = NativeMethodInfoPtr_Fire5; }
                        public void Fire(double precise) { _ = NativeMethodInfoPtr_Fire6; }

                        [System.Runtime.CompilerServices.OverloadResolutionPriority(-1)]
                        public void Fire(System.Action cb) { }

                        public class NestedTurret : Il2CppObjectBase
                        {
                            private static readonly IntPtr NativeMethodInfoPtr_Aim = new IntPtr(1);
                            public NestedTurret(IntPtr ptr) : base(ptr) { }
                            public void Aim(float yaw) { _ = NativeMethodInfoPtr_Aim; }
                        }
                    }
                }
                """;
            SyntheticAssemblyCompiler.WriteAssembly(interopDir, "Assembly-CSharp", acsSource, [coreBytes]);

            using var universe = InteropUniverse.Open(tempRoot, loadNativeMaps: false);

            // 1. Inherited member miss (both branch 3 without params and branch 1 with params) reports base type + SPTIL035
            var inheritedNoParams = InteropInspector.Inspect("EFT.DerivedFighter.TakeDamage", universe);
            Assert.False(inheritedNoParams.Found);
            Assert.Equal(InspectTargetKind.Member, inheritedNoParams.TargetKind);
            Assert.Contains("EFT.BaseFighter", inheritedNoParams.Notes, StringComparison.Ordinal);
            Assert.Contains("SPTIL035", inheritedNoParams.Notes, StringComparison.Ordinal);

            var inheritedWithParams = InteropInspector.Inspect("EFT.DerivedFighter.TakeDamage(Single)", universe);
            Assert.False(inheritedWithParams.Found);
            Assert.Equal(InspectTargetKind.Member, inheritedWithParams.TargetKind);
            Assert.Contains("EFT.BaseFighter", inheritedWithParams.Notes, StringComparison.Ordinal);
            Assert.Contains("SPTIL035", inheritedWithParams.Notes, StringComparison.Ordinal);

            // 2. Parameter-list mismatch lists up to 5 actual overloads (native before synthetic) + (and N more)
            var mismatch = InteropInspector.Inspect("EFT.DerivedFighter.Fire(Guid)", universe);
            Assert.False(mismatch.Found);
            Assert.Contains("Available overload", mismatch.Notes, StringComparison.Ordinal);
            Assert.Contains("(and 2 more)", mismatch.Notes, StringComparison.Ordinal);
            Assert.DoesNotContain("System.Action", mismatch.Notes, StringComparison.Ordinal);

            // 3. Copy-paste query normalization: Rider M:/T:/P:/F:, .#ctor, stack trace 'at ... in <file>:line N', C# modifiers/return types, Harmony ':', dnSpy '/'
            Assert.True(InteropInspector.Inspect("M:EFT.DerivedFighter.#ctor(System.Int32)", universe).Found);
            Assert.True(InteropInspector.Inspect("T:EFT.DerivedFighter", universe).Found);
            Assert.True(InteropInspector.Inspect("at EFT.DerivedFighter.Fire(Int32 a) in C:\\repo\\Patch.cs:line 42", universe).Found);
            Assert.True(InteropInspector.Inspect("public virtual void EFT.DerivedFighter.Fire(int a)", universe).Found);
            Assert.True(InteropInspector.Inspect("EFT.DerivedFighter:Fire(Int32)", universe).Found);
            Assert.True(InteropInspector.Inspect("EFT.DerivedFighter/NestedTurret.Aim", universe).Found);
            Assert.True(InteropInspector.Inspect("EFT.DerivedFighter/NestedTurret:Aim(Single)", universe).Found);

            // 4. File-path bail-out preserves file-path hint
            var filePathQuery = InteropInspector.Inspect(@"C:\mods\MyMod.dll", universe);
            Assert.False(filePathQuery.Found);
            Assert.Contains("use 'scan' or 'check-patches'", filePathQuery.Notes, StringComparison.Ordinal);

            var relPathQuery = InteropInspector.Inspect("./MyMod.csproj", universe);
            Assert.False(relPathQuery.Found);
            Assert.Contains("use 'scan' or 'check-patches'", relPathQuery.Notes, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void Inspect_Filter_PatchableOnly_NestedTypes_AndPartitionInvariant_AreDeterministic()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_inspect_w1_filter_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            Directory.CreateDirectory(interopDir);

            var coreBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "UnityEngine.CoreModule",
                CommonInteropAttributesAndBaseTypesSource);
            File.WriteAllBytes(Path.Combine(interopDir, "UnityEngine.CoreModule.dll"), coreBytes);

            const string acsSource = """
                using System;
                using Il2CppInterop.Common.Attributes;
                using Il2CppInterop.Runtime.InteropTypes;

                namespace EFT
                {
                    public class FilterHost : Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeFieldInfoPtr_Hp = new IntPtr(1);
                        private static readonly IntPtr NativeMethodInfoPtr_ApplyDamage = new IntPtr(2);
                        private static readonly IntPtr NativeMethodInfoPtr_ResetState = new IntPtr(3);
                        private static readonly IntPtr NativeMethodInfoPtr_InlinedTick = new IntPtr(4);

                        public FilterHost(IntPtr ptr) : base(ptr) { }

                        public float Hp
                        {
                            get { _ = NativeFieldInfoPtr_Hp; return 100f; }
                            set { _ = NativeFieldInfoPtr_Hp; }
                        }

                        [ObfuscatedName("method_77")]
                        public void ApplyDamage(float dmg) { _ = NativeMethodInfoPtr_ApplyDamage; }

                        public void ResetState(string reason) { _ = NativeMethodInfoPtr_ResetState; }

                        [InlinedInto(new[] { "EFT.FilterHost.ApplyDamage(Single)" }, 1, 0, null)]
                        public void InlinedTick() { _ = NativeMethodInfoPtr_InlinedTick; }

                        // Managed helper (no NativeMethodInfoPtr_* reference -> ManagedWrapperOrUnstripped)
                        public void ManagedHelper() { }

                        public class PublicNested : Il2CppObjectBase
                        {
                            private static readonly IntPtr NativeMethodInfoPtr_Run = new IntPtr(1);
                            public PublicNested(IntPtr ptr) : base(ptr) { }
                            public void Run() { _ = NativeMethodInfoPtr_Run; }
                        }

                        [ObfuscatedName("Class42")]
                        private sealed class ClosureNested
                        {
                            public void Invoke() { }
                        }
                    }
                }
                """;
            SyntheticAssemblyCompiler.WriteAssembly(interopDir, "Assembly-CSharp", acsSource, [coreBytes]);

            using var universe = InteropUniverse.Open(tempRoot, loadNativeMaps: false);

            // 1. Default inspect omits omittedByFilter and nestedTypes from JSON
            var defaultReport = InteropInspector.Inspect("EFT.FilterHost", universe);
            Assert.Equal(0, defaultReport.OmittedByFilter);
            Assert.Null(defaultReport.NestedTypes);
            Assert.Equal(
                defaultReport.TotalMethods,
                defaultReport.ReturnedMethods + defaultReport.OmittedFieldAccessors + defaultReport.OmittedByFilter + defaultReport.OmittedByLimit);

            using (var sw = new StringWriter())
            {
                ReportFormatter.Format(defaultReport, ReportFormat.Json, sw);
                using var doc = System.Text.Json.JsonDocument.Parse(sw.ToString());
                Assert.False(doc.RootElement.GetProperty("summary").TryGetProperty("omittedByFilter", out _));
                Assert.False(doc.RootElement.TryGetProperty("nestedTypes", out _));
            }

            // 2. --filter matches Name, Signature, and [ObfuscatedName] (case-insensitive)
            var byObf = InteropInspector.Inspect("EFT.FilterHost", universe, filter: "METHOD_77");
            Assert.Equal("ApplyDamage", Assert.Single(byObf.Methods).Name);
            Assert.True(byObf.OmittedByFilter > 0);
            Assert.Equal(
                byObf.TotalMethods,
                byObf.ReturnedMethods + byObf.OmittedFieldAccessors + byObf.OmittedByFilter + byObf.OmittedByLimit);

            var bySig = InteropInspector.Inspect("EFT.FilterHost", universe, filter: "system.string");
            Assert.Equal("ResetState", Assert.Single(bySig.Methods).Name);

            // 3. --patchable-only strictly matches PatchabilityVerdict.Patchable (excludes ManagedWrapperOrUnstripped)
            var patchable = InteropInspector.Inspect("EFT.FilterHost", universe, patchableOnly: true);
            Assert.Equal(patchable.PatchableCount, patchable.ReturnedMethods);
            Assert.All(patchable.Methods, static m => Assert.Equal(PatchabilityVerdict.Patchable, m.Verdict));
            Assert.DoesNotContain(patchable.Methods, static m => m.Name == "ManagedHelper");
            Assert.Equal(
                patchable.TotalMethods,
                patchable.ReturnedMethods + patchable.OmittedFieldAccessors + patchable.OmittedByFilter + patchable.OmittedByLimit);

            // 4. --filter + --patchable-only + --limit + --members keeps nestedTypes unfiltered and sorted
            var combined = InteropInspector.Inspect(
                "EFT.FilterHost",
                universe,
                limit: 1,
                includeMembers: true,
                filter: "a",
                patchableOnly: true);
            Assert.Equal(1, combined.ReturnedMethods);
            Assert.Equal(
                combined.TotalMethods,
                combined.ReturnedMethods + combined.OmittedFieldAccessors + combined.OmittedByFilter + combined.OmittedByLimit);
            Assert.NotNull(combined.NestedTypes);
            Assert.Equal(2, combined.NestedTypes.Count);
            Assert.Equal("EFT.FilterHost+ClosureNested", combined.NestedTypes[0].FullName);
            Assert.False(combined.NestedTypes[0].IsPublic);
            Assert.Equal("Class42", combined.NestedTypes[0].ObfuscatedName);
            Assert.Equal("EFT.FilterHost+PublicNested", combined.NestedTypes[1].FullName);
            Assert.True(combined.NestedTypes[1].IsPublic);

            using (var sw = new StringWriter())
            {
                ReportFormatter.Format(combined, ReportFormat.Text, sw);
                var text = sw.ToString();
                Assert.Contains("Nested Types (2):", text, StringComparison.Ordinal);
                Assert.Contains("EFT.FilterHost+ClosureNested", text, StringComparison.Ordinal);
                Assert.Contains("omitted by --filter/--patchable-only", text, StringComparison.Ordinal);
                Assert.Contains("omitted by --limit", text, StringComparison.Ordinal);
            }

            using (var sw = new StringWriter())
            {
                ReportFormatter.Format(combined, ReportFormat.Json, sw);
                using var doc = System.Text.Json.JsonDocument.Parse(sw.ToString());
                Assert.Equal(combined.OmittedByFilter, doc.RootElement.GetProperty("summary").GetProperty("omittedByFilter").GetInt32());
                Assert.Equal(2, doc.RootElement.GetProperty("nestedTypes").GetArrayLength());
            }

            // 5. TargetKind == Member partition invariant with --patchable-only (OmittedFieldAccessors == 0)
            var memberPatchableOnly = InteropInspector.Inspect("EFT.FilterHost.InlinedTick", universe, patchableOnly: true);
            Assert.Equal(InspectTargetKind.Member, memberPatchableOnly.TargetKind);
            Assert.Equal(0, memberPatchableOnly.OmittedFieldAccessors);
            Assert.Equal(1, memberPatchableOnly.OmittedByFilter);
            Assert.Equal(0, memberPatchableOnly.ReturnedMethods);
            Assert.Equal(
                memberPatchableOnly.TotalMethods,
                memberPatchableOnly.ReturnedMethods + memberPatchableOnly.OmittedFieldAccessors + memberPatchableOnly.OmittedByFilter + memberPatchableOnly.OmittedByLimit);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void Inspect_CallerDepth_ExpandsUpToThreeHops_HandlesDiamondsAndCycles_AndEnforcesBudgets()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_inspect_w1_depth_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            Directory.CreateDirectory(interopDir);

            var coreBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "UnityEngine.CoreModule",
                CommonInteropAttributesAndBaseTypesSource);
            File.WriteAllBytes(Path.Combine(interopDir, "UnityEngine.CoreModule.dll"), coreBytes);

            var fanoutCallers = string.Join(", ", Enumerable.Range(0, 70).Select(i => $"\"EFT.BudgetHost.C{i}()\""));
            var fanoutMethods = string.Join(
                "\n",
                Enumerable.Range(0, 70).Select(i =>
                    $"public void C{i}() {{ _ = NativeMethodInfoPtr_Stub; }}"));

            var acsSource = $$"""
                using System;
                using Il2CppInterop.Common.Attributes;
                using Il2CppInterop.Runtime.InteropTypes;

                namespace EFT
                {
                    public class ChainHost : Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Stub = new IntPtr(1);
                        public ChainHost(IntPtr ptr) : base(ptr) { }

                        public void TopSafe() { _ = NativeMethodInfoPtr_Stub; }

                        [InlinedInto(new[] { "EFT.ChainHost.TopSafe()" }, 1, 0, null)]
                        public void Hop2() { _ = NativeMethodInfoPtr_Stub; }

                        [InlinedInto(new[] { "EFT.ChainHost.Hop2()" }, 1, 0, null)]
                        public void Hop1A() { _ = NativeMethodInfoPtr_Stub; }

                        [InlinedInto(new[] { "EFT.ChainHost.Hop2()" }, 1, 0, null)]
                        public void Hop1B() { _ = NativeMethodInfoPtr_Stub; }

                        [InlinedInto(new[] { "EFT.ChainHost.Hop1A()", "EFT.ChainHost.Hop1B()", "sub_DEADBEEF" }, 3, 0, null)]
                        public void DiamondLeaf() { _ = NativeMethodInfoPtr_Stub; }

                        [InlinedInto(new[] { "EFT.ChainHost.CycleB()" }, 1, 0, null)]
                        public void CycleA() { _ = NativeMethodInfoPtr_Stub; }

                        [InlinedInto(new[] { "EFT.ChainHost.CycleA()" }, 1, 0, null)]
                        public void CycleB() { _ = NativeMethodInfoPtr_Stub; }
                    }

                    public class BudgetHost : Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Stub = new IntPtr(1);
                        public BudgetHost(IntPtr ptr) : base(ptr) { }

                        {{fanoutMethods}}

                        [InlinedInto(new[] { {{fanoutCallers}} }, 70, 0, null)]
                        public void HugeMid() { _ = NativeMethodInfoPtr_Stub; }

                        [InlinedInto(new[] { "EFT.BudgetHost.HugeMid()" }, 1, 0, null)]
                        public void HugeLeaf() { _ = NativeMethodInfoPtr_Stub; }
                    }
                }
                """;
            SyntheticAssemblyCompiler.WriteAssembly(interopDir, "Assembly-CSharp", acsSource, [coreBytes]);

            using var universe = InteropUniverse.Open(tempRoot, loadNativeMaps: false);

            // 1. Default depth 1 omits recursive 'callers' in JSON
            var depth1 = InteropInspector.Inspect("EFT.ChainHost.DiamondLeaf", universe, callerDepth: 1);
            Assert.Equal(3, depth1.OneHopCallerCount);
            Assert.All(depth1.Methods[0].OneHopCallers.SelectMany(static h => h.Candidates), static c => Assert.Null(c.Callers));

            using (var sw = new StringWriter())
            {
                ReportFormatter.Format(depth1, ReportFormat.Json, sw);
                using var doc = System.Text.Json.JsonDocument.Parse(sw.ToString());
                foreach (var hop in doc.RootElement.GetProperty("methods")[0].GetProperty("oneHopCallers").EnumerateArray())
                {
                    foreach (var cand in hop.GetProperty("candidates").EnumerateArray())
                    {
                        Assert.False(cand.TryGetProperty("callers", out _));
                    }
                }
            }

            // 2. Depth 3 resolves DiamondLeaf -> Hop1A -> Hop2 -> TopSafe (Patchable) and marks Hop1B -> Hop2 as "Already expanded above."
            var depth3 = InteropInspector.Inspect("EFT.ChainHost.DiamondLeaf", universe, callerDepth: 3);
            Assert.Equal(3, depth3.OneHopCallerCount); // untouched!
            var hop1A = Assert.Single(depth3.Methods[0].OneHopCallers, static h => h.RawDescription.Contains("Hop1A"));
            var hop2FromA = Assert.Single(hop1A.Candidates[0].Callers!);
            Assert.Equal("Hop2", hop2FromA.Candidates[0].MethodName);
            var topSafe = Assert.Single(hop2FromA.Candidates[0].Callers!);
            Assert.Equal("TopSafe", topSafe.Candidates[0].MethodName);
            Assert.Equal(PatchabilityVerdict.Patchable, topSafe.Candidates[0].Verdict);
            Assert.Null(topSafe.Candidates[0].Callers);

            var hop1B = Assert.Single(depth3.Methods[0].OneHopCallers, static h => h.RawDescription.Contains("Hop1B"));
            var hop2FromB = Assert.Single(hop1B.Candidates[0].Callers!);
            Assert.Contains("Already expanded above", hop2FromB.Notes, StringComparison.Ordinal);
            Assert.Null(hop2FromB.Candidates[0].Callers);

            using (var sw = new StringWriter())
            {
                ReportFormatter.Format(depth3, ReportFormat.Text, sw);
                var text = sw.ToString();
                Assert.Contains("TopSafe", text, StringComparison.Ordinal);
                Assert.Contains("Already expanded above", text, StringComparison.Ordinal);
            }

            // 3. Cycle A <-> B stops cleanly with "Already expanded above." on CycleA re-visit
            var cycle = InteropInspector.Inspect("EFT.ChainHost.CycleA", universe, callerDepth: 3);
            var cycleB = Assert.Single(cycle.Methods[0].OneHopCallers);
            var backToA = Assert.Single(cycleB.Candidates[0].Callers!);
            Assert.Contains("Already expanded above", backToA.Notes, StringComparison.Ordinal);
            Assert.Null(backToA.Candidates[0].Callers);

            // 4. 64-node per-method budget truncates cleanly with note
            var budget = InteropInspector.Inspect("EFT.BudgetHost.HugeLeaf", universe, callerDepth: 3);
            var hugeMid = Assert.Single(budget.Methods[0].OneHopCallers);
            Assert.Equal(64, hugeMid.Candidates[0].Callers!.Count);
            Assert.Contains(budget.Methods[0].PatchNotes, static n => n.Contains("budget", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void Inspect_NormalizeQueryPrefix_ExtractsDeclaredSymbolFromPastedTypeAndPropertyHeaders()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_inspect_hdr_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            Directory.CreateDirectory(interopDir);

            const string acsSource = """
                namespace EFT
                {
                    public class BaseFighter
                    {
                        public virtual void Attack() { }
                    }

                    public sealed class DerivedFighter : BaseFighter
                    {
                        public bool IsReady => true;
                    }
                }
                """;
            SyntheticAssemblyCompiler.WriteAssembly(interopDir, "Assembly-CSharp", acsSource);

            using var universe = InteropUniverse.Open(tempRoot, loadNativeMaps: false);

            var classHeader = InteropInspector.Inspect("public sealed class EFT.DerivedFighter : EFT.BaseFighter", universe);
            Assert.True(classHeader.Found);
            Assert.Equal(InspectTargetKind.Type, classHeader.TargetKind);
            Assert.Equal("EFT.DerivedFighter", classHeader.Type!.FullName);

            var propHeader = InteropInspector.Inspect("public bool EFT.DerivedFighter.get_IsReady => true", universe);
            Assert.True(propHeader.Found);
            Assert.Equal(InspectTargetKind.Member, propHeader.TargetKind);
            Assert.Equal("get_IsReady", Assert.Single(propHeader.Methods).Name);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void Inspect_PositiveOverloadPriority_AndSpt501Notes_GateOnGeneratedWrappersAndKeepV1Schema()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_inspect_501_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            var pluginsDir = Path.Combine(tempRoot, "BepInEx", "plugins");
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(pluginsDir);

            var coreBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "UnityEngine.CoreModule",
                CommonInteropAttributesAndBaseTypesSource);
            File.WriteAllBytes(Path.Combine(interopDir, "UnityEngine.CoreModule.dll"), coreBytes);

            const string acsSource = """
                using System;
                using System.Runtime.CompilerServices;
                using Il2CppInterop.Runtime.InteropTypes;

                namespace EFT
                {
                    public class CompositeDisposable : Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_AddDisposable = new IntPtr(1);
                        private static readonly IntPtr NativeInterfaceMethodInfoPtr_SharedIface = new IntPtr(2);
                        private static readonly IntPtr NativeInterfaceMethodInfoPtr_SoloIface = new IntPtr(3);

                        static CompositeDisposable()
                        {
                            _ = NativeMethodInfoPtr_AddDisposable;
                        }

                        public CompositeDisposable(IntPtr ptr) : base(ptr) { }

                        public void AddDisposable(Il2CppSystem.Action destroy) { _ = NativeMethodInfoPtr_AddDisposable; }

                        [OverloadResolutionPriority(1)]
                        public void AddDisposable(Action destroy) { }

                        public void ManagedUnstrippedHelper() { }

                        public static void SharedInterfaceCall(int x) { _ = NativeInterfaceMethodInfoPtr_SharedIface; }
                        public static void SharedSibling(int x) { _ = NativeMethodInfoPtr_AddDisposable; }
                        public void SoloInterfaceCall() { _ = NativeInterfaceMethodInfoPtr_SoloIface; }
                    }
                }
                """;
            var acsPath = SyntheticAssemblyCompiler.WriteAssembly(interopDir, "Assembly-CSharp", acsSource, [coreBytes]);

            const string pluginSource = """
                using System;
                using System.Runtime.CompilerServices;
                using Il2CppInterop.Runtime.InteropTypes;

                namespace SamplePlugin
                {
                    public sealed class ModWrapperSubclass : Il2CppObjectBase
                    {
                        public ModWrapperSubclass(IntPtr ptr) : base(ptr) { }

                        [OverloadResolutionPriority(1)]
                        public void CustomPluginHelper(Action cb) => cb();
                    }
                }
                """;
            SyntheticAssemblyCompiler.WriteAssembly(pluginsDir, "SamplePlugin", pluginSource, [coreBytes]);

            // Write a MethodAddressToToken.db making SharedInterfaceCall and SharedSibling share an unguarded RVA (static int -> Unguarded)
            using (var acsIdx = InteropAssemblyIndex.Load(acsPath))
            {
                var compType = acsIdx.FindType("EFT.CompositeDisposable")!;
                var sharedIfaceToken = compType.FindMethods("SharedInterfaceCall").Single().MetadataToken;
                var sharedSiblingToken = compType.FindMethods("SharedSibling").Single().MetadataToken;
                var soloIfaceToken = compType.FindMethods("SoloInterfaceCall").Single().MetadataToken;
                var dbBytes = MetadataBinaryIndexesTests.BuildSyntheticMethodAddressDb(
                    assemblies: ["Assembly-CSharp"],
                    entries:
                    [
                        (0x123400L, sharedIfaceToken, 0),
                        (0x123400L, sharedSiblingToken, 0),
                        (0x123500L, soloIfaceToken, 0),
                    ]);
                File.WriteAllBytes(Path.Combine(interopDir, "MethodAddressToToken.db"), dbBytes);
            }

            using var universe = InteropUniverse.Open(tempRoot, loadNativeMaps: true);

            // 1. Generated wrapper +1 overload is UnpatchableSyntheticOverload, renders [OverloadResolutionPriority(1)],
            //    and keeps JSON hasNegativeOverloadPriority=false with zero schema drift.
            var addDispReport = InteropInspector.Inspect("EFT.CompositeDisposable.AddDisposable", universe);
            var posMethod = Assert.Single(addDispReport.Methods, static m => m.Signature.Contains("(System.Action", StringComparison.Ordinal));
            Assert.Equal(PatchabilityVerdict.UnpatchableSyntheticOverload, posMethod.Verdict);
            Assert.False(posMethod.HasNegativeOverloadPriority);
            Assert.Equal(1, posMethod.OverloadResolutionPriority);
            Assert.Contains(posMethod.PatchNotes, static n => n.Contains("[OverloadResolutionPriority(1)]", StringComparison.Ordinal));

            using (var textWriter = new StringWriter())
            {
                ReportFormatter.Format(addDispReport, ReportFormat.Text, textWriter);
                var text = textWriter.ToString();
                Assert.Contains("[UnpatchableSyntheticOverload]", text, StringComparison.Ordinal);
                Assert.Contains("[OverloadResolutionPriority(1)]", text, StringComparison.Ordinal);
            }

            using (var jsonWriter = new StringWriter())
            {
                ReportFormatter.Format(addDispReport, ReportFormat.Json, jsonWriter);
                using var doc = System.Text.Json.JsonDocument.Parse(jsonWriter.ToString());
                var jsonPos = doc.RootElement.GetProperty("methods").EnumerateArray()
                    .Single(static m => m.GetProperty("signature").GetString()!.Contains("(System.Action", StringComparison.Ordinal));
                Assert.False(jsonPos.GetProperty("hasNegativeOverloadPriority").GetBoolean());
                Assert.Equal("UnpatchableSyntheticOverload", jsonPos.GetProperty("verdict").GetString());
                Assert.False(jsonPos.TryGetProperty("overloadResolutionPriority", out _));
            }

            // 2. Non-generated plugin Il2CppObjectBase subclass with +1 priority is NOT marked UnpatchableSyntheticOverload
            var pluginReport = InteropInspector.Inspect("SamplePlugin.ModWrapperSubclass.CustomPluginHelper", universe);
            var pluginMethod = Assert.Single(pluginReport.Methods);
            Assert.Equal(PatchabilityVerdict.ManagedWrapperOrUnstripped, pluginMethod.Verdict);
            Assert.DoesNotContain(pluginMethod.PatchNotes, static n => n.Contains("SPTIL007", StringComparison.Ordinal));
            Assert.DoesNotContain(pluginMethod.PatchNotes, static n => n.Contains("bypassed by native C++ game callers", StringComparison.Ordinal));

            // 3. ManagedWrapperOrUnstripped generated wrapper method (non-ctor) emits plugin-only caveat; .cctor does not
            var managedHelperReport = InteropInspector.Inspect("EFT.CompositeDisposable.ManagedUnstrippedHelper", universe);
            var managedHelper = Assert.Single(managedHelperReport.Methods);
            Assert.Equal(PatchabilityVerdict.ManagedWrapperOrUnstripped, managedHelper.Verdict);
            Assert.Contains(managedHelper.PatchNotes, static n => n.Contains("only run for managed plugin calls", StringComparison.Ordinal));

            var cctorReport = InteropInspector.Inspect("EFT.CompositeDisposable..cctor", universe);
            var cctor = Assert.Single(cctorReport.Methods);
            Assert.Equal(PatchabilityVerdict.ManagedWrapperOrUnstripped, cctor.Verdict);
            Assert.DoesNotContain(cctor.PatchNotes, static n => n.Contains("only run for managed plugin calls", StringComparison.Ordinal));

            // 4. NativeInterfaceMethod emits VTableDetour note (and unguarded shared-body refusal note when unguarded + shared)
            var soloIface = Assert.Single(InteropInspector.Inspect("EFT.CompositeDisposable.SoloInterfaceCall", universe).Methods);
            Assert.Equal(Il2CppBackingKind.NativeInterfaceMethod, soloIface.BackingKind);
            Assert.Contains(soloIface.PatchNotes, static n => n.Contains("VTableDetour", StringComparison.Ordinal));

            var sharedIface = Assert.Single(InteropInspector.Inspect("EFT.CompositeDisposable.SharedInterfaceCall", universe).Methods);
            Assert.Equal(Il2CppBackingKind.NativeInterfaceMethod, sharedIface.BackingKind);
            Assert.Equal(SharedBodyGuardStatus.Unguarded, sharedIface.NativeBody.SharedBodyGuard);
            Assert.Contains(sharedIface.PatchNotes, static n =>
                n.Contains("VTableDetour", StringComparison.Ordinal) &&
                n.Contains("refuses to detour unguarded shared-body interface methods", StringComparison.Ordinal));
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
