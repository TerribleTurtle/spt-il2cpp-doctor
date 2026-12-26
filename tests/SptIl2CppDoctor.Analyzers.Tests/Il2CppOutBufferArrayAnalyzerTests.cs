using System.Globalization;
using Microsoft.CodeAnalysis;
using SptIl2CppDoctor.Analyzers.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Analyzers.Tests;

public sealed class Il2CppOutBufferArrayAnalyzerTests
{
    internal const string OutBufferStubSource = """
        using System;
        using Il2CppInterop.Runtime.InteropTypes;
        using Il2CppInterop.Runtime.InteropTypes.Arrays;

        namespace UnityEngine
        {
            public struct Vector3 { public float x, y, z; }
            public struct Plane { public float distance; }
            public struct Bounds { public Vector3 center; }
            public struct Ray { public Vector3 origin; }
            public struct RaycastHit { public float distance; }
            public struct Rect { public float x, y, width, height; }
            public enum FFTWindow { Rectangular = 0 }

            public class Camera : Component
            {
                public Camera(IntPtr ptr) : base(ptr) { }
                public enum MonoOrStereoscopicEye { Mono = 2 }
                public void CalculateFrustumCorners(Rect viewport, float z, MonoOrStereoscopicEye eye, Il2CppStructArray<Vector3> outCorners) { }
            }

            public static class GeometryUtility
            {
                public static void CalculateFrustumPlanes(Camera camera, Il2CppStructArray<Plane> planes) { }
                public static bool TestPlanesAABB(Il2CppStructArray<Plane> planes, Bounds bounds) => true;
            }

            public class RectTransform : Component
            {
                public RectTransform(IntPtr ptr) : base(ptr) { }
                public void GetWorldCorners(Il2CppStructArray<Vector3> fourCornersArray) { }
                public void GetLocalCorners(Il2CppStructArray<Vector3> fourCornersArray) { }
            }

            public class AudioClip : Object
            {
                public AudioClip(IntPtr ptr) : base(ptr) { }
                public bool GetData(Il2CppStructArray<float> data, int offsetSamples) => true;
                public bool SetData(Il2CppStructArray<float> data, int offsetSamples) => true;
            }

            public class AudioSource : Component
            {
                public AudioSource(IntPtr ptr) : base(ptr) { }
                public void GetOutputData(Il2CppStructArray<float> samples, int channel) { }
                public void GetSpectrumData(Il2CppStructArray<float> samples, int channel, FFTWindow window) { }
            }

            public class AudioListener : Component
            {
                public AudioListener(IntPtr ptr) : base(ptr) { }
                public static void GetOutputData(Il2CppStructArray<float> samples, int channel) { }
                public static void GetSpectrumData(Il2CppStructArray<float> samples, int channel, FFTWindow window) { }
            }

            public class LineRenderer : Component
            {
                public LineRenderer(IntPtr ptr) : base(ptr) { }
                public int GetPositions(Il2CppStructArray<Vector3> positions) => 0;
                public void SetPositions(Il2CppStructArray<Vector3> positions) { }
            }

            public class TrailRenderer : Component
            {
                public TrailRenderer(IntPtr ptr) : base(ptr) { }
                public int GetPositions(Il2CppStructArray<Vector3> positions) => 0;
            }

            public class ParticleSystem : Component
            {
                public ParticleSystem(IntPtr ptr) : base(ptr) { }
                public struct Particle { public float remainingLifetime; }
                public int GetParticles(Il2CppStructArray<Particle> particles) => 0;
                public void SetParticles(Il2CppStructArray<Particle> particles, int size) { }
            }

            public static class Physics
            {
                public static int RaycastNonAlloc(Ray ray, Il2CppStructArray<RaycastHit> results, float maxDistance) => 0;
                public static int OverlapSphereNonAlloc(Vector3 position, float radius, Il2CppReferenceArray<Collider> results) => 0;
            }
        }

        namespace UnityEngine.AI
        {
            public class NavMeshPath : Il2CppSystem.Object
            {
                public NavMeshPath(IntPtr ptr) : base(ptr) { }
                public int GetCornersNonAlloc(Il2CppStructArray<UnityEngine.Vector3> results) => 0;
            }
        }

        namespace Il2CppSystem.Collections.Generic
        {
            public interface IList<T> { }
        }

        namespace EFT
        {
            public enum EquipmentSlot { Pockets, TacticalVest }

            public class Weapon : Il2CppSystem.Object
            {
                public Weapon(IntPtr ptr) : base(ptr) { }
                public void GetAllItemsNonAlloc(Il2CppSystem.Collections.Generic.List<Weapon> results, bool a, bool b) { }
                public void GetAcceptableItemsNonAlloc<T>(Il2CppStructArray<EquipmentSlot> equipmentSlots, Il2CppSystem.Collections.Generic.IList<T> preAllocatedList) { }
                public int CollectIdsNonAlloc(Il2CppStringArray ids) => 0;
                public int CollectHitsNonAlloc(Il2CppStructArray<UnityEngine.RaycastHit> hits) => 0;
            }
        }
        """;

    internal static readonly Lazy<PortableExecutableReference> OutBufferStubRef = new(() =>
        AnalyzerTestHarness.CompileInteropStubReference("OutBufferStubs", OutBufferStubSource));

    [Fact]
    public async Task Flags_ManagedArray_PassedToCuratedUnityAndNonAllocOutBufferApis()
    {
        const string source = """
            using EFT;
            using UnityEngine;
            using UnityEngine.AI;

            namespace SampleMod;

            public static class OutBufferTraps
            {
                public static void AllTraps(
                    Camera cam,
                    RectTransform rt,
                    AudioClip clip,
                    LineRenderer lr,
                    TrailRenderer tr,
                    ParticleSystem ps,
                    Collision col,
                    AudioSource audioSrc,
                    NavMeshPath navPath,
                    Weapon weapon)
                {
                    var planes = new Plane[6];
                    GeometryUtility.CalculateFrustumPlanes(cam, planes);

                    var corners = new Vector3[4];
                    rt.GetWorldCorners(corners);
                    rt.GetLocalCorners(corners);

                    var samples = new float[1024];
                    clip.GetData(samples, 0);

                    var hits = new RaycastHit[16];
                    Physics.RaycastNonAlloc(new Ray(), hits, 100f);

                    var colliders = new Collider[16];
                    Physics.OverlapSphereNonAlloc(default, 5f, colliders);

                    navPath.GetCornersNonAlloc(corners);
                    lr.GetPositions(corners);
                    tr.GetPositions(corners);

                    var particles = new ParticleSystem.Particle[32];
                    ps.GetParticles(particles);

                    var contacts = new ContactPoint[8];
                    col.GetContacts(contacts);

                    audioSrc.GetOutputData(samples, 0);
                    AudioListener.GetSpectrumData(samples, 0, FFTWindow.Rectangular);

                    cam.CalculateFrustumCorners(default, 10f, Camera.MonoOrStereoscopicEye.Mono, corners);

                    var ids = new string[8];
                    weapon.CollectIdsNonAlloc(ids);
                    weapon.CollectHitsNonAlloc(hits);
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [OutBufferStubRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppOutBufferArrayAnalyzer()]);

        var hits = diags.Where(static d => d.Id == "SPTIL026").ToArray();
        Assert.Equal(16, hits.Length);
        Assert.All(hits, static d =>
        {
            Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
            Assert.Contains("Il2Cpp", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task DoesNotFlag_Il2CppArrays_Il2CppLists_OrReadOnlyInBufferCalls()
    {
        const string source = """
            using EFT;
            using Il2CppInterop.Runtime.InteropTypes.Arrays;
            using UnityEngine;
            using UnityEngine.AI;

            namespace SampleMod;

            public static class SafeOutBufferUsage
            {
                public static void AllSafe(
                    Camera cam,
                    RectTransform rt,
                    AudioClip clip,
                    LineRenderer lr,
                    ParticleSystem ps,
                    NavMeshPath navPath,
                    Weapon weapon)
                {
                    // Safe: direct Il2CppStructArray<T> / Il2CppReferenceArray<T> / Il2CppStringArray (SAIN pattern)
                    var planes = new Il2CppStructArray<Plane>(6);
                    GeometryUtility.CalculateFrustumPlanes(cam, planes);

                    var corners = new Il2CppStructArray<Vector3>(4);
                    rt.GetWorldCorners(corners);
                    rt.GetLocalCorners(corners);
                    navPath.GetCornersNonAlloc(corners);
                    lr.GetPositions(corners);

                    var samples = new Il2CppStructArray<float>(1024);
                    clip.GetData(samples, 0);

                    var hits = new Il2CppStructArray<RaycastHit>(16);
                    Physics.RaycastNonAlloc(new Ray(), hits, 100f);

                    var colliders = new Il2CppReferenceArray<Collider>(16);
                    Physics.OverlapSphereNonAlloc(default, 5f, colliders);

                    var ids = new Il2CppStringArray(8);
                    weapon.CollectIdsNonAlloc(ids);

                    // Safe: Il2CppSystem.Collections.Generic.List<T> (Fika.Core / UIFixes pattern)
                    var weaponParts = new Il2CppSystem.Collections.Generic.List<Weapon>();
                    weapon.GetAllItemsNonAlloc(weaponParts, false, true);

                    // Safe: *NonAlloc* taking a mutable IList<T> out-buffer alongside a read-only filter T[] (SAIN pattern)
                    var slots = new[] { EquipmentSlot.Pockets, EquipmentSlot.TacticalVest };
                    weapon.GetAcceptableItemsNonAlloc<Weapon>(slots, null!);

                    // Safe: read-only IN-buffer Unity APIs taking managed T[]
                    var managedPlanes = new Plane[6];
                    _ = GeometryUtility.TestPlanesAABB(managedPlanes, default);

                    var managedSamples = new float[128];
                    clip.SetData(managedSamples, 0);

                    var managedPositions = new Vector3[4];
                    lr.SetPositions(managedPositions);

                    var managedParticles = new ParticleSystem.Particle[8];
                    ps.SetParticles(managedParticles, 8);
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [OutBufferStubRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppOutBufferArrayAnalyzer()]);

        Assert.DoesNotContain(diags, static d => d.Id == "SPTIL026");
    }

    [Fact]
    public async Task SelfGates_OnNonIl2CppCompilation()
    {
        const string source = """
            using UnityEngine;

            namespace SampleMod;

            public static class Probe
            {
                public static void ReadAudio(AudioClip clip)
                {
                    var samples = new float[256];
                    clip.GetData(samples, 0);
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: false,
            extraReferences: [OutBufferStubRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppOutBufferArrayAnalyzer()]);

        Assert.DoesNotContain(diags, static d => d.Id == "SPTIL026");
    }

    [Theory]
    [InlineData("auto", false)]
    [InlineData("auto", true)]
    [InlineData("full", true)]
    [InlineData("defer", true)]
    public async Task StaysActive_AcrossAllCoexistenceModes(string mode, bool includeUpstreamGameClass)
    {
        const string source = """
            using UnityEngine;

            namespace SampleMod;

            public static class Probe
            {
                public static void ReadAudio(AudioClip clip)
                {
                    var samples = new float[256];
                    clip.GetData(samples, 0);
                }
            }
            """;

        var sources = includeUpstreamGameClass
            ? new[] { source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource }
            : new[] { source };

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            sources,
            includeBepInExIl2Cpp: true,
            extraReferences: [OutBufferStubRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppOutBufferArrayAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions(mode));

        Assert.Single(diags, static d => d.Id == "SPTIL026");
    }
}
