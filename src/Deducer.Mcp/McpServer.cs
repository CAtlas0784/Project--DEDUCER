using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Deducer.Mcp;

/// <summary>Model Context Protocol over newline-delimited JSON-RPC 2.0.</summary>
internal sealed class McpServer(Func<string, JsonElement, string> call)
{
    private static readonly string[] Versions = ["2025-06-18", "2025-03-26", "2024-11-05"];
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The reply line, or null for a notification.</summary>
    public string? Answer(string line)
    {
        JsonNode? id = null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var message = doc.RootElement;
            if (message.ValueKind != JsonValueKind.Object) return Error(null, -32600, "invalid request");
            var isRequest = message.TryGetProperty("id", out var idElement);
            if (isRequest) id = JsonNode.Parse(idElement.GetRawText());
            if (Text(message, "method") is not { } method) return Error(id, -32600, "invalid request");
            if (!isRequest) return null;
            message.TryGetProperty("params", out var args);
            return method switch
            {
                "initialize" => Result(id, new JsonObject
                {
                    ["protocolVersion"] = Text(args, "protocolVersion") is { } v && Versions.Contains(v) ? v : Versions[0],
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["serverInfo"] = new JsonObject { ["name"] = "deducer", ["version"] = "0.1.0" },
                }),
                "ping" => Result(id, new JsonObject()),
                "tools/list" => Result(id, JsonNode.Parse(ToolList.Json)!),
                "tools/call" => Result(id, CallTool(args)),
                _ => Error(id, -32601, $"unknown method: {method}"),
            };
        }
        catch (JsonException) { return Error(null, -32700, "not JSON"); }
        catch (ArgumentException e) { return Error(id, -32602, e.Message); }
    }

    private JsonObject CallTool(JsonElement args)
    {
        var name = Text(args, "name") ?? throw new ArgumentException("missing tool name");
        if (!ToolList.Names.Contains(name)) throw new ArgumentException($"unknown tool: {name}");
        args.TryGetProperty("arguments", out var arguments);
        string text;
        var failed = false;
        try { text = call(name, arguments); }
        catch (Exception e) { (text, failed) = ($"error: {e.Message}", true); }
        var result = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }) };
        if (failed) result["isError"] = true;
        return result;
    }

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string Result(JsonNode? id, JsonNode result) =>
        new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result }.ToJsonString(Json);

    private static string Error(JsonNode? id, int code, string message) =>
        new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } }.ToJsonString(Json);
}
