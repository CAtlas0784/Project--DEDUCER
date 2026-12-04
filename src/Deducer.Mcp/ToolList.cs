using System.Text.Json.Nodes;

namespace Deducer.Mcp;

internal static class ToolList
{
    private const string Page = """
        "offset":{"type":"integer"},"limit":{"type":"integer"},"maxChars":{"type":"integer"}
        """;

    public static readonly string Json = """
        {"tools":[
        {"name":"status","description":"Game version, file counts, what is locked.","inputSchema":{"type":"object","properties":{}}},
        {"name":"find","description":"Search by name. Returns path and size.","inputSchema":{"type":"object","properties":{"q":{"type":"string"},"kind":{"enum":["file","table","model","anim","sequence","video","locked"]},PAGE}}},
        {"name":"table","description":"Data table. Only path: columns. filter: field=v, field~text, field>n, field<n, joined by &. groupBy counts rows per value.","inputSchema":{"type":"object","properties":{"path":{"type":"string"},"patch":{"type":"integer"},"fields":{"type":"array","items":{"type":"string"}},"filter":{"type":"string"},"groupBy":{"type":"string"},PAGE},"required":["path"]}},
        {"name":"text","description":"Localised strings by text or ids.","inputSchema":{"type":"object","properties":{"lang":{"type":"string"},"q":{"type":"string"},"ids":{"type":"array","items":{"type":["integer","string"]}},PAGE}}},
        {"name":"patch","description":"No path: changed files. With path: row or line diff.","inputSchema":{"type":"object","properties":{"path":{"type":"string"},"patch":{"type":"integer"},"q":{"type":"string"},PAGE}}},
        {"name":"proto","description":"q: network commands. message: that definition.","inputSchema":{"type":"object","properties":{"q":{"type":"string"},"message":{"type":"string"},PAGE}}},
        {"name":"info","description":"Facts about one model, anim, sequence, texture or video.","inputSchema":{"type":"object","properties":{"path":{"type":"string"}},"required":["path"]}},
        {"name":"export","description":"Write files to the output folder, return paths.","inputSchema":{"type":"object","properties":{"paths":{"type":"array","items":{"type":"string"}},"kind":{"enum":["raw","json","webm","protocol","glb","png"]},"anim":{"type":"string"}},"required":["kind"]}}
        ]}
        """.Replace("PAGE", Page);

    public static readonly HashSet<string> Names =
        JsonNode.Parse(Json)!["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>()).ToHashSet();
}
