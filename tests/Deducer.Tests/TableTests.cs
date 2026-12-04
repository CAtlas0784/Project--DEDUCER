using System.Text.Json;
using Deducer.Core.Patches;
using Deducer.Core.Tables;

namespace Deducer.Tests;

public class TableTests
{
    private const string Schema = """
        syntax = "proto2"; // note
        message Item {
          enum Kind { NONE = 0; BIG = 2 [deprecated = true]; NEG = -1; }
          message Inner { optional sint32 depth = 1; repeated Inner kids = 2; }
          /** the id */ optional uint32 ID = 1;
          optional Kind kind = 2 [default = NONE];
          repeated int32 nums = 3 [packed=true];
          optional Inner inner = 4;
          optional bytes text = 5;
          optional float ratio = 6;
          optional uint64 big = 7;
          repeated Kind kinds = 8;
          optional int32 minus = 9;
          optional bool on = 10;
          optional fixed64 f64 = 11;
        }
        message Item_ARRAY { repeated Item items = 1; }
        """;

    [Fact]
    public void Decodes_every_kind_of_field()
    {
        var kid = new Wire().Int(1, 3).Done; // zigzag -2
        var row = new Wire().Int(1, 7).Int(2, 2).Bytes(3, [1, 0x96, 1]).Int(3, 9)
            .Bytes(4, new Wire().Int(1, 4).Bytes(2, kid).Done).Text(5, "ไทย")
            .Tag(6, 5).Raw(BitConverter.GetBytes(1.5f)).Tag(7, 0).Raw(Wire.Varint(ulong.MaxValue))
            .Bytes(8, [0, 2, 5]).Int(9, -4).Int(10, 1).Tag(11, 1).Raw(BitConverter.GetBytes(12ul)).Done;
        var t = TableDecoder.Decode(Wire.Data(Schema, ["nums"], row));
        Assert.Equal("Item", t.Name);
        Assert.Equal("the id", t.Columns[0].Comment);
        Assert.Equal(["nums"], t.ListColumns);
        Assert.Equal(0, t.UnknownFields);
        Assert.Equal("""{"ID":7,"kind":"BIG","nums":[1,150,9],"inner":{"depth":2,"kids":[{"depth":-2}]},"text":"ไทย","ratio":1.5""" +
            ""","big":"18446744073709551615","kinds":["NONE","BIG",5],"minus":-4,"on":true,"f64":12}""",
            JsonSerializer.Serialize(t.Rows.Single(), new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    }

    [Fact]
    public void Binary_bytes_and_odd_floats_survive_json()
    {
        var row = new Wire().Bytes(5, [0xFF, 0xFE, 0]).Tag(6, 5).Raw(BitConverter.GetBytes(float.NaN)).Done;
        Assert.Equal("""{"text":{"$base64":"//4A"},"ratio":"NaN"}""", JsonSerializer.Serialize(TableDecoder.Decode(Wire.Data(Schema, row)).Rows[0]));
    }

    [Fact]
    public void Unknown_fields_are_kept_and_counted()
    {
        var t = TableDecoder.Decode(Wire.Data(Schema, new Wire().Int(1, 1).Int(99, 5).Done));
        Assert.Equal(1, t.UnknownFields);
        Assert.Equal("05", t.Rows[0]["?99"]);
    }

    [Fact]
    public void Broken_input_is_an_error()
    {
        var good = Wire.Data(Schema, new Wire().Text(5, "hello").Done);
        Assert.Throws<FormatException>(() => TableDecoder.Decode(good.AsSpan(0, good.Length - 2)));
        Assert.Throws<FormatException>(() => TableDecoder.Decode(new Wire().Bytes(2, []).Done));
        Assert.Throws<FormatException>(() => TableDecoder.Decode(Wire.Data(Schema, new Wire().Text(1, "x").Done)));
        Assert.Throws<FormatException>(() => TableDecoder.Decode(Wire.Data("message A { optional Nope x = 1; }")));
        Assert.Throws<FormatException>(() => TableDecoder.Decode([0x22, 0]));
    }

    private static Table T(params (int Id, int Group, string Text)[] rows) => TableDecoder.Decode(Wire.Data(
        "message R { optional uint32 Group = 1; optional uint32 Id = 2; optional bytes Text = 3; } message R_ARRAY { repeated R items = 1; }",
        rows.Select(r => new Wire().Int(1, r.Group).Int(2, r.Id).Text(3, r.Text).Done).ToArray()));

    [Fact]
    public void Row_diff_uses_the_first_unique_column()
    {
        var d = RowDiff.Compare(T((1, 0, "a"), (2, 0, "b"), (3, 0, "c")), T((2, 0, "B"), (1, 0, "a"), (4, 0, "d")));
        Assert.Equal("Id", d.Key);
        Assert.Equal(4L, d.Added.Single()["Id"]);
        Assert.Equal(3L, d.Removed.Single()["Id"]);
        var change = d.Changed.Single();
        Assert.Equal(2L, change.Key);
        Assert.Equal(new FieldChange("Text", "b", "B"), change.Fields.Single());
    }

    [Fact]
    public void Row_diff_without_a_unique_column_uses_positions()
    {
        var d = RowDiff.Compare(T((1, 0, "a"), (1, 0, "a")), T((1, 0, "a"), (1, 0, "z")));
        Assert.Null(d.Key);
        Assert.Equal(1, d.Changed.Single().Key);
        Assert.Equal(2, RowDiff.Compare(null, T((1, 0, "a"), (2, 0, "b"))).Added.Count);
    }
}
