using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Deducer.Core.Scripts;

public sealed record LuaConstantInfo(int Index, string Kind, string Value);

public sealed record LuaUpvalueInfo(int Index, string? Name, bool InStack, byte SlotIndex, byte Kind);

public sealed record LuaLocalVarInfo(int Index, string Name, int StartPc, int EndPc);

public sealed record LuaInstructionInfo(
    int Pc,
    int? Line,
    uint RawWord,
    string OpName,
    string Operands,
    string? Comment = null);

public sealed record LuaPrototypeInfo(
    int Id,
    int Depth,
    string? Source,
    int LineDefined,
    int LastLineDefined,
    int NumParams,
    bool IsVarArg,
    int MaxStackSize,
    int InstructionCount,
    int ConstantCount,
    int UpvalueCount,
    int ChildCount,
    IReadOnlyList<LuaConstantInfo> Constants,
    IReadOnlyList<LuaUpvalueInfo> Upvalues,
    IReadOnlyList<LuaLocalVarInfo> Locals,
    IReadOnlyList<LuaInstructionInfo> Instructions,
    IReadOnlyList<int> ChildIds,
    bool InstructionsTruncated = false);

public sealed record LuaBytecodeInfo(
    bool IsValidLuaBytecode,
    bool IsSupportedLua54,
    byte VersionByte,
    string VersionLabel,
    byte FormatByte,
    int InstructionSize,
    int LuaIntSize,
    int LuaNumSize,
    long TestInt,
    double TestNumber,
    int TopUpvalues,
    int TotalPrototypes,
    int TotalInstructions,
    int TotalConstants,
    IReadOnlyList<LuaPrototypeInfo> Prototypes,
    string? Error = null);

/// <summary>
/// Read-only Lua 5.4 (<c>0x54</c>, format <c>0</c>) binary bytecode parser and disassembler.
/// Strictly bounds-checked; never executes bytecode and never claims source-code decompilation.
/// </summary>
public static class LuaBytecodeReader
{
    private const int MaxPrototypes = 8192;
    private const int MaxDepth = 64;
    private const int MaxInstructionsPerProto = 16_384;
    private const int MaxConstantsPerProto = 16_384;
    private const int MaxStringLength = 4 * 1024 * 1024;
    private static readonly byte[] LuaSig = [0x1B, (byte)'L', (byte)'u', (byte)'a'];
    private static readonly byte[] LuacData = [0x19, 0x93, 0x0D, 0x0A, 0x1A, 0x0A];

    private enum OpMode { IABC, IABx, IAsBx, IAx, IsJ }

    private readonly record struct OpSpec(string Name, OpMode Mode, bool SignedB = false, bool SignedC = false);

    // Official Lua 5.4.x opcode table (OP_MOVE = 0 .. OP_EXTRAARG = 82)
    private static readonly OpSpec[] Lua54Ops =
    [
        new("MOVE", OpMode.IABC),
        new("LOADI", OpMode.IAsBx),
        new("LOADF", OpMode.IAsBx),
        new("LOADK", OpMode.IABx),
        new("LOADKX", OpMode.IABx),
        new("LOADFALSE", OpMode.IABC),
        new("LFALSESKIP", OpMode.IABC),
        new("LOADTRUE", OpMode.IABC),
        new("LOADNIL", OpMode.IABC),
        new("GETUPVAL", OpMode.IABC),
        new("SETUPVAL", OpMode.IABC),
        new("GETTABUP", OpMode.IABC),
        new("GETTABLE", OpMode.IABC),
        new("GETI", OpMode.IABC),
        new("GETFIELD", OpMode.IABC),
        new("SETTABUP", OpMode.IABC),
        new("SETTABLE", OpMode.IABC),
        new("SETI", OpMode.IABC),
        new("SETFIELD", OpMode.IABC),
        new("NEWTABLE", OpMode.IABC),
        new("SELF", OpMode.IABC),
        new("ADDI", OpMode.IABC, SignedC: true),
        new("ADDK", OpMode.IABC),
        new("SUBK", OpMode.IABC),
        new("MULK", OpMode.IABC),
        new("MODK", OpMode.IABC),
        new("POWK", OpMode.IABC),
        new("DIVK", OpMode.IABC),
        new("IDIVK", OpMode.IABC),
        new("BANDK", OpMode.IABC),
        new("BORK", OpMode.IABC),
        new("BXORK", OpMode.IABC),
        new("SHRI", OpMode.IABC, SignedC: true),
        new("SHLI", OpMode.IABC, SignedC: true),
        new("ADD", OpMode.IABC),
        new("SUB", OpMode.IABC),
        new("MUL", OpMode.IABC),
        new("MOD", OpMode.IABC),
        new("POW", OpMode.IABC),
        new("DIV", OpMode.IABC),
        new("IDIV", OpMode.IABC),
        new("BAND", OpMode.IABC),
        new("BOR", OpMode.IABC),
        new("BXOR", OpMode.IABC),
        new("SHL", OpMode.IABC),
        new("SHR", OpMode.IABC),
        new("MMBIN", OpMode.IABC),
        new("MMBINI", OpMode.IABC, SignedB: true),
        new("MMBINK", OpMode.IABC),
        new("UNM", OpMode.IABC),
        new("BNOT", OpMode.IABC),
        new("NOT", OpMode.IABC),
        new("LEN", OpMode.IABC),
        new("CONCAT", OpMode.IABC),
        new("CLOSE", OpMode.IABC),
        new("TBC", OpMode.IABC),
        new("JMP", OpMode.IsJ),
        new("EQ", OpMode.IABC),
        new("LT", OpMode.IABC),
        new("LE", OpMode.IABC),
        new("EQK", OpMode.IABC),
        new("EQI", OpMode.IABC, SignedB: true),
        new("LTI", OpMode.IABC, SignedB: true),
        new("LEI", OpMode.IABC, SignedB: true),
        new("GTI", OpMode.IABC, SignedB: true),
        new("GEI", OpMode.IABC, SignedB: true),
        new("TEST", OpMode.IABC),
        new("TESTSET", OpMode.IABC),
        new("CALL", OpMode.IABC),
        new("TAILCALL", OpMode.IABC),
        new("RETURN", OpMode.IABC),
        new("RETURN0", OpMode.IABC),
        new("RETURN1", OpMode.IABC),
        new("FORLOOP", OpMode.IABx),
        new("FORPREP", OpMode.IABx),
        new("TFORPREP", OpMode.IABx),
        new("TFORCALL", OpMode.IABC),
        new("TFORLOOP", OpMode.IABx),
        new("SETLIST", OpMode.IABC),
        new("CLOSURE", OpMode.IABx),
        new("VARARG", OpMode.IABC),
        new("VARARGPREP", OpMode.IABC),
        new("EXTRAARG", OpMode.IAx),
    ];

    public static bool HasLuaSignature(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 6 && bytes[..4].SequenceEqual(LuaSig);

    public static LuaBytecodeInfo Parse(ReadOnlySpan<byte> bytes, int maxInstructionsReturned = 2000)
    {
        if (bytes.Length < 4 || !bytes[..4].SequenceEqual(LuaSig))
        {
            return new LuaBytecodeInfo(false, false, 0, "Not Lua Bytecode", 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, [],
                "Missing standard \\x1BLua magic header.");
        }

        if (bytes.Length < 33)
        {
            return new LuaBytecodeInfo(true, false, bytes.Length > 4 ? bytes[4] : (byte)0, "Truncated", 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, [],
                $"Bytecode header truncated ({bytes.Length} bytes).");
        }

        var version = bytes[4];
        var major = version >> 4;
        var minor = version & 0x0F;
        var versionLabel = $"Lua {major}.{minor} (0x{version:X2})";
        var format = bytes[5];

        if (version != 0x54 || format != 0)
        {
            return new LuaBytecodeInfo(true, false, version, versionLabel, format, 0, 0, 0, 0, 0, 0, 0, 0, 0, [],
                $"Unsupported bytecode variant: version={versionLabel}, format={format} (only standard Lua 5.4 format 0 is decoded).");
        }

        if (!bytes.Slice(6, 6).SequenceEqual(LuacData))
        {
            return new LuaBytecodeInfo(true, false, version, versionLabel, format, 0, 0, 0, 0, 0, 0, 0, 0, 0, [],
                "LUAC_DATA header mismatch (possible endianness/custom format alteration).");
        }

        var instrSize = bytes[12];
        var intSize = bytes[13];
        var numSize = bytes[14];
        if (instrSize != 4 || (intSize is not (4 or 8)) || (numSize is not (4 or 8)))
        {
            return new LuaBytecodeInfo(true, false, version, versionLabel, format, instrSize, intSize, numSize, 0, 0, 0, 0, 0, 0, [],
                $"Unsupported Lua 5.4 word sizes: instruction={instrSize}, lua_Integer={intSize}, lua_Number={numSize}.");
        }

        var pos = 15;
        if (pos + intSize + numSize + 1 > bytes.Length)
        {
            return new LuaBytecodeInfo(true, false, version, versionLabel, format, instrSize, intSize, numSize, 0, 0, 0, 0, 0, 0, [],
                "Truncated LUAC_INT / LUAC_NUM header.");
        }

        var testInt = intSize == 8
            ? BinaryPrimitives.ReadInt64LittleEndian(bytes.Slice(pos, 8))
            : BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(pos, 4));
        pos += intSize;

        var testNum = numSize == 8
            ? BinaryPrimitives.ReadDoubleLittleEndian(bytes.Slice(pos, 8))
            : BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(pos, 4));
        pos += numSize;

        if (testInt != 0x5678 || Math.Abs(testNum - 370.5) > 1e-6)
        {
            return new LuaBytecodeInfo(true, false, version, versionLabel, format, instrSize, intSize, numSize, testInt, testNum, 0, 0, 0, 0, [],
                $"LUAC_INT / LUAC_NUM verification failed (got int=0x{testInt:X}, num={testNum}).");
        }

        var topUpvalues = bytes[pos++];
        var reader = new Cursor(bytes, pos, intSize, numSize);
        var protos = new List<LuaPrototypeInfo>();
        var remainingBudget = Math.Max(64, maxInstructionsReturned);

        try
        {
            ReadPrototype(ref reader, null, depth: 0, protos, ref remainingBudget);
            var totalInst = protos.Sum(p => p.InstructionCount);
            var totalConsts = protos.Sum(p => p.ConstantCount);
            return new LuaBytecodeInfo(
                IsValidLuaBytecode: true,
                IsSupportedLua54: true,
                VersionByte: version,
                VersionLabel: versionLabel,
                FormatByte: format,
                InstructionSize: instrSize,
                LuaIntSize: intSize,
                LuaNumSize: numSize,
                TestInt: testInt,
                TestNumber: testNum,
                TopUpvalues: topUpvalues,
                TotalPrototypes: protos.Count,
                TotalInstructions: totalInst,
                TotalConstants: totalConsts,
                Prototypes: protos);
        }
        catch (Exception ex) when (ex is InvalidDataException or OverflowException or ArgumentOutOfRangeException)
        {
            var validProtos = protos.Where(p => p != null).ToList();
            return new LuaBytecodeInfo(
                IsValidLuaBytecode: true,
                IsSupportedLua54: true,
                VersionByte: version,
                VersionLabel: versionLabel,
                FormatByte: format,
                InstructionSize: instrSize,
                LuaIntSize: intSize,
                LuaNumSize: numSize,
                TestInt: testInt,
                TestNumber: testNum,
                TopUpvalues: topUpvalues,
                TotalPrototypes: validProtos.Count,
                TotalInstructions: validProtos.Sum(p => p.InstructionCount),
                TotalConstants: validProtos.Sum(p => p.ConstantCount),
                Prototypes: validProtos,
                Error: $"Bytecode parse stopped cleanly at offset {reader.Position}: {ex.Message}");
        }
    }

    private static int ReadPrototype(
        ref Cursor r,
        string? inheritedSource,
        int depth,
        List<LuaPrototypeInfo> allProtos,
        ref int instructionBudget)
    {
        if (depth > MaxDepth) throw new InvalidDataException($"Exceeded max prototype nesting depth ({MaxDepth})");
        if (allProtos.Count >= MaxPrototypes) throw new InvalidDataException($"Exceeded max prototype limit ({MaxPrototypes})");

        var protoId = allProtos.Count;
        // Reserve slot so parent appears before children cleanly
        allProtos.Add(null!);

        var source = r.ReadString() ?? inheritedSource;
        var lineDefined = r.ReadInt();
        var lastLineDefined = r.ReadInt();
        var numParams = r.ReadByte();
        var isVarArg = r.ReadByte() != 0;
        var maxStackSize = r.ReadByte();

        // Instructions
        var sizeCode = r.ReadCount(MaxInstructionsPerProto * 16);
        var words = new uint[sizeCode];
        for (var i = 0; i < sizeCode; i++)
            words[i] = r.ReadUInt32();

        // Constants
        var sizeK = r.ReadCount(MaxConstantsPerProto);
        var constants = new List<LuaConstantInfo>(Math.Min(sizeK, 512));
        for (var i = 0; i < sizeK; i++)
        {
            var tag = r.ReadByte();
            constants.Add(ReadConstant(ref r, i, tag));
        }

        // Upvalues
        var sizeUpvals = r.ReadCount(MaxConstantsPerProto);
        var rawUpvals = new (bool InStack, byte Slot, byte Kind)[sizeUpvals];
        for (var i = 0; i < sizeUpvals; i++)
        {
            var inStack = r.ReadByte() != 0;
            var slot = r.ReadByte();
            var kind = r.ReadByte();
            rawUpvals[i] = (inStack, slot, kind);
        }

        // Child prototypes
        var sizeP = r.ReadCount(MaxPrototypes);
        var childIds = new int[sizeP];
        for (var i = 0; i < sizeP; i++)
            childIds[i] = ReadPrototype(ref r, source, depth + 1, allProtos, ref instructionBudget);

        // Debug lineinfo (relative sbyte deltas)
        var sizeLineInfo = r.ReadCount(MaxInstructionsPerProto * 16);
        var lineDeltas = r.ReadBytes(sizeLineInfo);

        var sizeAbsLineInfo = r.ReadCount(MaxInstructionsPerProto * 16);
        var absLines = new List<(int Pc, int Line)>(sizeAbsLineInfo);
        for (var i = 0; i < sizeAbsLineInfo; i++)
            absLines.Add((r.ReadInt(), r.ReadInt()));

        // Local variables
        var sizeLocVars = r.ReadCount(MaxConstantsPerProto);
        var locals = new List<LuaLocalVarInfo>(sizeLocVars);
        for (var i = 0; i < sizeLocVars; i++)
        {
            var name = r.ReadString() ?? "";
            var startPc = r.ReadInt();
            var endPc = r.ReadInt();
            locals.Add(new LuaLocalVarInfo(i, name, startPc, endPc));
        }

        // Debug upvalue names
        var sizeUpvalNames = r.ReadCount(MaxConstantsPerProto);
        var upvalNames = new string?[sizeUpvalNames];
        for (var i = 0; i < sizeUpvalNames; i++)
            upvalNames[i] = r.ReadString();

        var upvalues = new LuaUpvalueInfo[sizeUpvals];
        for (var i = 0; i < sizeUpvals; i++)
            upvalues[i] = new LuaUpvalueInfo(i, i < upvalNames.Length ? upvalNames[i] : null, rawUpvals[i].InStack, rawUpvals[i].Slot, rawUpvals[i].Kind);

        var pcLines = ComputePcLines(lineDefined, sizeCode, lineDeltas, absLines);
        var takeInst = Math.Min(sizeCode, Math.Min(instructionBudget, 500));
        instructionBudget = Math.Max(0, instructionBudget - takeInst);
        var insts = new List<LuaInstructionInfo>(takeInst);
        for (var pc = 0; pc < takeInst; pc++)
            insts.Add(DisassembleInstruction(pc, pc < pcLines.Length ? pcLines[pc] : null, words[pc], constants, upvalues));

        allProtos[protoId] = new LuaPrototypeInfo(
            Id: protoId,
            Depth: depth,
            Source: source,
            LineDefined: lineDefined,
            LastLineDefined: lastLineDefined,
            NumParams: numParams,
            IsVarArg: isVarArg,
            MaxStackSize: maxStackSize,
            InstructionCount: sizeCode,
            ConstantCount: sizeK,
            UpvalueCount: sizeUpvals,
            ChildCount: sizeP,
            Constants: constants,
            Upvalues: upvalues,
            Locals: locals,
            Instructions: insts,
            ChildIds: childIds,
            InstructionsTruncated: takeInst < sizeCode);

        return protoId;
    }

    private static LuaConstantInfo ReadConstant(ref Cursor r, int index, byte tag) => tag switch
    {
        0x00 => new LuaConstantInfo(index, "nil", "nil"),
        0x01 => new LuaConstantInfo(index, "bool", "false"),
        0x11 => new LuaConstantInfo(index, "bool", "true"),
        0x03 => new LuaConstantInfo(index, "int", r.ReadLuaInt().ToString(CultureInfo.InvariantCulture)),
        0x13 => new LuaConstantInfo(index, "float", r.ReadLuaNum().ToString("G", CultureInfo.InvariantCulture)),
        0x04 or 0x14 => new LuaConstantInfo(index, tag == 0x14 ? "longstr" : "str", FormatStringLiteral(r.ReadString() ?? "")),
        _ => throw new InvalidDataException($"Unknown Lua 5.4 constant tag 0x{tag:X2} at constant #{index}"),
    };

    private static int?[] ComputePcLines(int lineDefined, int sizeCode, ReadOnlySpan<byte> deltas, List<(int Pc, int Line)> absLines)
    {
        if (sizeCode == 0 || deltas.Length == 0) return [];
        var lines = new int?[Math.Min(sizeCode, deltas.Length)];
        var absIdx = 0;
        var baseLine = lineDefined;
        for (var pc = 0; pc < lines.Length; pc++)
        {
            while (absIdx < absLines.Count && absLines[absIdx].Pc == pc)
            {
                baseLine = absLines[absIdx].Line;
                absIdx++;
            }
            var d = unchecked((sbyte)deltas[pc]);
            if (d == -128) // ABSLINEINFO marker (-0x80)
                lines[pc] = baseLine;
            else
            {
                baseLine += d;
                lines[pc] = baseLine;
            }
        }
        return lines;
    }

    private static LuaInstructionInfo DisassembleInstruction(
        int pc,
        int? line,
        uint word,
        IReadOnlyList<LuaConstantInfo> constants,
        IReadOnlyList<LuaUpvalueInfo> upvalues)
    {
        var op = (int)(word & 0x7F);
        var a = (int)((word >> 7) & 0xFF);
        var spec = op < Lua54Ops.Length ? Lua54Ops[op] : new OpSpec($"OP_{op}", OpMode.IABC);

        string operands;
        string? comment = null;

        switch (spec.Mode)
        {
            case OpMode.IABC:
                var k = (int)((word >> 15) & 1);
                var rawB = (int)((word >> 16) & 0xFF);
                var rawC = (int)((word >> 24) & 0xFF);
                var b = spec.SignedB ? rawB - 127 : rawB;
                var c = spec.SignedC ? rawC - 127 : rawC;
                operands = $"{a} {b} {c}{(k != 0 ? " k" : "")}";

                if (spec.Name is "GETUPVAL" or "SETUPVAL" && b >= 0 && b < upvalues.Count && !string.IsNullOrEmpty(upvalues[b].Name))
                    comment = upvalues[b].Name;
                else if (spec.Name is "GETTABUP" or "SETTABUP")
                {
                    var uv = b >= 0 && b < upvalues.Count ? upvalues[b].Name ?? $"uv{b}" : $"uv{b}";
                    var key = spec.Name == "GETTABUP" && c >= 0 && c < constants.Count ? constants[c].Value
                        : spec.Name == "SETTABUP" && b >= 0 && b < constants.Count ? constants[b].Value : null;
                    comment = spec.Name == "GETTABUP" && key != null ? $"{uv}[{key}]"
                        : spec.Name == "SETTABUP" && b >= 0 && b < upvalues.Count && a >= 0 ? $"{(upvalues[a].Name ?? $"uv{a}")}[{constants.ElementAtOrDefault(b)?.Value ?? $"K{b}"}]" : uv;
                }
                else if (spec.Name is "GETFIELD" or "SETFIELD" or "SELF" && k == 1 && c >= 0 && c < constants.Count)
                    comment = constants[c].Value;
                else if (spec.Name.EndsWith("K", StringComparison.Ordinal) && c >= 0 && c < constants.Count)
                    comment = constants[c].Value;
                break;

            case OpMode.IABx:
                var bx = (int)((word >> 15) & 0x1FFFF);
                operands = $"{a} {bx}";
                if (spec.Name == "LOADK" && bx >= 0 && bx < constants.Count)
                    comment = constants[bx].Value;
                else if (spec.Name == "JMP")
                    comment = $"-> {pc + 1 + bx}";
                else if (spec.Name == "CLOSURE")
                    comment = $"proto#{bx}";
                break;

            case OpMode.IAsBx:
                var rawBx = (int)((word >> 15) & 0x1FFFF);
                var sbx = rawBx - 65535;
                operands = $"{a} {sbx}";
                break;

            case OpMode.IAx:
                var ax = (int)((word >> 7) & 0x1FFFFFF);
                operands = $"{ax}";
                break;

            case OpMode.IsJ:
                var sj = (int)((word >> 7) & 0x1FFFFFF) - 16777215;
                operands = $"{sj}";
                comment = $"-> pc {pc + 1 + sj}";
                break;

            default:
                operands = $"0x{word:X8}";
                break;
        }

        return new LuaInstructionInfo(pc, line, word, spec.Name, operands, comment);
    }

    private static string FormatStringLiteral(string raw)
    {
        if (raw.Length > 160) raw = raw[..160] + "...";
        var sb = new StringBuilder(raw.Length + 2);
        sb.Append('"');
        foreach (var ch in raw)
        {
            sb.Append(ch switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                < ' ' => $"\\x{(int)ch:X2}",
                _ => ch,
            });
        }
        sb.Append('"');
        return sb.ToString();
    }

    private ref struct Cursor(ReadOnlySpan<byte> data, int pos, int intSize, int numSize)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _pos = pos;
        public readonly int Position => _pos;

        public byte ReadByte()
        {
            if (_pos >= _data.Length) throw new InvalidDataException("Unexpected end of Lua bytecode");
            return _data[_pos++];
        }

        public ReadOnlySpan<byte> ReadBytes(int count)
        {
            if (count < 0 || _pos + count > _data.Length)
                throw new InvalidDataException($"ReadBytes out of range ({count} bytes at {_pos}/{_data.Length})");
            var slice = _data.Slice(_pos, count);
            _pos += count;
            return slice;
        }

        public uint ReadUInt32()
        {
            var span = ReadBytes(4);
            return BinaryPrimitives.ReadUInt32LittleEndian(span);
        }

        public long ReadLuaInt() => intSize == 8
            ? BinaryPrimitives.ReadInt64LittleEndian(ReadBytes(8))
            : BinaryPrimitives.ReadInt32LittleEndian(ReadBytes(4));

        public double ReadLuaNum() => numSize == 8
            ? BinaryPrimitives.ReadDoubleLittleEndian(ReadBytes(8))
            : BinaryPrimitives.ReadSingleLittleEndian(ReadBytes(4));

        // Lua 5.4 lundump.c LoadUnsigned: 7-bit chunks big-endian with 0x80 marking the final byte.
        public ulong ReadUnsigned(ulong limit)
        {
            ulong x = 0;
            limit >>= 7;
            byte b;
            var steps = 0;
            do
            {
                b = ReadByte();
                if (x >= limit || ++steps > 10)
                    throw new OverflowException("Lua integer overflow in varint");
                x = (x << 7) | (uint)(b & 0x7F);
            } while ((b & 0x80) == 0);
            return x;
        }

        public int ReadInt() => (int)ReadUnsigned(int.MaxValue);

        public int ReadCount(int max)
        {
            var v = ReadInt();
            if (v < 0 || v > max) throw new InvalidDataException($"Lua vector size {v} out of range (max {max})");
            return v;
        }

        public string? ReadString()
        {
            var size = ReadUnsigned(MaxStringLength);
            if (size == 0) return null;
            var len = checked((int)(size - 1));
            var span = ReadBytes(len);
            return Encoding.UTF8.GetString(span);
        }
    }
}
