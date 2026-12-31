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
        Assert.Equal(0, pdata.ChainedEntryCount);
    }

    [Fact]
    public void PdataIndex_UnwindsChainedRuntimeFunctions_AndFallsBackSafelyOnMalformedMetadata()
    {
        const uint rdataRva = 0x5000u;
        var rdata = new byte[0x1000];

        // Primary function [0x1000, 0x1080), unwind at 0x5000 (not chained)
        WriteUnwindInfo(rdata, 0x000, flags: 0x0, countOfCodes: 2);

        // 1-hop chained chunk [0x1100, 0x1140) -> primary 0x1000, odd CountOfCodes=3 (pads to 4 -> offset 12)
        WriteUnwindInfo(rdata, 0x020, flags: 0x4, countOfCodes: 3, parent: (0x1000u, 0x1080u, 0x5000u));

        // Odd unwindRva bit-0 masking (& ~1u): chunk [0x1180, 0x11C0) points to 0x5021 (bit 0 set -> masks to 0x5020)
        // Multi-hop depth 5: [0x1200..0x1210] -> [0x1220..0x1230] -> [0x1240..0x1250] -> [0x1260..0x1270] -> [0x1280..0x1290] -> primary 0x1000
        WriteUnwindInfo(rdata, 0x060, flags: 0x4, countOfCodes: 1, parent: (0x1000u, 0x1080u, 0x5000u)); // hop 5 -> primary
        WriteUnwindInfo(rdata, 0x080, flags: 0x4, countOfCodes: 0, parent: (0x1280u, 0x1290u, 0x5060u)); // hop 4
        WriteUnwindInfo(rdata, 0x0A0, flags: 0x4, countOfCodes: 2, parent: (0x1260u, 0x1270u, 0x5080u)); // hop 3
        WriteUnwindInfo(rdata, 0x0C0, flags: 0x4, countOfCodes: 1, parent: (0x1240u, 0x1250u, 0x50A0u)); // hop 2
        WriteUnwindInfo(rdata, 0x0E0, flags: 0x4, countOfCodes: 0, parent: (0x1220u, 0x1230u, 0x50C0u)); // hop 1

        // Backward cold chunk [0x0900, 0x0940) -> primary 0x1000 (chunk.Begin < primary.Begin)
        WriteUnwindInfo(rdata, 0x100, flags: 0x4, countOfCodes: 0, parent: (0x1000u, 0x1080u, 0x5000u));

        // Invalid parent [begin=0x2000, end=0x2000) -> fallback to own begin
        WriteUnwindInfo(rdata, 0x120, flags: 0x4, countOfCodes: 0, parent: (0x2000u, 0x2000u, 0x5000u));

        // Cycle A (0x5140) <-> B (0x5160) -> fallback to own begin
        WriteUnwindInfo(rdata, 0x140, flags: 0x4, countOfCodes: 0, parent: (0x2200u, 0x2240u, 0x5160u));
        WriteUnwindInfo(rdata, 0x160, flags: 0x4, countOfCodes: 0, parent: (0x2100u, 0x2140u, 0x5140u));

        // Depth-cap overflow: 33 chained hops (0x5200 + i * 0x20 for i = 0..32) ending at primary 0x1000
        // Starting at hop 0 takes 33 hops (> cap 32) -> fallback to own begin.
        // Starting at hop 1 takes 32 hops (== cap 32) -> succeeds and resolves to 0x1000.
        for (var i = 0; i < 33; i++)
        {
            var off = 0x200 + (i * 0x20);
            var nextParent = i == 32
                ? (0x1000u, 0x1080u, 0x5000u)
                : ((uint)(0x3000 + ((i + 1) * 0x10)), (uint)(0x3000 + ((i + 1) * 0x10) + 0x8), (uint)(rdataRva + 0x200 + ((i + 1) * 0x20)));
            WriteUnwindInfo(rdata, off, flags: 0x4, countOfCodes: 0, parent: nextParent);
        }

        // Truncated UNWIND_INFO near end of .rdata (only 8 bytes left, needs 4 + 12 = 16)
        WriteUnwindInfoHeaderOnly(rdata, rdata.Length - 8, flags: 0x4, countOfCodes: 0);

        var peBytes = BuildSyntheticPe64WithPdataAndRdata(
            functions:
            [
                (0x0900u, 0x0940u, 0x5100u), // backward cold chunk -> 0x1000 (chained)
                (0x1000u, 0x1080u, 0x5000u), // primary
                (0x1100u, 0x1140u, 0x5020u), // 1-hop odd CountOfCodes=3 -> 0x1000 (chained)
                (0x1180u, 0x11C0u, 0x5021u), // odd unwindRva bit-0 set -> masks to 0x5020 -> 0x1000 (chained)
                (0x1200u, 0x1210u, 0x50E0u), // 5-hop chain -> 0x1000 (chained)
                (0x1300u, 0x1340u, 0x99990u), // unmapped unwindRva -> fallback 0x1300
                (0x1380u, 0x13C0u, (uint)(rdataRva + rdata.Length - 8)), // truncated UNWIND_INFO -> fallback 0x1380
                (0x2050u, 0x2080u, 0x5120u), // invalid parent [0x2000, 0x2000) -> fallback 0x2050
                (0x2100u, 0x2140u, 0x5140u), // cycle A -> fallback 0x2100
                (0x2200u, 0x2240u, 0x5160u), // cycle B -> fallback 0x2200
                (0x3000u, 0x3008u, 0x5200u), // 33 hops (> cap 32) -> fallback 0x3000
                (0x3010u, 0x3018u, 0x5220u), // 32 hops (== cap 32) -> 0x1000 (chained)
            ],
            rdataBytes: rdata,
            rdataRva: rdataRva);

        using var ms = new MemoryStream(peBytes, writable: false);
        var pdata = PdataIndex.FromPeStream(ms);

        Assert.True(pdata.IsAvailable);
        Assert.Equal(12, pdata.EntryCount);
        Assert.Equal(5, pdata.ChainedEntryCount);

        // 1-hop odd CountOfCodes
        Assert.True(pdata.TryGetFunctionRange(0x1110L, out var b1, out var e1, out var p1));
        Assert.Equal(0x1100u, b1);
        Assert.Equal(0x1140u, e1);
        Assert.Equal(0x1000u, p1);
        // 3-arg overload still returns chunk range
        Assert.True(pdata.TryGetFunctionRange(0x1110L, out var b1Old, out var e1Old));
        Assert.Equal(0x1100u, b1Old);
        Assert.Equal(0x1140u, e1Old);

        // Odd unwindRva bit-0 masking
        Assert.True(pdata.TryGetFunctionRange(0x1190L, out var bOdd, out var eOdd, out var pOdd));
        Assert.Equal(0x1180u, bOdd);
        Assert.Equal(0x11C0u, eOdd);
        Assert.Equal(0x1000u, pOdd);

        // 5-hop chain
        Assert.True(pdata.TryGetFunctionRange(0x1204L, out var b5, out var e5, out var p5));
        Assert.Equal(0x1200u, b5);
        Assert.Equal(0x1210u, e5);
        Assert.Equal(0x1000u, p5);

        // Backward cold chunk (chunk.Begin < primary.Begin)
        Assert.True(pdata.TryGetFunctionRange(0x0910L, out var bCold, out var eCold, out var pCold));
        Assert.Equal(0x0900u, bCold);
        Assert.Equal(0x0940u, eCold);
        Assert.Equal(0x1000u, pCold);

        // Depth 32 exact cap succeeds
        Assert.True(pdata.TryGetFunctionRange(0x3012L, out _, out _, out var pCap32));
        Assert.Equal(0x1000u, pCap32);

        // Fallbacks: unmapped, truncated, invalid parent, cycle, cap-32 overflow
        Assert.True(pdata.TryGetFunctionRange(0x1310L, out _, out _, out var pUnmapped));
        Assert.Equal(0x1300u, pUnmapped);

        Assert.True(pdata.TryGetFunctionRange(0x1390L, out _, out _, out var pTrunc));
        Assert.Equal(0x1380u, pTrunc);

        Assert.True(pdata.TryGetFunctionRange(0x2060L, out _, out _, out var pInvalidParent));
        Assert.Equal(0x2050u, pInvalidParent);

        Assert.True(pdata.TryGetFunctionRange(0x2110L, out _, out _, out var pCycleA));
        Assert.Equal(0x2100u, pCycleA);

        Assert.True(pdata.TryGetFunctionRange(0x2210L, out _, out _, out var pCycleB));
        Assert.Equal(0x2200u, pCycleB);

        Assert.True(pdata.TryGetFunctionRange(0x3002L, out _, out _, out var pCapOverflow));
        Assert.Equal(0x3000u, pCapOverflow);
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

    internal static void WriteUnwindInfoHeaderOnly(byte[] rdata, int offset, byte flags, byte countOfCodes, byte version = 1)
    {
        rdata[offset + 0] = (byte)((flags << 3) | (version & 0x07));
        rdata[offset + 1] = 0; // SizeOfProlog
        rdata[offset + 2] = countOfCodes;
        rdata[offset + 3] = 0; // FrameRegister / FrameOffset
    }

    internal static void WriteUnwindInfo(
        byte[] rdata,
        int offset,
        byte flags,
        byte countOfCodes,
        (uint Begin, uint End, uint Unwind)? parent = null,
        byte version = 1)
    {
        WriteUnwindInfoHeaderOnly(rdata, offset, flags, countOfCodes, version);
        if (parent is { } p)
        {
            var alignedCount = (countOfCodes + 1) & ~1;
            var chainOff = offset + 4 + (alignedCount * 2);
            BinaryPrimitives.WriteUInt32LittleEndian(rdata.AsSpan(chainOff, 4), p.Begin);
            BinaryPrimitives.WriteUInt32LittleEndian(rdata.AsSpan(chainOff + 4, 4), p.End);
            BinaryPrimitives.WriteUInt32LittleEndian(rdata.AsSpan(chainOff + 8, 4), p.Unwind);
        }
    }

    internal static byte[] BuildSyntheticPe64WithPdataAndRdata(
        IReadOnlyList<(uint Begin, uint End, uint Unwind)> functions,
        byte[] rdataBytes,
        uint rdataRva = 0x5000u)
    {
        // Minimal valid PE32+ (x64) with 2 sections: .pdata (RVA 0x4000) and .rdata (RVA rdataRva)
        const uint pdataRva = 0x4000u;
        const int pdataFileOffset = 0x200;
        var pdataByteLength = functions.Count * 12;
        var pdataRawSize = Math.Max(0x200, (pdataByteLength + 0x1FF) & ~0x1FF);
        var rdataFileOffset = pdataFileOffset + pdataRawSize;
        var rdataRawSize = Math.Max(0x200, (rdataBytes.Length + 0x1FF) & ~0x1FF);
        var totalSize = rdataFileOffset + rdataRawSize;
        var buf = new byte[totalSize];

        buf[0] = (byte)'M';
        buf[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0x3C, 4), 0x80);

        var pos = 0x80;
        buf[pos + 0] = (byte)'P';
        buf[pos + 1] = (byte)'E';
        pos += 4;

        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(pos + 0, 2), 0x8664); // AMD64
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(pos + 2, 2), 2);      // NumberOfSections = 2
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(pos + 16, 2), 0xF0);  // SizeOfOptionalHeader = 240
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(pos + 18, 2), 0x2022);
        pos += 20;

        var sizeOfImage = ((rdataRva + (uint)rdataRawSize + 0xFFFu) & ~0xFFFu);
        var opt = buf.AsSpan(pos, 0xF0);
        BinaryPrimitives.WriteUInt16LittleEndian(opt[..2], 0x20B);
        BinaryPrimitives.WriteUInt64LittleEndian(opt.Slice(24, 8), 0x180000000UL);
        BinaryPrimitives.WriteUInt32LittleEndian(opt.Slice(32, 4), 0x1000u);
        BinaryPrimitives.WriteUInt32LittleEndian(opt.Slice(36, 4), 0x200u);
        BinaryPrimitives.WriteUInt32LittleEndian(opt.Slice(56, 4), sizeOfImage);
        BinaryPrimitives.WriteUInt32LittleEndian(opt.Slice(60, 4), (uint)pdataFileOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(opt.Slice(108, 4), 16u);
        BinaryPrimitives.WriteUInt32LittleEndian(opt.Slice(136, 4), pdataRva);
        BinaryPrimitives.WriteUInt32LittleEndian(opt.Slice(140, 4), (uint)pdataByteLength);
        pos += 0xF0;

        // Section 1: .pdata
        var sec1 = buf.AsSpan(pos, 40);
        Encoding.ASCII.GetBytes(".pdata").CopyTo(sec1[..8]);
        BinaryPrimitives.WriteUInt32LittleEndian(sec1.Slice(8, 4), (uint)Math.Max(12, pdataByteLength));
        BinaryPrimitives.WriteUInt32LittleEndian(sec1.Slice(12, 4), pdataRva);
        BinaryPrimitives.WriteUInt32LittleEndian(sec1.Slice(16, 4), (uint)pdataRawSize);
        BinaryPrimitives.WriteUInt32LittleEndian(sec1.Slice(20, 4), (uint)pdataFileOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(sec1.Slice(36, 4), 0x40000040u);
        pos += 40;

        // Section 2: .rdata
        var sec2 = buf.AsSpan(pos, 40);
        Encoding.ASCII.GetBytes(".rdata").CopyTo(sec2[..8]);
        BinaryPrimitives.WriteUInt32LittleEndian(sec2.Slice(8, 4), (uint)Math.Max(16, rdataBytes.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(sec2.Slice(12, 4), rdataRva);
        BinaryPrimitives.WriteUInt32LittleEndian(sec2.Slice(16, 4), (uint)rdataRawSize);
        BinaryPrimitives.WriteUInt32LittleEndian(sec2.Slice(20, 4), (uint)rdataFileOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(sec2.Slice(36, 4), 0x40000040u);

        var cursor = pdataFileOffset;
        foreach (var fn in functions)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(cursor, 4), fn.Begin);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(cursor + 4, 4), fn.End);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(cursor + 8, 4), fn.Unwind);
            cursor += 12;
        }

        rdataBytes.CopyTo(buf.AsSpan(rdataFileOffset));
        return buf;
    }
}
