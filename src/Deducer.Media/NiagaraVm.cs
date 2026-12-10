namespace Deducer.Media;

/// <summary>
/// The legacy Niagara VectorVM (UE 5.4 <c>EVectorVMOp</c>) as stored in a cooked script's <c>CachedScriptVM.ByteCode</c>.
/// Decoding only: every operand is read, nothing is executed.
/// </summary>
public static class NiagaraVm
{
    /// <summary>How an op's operands are laid out after the op byte.</summary>
    public enum Shape
    {
        None,
        /// <summary>u8 source kinds, then <c>Inputs</c> u16 sources, then one u16 destination.</summary>
        Math,
        /// <summary>u16 data set, u16 component, u16 destination register.</summary>
        Input,
        /// <summary>u8 source kinds, u16 data set, u16 index register, u16 source, u16 component.</summary>
        Output,
        /// <summary>u8 source kinds, u16 data set, u16 keep test, u16 destination.</summary>
        AcquireIndex,
        /// <summary>u16 function index, then one u16 per input and output (bit 15: a register, else a constant offset).</summary>
        External,
        /// <summary>One u16.</summary>
        U16,
        /// <summary>Two u16.</summary>
        U16x2,
        /// <summary>Three u16.</summary>
        U16x3,
    }

    public sealed record OpInfo(string Name, Shape Shape, int Inputs = 0);

    public static readonly OpInfo[] Ops = Build();

    private static OpInfo[] Build()
    {
        var ops = new List<OpInfo> { new("done", Shape.None) };
        void M(int inputs, params string[] names) { foreach (var n in names) ops.Add(new(n, Shape.Math, inputs)); }
        M(2, "add", "sub", "mul", "div");
        M(3, "mad", "lerp");
        M(1, "rcp", "rsq", "sqrt", "neg", "abs", "exp", "exp2", "log", "log2", "sin", "cos", "tan", "asin", "acos", "atan");
        M(2, "atan2");
        M(1, "ceil", "floor");
        M(2, "fmod");
        M(1, "frac", "trunc");
        M(3, "clamp");
        M(2, "min", "max", "pow");
        M(1, "round", "sign");
        M(2, "step");
        M(1, "random");
        M(1, "noise");
        M(2, "cmplt", "cmple", "cmpgt", "cmpge", "cmpeq", "cmpneq");
        M(3, "select");
        M(2, "addi", "subi", "muli", "divi");
        M(3, "clampi");
        M(2, "mini", "maxi");
        M(1, "absi", "negi", "signi", "randomi");
        M(2, "cmplti", "cmplei", "cmpgti", "cmpgei", "cmpeqi", "cmpneqi");
        M(2, "bit_and", "bit_or", "bit_xor");
        M(1, "bit_not");
        M(2, "bit_lshift", "bit_rshift");
        M(2, "logic_and", "logic_or", "logic_xor");
        M(1, "logic_not");
        M(1, "f2i", "i2f", "f2b", "b2f", "i2b", "b2i");
        foreach (var n in (string[])["inputdata_float", "inputdata_int32", "inputdata_half", "inputdata_noadvance_float", "inputdata_noadvance_int32", "inputdata_noadvance_half"])
            ops.Add(new(n, Shape.Input));
        foreach (var n in (string[])["outputdata_float", "outputdata_int32", "outputdata_half"]) ops.Add(new(n, Shape.Output));
        ops.Add(new("acquireindex", Shape.AcquireIndex));
        ops.Add(new("external_func_call", Shape.External));
        ops.Add(new("exec_index", Shape.U16));
        M(2, "noise2D");
        M(3, "noise3D");
        ops.Add(new("enter_stat_scope", Shape.U16));
        ops.Add(new("exit_stat_scope", Shape.None));
        ops.Add(new("update_id", Shape.U16x3));
        ops.Add(new("acquire_id", Shape.U16x3));
        M(1, "half_to_float");
        return [.. ops];
    }

    /// <summary>One decoded op. <c>Consts</c> bit i set: operand i (sources, in order) is a constant-table byte offset.</summary>
    public sealed record Instr(int At, byte Op, string Name, byte Consts, ushort[] Args);

    /// <param name="externalArgCounts">Per called external function: inputs + outputs, in call-table order.</param>
    public static List<Instr> Decode(ReadOnlySpan<byte> code, IReadOnlyList<int> externalArgCounts, List<Instr>? into = null)
    {
        var list = into ?? new List<Instr>();
        var at = 0;
        ushort U16(ReadOnlySpan<byte> c, ref int p) { var v = (ushort)(c[p] | (c[p + 1] << 8)); p += 2; return v; }
        while (at < code.Length)
        {
            var start = at;
            var op = code[at++];
            if (op >= Ops.Length) throw new InvalidDataException($"unknown op {op} at {start}");
            var info = Ops[op];
            byte consts = 0;
            ushort[] args;
            switch (info.Shape)
            {
                case Shape.None: args = []; break;
                case Shape.Math:
                    consts = code[at++];
                    args = new ushort[info.Inputs + 1];
                    for (var i = 0; i < args.Length; i++) args[i] = U16(code, ref at);
                    break;
                case Shape.Input: args = [U16(code, ref at), U16(code, ref at), U16(code, ref at)]; break;
                case Shape.Output:
                    consts = code[at++];
                    args = [U16(code, ref at), U16(code, ref at), U16(code, ref at), U16(code, ref at)];
                    break;
                case Shape.AcquireIndex:
                    consts = code[at++];
                    args = [U16(code, ref at), U16(code, ref at), U16(code, ref at)];
                    break;
                case Shape.External:
                    var fn = U16(code, ref at);
                    if (fn >= externalArgCounts.Count) throw new InvalidDataException($"external function {fn} not in the call table at {start}");
                    args = new ushort[externalArgCounts[fn] + 1];
                    args[0] = fn;
                    for (var i = 1; i < args.Length; i++) args[i] = U16(code, ref at);
                    break;
                case Shape.U16: args = [U16(code, ref at)]; break;
                case Shape.U16x2: args = [U16(code, ref at), U16(code, ref at)]; break;
                case Shape.U16x3: args = [U16(code, ref at), U16(code, ref at), U16(code, ref at)]; break;
                default: throw new InvalidOperationException();
            }
            list.Add(new Instr(start, op, info.Name, consts, args));
            if (op == 0) break;
        }
        if (at != code.Length) throw new InvalidDataException($"decoding stopped at {at} of {code.Length}");
        if (list.Count == 0 || list[^1].Op != 0) throw new InvalidDataException("no done at the end");
        return list;
    }

    public static string Format(Instr i) =>
        $"{i.At,5}: {i.Name,-20} {(i.Consts != 0 ? $"k{i.Consts:x} " : "")}{string.Join(' ', i.Args)}";
}
