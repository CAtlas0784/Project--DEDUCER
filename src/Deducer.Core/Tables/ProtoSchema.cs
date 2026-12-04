using System.Globalization;

namespace Deducer.Core.Tables;

public sealed record ProtoField(int Number, string Name, string Type, bool Repeated, string Comment)
{
    public ProtoMessage? Message { get; internal set; }
    public ProtoEnum? Enum { get; internal set; }
}

public sealed record ProtoEnum(string Name, IReadOnlyDictionary<int, string> Values);

public sealed class ProtoMessage(string name, ProtoMessage? parent)
{
    public string Name { get; } = name;
    public ProtoMessage? Parent { get; } = parent;
    public List<ProtoField> Fields { get; } = [];
    public List<ProtoMessage> Messages { get; } = [];
    public List<ProtoEnum> Enums { get; } = [];
    private Dictionary<int, ProtoField>? _byNumber;

    public ProtoField? Field(int number) => (_byNumber ??= Fields.ToDictionary(f => f.Number)).GetValueOrDefault(number);
}

/// <summary>Reader for the proto2 text embedded in tables.</summary>
public sealed class ProtoSchema
{
    private readonly record struct Token(string Text, string Comment);
    private readonly List<Token> _tokens;
    private int _at;

    public List<ProtoMessage> Messages { get; } = [];
    public List<ProtoEnum> Enums { get; } = [];

    public static ProtoSchema Parse(string text) => new(text);

    private ProtoSchema(string text)
    {
        _tokens = Tokenize(text);
        while (_at < _tokens.Count)
        {
            switch (Peek())
            {
                case "message": Messages.Add(ReadMessage(null)); break;
                case "enum": Enums.Add(ReadEnum()); break;
                case ";": _at++; break;
                default: SkipStatement(); break;
            }
        }
        foreach (var m in Messages) Link(m);
    }

    /// <summary>The wrapper whose only field is the repeated row message.</summary>
    public ProtoField FindRows()
    {
        for (var i = Messages.Count - 1; i >= 0; i--)
            if (Messages[i].Fields is [{ Repeated: true, Message: not null, Number: 1 } rows] &&
                Messages[i].Name.EndsWith("_ARRAY", StringComparison.Ordinal))
                return rows;
        throw new FormatException("the schema has no <Name>_ARRAY message");
    }

    private ProtoMessage ReadMessage(ProtoMessage? parent)
    {
        Expect("message");
        var message = new ProtoMessage(Next().Text, parent);
        Expect("{");
        while (Peek() != "}") ReadMember(message);
        _at++;
        return message;
    }

    private void ReadMember(ProtoMessage owner)
    {
        switch (Peek())
        {
            case "message": owner.Messages.Add(ReadMessage(owner)); return;
            case "enum": owner.Enums.Add(ReadEnum()); return;
            case ";": _at++; return;
            case "reserved" or "extensions" or "option" or "extend": SkipStatement(); return;
            case "oneof":
                _at += 2;
                Expect("{");
                while (Peek() != "}") ReadMember(owner);
                _at++;
                return;
        }
        var first = Next();
        var repeated = first.Text == "repeated";
        var type = first.Text is "optional" or "required" or "repeated" ? Next().Text : first.Text;
        if (type is "map" or "group") throw new FormatException($"'{type}' fields are not supported");
        var name = Next().Text;
        Expect("=");
        var number = Number(Next().Text);
        if (Peek() == "[") SkipOptions();
        Expect(";");
        owner.Fields.Add(new ProtoField(number, name, type, repeated, first.Comment));
    }

    private ProtoEnum ReadEnum()
    {
        Expect("enum");
        var name = Next().Text;
        var values = new Dictionary<int, string>();
        Expect("{");
        while (Peek() != "}")
        {
            if (Peek() == ";") { _at++; continue; }
            if (Peek() is "option" or "reserved") { SkipStatement(); continue; }
            var label = Next().Text;
            Expect("=");
            values.TryAdd(Number(Next().Text), label);
            if (Peek() == "[") SkipOptions();
            Expect(";");
        }
        _at++;
        return new ProtoEnum(name, values);
    }

    private void Link(ProtoMessage message)
    {
        foreach (var f in message.Fields)
        {
            if (Scalars.Contains(f.Type)) continue;
            f.Message = Lookup(message, f.Type, m => m.Messages, Messages, m => m.Name);
            f.Enum = f.Message == null ? Lookup(message, f.Type, m => m.Enums, Enums, e => e.Name) : null;
            if (f.Message == null && f.Enum == null) throw new FormatException($"unknown type '{f.Type}'");
        }
        foreach (var nested in message.Messages) Link(nested);
    }

    /// <summary>Innermost scope first, then outwards.</summary>
    private static T? Lookup<T>(ProtoMessage scope, string type, Func<ProtoMessage, List<T>> inner, List<T> top, Func<T, string> name) where T : class
    {
        var parts = type.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 1 && Lookup(scope, string.Join('.', parts[..^1]), m => m.Messages, Root(scope), m => m.Name) is { } owner)
            return inner(owner).Find(x => name(x) == parts[^1]);
        for (var m = scope; m != null; m = m.Parent)
            if (inner(m).Find(x => name(x) == parts[^1]) is { } hit) return hit;
        return top.Find(x => name(x) == parts[^1]);

        static List<ProtoMessage> Root(ProtoMessage m)
        {
            while (m.Parent != null) m = m.Parent;
            return [m];
        }
    }

    internal static readonly HashSet<string> Scalars =
    [
        "double", "float", "int32", "int64", "uint32", "uint64", "sint32", "sint64",
        "fixed32", "fixed64", "sfixed32", "sfixed64", "bool", "string", "bytes",
    ];

    private string Peek() => _at < _tokens.Count ? _tokens[_at].Text : throw new FormatException("schema ends too early");

    private Token Next()
    {
        Peek();
        return _tokens[_at++];
    }

    private void Expect(string text)
    {
        var t = Next().Text;
        if (t != text) throw new FormatException($"expected '{text}', found '{t}'");
    }

    private void SkipStatement()
    {
        for (var depth = 0; ;)
        {
            var t = Next().Text;
            if (t == "{") depth++;
            else if (t == "}" && --depth <= 0) return;
            else if (t == ";" && depth == 0) return;
        }
    }

    private void SkipOptions()
    {
        while (Next().Text != "]") { }
    }

    private static int Number(string s)
    {
        var hex = s.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        return int.TryParse(hex ? s[2..] : s, hex ? NumberStyles.HexNumber : NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)
            ? n : throw new FormatException($"'{s}' is not a number");
    }

    private static List<Token> Tokenize(string s)
    {
        var tokens = new List<Token>();
        var comment = "";
        for (var i = 0; i < s.Length;)
        {
            var c = s[i];
            if (char.IsWhiteSpace(c) || c == '﻿') { i++; continue; }
            if (c == '/' && i + 1 < s.Length && s[i + 1] is '/' or '*')
            {
                var block = s[i + 1] == '*';
                var end = s.IndexOf(block ? "*/" : "\n", i + 2, StringComparison.Ordinal);
                if (end < 0) end = s.Length;
                comment = s[(i + 2)..end].Trim('*', ' ', '\t', '\r', '\n');
                i = Math.Min(s.Length, end + (block ? 2 : 1));
                continue;
            }
            var start = i;
            if (c is '"' or '\'')
            {
                for (i++; i < s.Length && s[i] != c; i++)
                    if (s[i] == '\\') i++;
                i = Math.Min(s.Length, i + 1);
            }
            else if (IsWord(c))
                while (i < s.Length && IsWord(s[i])) i++;
            else i++;
            tokens.Add(new Token(s[start..i], comment));
            comment = "";
        }
        return tokens;
    }

    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c is '_' or '.' or '-' or '+';
}
