using System.Text.Json;
using SptIl2CppDoctor.Cli;
using SptIl2CppDoctor.Core.Analysis;
using SptIl2CppDoctor.Core.Formatting;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Models;
using SptIl2CppDoctor.Core.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Core.Tests;

public sealed class InteropFinderTests
{
    private const string ObfAttrSource = """
        using System;
        namespace Il2CppInterop.Common.Attributes
        {
            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface | AttributeTargets.Enum | AttributeTargets.Method)]
            public sealed class ObfuscatedNameAttribute : Attribute
            {
                public ObfuscatedNameAttribute(string obfuscatedName) { }
            }
        }
        """;

    [Fact]
    public void FindTypes_StreamsAssemblies_MatchesFullNameAndObfuscatedName_AndRespectsLimitZero()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_find_types_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            Directory.CreateDirectory(interopDir);

            var attrBytes = SyntheticAssemblyCompiler.CompileToBytes("Il2CppInterop.Common", ObfAttrSource);
            File.WriteAllBytes(Path.Combine(interopDir, "Il2CppInterop.Common.dll"), attrBytes);

            SyntheticAssemblyCompiler.WriteAssembly(
                interopDir,
                "Assembly-CSharp",
                """
                using Il2CppInterop.Common.Attributes;
                namespace EFT.HealthSystem
                {
                    [ObfuscatedName("GClass3921")]
                    public class ActiveHealthController
                    {
                        public class BodyPartState { }
                    }

                    [ObfuscatedName("GInterface44")]
                    public interface IHealthController { }
                }
                """,
                [attrBytes]);

            SyntheticAssemblyCompiler.WriteAssembly(
                interopDir,
                "EFT.UI",
                """
                using Il2CppInterop.Common.Attributes;
                namespace EFT.UI
                {
                    [ObfuscatedName("GClass3921Helper")]
                    public sealed class HealthPanel { }
                }
                """,
                [attrBytes]);

            // 1. Substring match against FullName across multiple interop assemblies
            var byName = InteropFinder.FindTypes("Health", tempRoot);
            Assert.True(byName.Found);
            Assert.Equal(FindMode.TypeSearch, byName.Mode);
            Assert.Equal(4, byName.TotalMatches);
            Assert.Equal(4, byName.ReturnedMatches);
            Assert.Equal(0, byName.OmittedByLimit);
            Assert.NotNull(byName.Types);
            Assert.Contains(byName.Types, static t => t.FullName == "EFT.HealthSystem.ActiveHealthController" && t.ObfuscatedName == "GClass3921");
            Assert.Contains(byName.Types, static t => t.FullName == "EFT.HealthSystem.ActiveHealthController+BodyPartState");
            Assert.Contains(byName.Types, static t => t.FullName == "EFT.UI.HealthPanel" && t.AssemblyName == "EFT.UI");

            // 2. Case-insensitive match against type-level [ObfuscatedName]
            var byObf = InteropFinder.FindTypes("gclass3921", tempRoot);
            Assert.True(byObf.Found);
            Assert.Equal(2, byObf.TotalMatches);
            Assert.Equal("EFT.HealthSystem.ActiveHealthController", byObf.Types![0].FullName);
            Assert.Equal("ObfuscatedName", byObf.Types[0].MatchedOn);
            Assert.Equal("EFT.UI.HealthPanel", byObf.Types[1].FullName);

            // 3. --limit 0 returns summary-only with exact totalMatches/returnedMatches/omittedByLimit
            var summaryOnly = InteropFinder.FindTypes("Health", tempRoot, limit: 0);
            Assert.True(summaryOnly.Found);
            Assert.Equal(4, summaryOnly.TotalMatches);
            Assert.Equal(0, summaryOnly.ReturnedMatches);
            Assert.Equal(4, summaryOnly.OmittedByLimit);
            Assert.Empty(summaryOnly.Types!);

            using (var sw = new StringWriter())
            {
                FindReportRenderer.RenderText(summaryOnly, sw);
                Assert.Contains("--limit 0 summary-only", sw.ToString(), StringComparison.Ordinal);
            }

            // 4. --limit 1 caps returned items
            var capped = InteropFinder.FindTypes("Health", tempRoot, limit: 1);
            Assert.Equal(4, capped.TotalMatches);
            Assert.Equal(1, capped.ReturnedMatches);
            Assert.Equal(3, capped.OmittedByLimit);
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
    public void FindByRva_CoversAllFourMatchKinds_ExplicitSharerLimit_InputFormats_AndAbsoluteVaHint()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_find_rva_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            Directory.CreateDirectory(interopDir);

            const string acsSource = """
                namespace EFT
                {
                    public class Combat
                    {
                        public void M0() { }
                        public void M1() { }
                        public void M2() { }
                        public void M3() { }
                        public void M4() { }
                        public void M5() { }
                        public void M6() { }
                        public void LeafFn() { }
                    }
                }
                """;
            var acsPath = SyntheticAssemblyCompiler.WriteAssembly(interopDir, "Assembly-CSharp", acsSource);

            var tokens = new int[7];
            int leafToken;
            using (var idx = InteropAssemblyIndex.Load(acsPath))
            {
                var combat = idx.FindType("EFT.Combat")!;
                for (var i = 0; i < 7; i++)
                {
                    tokens[i] = Assert.Single(combat.FindMethods($"M{i}")).MetadataToken;
                }

                leafToken = Assert.Single(combat.FindMethods("LeafFn")).MetadataToken;
            }

            // 7 sharers at 0x1000 (proves GetSharers does not silently truncate at 5!), plus leaf at 0x3000 (not in .pdata)
            var dbEntries = new List<(long Rva, int Token, int AssemblyIndex)>
            {
                (0L, tokens[0], 0), // sentinel row must be ignored by TryFindFloorRva
            };
            for (var i = 0; i < 7; i++)
            {
                dbEntries.Add((0x1000L, tokens[i], 0));
            }
            dbEntries.Add((0x3000L, leafToken, 0));

            File.WriteAllBytes(
                Path.Combine(interopDir, "MethodAddressToToken.db"),
                MetadataBinaryIndexesTests.BuildSyntheticMethodAddressDb(["Assembly-CSharp"], dbEntries));

            // .pdata: [0x1000, 0x1080) managed Combat.M0..M6; [0x2000, 0x2090) native C++ subroutine with NO MethodAddressDb entry!
            File.WriteAllBytes(
                Path.Combine(tempRoot, "GameAssembly.dll"),
                MetadataBinaryIndexesTests.BuildSyntheticPe64WithPdata(
                [
                    (0x1000u, 0x1080u, 0x5000u),
                    (0x2000u, 0x2090u, 0x5020u),
                ]));

            using var universe = InteropUniverse.Open(tempRoot, loadNativeMaps: true);

            // 1. Exact match with 7 sharers -> returns all 7 (no silent 5-item cap!) across all RVA input formats
            foreach (var raw in new[] { "0x1000", "1000", "sub_1000", "GameAssembly.dll+0x1000", "GameAssembly+1000" })
            {
                var exact = InteropFinder.FindByRva(raw, universe, limit: 25);
                Assert.True(exact.Found);
                Assert.Equal(RvaMatchKind.Exact, exact.RvaLookup!.MatchKind);
                Assert.Equal(7, exact.TotalMatches);
                Assert.Equal(7, exact.ReturnedMatches);
                Assert.Equal(0, exact.OmittedByLimit);
                Assert.Equal(0L, exact.RvaLookup.OffsetFromStart);
                Assert.True(exact.RvaLookup.HasPdataUnwindEntry);
                Assert.False(exact.RvaLookup.IsPdataLeaf);
            }

            // 2. PdataFunctionStart: interior offset 0x1028 inside [0x1000, 0x1080)
            var interior = InteropFinder.FindByRva("GameAssembly.dll+0x1028", universe, limit: 3);
            Assert.True(interior.Found);
            Assert.Equal(RvaMatchKind.PdataFunctionStart, interior.RvaLookup!.MatchKind);
            Assert.Equal("0x1000", interior.RvaLookup.ResolvedRva);
            Assert.Equal(0x28L, interior.RvaLookup.OffsetFromStart);
            Assert.Equal("0x1000", interior.RvaLookup.PdataBegin);
            Assert.Equal("0x1080", interior.RvaLookup.PdataEnd);
            Assert.Equal(7, interior.TotalMatches);
            Assert.Equal(3, interior.ReturnedMatches);
            Assert.Equal(4, interior.OmittedByLimit);

            // 3. NativeSubroutine: interior offset 0x2034 inside native .pdata [0x2000, 0x2090) with NO MethodAddressDb entry at 0x2000
            //    MUST NOT falsely attribute to earlier 0x1000 managed method!
            var nativeSub = InteropFinder.FindByRva("0x2034", universe);
            Assert.True(nativeSub.Found);
            Assert.Equal(RvaMatchKind.NativeSubroutine, nativeSub.RvaLookup!.MatchKind);
            Assert.Equal("sub_2000", nativeSub.RvaLookup.NativeSubroutine);
            Assert.Equal(0x34L, nativeSub.RvaLookup.OffsetFromStart);
            Assert.Empty(nativeSub.RvaLookup.Methods);
            Assert.Contains("sub_2000+0x34", nativeSub.Notes, StringComparison.Ordinal);

            // 4. ApproximateFloor: offset 0x3014 outside .pdata (leaf function at 0x3000)
            var approx = InteropFinder.FindByRva("0x3014", universe);
            Assert.True(approx.Found);
            Assert.Equal(RvaMatchKind.ApproximateFloor, approx.RvaLookup!.MatchKind);
            Assert.Equal("0x3000", approx.RvaLookup.ResolvedRva);
            Assert.Equal(0x14L, approx.RvaLookup.OffsetFromStart);
            Assert.False(approx.RvaLookup.HasPdataUnwindEntry);
            Assert.True(approx.RvaLookup.IsPdataLeaf);
            var leafMethod = Assert.Single(approx.RvaLookup.Methods);
            Assert.Equal("LeafFn", leafMethod.MethodName);
            Assert.True(leafMethod.IsPdataLeaf);
            Assert.Contains("Approximate floor", approx.Notes, StringComparison.Ordinal);

            // 4b. Non-.pdata offset AFTER an already-ended .pdata function (0x1000 ended at 0x1080 -> query 0x1200;
            //     and native sub_2000 ended at 0x2090 -> query 0x2500) must NOT falsely attribute to 0x1000!
            var pastManagedPdata = InteropFinder.FindByRva("0x1200", universe);
            Assert.False(pastManagedPdata.Found);
            Assert.Equal(RvaMatchKind.None, pastManagedPdata.RvaLookup!.MatchKind);
            Assert.Empty(pastManagedPdata.RvaLookup.Methods);

            var pastNativePdata = InteropFinder.FindByRva("0x2500", universe);
            Assert.False(pastNativePdata.Found);
            Assert.Equal(RvaMatchKind.None, pastNativePdata.RvaLookup!.MatchKind);
            Assert.Empty(pastNativePdata.RvaLookup.Methods);

            // 5. Absolute virtual address (> uint.MaxValue) emits actionable VA hint
            var absVa = InteropFinder.FindByRva("0x7FF812345678", universe);
            Assert.False(absVa.Found);
            Assert.Equal(RvaMatchKind.None, absVa.RvaLookup!.MatchKind);
            Assert.Contains("absolute virtual address", absVa.Notes, StringComparison.OrdinalIgnoreCase);

            // 6. End-to-end CLI JSON output
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = CliRunner.Run(
                ["find", "--rva", "GameAssembly.dll+0x1028", "--spt-dir", tempRoot, "--format", "json"],
                stdout,
                stderr,
                getEnvironmentVariable: static _ => null);
            Assert.Equal(0, exit);
            Assert.Empty(stderr.ToString());
            using var doc = JsonDocument.Parse(stdout.ToString());
            Assert.Equal("find", doc.RootElement.GetProperty("command").GetString());
            Assert.Equal("RvaLookup", doc.RootElement.GetProperty("mode").GetString());
            Assert.Equal("PdataFunctionStart", doc.RootElement.GetProperty("rvaLookup").GetProperty("matchKind").GetString());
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
    public void FindByRva_UnwindsChainedPdataChunks_ForManagedColdChunkNativeAndNoDbLookups()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_find_chain_{Guid.NewGuid():N}");
        var tempNoDbRoot = Path.Combine(Path.GetTempPath(), $"spt_find_chain_nodb_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            Directory.CreateDirectory(interopDir);

            const string acsSource = """
                namespace EFT
                {
                    public class ItemManipulator
                    {
                        public void MovePathCheck() { }
                    }
                }
                """;
            var acsPath = SyntheticAssemblyCompiler.WriteAssembly(interopDir, "Assembly-CSharp", acsSource);
            int moveToken;
            using (var idx = InteropAssemblyIndex.Load(acsPath))
            {
                moveToken = Assert.Single(idx.FindType("EFT.ItemManipulator")!.FindMethods("MovePathCheck")).MetadataToken;
            }

            File.WriteAllBytes(
                Path.Combine(interopDir, "MethodAddressToToken.db"),
                MetadataBinaryIndexesTests.BuildSyntheticMethodAddressDb(
                    ["Assembly-CSharp"],
                    [(0x2000L, moveToken, 0)]));

            const uint rdataRva = 0x5000u;
            var rdata = new byte[0x400];
            // Managed primary [0x2000, 0x2080) -> unwind 0x5000
            MetadataBinaryIndexesTests.WriteUnwindInfo(rdata, 0x000, flags: 0x0, countOfCodes: 2);
            // Forward chained managed chunk [0x2100, 0x2180) -> primary 0x2000
            MetadataBinaryIndexesTests.WriteUnwindInfo(rdata, 0x020, flags: 0x4, countOfCodes: 1, parent: (0x2000u, 0x2080u, 0x5000u));
            // Backward cold chunk [0x1800, 0x1840) -> primary 0x2000 (chunk.Begin < primary.Begin)
            MetadataBinaryIndexesTests.WriteUnwindInfo(rdata, 0x040, flags: 0x4, countOfCodes: 0, parent: (0x2000u, 0x2080u, 0x5000u));
            // Native primary [0x3000, 0x3080) (not in MethodAddressToToken.db) -> unwind 0x5060
            MetadataBinaryIndexesTests.WriteUnwindInfo(rdata, 0x060, flags: 0x0, countOfCodes: 0);
            // Chained native chunk [0x3100, 0x3180) -> primary 0x3000
            MetadataBinaryIndexesTests.WriteUnwindInfo(rdata, 0x080, flags: 0x4, countOfCodes: 3, parent: (0x3000u, 0x3080u, 0x5060u));

            var peBytes = MetadataBinaryIndexesTests.BuildSyntheticPe64WithPdataAndRdata(
                functions:
                [
                    (0x1800u, 0x1840u, 0x5040u), // backward cold chunk -> 0x2000
                    (0x2000u, 0x2080u, 0x5000u), // managed primary
                    (0x2100u, 0x2180u, 0x5020u), // forward chained managed chunk -> 0x2000
                    (0x3000u, 0x3080u, 0x5060u), // native primary
                    (0x3100u, 0x3180u, 0x5080u), // forward chained native chunk -> 0x3000
                ],
                rdataBytes: rdata,
                rdataRva: rdataRva);
            File.WriteAllBytes(Path.Combine(tempRoot, "GameAssembly.dll"), peBytes);

            using (var universe = InteropUniverse.Open(tempRoot, loadNativeMaps: true))
            {
                // 1. Forward chained managed chunk -> PdataFunctionStart resolving to primary 0x2000
                var forward = InteropFinder.FindByRva("0x2124", universe);
                Assert.True(forward.Found);
                Assert.Equal(RvaMatchKind.PdataFunctionStart, forward.RvaLookup!.MatchKind);
                Assert.Equal("0x2000", forward.RvaLookup.ResolvedRva);
                Assert.Equal(0x124L, forward.RvaLookup.OffsetFromStart);
                Assert.Equal("0x2100", forward.RvaLookup.PdataBegin);
                Assert.Equal("0x2180", forward.RvaLookup.PdataEnd);
                var matched = Assert.Single(forward.RvaLookup.Methods);
                Assert.Equal("MovePathCheck", matched.MethodName);
                Assert.Contains("chained", forward.Notes, StringComparison.OrdinalIgnoreCase);

                // 2. Backward cold chunk (0x1810 < primary 0x2000) -> offsetFromStart must be null (schema minimum=0)
                var backward = InteropFinder.FindByRva("0x1810", universe);
                Assert.True(backward.Found);
                Assert.Equal(RvaMatchKind.PdataFunctionStart, backward.RvaLookup!.MatchKind);
                Assert.Equal("0x2000", backward.RvaLookup.ResolvedRva);
                Assert.Null(backward.RvaLookup.OffsetFromStart);
                Assert.Equal("0x1800", backward.RvaLookup.PdataBegin);
                Assert.Equal("0x1840", backward.RvaLookup.PdataEnd);
                Assert.Equal("MovePathCheck", Assert.Single(backward.RvaLookup.Methods).MethodName);
                Assert.Contains("chained", backward.Notes, StringComparison.OrdinalIgnoreCase);

                using (var textWriter = new StringWriter())
                {
                    FindReportRenderer.RenderText(backward, textWriter, useAnsi: false);
                    Assert.Contains("start=0x2000", textWriter.ToString(), StringComparison.Ordinal);
                }

                using (var jsonWriter = new StringWriter())
                {
                    FindReportRenderer.RenderJson(backward, jsonWriter);
                    using var doc = JsonDocument.Parse(jsonWriter.ToString());
                    Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("rvaLookup").GetProperty("offsetFromStart").ValueKind);
                    Assert.Equal("0x2000", doc.RootElement.GetProperty("rvaLookup").GetProperty("resolvedRva").GetString());
                }

                // 3. Chained native subroutine -> NativeSubroutine pointing to primary sub_3000
                var chainedNative = InteropFinder.FindByRva("0x3134", universe);
                Assert.True(chainedNative.Found);
                Assert.Equal(RvaMatchKind.NativeSubroutine, chainedNative.RvaLookup!.MatchKind);
                Assert.Equal("sub_3000", chainedNative.RvaLookup.NativeSubroutine);
                Assert.Equal("0x3000", chainedNative.RvaLookup.ResolvedRva);
                Assert.Equal(0x134L, chainedNative.RvaLookup.OffsetFromStart);
                Assert.Equal("0x3100", chainedNative.RvaLookup.PdataBegin);
                Assert.Equal("0x3180", chainedNative.RvaLookup.PdataEnd);
                Assert.Empty(chainedNative.RvaLookup.Methods);
                Assert.Contains("chained", chainedNative.Notes, StringComparison.OrdinalIgnoreCase);
            }

            // 4. No-DB chained lookup -> resolves to primary sub_2000 with chunk bounds
            Directory.CreateDirectory(Path.Combine(tempNoDbRoot, "BepInEx", "interop"));
            File.WriteAllBytes(Path.Combine(tempNoDbRoot, "GameAssembly.dll"), peBytes);
            using (var noDbUniverse = InteropUniverse.Open(tempNoDbRoot, loadNativeMaps: true))
            {
                var noDbForward = InteropFinder.FindByRva("0x2124", noDbUniverse);
                Assert.True(noDbForward.Found);
                Assert.Equal(RvaMatchKind.NativeSubroutine, noDbForward.RvaLookup!.MatchKind);
                Assert.Equal("sub_2000", noDbForward.RvaLookup.NativeSubroutine);
                Assert.Equal("0x2000", noDbForward.RvaLookup.ResolvedRva);
                Assert.Equal(0x124L, noDbForward.RvaLookup.OffsetFromStart);
                Assert.Equal("0x2100", noDbForward.RvaLookup.PdataBegin);
                Assert.Equal("0x2180", noDbForward.RvaLookup.PdataEnd);
                Assert.Contains("chained", noDbForward.Notes, StringComparison.OrdinalIgnoreCase);

                var noDbCold = InteropFinder.FindByRva("0x1810", noDbUniverse);
                Assert.True(noDbCold.Found);
                Assert.Equal("sub_2000", noDbCold.RvaLookup!.NativeSubroutine);
                Assert.Equal("0x2000", noDbCold.RvaLookup.ResolvedRva);
                Assert.Null(noDbCold.RvaLookup.OffsetFromStart);
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }

            if (Directory.Exists(tempNoDbRoot))
            {
                Directory.Delete(tempNoDbRoot, recursive: true);
            }
        }
    }
}
