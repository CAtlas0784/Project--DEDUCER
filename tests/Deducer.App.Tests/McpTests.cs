using System.Text;
using System.Text.Json;
using Deducer.Mcp;

namespace Deducer.App.Tests;

public class McpTests
{
    private static readonly McpServer Server = new((name, args) => name == "status" ? "สวัสดี" : throw new ArgumentException("bad argument"));
    private static JsonElement Ask(string line) => JsonDocument.Parse(Server.Answer(line)!).RootElement;

    [Fact] public void Handshake()
    {
        var r = Ask("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05"}}""").GetProperty("result");
        Assert.Equal("2024-11-05", r.GetProperty("protocolVersion").GetString());
        Assert.Null(Server.Answer("""{"jsonrpc":"2.0","method":"notifications/initialized"}"""));
        Assert.Equal("a", Ask("""{"jsonrpc":"2.0","id":"a","method":"ping"}""").GetProperty("id").GetString());
    }

    [Fact] public void ToolListIsSmall()
    {
        var reply = Server.Answer("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""")!;
        Assert.True(Encoding.UTF8.GetByteCount(reply) < 6144);
        Assert.Equal(["export", "find", "info", "patch", "proto", "status", "table", "text"], ToolList.Names.Order());
    }

    [Fact] public void ReplyIsOneLineAndKeepsThai()
    {
        var line = Server.Answer("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"status"}}""")!;
        Assert.DoesNotContain('\n', line);
        Assert.Contains("สวัสดี", line);
    }

    [Theory]
    [InlineData("nonsense", -32700)]
    [InlineData("[]", -32600)]
    [InlineData("""{"id":1}""", -32600)]
    [InlineData("""{"id":1,"method":"x"}""", -32601)]
    [InlineData("""{"id":1,"method":"tools/call","params":{"name":"nope"}}""", -32602)]
    public void BadRequests(string line, int code) => Assert.Equal(code, Ask(line).GetProperty("error").GetProperty("code").GetInt32());

    [Fact] public void ToolErrorIsAResult() =>
        Assert.True(Ask("""{"id":1,"method":"tools/call","params":{"name":"find"}}""").GetProperty("result").GetProperty("isError").GetBoolean());

    [Fact] public void PageStopsBeforeMaxCharsAndSaysWhereToContinue()
    {
        var page = Format.Page("head", Enumerable.Range(0, 100).Select(i => $"row {i}").ToArray(), 10, 500, 200);
        Assert.True(page.Length <= 200);
        var shown = page.Split('\n').Count(l => l.StartsWith("row"));
        Assert.EndsWith($"more: offset={10 + shown} total=500", page);
    }

    [Fact] public void OneHugeRowStillMovesForward() => Assert.EndsWith("more: offset=1 total=2", Format.Page("h", [new string('x', 900), "y"], 0, 2, 300));

    private static IReadOnlyDictionary<string, object?> Row(long id, string? name) => new Dictionary<string, object?> { ["ID"] = id, ["Name"] = name, ["Empty"] = null };

    [Theory]
    [InlineData("id=2", 1)]
    [InlineData("ID>1", 2)]
    [InlineData("ID>1 & ID<3", 1)]
    [InlineData("name~ต้น", 1)]
    public void Filters(string filter, int count) =>
        Assert.Equal(count, new[] { Row(1, "a"), Row(2, "ต้นไม้"), Row(3, "c") }.Count(Format.Filter(filter, ["ID", "Name"])));

    [Theory]
    [InlineData("??")]
    [InlineData("Nope=1")]
    [InlineData("ID>x")]
    public void BadFilters(string filter) => Assert.Throws<ArgumentException>(() => Format.Filter(filter, ["ID"]));

    [Fact] public void EmptyColumnsAreDropped()
    {
        var (head, rows) = Format.Table([Row(1, "a\tb\nc")], ["ID", "Name", "Empty"]);
        Assert.Equal("ID\tName", head);
        Assert.Equal("1\ta\\tb\\nc", rows[0]);
    }

    [Fact] public void MessageBracesAreBalanced() =>
        Assert.Equal("message A { message B { } }", Format.Message("message AB { }\nmessage A { message B { } }\nmessage C { }", "a"));
}
