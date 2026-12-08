using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Deducer.Media;

/// <summary>
/// Turns the disassembly of a cooked compute shader (DXIL, as LLVM text) into a JavaScript module that runs it one
/// thread at a time, for the GPU Niagara emitters. One thread at a time means barriers do nothing and the
/// group-shared arrays hold only that thread's entry.
/// The shader comes from the game's files and the result is executed, so nothing from the input is copied into the
/// output as text: names are built from value numbers, constants are parsed as numbers, and anything not understood
/// throws.
/// </summary>
public static class DxilToJs
{
    private sealed record Handle(int Class, int Register);
    private sealed record Phi(int Value, List<(string From, int Block)> Incoming);
    private sealed class Block { public List<Phi> Phis = []; public List<string> Lines = []; }

    private static readonly Regex Label = new(@"^; <label>:(\d+)", RegexOptions.Compiled);
    private static readonly Regex Assign = new(@"^%(\d+) = (.*)$", RegexOptions.Compiled);
    private static readonly Regex Call = new(@"^(?:tail )?call \S+ @dx\.op\.([A-Za-z0-9]+)(?:\.[a-z0-9]+)?\((.*)\)$", RegexOptions.Compiled);
    private static readonly Regex Binding = new(@"%dx\.types\.ResBind (?:zeroinitializer|\{ i32 (\d+), i32 \d+, i32 \d+, i8 (\d+) \})", RegexOptions.Compiled);
    private static readonly Regex Global = new(@"^@""[^""]*"" = external addrspace\(3\) global (?:\[(\d+) x i32\]|i32)", RegexOptions.Compiled);
    private static readonly Regex GlobalName = new(@"@""([^""]*)""", RegexOptions.Compiled);

    public static string Translate(string ir)
    {
        var globals = new Dictionary<string, (int Index, int Length)>();
        var handles = new Dictionary<int, Handle>();
        var kinds = new Dictionary<int, string>();
        var values = new SortedSet<int>();
        var blocks = new SortedDictionary<int, Block>();
        Block? block = null;

        foreach (var raw in ir.Split('\n'))
        {
            var line = raw.TrimEnd('\r', ' ');
            if (block == null)
            {
                if (Global.Match(line) is { Success: true } g)
                    globals[GlobalName.Match(line).Groups[1].Value] = (globals.Count, g.Groups[1].Success ? Number(g.Groups[1].Value) : 1);
                else if (line.StartsWith("define ")) blocks[0] = block = new Block();
                continue;
            }
            if (line == "}") break;
            if (Label.Match(line) is { Success: true } l) { blocks[Number(l.Groups[1].Value)] = block = new Block(); continue; }
            // Trailing comments and metadata carry nothing the code needs.
            line = Regex.Replace(line, @"\s+;.*$", "");
            line = Regex.Replace(line, @"(, ![\w.]+ !\d+)+$", "").Trim();
            if (line.Length == 0) continue;
            if (Assign.Match(line) is { Success: true } a && a.Groups[2].Value.StartsWith("phi "))
            {
                var value = Number(a.Groups[1].Value);
                values.Add(value);
                block.Phis.Add(new Phi(value, Regex.Matches(a.Groups[2].Value, @"\[ ([^,\]]+), %(\d+) \]")
                    .Select(m => (m.Groups[1].Value.Trim(), Number(m.Groups[2].Value))).ToList()));
                continue;
            }
            block.Lines.Add(line);
        }
        if (blocks.Count == 0) throw new NotSupportedException("no function body");

        var body = new StringBuilder();
        foreach (var (id, b) in blocks)
        {
            body.Append("case ").Append(id).Append(":\n");
            foreach (var line in b.Lines) Emit(body, id, line);
        }

        var js = new StringBuilder();
        js.Append("export const resources = [").AppendJoin(", ", Resources(ir)).Append("];\n");
        js.Append("export const members = [").AppendJoin(", ", Members(ir)).Append("];\n");
        foreach (var (index, length) in globals.Values) js.Append($"const g{index} = new Int32Array({length});\n");
        js.Append("export const groups = [").AppendJoin(", ", globals.Values.Select(g => "g" + g.Index)).Append("];\n");
        // The first group-shared array is the one a thread writes its "particle survives" flag to.
        js.Append("export default function run(rt) {\nconst ci = rt.ci, cf = rt.cf, s = rt.srv, u = rt.uav, f = Math.fround;\n");
        foreach (var (index, _) in globals.Values) js.Append($"g{index}.fill(0);\n");
        if (values.Count > 0) js.Append("let ").AppendJoin(", ", values.Select(v => "v" + v)).Append(";\n");
        js.Append("let b = 0;\nfor (;;) switch (b) {\n").Append(body).Append("}\n}\n");
        return js.ToString();

        void Emit(StringBuilder o, int from, string line)
        {
            if (line == "ret void") { o.Append("return;\n"); return; }
            if (line.StartsWith("br ")) { Branch(o, from, line); return; }
            if (line.StartsWith("call void @dx.op."))
            {
                var c = Call.Match(line);
                if (!c.Success) throw Unknown(line);
                var args = Args(c.Groups[2].Value);
                if (c.Groups[1].Value == "barrier") return;
                if (c.Groups[1].Value == "rawBufferStore") return;
                if (c.Groups[1].Value != "bufferStore") throw Unknown(line);
                var h = HandleOf(args[1]);
                o.Append($"u[{h.Register}][{V(args[2])}] = {V(args[4])};\n");
                return;
            }
            if (line.StartsWith("store "))
            {
                var m = Regex.Match(line, @"^store i32 (\S+), i32 addrspace\(3\)\* (.+?), align \d+$");
                if (!m.Success) throw Unknown(line);
                o.Append($"{Slot(m.Groups[2].Value)} = {V(m.Groups[1].Value)};\n");
                return;
            }
            var a = Assign.Match(line);
            if (!a.Success) throw Unknown(line);
            var id = Number(a.Groups[1].Value);
            var expr = Expression(id, a.Groups[2].Value);
            if (expr == null) return;
            values.Add(id);
            o.Append($"v{id} = {expr};\n");
        }

        void Branch(StringBuilder o, int from, string line)
        {
            string Go(int to)
            {
                if (!blocks.TryGetValue(to, out var target)) throw Unknown(line);
                var moves = target.Phis.Select((p, i) => (p.Value, i, From: V(p.Incoming.First(x => x.Block == from).From))).ToList();
                // All of a block's phis read their values before any of them is written.
                return string.Concat(moves.Select(m => $"const t{m.i} = {m.From}; ")) + string.Concat(moves.Select(m => $"v{m.Value} = t{m.i}; ")) + $"b = {to};";
            }
            if (Regex.Match(line, @"^br label %(\d+)") is { Success: true } u) { o.Append($"{{ {Go(Number(u.Groups[1].Value))} }} continue;\n"); return; }
            var c = Regex.Match(line, @"^br i1 (\S+), label %(\d+), label %(\d+)");
            if (!c.Success) throw Unknown(line);
            o.Append($"if ({V(c.Groups[1].Value)}) {{ {Go(Number(c.Groups[2].Value))} }} else {{ {Go(Number(c.Groups[3].Value))} }} continue;\n");
        }

        string? Expression(int id, string text)
        {
            if (Call.Match(text) is { Success: true } call) return Intrinsic(id, call.Groups[1].Value, call.Groups[2].Value, text);
            var op = text[..text.IndexOf(' ')];
            var rest = Regex.Replace(text[(op.Length + 1)..], @"^(?:(?:fast|nuw|nsw|exact|inbounds|nnan|ninf|nsz|arcp|contract) )+", "");
            if (op is "zext" or "sext" or "sitofp" or "uitofp" or "fptosi" or "fptoui" or "bitcast")
            {
                var m = Regex.Match(rest, @"^(\S+) (\S+) to (\S+)$");
                if (!m.Success) throw Unknown(text);
                var x = V(m.Groups[2].Value);
                return op switch
                {
                    "zext" => m.Groups[1].Value == "i1" ? $"{x} ? 1 : 0" : throw Unknown(text),
                    "sext" => m.Groups[1].Value == "i1" ? $"{x} ? -1 : 0" : throw Unknown(text),
                    "sitofp" => $"f({x})",
                    "uitofp" => $"f({x} >>> 0)",
                    "fptosi" => $"{x} | 0",
                    "fptoui" => $"(Math.min(Math.max({x}, 0), 4294967295) >>> 0) | 0",
                    _ => (m.Groups[1].Value, m.Groups[3].Value) switch
                    {
                        ("float", "i32") => $"rt.floatBits({x})",
                        ("i32", "float") => $"rt.bitsFloat({x})",
                        _ => throw Unknown(text),
                    },
                };
            }
            if (op is "icmp" or "fcmp")
            {
                var m = Regex.Match(rest, @"^(\w+) \S+ (\S+), (\S+)$");
                if (!m.Success) throw Unknown(text);
                string x = V(m.Groups[2].Value), y = V(m.Groups[3].Value), p = m.Groups[1].Value;
                if (op == "icmp")
                    return p switch
                    {
                        "eq" => $"{x} === {y}", "ne" => $"{x} !== {y}",
                        "sgt" => $"{x} > {y}", "sge" => $"{x} >= {y}", "slt" => $"{x} < {y}", "sle" => $"{x} <= {y}",
                        "ugt" => $"({x} >>> 0) > ({y} >>> 0)", "uge" => $"({x} >>> 0) >= ({y} >>> 0)",
                        "ult" => $"({x} >>> 0) < ({y} >>> 0)", "ule" => $"({x} >>> 0) <= ({y} >>> 0)",
                        _ => throw Unknown(text),
                    };
                // "o…" is false when either side is NaN, "u…" true.
                return p switch
                {
                    "oeq" => $"{x} === {y}", "ogt" => $"{x} > {y}", "oge" => $"{x} >= {y}", "olt" => $"{x} < {y}", "ole" => $"{x} <= {y}",
                    "one" => $"({x} < {y} || {x} > {y})", "une" => $"{x} !== {y}", "ueq" => $"!({x} < {y} || {x} > {y})",
                    "ugt" => $"!({x} <= {y})", "uge" => $"!({x} < {y})", "ult" => $"!({x} >= {y})", "ule" => $"!({x} > {y})",
                    "uno" => $"(Number.isNaN({x}) || Number.isNaN({y}))", "ord" => $"!(Number.isNaN({x}) || Number.isNaN({y}))",
                    _ => throw Unknown(text),
                };
            }
            if (op == "select")
            {
                var m = Regex.Match(rest, @"^i1 (\S+), \S+ (\S+), \S+ (\S+)$");
                if (!m.Success) throw Unknown(text);
                return $"{V(m.Groups[1].Value)} ? {V(m.Groups[2].Value)} : {V(m.Groups[3].Value)}";
            }
            if (op == "extractvalue")
            {
                var m = Regex.Match(rest, @"^\S+ %(\d+), (\d)$");
                if (!m.Success) throw Unknown(text);
                int source = Number(m.Groups[1].Value), part = Number(m.Groups[2].Value);
                return (kinds.GetValueOrDefault(source) ?? "") switch
                {
                    ['c', 'b', 'f', .. var d] => $"cf[{Number(new string(d))}][v{source} + {part}]",
                    ['c', 'b', 'i', .. var d] => $"ci[{Number(new string(d))}][v{source} + {part}]",
                    "buf" => part == 0 ? $"v{source}" : "0",
                    "vec" => $"v{source}[{part}]",
                    _ => throw Unknown(text),
                };
            }
            if (op == "getelementptr")
            {
                var m = Regex.Match(rest, @"^\[\d+ x i32\], \[\d+ x i32\] addrspace\(3\)\* @""([^""]*)"", i32 0, i32 (\S+)$");
                if (!m.Success) throw Unknown(text);
                kinds[id] = "ptr" + globals[m.Groups[1].Value].Index;
                return V(m.Groups[2].Value);
            }
            if (op == "load")
            {
                var m = Regex.Match(rest, @"^i32, i32 addrspace\(3\)\* (.+?), align \d+$");
                if (!m.Success) throw Unknown(text);
                return Slot(m.Groups[1].Value);
            }
            var two = Regex.Match(rest, @"^(\S+) (\S+), (\S+)$");
            if (!two.Success) throw Unknown(text);
            string l = V(two.Groups[2].Value), r = V(two.Groups[3].Value);
            var boolean = two.Groups[1].Value == "i1";
            return op switch
            {
                "add" => $"({l} + {r}) | 0",
                "sub" => $"({l} - {r}) | 0",
                "mul" => $"Math.imul({l}, {r})",
                "and" => boolean ? $"!!({l} & {r})" : $"{l} & {r}",
                "or" => boolean ? $"!!({l} | {r})" : $"{l} | {r}",
                "xor" => boolean ? $"!!({l} ^ {r})" : $"{l} ^ {r}",
                "shl" => $"{l} << {r}",
                "lshr" => $"({l} >>> {r}) | 0",
                "ashr" => $"{l} >> {r}",
                "fadd" => $"f({l} + {r})",
                "fsub" => $"f({l} - {r})",
                "fmul" => $"f({l} * {r})",
                "fdiv" => $"f({l} / {r})",
                _ => throw Unknown(text),
            };
        }

        string? Intrinsic(int id, string name, string list, string text)
        {
            if (name == "createHandleFromBinding")
            {
                var b = Binding.Match(list);
                if (!b.Success) throw Unknown(text);
                handles[id] = b.Groups[1].Success ? new Handle(Number(b.Groups[2].Value), Number(b.Groups[1].Value)) : new Handle(0, 0);
                return null;
            }
            var args = Args(list);
            if (name == "annotateHandle") { handles[id] = HandleOf(args[1]); return null; }
            var op = Number(args[0]);
            string A(int i) => V(args[i]);
            switch (name)
            {
                case "threadId" or "threadIdInGroup": return "0";
                case "cbufferLoadLegacy":
                    kinds[id] = (text.Contains("CBufRet.f32") ? "cbf" : "cbi") + HandleOf(args[1]).Register;
                    return $"{A(2)} * 4";
                case "bufferLoad":
                    var from = HandleOf(args[1]);
                    kinds[id] = "buf";
                    return $"{(from.Class == 1 ? "u" : "s")}[{from.Register}][{A(2)}] || 0";
                case "sampleLevel":
                    kinds[id] = "vec";
                    return $"rt.sample({HandleOf(args[1]).Register}, {A(3)}, {A(4)}, {A(5)})";
                case "atomicBinOp":
                {
                    var binOp = Number(args[2]);
                    if (binOp == 0) return $"rt.add({HandleOf(args[1]).Register}, {A(3)}, {A(6)})";
                    if (binOp is >= 1 and <= 8) return $"rt.atomic({HandleOf(args[1]).Register}, {binOp}, {A(3)}, {A(6)})";
                    throw Unknown(text);
                }
                case "textureLoad":
                    kinds[id] = "vec";
                    return $"rt.texLoad({HandleOf(args[1]).Register}, {A(2)}, {A(3)}, {A(4)})";
                case "textureGather":
                    kinds[id] = "vec";
                    return $"rt.texLoad({HandleOf(args[1]).Register}, {A(3)}, {A(4)}, {A(5)})";
                case "rawBufferLoad":
                    kinds[id] = "vec";
                    return $"rt.rawLoad({HandleOf(args[1]).Register}, {A(2)}, {A(3)})";
                case "unary":
                    var x = A(1);
                    return op switch
                    {
                        6 => $"Math.abs({x})",
                        7 => $"Math.min(Math.max({x}, 0), 1) || 0",
                        12 => $"f(Math.cos({x}))",
                        13 => $"f(Math.sin({x}))",
                        14 => $"f(Math.tan({x}))",
                        15 => $"f(Math.acos({x}))",
                        16 => $"f(Math.asin({x}))",
                        17 => $"f(Math.atan({x}))",
                        21 => $"f(Math.exp({x}))",
                        22 => $"f({x} - Math.floor({x}))",
                        23 => $"f(Math.log({x}))",
                        24 => $"f(Math.sqrt({x}))",
                        25 => $"f(1 / Math.sqrt({x}))",
                        26 => $"rt.roundEven({x})",
                        27 => $"Math.floor({x})",
                        28 => $"Math.ceil({x})",
                        29 => $"Math.trunc({x})",
                        _ => throw Unknown(text),
                    };
                case "binary":
                    return op switch
                    {
                        35 => $"rt.max({A(1)}, {A(2)})",
                        36 => $"rt.min({A(1)}, {A(2)})",
                        37 => $"Math.max({A(1)}, {A(2)})",
                        38 => $"Math.min({A(1)}, {A(2)})",
                        39 => $"Math.max({A(1)} >>> 0, {A(2)} >>> 0) | 0",
                        40 => $"Math.min({A(1)} >>> 0, {A(2)} >>> 0) | 0",
                        _ => throw Unknown(text),
                    };
                case "tertiary":
                    return op == 46 ? $"f({A(1)} * {A(2)} + {A(3)})" : throw Unknown(text);
                case "isSpecialFloat":
                    return op switch
                    {
                        8 => $"Number.isNaN({A(1)})",
                        9 => $"(!Number.isFinite({A(1)}) && !Number.isNaN({A(1)}))",
                        10 => $"Number.isFinite({A(1)})",
                        11 => $"(Number.isFinite({A(1)}) && {A(1)} !== 0)",
                        _ => throw Unknown(text),
                    };
                case "dot2": return $"f({A(1)} * {A(3)} + {A(2)} * {A(4)})";
                case "dot3": return $"f({A(1)} * {A(4)} + {A(2)} * {A(5)} + {A(3)} * {A(6)})";
                case "dot4": return $"f({A(1)} * {A(5)} + {A(2)} * {A(6)} + {A(3)} * {A(7)} + {A(4)} * {A(8)})";
                default: throw Unknown(text);
            }
        }

        Handle HandleOf(string operand) => handles[Number(operand[1..])];

        // A group-shared cell: a global itself, or a value that a getelementptr turned into an index of one.
        string Slot(string pointer)
        {
            if (GlobalName.Match(pointer) is { Success: true } g) return $"g{globals[g.Groups[1].Value].Index}[0]";
            var id = Number(pointer[1..]);
            return kinds.TryGetValue(id, out var k) && k.StartsWith("ptr") ? $"g{Number(k[3..])}[v{id}]" : throw Unknown(pointer);
        }

        string V(string operand)
        {
            if (operand.StartsWith('%')) return "v" + Number(operand[1..]);
            if (operand is "true" or "false") return operand;
            if (operand == "undef") return "0";
            double d;
            if (operand.StartsWith("0x")) d = BitConverter.Int64BitsToDouble(long.Parse(operand[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            else d = double.Parse(operand, NumberStyles.Float, CultureInfo.InvariantCulture);
            if (double.IsNaN(d)) return "NaN";
            if (double.IsInfinity(d)) return d > 0 ? "Infinity" : "-Infinity";
            var text = d.ToString("R", CultureInfo.InvariantCulture);
            return d < 0 || (d == 0 && double.IsNegative(d)) ? $"({(d == 0 ? "-0" : text)})" : text;
        }
    }

    /// <summary>The shader's bound resources, from the disassembler's table: <c>[kind, register, is integer, is 3D]</c>.</summary>
    private static IEnumerable<string> Resources(string ir) =>
        Regex.Matches(ir, @"^;\s+(cbuffer|sampler|texture|UAV)\s+(\S+)\s+(\S+)\s+\w+\s+(?:cb|[stu])(\d+)\s+\d+", RegexOptions.Multiline)
            .Select(m => $"['{m.Groups[1].Value switch { "cbuffer" => 'c', "sampler" => 's', "texture" => 't', _ => 'u' }}', " +
                $"{Number(m.Groups[4].Value)}, {(m.Groups[2].Value is "i32" or "u32" ? 1 : 0)}, {(m.Groups[3].Value == "3d" ? 1 : 0)}]");

    /// <summary>
    /// The members of the shader's parameter block in order, placed by HLSL's packing rules:
    /// <c>[offset, length, is integer]</c> in 32-bit words.
    /// </summary>
    private static IEnumerable<string> Members(string ir)
    {
        var type = Regex.Match(ir, @"^%""(?:hostlayout\.)?\$Globals"" = type \{ (.*) \}", RegexOptions.Multiline);
        if (!type.Success) yield break;
        var offset = 0;
        foreach (var member in Regex.Matches(type.Groups[1].Value, @"\[\d+ x <\d+ x \w+>\]|\[\d+ x \w+\]|<\d+ x \w+>|\w+").Select(m => m.Value))
        {
            var array = Regex.Match(member, @"^\[(\d+) x (.*)\]$");
            var element = array.Success ? array.Groups[2].Value : member;
            var vector = Regex.Match(element, @"^<(\d+) x ");
            var width = vector.Success ? Number(vector.Groups[1].Value) : 1;
            var length = array.Success ? (Number(array.Groups[1].Value) - 1) * 4 + width : width;
            // Arrays start a register; anything else may not straddle one.
            if (array.Success || offset % 4 + length > 4) offset = (offset + 3) / 4 * 4;
            yield return $"[{offset}, {length}, {(element.Contains("i32") ? 1 : 0)}]";
            offset += length;
        }
    }

    /// <summary>The operands of a call, without their types.</summary>
    private static List<string> Args(string list)
    {
        var args = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i <= list.Length; i++)
        {
            if (i < list.Length && list[i] is '{' or '(') depth++;
            else if (i < list.Length && list[i] is '}' or ')') depth--;
            if (i < list.Length && (list[i] != ',' || depth != 0)) continue;
            var part = list[start..i].Trim();
            args.Add(part[(part.LastIndexOf(' ') + 1)..]);
            start = i + 1;
        }
        return args;
    }

    private static int Number(string text) => int.Parse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);

    private static NotSupportedException Unknown(string line) => new("DXIL not understood: " + line);
}
