using System.Globalization;
using System.Text;

namespace Deducer.Core.Tables;

using Row = Dictionary<string, object?>;

/// <param name="Type">proto type, or the message/enum name.</param>
public sealed record TableColumn(string Name, string Type, bool Repeated, string Comment);

/// <param name="ListColumns">Columns the file itself marks as holding a list wrapped in a message.</param>
/// <param name="UnknownFields">Values the schema does not describe. Those inside a row are kept as hex under <c>?number</c>.</param>
public sealed record Table(string Name, string Schema, IReadOnlyList<TableColumn> Columns,
    IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows,
    IReadOnlyList<string> ListColumns, int UnknownFields);

/// <summary>Decodes <c>.data</c>: protobuf {1: proto2 schema text, 2: payload described by that schema, 3: repeated list column name}.</summary>
public static class TableDecoder
{
    private const long SafeInteger = 1L << 53;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static Table Decode(ReadOnlySpan<byte> data)
    {
        var payload = Split(data, out var schemaText, out var lists);
        var rowsField = ProtoSchema.Parse(schemaText).FindRows();
        var type = rowsField.Message!;
        var columns = type.Fields.Select(f => new TableColumn(f.Name, f.Type, f.Repeated, f.Comment)).ToArray();
        var rows = new List<Row>();
        var unknown = 0;
        var r = new WireReader(payload);
        while (!r.AtEnd)
        {
            var (field, wire) = r.Tag();
            if (field == rowsField.Number && wire == 2) rows.Add(ReadMessage(r.Bytes(), type, ref unknown, 0));
            else
            {
                r.SkipRaw(wire);
                unknown++;
            }
        }
        return new Table(type.Name, schemaText, columns, rows, lists, unknown);
    }

    /// <summary>Schema text only, without decoding rows.</summary>
    public static string ReadSchema(ReadOnlySpan<byte> data)
    {
        Split(data, out var schema, out _);
        return schema;
    }

    private static ReadOnlySpan<byte> Split(ReadOnlySpan<byte> data, out string schema, out List<string> lists)
    {
        string? text = null;
        lists = [];
        ReadOnlySpan<byte> payload = default;
        var r = new WireReader(data);
        while (!r.AtEnd)
        {
            var (field, wire) = r.Tag();
            if (wire != 2 || field > 3) throw new FormatException($"unexpected outer field {field} (wire type {wire})");
            if (field == 1) text = StrictUtf8.GetString(r.Bytes());
            else if (field == 2) payload = r.Bytes();
            else lists.Add(StrictUtf8.GetString(r.Bytes()));
        }
        schema = text ?? throw new FormatException("no embedded schema");
        return payload;
    }

    private static Row ReadMessage(ReadOnlySpan<byte> data, ProtoMessage type, ref int unknown, int depth)
    {
        if (depth > 64) throw new FormatException("messages are nested too deeply");
        var row = new Row();
        var r = new WireReader(data);
        while (!r.AtEnd)
        {
            var (number, wire) = r.Tag();
            var field = type.Field(number);
            if (field == null)
            {
                row["?" + number.ToString(CultureInfo.InvariantCulture)] = Convert.ToHexString(r.SkipRaw(wire));
                unknown++;
            }
            else if (field.Repeated)
            {
                if (!row.TryGetValue(field.Name, out var existing)) row[field.Name] = existing = new List<object?>();
                var list = (List<object?>)existing!;
                if (wire == 2 && WireType(field) != 2)
                {
                    var packed = new WireReader(r.Bytes());
                    while (!packed.AtEnd) list.Add(ReadValue(ref packed, field, WireType(field), ref unknown, depth));
                }
                else list.Add(ReadValue(ref r, field, wire, ref unknown, depth));
            }
            else row[field.Name] = ReadValue(ref r, field, wire, ref unknown, depth);
        }
        return row;
    }

    private static int WireType(ProtoField f) => f.Message != null ? 2 : f.Type switch
    {
        "double" or "fixed64" or "sfixed64" => 1,
        "string" or "bytes" => 2,
        "float" or "fixed32" or "sfixed32" => 5,
        _ => 0,
    };

    private static object ReadValue(ref WireReader r, ProtoField f, int wire, ref int unknown, int depth)
    {
        if (wire != WireType(f)) throw new FormatException($"{f.Type} field {f.Number} has wire type {wire}");
        if (f.Message != null) return ReadMessage(r.Bytes(), f.Message, ref unknown, depth + 1);
        return f.Type switch
        {
            "bool" => r.Varint() != 0,
            "int32" => (long)(int)r.Varint(),
            "uint32" => (long)(uint)r.Varint(),
            "int64" => Integer((long)r.Varint()),
            "uint64" => Integer(r.Varint()),
            "sint32" => (long)(int)ZigZag((uint)r.Varint()),
            "sint64" => Integer(ZigZag(r.Varint())),
            "fixed32" => (long)r.Fixed32(),
            "sfixed32" => (long)(int)r.Fixed32(),
            "fixed64" => Integer(r.Fixed64()),
            "sfixed64" => Integer((long)r.Fixed64()),
            "float" => Float(BitConverter.UInt32BitsToSingle(r.Fixed32())),
            "double" => Double(BitConverter.UInt64BitsToDouble(r.Fixed64())),
            "string" or "bytes" => TextOrBytes(r.Bytes()),
            _ => EnumLabel(f.Enum!, (int)r.Varint()),
        };
    }

    private static object EnumLabel(ProtoEnum e, int n) => e.Values.TryGetValue(n, out var label) ? label : (long)n;
    private static long ZigZag(ulong v) => (long)(v >> 1) ^ -(long)(v & 1);

    // JSON has no NaN or infinity, and JavaScript numbers lose precision above 2^53.
    private static object Float(float v) => float.IsFinite(v) ? v : v.ToString(CultureInfo.InvariantCulture);
    private static object Double(double v) => double.IsFinite(v) ? v : v.ToString(CultureInfo.InvariantCulture);
    private static object Integer(long v) => v is > SafeInteger or < -SafeInteger ? v.ToString(CultureInfo.InvariantCulture) : v;
    private static object Integer(ulong v) => v > (ulong)SafeInteger ? v.ToString(CultureInfo.InvariantCulture) : (long)v;

    /// <summary>Text when the bytes are printable UTF-8, otherwise <c>{"$base64": "..."}</c>.</summary>
    private static object TextOrBytes(ReadOnlySpan<byte> bytes)
    {
        if (System.Text.Unicode.Utf8.IsValid(bytes))
        {
            var text = Encoding.UTF8.GetString(bytes);
            if (!text.Any(c => char.IsControl(c) && c is not ('\t' or '\r' or '\n'))) return text;
        }
        return new Row { ["$base64"] = Convert.ToBase64String(bytes) };
    }
}
