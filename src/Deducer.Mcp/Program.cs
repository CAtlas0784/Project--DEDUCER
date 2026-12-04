using System.Text;
using Deducer;
using Deducer.Mcp;

var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
// Only protocol lines may reach stdout.
Console.SetOut(Console.Error);

var root = GameServices.FindRoot(Path.Combine("config", "settings.json")) ?? AppContext.BaseDirectory;
GameServices? game = null;
var server = new McpServer(new Tools(() => game ??= GameServices.Open(root)).Call);
while (await input.ReadLineAsync() is { } line)
    if (server.Answer(line) is { } reply) await output.WriteLineAsync(reply);
