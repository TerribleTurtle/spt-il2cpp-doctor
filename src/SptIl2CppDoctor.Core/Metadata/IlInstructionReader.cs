using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Emit;

namespace SptIl2CppDoctor.Core.Metadata;

public readonly record struct IlInstruction(
    int Offset,
    OpCode OpCode,
    long OperandInt64,
    double OperandFloat64,
    int[]? SwitchTargets)
{
    public int OperandToken => (int)OperandInt64;
    public int OperandInt32 => (int)OperandInt64;
}

public static class IlInstructionReader
{
    private static readonly OpCode[] SingleByteOpCodes = new OpCode[256];
    private static readonly OpCode[] TwoByteOpCodes = new OpCode[256];
    private static readonly bool[] SingleByteValid = new bool[256];
    private static readonly bool[] TwoByteValid = new bool[256];

    static IlInstructionReader()
    {
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.FieldType != typeof(OpCode))
            {
                continue;
            }

            var op = (OpCode)field.GetValue(null)!;
            var raw = unchecked((ushort)op.Value);
            if (raw < 0x100)
            {
                SingleByteOpCodes[raw] = op;
                SingleByteValid[raw] = true;
            }
            else if ((raw & 0xFF00) == 0xFE00)
            {
                TwoByteOpCodes[raw & 0xFF] = op;
                TwoByteValid[raw & 0xFF] = true;
            }
        }
    }

    public static List<IlInstruction> Decode(ReadOnlySpan<byte> ilBytes)
    {
        var list = new List<IlInstruction>();
        var cursor = 0;

        while (cursor < ilBytes.Length)
        {
            var instOffset = cursor;
            var b0 = ilBytes[cursor++];
            OpCode op;

            if (b0 == 0xFE)
            {
                if (cursor >= ilBytes.Length)
                {
                    break;
                }

                var b1 = ilBytes[cursor++];
                if (!TwoByteValid[b1])
                {
                    break;
                }

                op = TwoByteOpCodes[b1];
            }
            else
            {
                if (!SingleByteValid[b0])
                {
                    break;
                }

                op = SingleByteOpCodes[b0];
            }

            long i64 = 0;
            double f64 = 0;
            int[]? switchTargets = null;

            switch (op.OperandType)
            {
                case OperandType.InlineNone:
                    break;

                case OperandType.ShortInlineI:
                    if (cursor + 1 > ilBytes.Length) return list;
                    i64 = op == OpCodes.Ldc_I4_S ? unchecked((sbyte)ilBytes[cursor]) : ilBytes[cursor];
                    cursor += 1;
                    break;

                case OperandType.ShortInlineVar:
                    if (cursor + 1 > ilBytes.Length) return list;
                    i64 = ilBytes[cursor];
                    cursor += 1;
                    break;

                case OperandType.ShortInlineBrTarget:
                    if (cursor + 1 > ilBytes.Length) return list;
                    var delta8 = unchecked((sbyte)ilBytes[cursor]);
                    cursor += 1;
                    i64 = cursor + delta8;
                    break;

                case OperandType.InlineVar:
                    if (cursor + 2 > ilBytes.Length) return list;
                    i64 = BinaryPrimitives.ReadUInt16LittleEndian(ilBytes.Slice(cursor, 2));
                    cursor += 2;
                    break;

                case OperandType.InlineI:
                case OperandType.InlineField:
                case OperandType.InlineMethod:
                case OperandType.InlineSig:
                case OperandType.InlineString:
                case OperandType.InlineTok:
                case OperandType.InlineType:
                    if (cursor + 4 > ilBytes.Length) return list;
                    i64 = BinaryPrimitives.ReadInt32LittleEndian(ilBytes.Slice(cursor, 4));
                    cursor += 4;
                    break;

                case OperandType.InlineBrTarget:
                    if (cursor + 4 > ilBytes.Length) return list;
                    var delta32 = BinaryPrimitives.ReadInt32LittleEndian(ilBytes.Slice(cursor, 4));
                    cursor += 4;
                    i64 = cursor + delta32;
                    break;

                case OperandType.ShortInlineR:
                    if (cursor + 4 > ilBytes.Length) return list;
                    f64 = BinaryPrimitives.ReadSingleLittleEndian(ilBytes.Slice(cursor, 4));
                    cursor += 4;
                    break;

                case OperandType.InlineI8:
                    if (cursor + 8 > ilBytes.Length) return list;
                    i64 = BinaryPrimitives.ReadInt64LittleEndian(ilBytes.Slice(cursor, 8));
                    cursor += 8;
                    break;

                case OperandType.InlineR:
                    if (cursor + 8 > ilBytes.Length) return list;
                    f64 = BinaryPrimitives.ReadDoubleLittleEndian(ilBytes.Slice(cursor, 8));
                    cursor += 8;
                    break;

                case OperandType.InlineSwitch:
                    if (cursor + 4 > ilBytes.Length) return list;
                    var count = BinaryPrimitives.ReadInt32LittleEndian(ilBytes.Slice(cursor, 4));
                    cursor += 4;
                    if (count < 0 || cursor + ((long)count * 4L) > ilBytes.Length) return list;
                    var baseTarget = cursor + (count * 4);
                    switchTargets = new int[count];
                    for (var i = 0; i < count; i++)
                    {
                        var swDelta = BinaryPrimitives.ReadInt32LittleEndian(ilBytes.Slice(cursor + (i * 4), 4));
                        switchTargets[i] = baseTarget + swDelta;
                    }
                    cursor += count * 4;
                    break;
            }

            list.Add(new IlInstruction(instOffset, op, i64, f64, switchTargets));
        }

        return list;
    }
}
