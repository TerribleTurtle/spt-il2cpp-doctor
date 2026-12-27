using System.Buffers.Binary;
using System.Text;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Core.Tests;

public sealed class MetadataBinaryIndexesTests
{
    [Fact]
    public void MethodAddressDb_NormalizesDisplayNames_AndFindsSharedRvas()
    {
        var dbBytes = BuildSyntheticMethodAddressDb(
            assemblies:
            [
                "Assembly-CSharp, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null",
                "UnityEngine.CoreModule, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null",
            ],
            entries:
            [
                (Rva: 0x1000L, Token: 0x06000001, AssemblyIndex: 0),
                (Rva: 0x2000L, Token: 0x06000002, AssemblyIndex: 0),
                (Rva: 0x2000L, Token: 0x06000010, AssemblyIndex: 1),
                (Rva: 0x3500L, Token: 0x06000003, AssemblyIndex: 0),
            ]);

        var db = MethodAddressDb.Parse(dbBytes);

        Assert.Equal(2, db.AssemblyCount);
        Assert.Equal(4, db.MethodCount);
        Assert.Equal(3, db.UniqueRvaCount);
        Assert.Equal(1, db.SharedRvaCount);

        Assert.True(db.TryGetRva("Assembly-CSharp", 0x06000001, out var uniqueRva));
        Assert.Equal(0x1000L, uniqueRva);
        Assert.Equal(1, db.GetSharedCount(uniqueRva));

        Assert.True(db.TryGetRva("Assembly-CSharp", 0x06000002, out var sharedRva));
        Assert.Equal(0x2000L, sharedRva);
        Assert.Equal(2, db.GetSharedCount(sharedRva));

        var sharers = db.GetSharers(sharedRva, maxResults: 5);
        Assert.Equal(2, sharers.Count);
        Assert.Contains(sharers, s => s.ShortAssemblyName == "Assembly-CSharp" && s.MetadataToken == 0x06000002);
        Assert.Contains(sharers, s => s.ShortAssemblyName == "UnityEngine.CoreModule" && s.MetadataToken == 0x06000010);

        Assert.False(db.TryGetRva("Assembly-CSharp", 0x06009999, out _));

        // TryFindFloorRva finds exact and interior RVAs while skipping rva <= 0 sentinel rows
        Assert.True(db.TryFindFloorRva(0x1000L, out var floorExact));
        Assert.Equal(0x1000L, floorExact);
        Assert.True(db.TryFindFloorRva(0x20FFL, out var floorMid));
        Assert.Equal(0x2000L, floorMid);
        Assert.True(db.TryFindFloorRva(0x9000L, out var floorHigh));
        Assert.Equal(0x3500L, floorHigh);
        Assert.False(db.TryFindFloorRva(0x0500L, out _));
        Assert.False(db.TryFindFloorRva(0L, out _));

        var dbWithSentinels = MethodAddressDb.Parse(BuildSyntheticMethodAddressDb(
            assemblies: ["Assembly-CSharp"],
            entries:
            [
                (Rva: -1L, Token: 0x06000001, AssemblyIndex: 0),
                (Rva: 0L, Token: 0x06000002, AssemblyIndex: 0),
                (Rva: 0x1000L, Token: 0x06000003, AssemblyIndex: 0),
            ]));
        Assert.False(dbWithSentinels.TryFindFloorRva(0x500L, out _));
        Assert.True(dbWithSentinels.TryFindFloorRva(0x1020L, out var nonSentinelFloor));
        Assert.Equal(0x1000L, nonSentinelFloor);
    }

    [Fact]
    public void MethodAddressDb_RejectsInvalidMagic()
    {
        var bad = new byte[32];
        BinaryPrimitives.WriteInt32LittleEndian(bad.AsSpan(0, 4), 0x12345678);
        BinaryPrimitives.WriteInt32LittleEndian(bad.AsSpan(4, 4), 1);
        Assert.Throws<InvalidDataException>(() => MethodAddressDb.Parse(bad));
    }

    [Fact]
    public void PdataIndex_ParsesPeExceptionDirectory_AndMatchesFunctionRanges()
    {
        var peBytes = BuildSyntheticPe64WithPdata(
            functions:
            [
                (Begin: 0x1000u, End: 0x1040u, Unwind: 0x3000u),
                (Begin: 0x1080u, End: 0x1120u, Unwind: 0x3020u),
                (Begin: 0x2000u, End: 0x2010u, Unwind: 0x3040u),
            ]);

        using var ms = new MemoryStream(peBytes, writable: false);
        var pdata = PdataIndex.FromPeStream(ms);

        Assert.True(pdata.IsAvailable);
        Assert.Equal(3, pdata.EntryCount);

        // Non-leaf functions inside [Begin, End) match
        Assert.True(pdata.Contains(0x1000L));
        Assert.True(pdata.Contains(0x103FL));
        Assert.True(pdata.Contains(0x1080L));
        Assert.True(pdata.Contains(0x2000L));

        Assert.True(pdata.TryGetFunctionRange(0x1024L, out var begin1, out var end1));
        Assert.Equal(0x1000u, begin1);
        Assert.Equal(0x1040u, end1);
        Assert.False(pdata.TryGetFunctionRange(0x1040L, out _, out _));
        Assert.False(pdata.TryGetFunctionRange(0x1050L, out _, out _));

        // Leaf functions between entries or at/past End return false
        Assert.False(pdata.Contains(0x1040L));
        Assert.False(pdata.Contains(0x1050L)); // leaf function with no unwind entry!
        Assert.False(pdata.Contains(0x0500L));
        Assert.False(pdata.Contains(0x3000L));
        Assert.False(pdata.Contains(0L));
        Assert.False(pdata.Contains(-1L));
    }

    [Fact]
    public void InteropUniverse_Open_DegradesMethodAddressDbCapability_WhenDbIsCorruptOrUnsupportedVersion()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_universe_db_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            Directory.CreateDirectory(interopDir);

            var interopBytes = SyntheticAssemblyCompiler.CompileToBytes("Assembly-CSharp", "namespace EFT { public class Stub { } }");
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), interopBytes);

            var validPdataBytes = BuildSyntheticPe64WithPdata([(0x1000u, 0x1040u, 0x3000u)]);
            File.WriteAllBytes(Path.Combine(tempRoot, "GameAssembly.dll"), validPdataBytes);

            // 1. Corrupt / truncated MethodAddressToToken.db
            var dbPath = Path.Combine(interopDir, "MethodAddressToToken.db");
            File.WriteAllBytes(dbPath, [0x01, 0x02, 0x03, 0x04]);

            using (var universeCorrupt = InteropUniverse.Open(tempRoot))
            {
                Assert.True(universeCorrupt.Capabilities.InteropAssembliesLoaded);
                Assert.False(universeCorrupt.Capabilities.MethodAddressDbLoaded);
                Assert.Null(universeCorrupt.MethodAddressDb);
                Assert.True(universeCorrupt.Capabilities.PdataLoaded);
                Assert.True(universeCorrupt.PdataIndex.IsAvailable);
            }

            // 2. Unsupported future format version (v99) MethodAddressToToken.db
            var futureVersionDb = new byte[32];
            BinaryPrimitives.WriteInt32LittleEndian(futureVersionDb.AsSpan(0, 4), MethodAddressDb.ExpectedMagic);
            BinaryPrimitives.WriteInt32LittleEndian(futureVersionDb.AsSpan(4, 4), 99);
            File.WriteAllBytes(dbPath, futureVersionDb);

            using (var universeFuture = InteropUniverse.Open(tempRoot))
            {
                Assert.True(universeFuture.Capabilities.InteropAssembliesLoaded);
                Assert.False(universeFuture.Capabilities.MethodAddressDbLoaded);
                Assert.Null(universeFuture.MethodAddressDb);
                Assert.True(universeFuture.Capabilities.PdataLoaded);
                Assert.True(universeFuture.PdataIndex.IsAvailable);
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
    public void InteropUniverse_Open_DegradesPdataCapability_WhenGameAssemblyIsCorruptOrUnreadable()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_universe_pdata_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            Directory.CreateDirectory(interopDir);

            var interopBytes = SyntheticAssemblyCompiler.CompileToBytes("Assembly-CSharp", "namespace EFT { public class Stub { } }");
            File.WriteAllBytes(Path.Combine(interopDir, "Assembly-CSharp.dll"), interopBytes);

            var validDbBytes = BuildSyntheticMethodAddressDb(
                ["Assembly-CSharp, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null"],
                [(0x1000L, 0x06000001, 0)]);
            File.WriteAllBytes(Path.Combine(interopDir, "MethodAddressToToken.db"), validDbBytes);

            // Corrupt non-PE GameAssembly.dll must degrade PdataLoaded = false while keeping MethodAddressDbLoaded = true
            var gameAssemblyPath = Path.Combine(tempRoot, "GameAssembly.dll");
            File.WriteAllBytes(gameAssemblyPath, Encoding.ASCII.GetBytes("NOT_A_VALID_PE_IMAGE"));

            using var universe = InteropUniverse.Open(tempRoot);
            Assert.True(universe.Capabilities.InteropAssembliesLoaded);
            Assert.True(universe.Capabilities.MethodAddressDbLoaded);
            Assert.NotNull(universe.MethodAddressDb);
            Assert.False(universe.Capabilities.PdataLoaded);
            Assert.False(universe.PdataIndex.IsAvailable);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    internal static byte[] BuildSyntheticMethodAddressDb(
        IReadOnlyList<string> assemblies,
        IReadOnlyList<(long Rva, int Token, int AssemblyIndex)> entries)
    {
        var sorted = entries.OrderBy(e => e.Rva).ToList();
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

        bw.Write(MethodAddressDb.ExpectedMagic);
        bw.Write(MethodAddressDb.ExpectedVersion);
        bw.Write(assemblies.Count);
        bw.Write(sorted.Count);
        bw.Write(0); // placeholder DataOffset

        foreach (var asm in assemblies)
        {
            bw.Write(asm);
        }

        var dataOffset = (int)ms.Position;
        foreach (var e in sorted)
        {
            bw.Write(e.Rva);
        }

        foreach (var e in sorted)
        {
            bw.Write(e.Token);
            bw.Write(e.AssemblyIndex);
        }

        bw.Flush();
        ms.Position = 16;
        bw.Write(dataOffset);
        bw.Flush();
        return ms.ToArray();
    }

    internal static byte[] BuildSyntheticPe64WithPdata(
        IReadOnlyList<(uint Begin, uint End, uint Unwind)> functions)
    {
        // Minimal valid PE32+ (x64) with 1 section (.pdata at RVA 0x4000, file offset 0x200)
        const uint pdataRva = 0x4000u;
        const int pdataFileOffset = 0x200;
        var pdataByteLength = functions.Count * 12;
        var totalSize = Math.Max(0x400, pdataFileOffset + pdataByteLength + 64);
        var buf = new byte[totalSize];

        // DOS header
        buf[0] = (byte)'M';
        buf[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0x3C, 4), 0x80); // e_lfanew = 0x80

        // NT signature "PE\0\0" at 0x80
        var pos = 0x80;
        buf[pos + 0] = (byte)'P';
        buf[pos + 1] = (byte)'E';
        pos += 4;

        // COFF File Header (20 bytes)
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(pos + 0, 2), 0x8664); // AMD64
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(pos + 2, 2), 1);      // NumberOfSections = 1
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(pos + 16, 2), 0xF0);  // SizeOfOptionalHeader = 240 (PE32+)
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(pos + 18, 2), 0x2022); // Executable | LargeAddressAware | Dll
        pos += 20;

        // Optional Header PE32+ (240 bytes)
        var opt = buf.AsSpan(pos, 0xF0);
        BinaryPrimitives.WriteUInt16LittleEndian(opt[..2], 0x20B); // PE32+ magic
        BinaryPrimitives.WriteUInt32LittleEndian(opt.Slice(24, 4), 0x1000u); // BaseOfCode / ImageBase low
        BinaryPrimitives.WriteUInt64LittleEndian(opt.Slice(24, 8), 0x180000000UL); // ImageBase
        BinaryPrimitives.WriteUInt32LittleEndian(opt.Slice(32, 4), 0x1000u); // SectionAlignment
        BinaryPrimitives.WriteUInt32LittleEndian(opt.Slice(36, 4), 0x200u);  // FileAlignment
        BinaryPrimitives.WriteUInt32LittleEndian(opt.Slice(56, 4), 0x8000u); // SizeOfImage
        BinaryPrimitives.WriteUInt32LittleEndian(opt.Slice(60, 4), (uint)pdataFileOffset); // SizeOfHeaders
        BinaryPrimitives.WriteUInt32LittleEndian(opt.Slice(108, 4), 16u);    // NumberOfRvaAndSizes = 16

        // DataDirectory[3] = Exception Table (offset 112 + 3 * 8 = 136 inside PE32+ optional header)
        BinaryPrimitives.WriteUInt32LittleEndian(opt.Slice(136, 4), pdataRva);
        BinaryPrimitives.WriteUInt32LittleEndian(opt.Slice(140, 4), (uint)pdataByteLength);
        pos += 0xF0;

        // Section Header (40 bytes) for ".pdata"
        var sec = buf.AsSpan(pos, 40);
        Encoding.ASCII.GetBytes(".pdata").CopyTo(sec[..8]);
        BinaryPrimitives.WriteUInt32LittleEndian(sec.Slice(8, 4), (uint)Math.Max(12, pdataByteLength)); // VirtualSize
        BinaryPrimitives.WriteUInt32LittleEndian(sec.Slice(12, 4), pdataRva); // VirtualAddress
        BinaryPrimitives.WriteUInt32LittleEndian(sec.Slice(16, 4), (uint)((pdataByteLength + 0x1FF) & ~0x1FF)); // SizeOfRawData
        BinaryPrimitives.WriteUInt32LittleEndian(sec.Slice(20, 4), (uint)pdataFileOffset); // PointerToRawData
        BinaryPrimitives.WriteUInt32LittleEndian(sec.Slice(36, 4), 0x40000040u); // MEM_READ | CNT_INITIALIZED_DATA

        // Write RUNTIME_FUNCTION entries at pdataFileOffset
        var cursor = pdataFileOffset;
        foreach (var fn in functions)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(cursor, 4), fn.Begin);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(cursor + 4, 4), fn.End);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(cursor + 8, 4), fn.Unwind);
            cursor += 12;
        }

        return buf;
    }
}
