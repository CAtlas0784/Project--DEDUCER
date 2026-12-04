using System.Text;
using Deducer.Core.Archives;

namespace Deducer.Core.Protocol;

public sealed record ProtoFileItem(string Path, string Name, long Size, IReadOnlyList<string> Messages);

public sealed class ProtocolService
{
    private readonly GameLibrary _library;
    private readonly Lazy<IReadOnlyList<ProtoFileItem>> _files;
    private readonly Lazy<IReadOnlyList<Command>> _commands;

    public ProtocolService(GameLibrary library)
    {
        _library = library;
        _files = new(() => library.Sorted.Where(f => f.Ext == "proto")
            .Select(f => new ProtoFileItem(f.Path, f.Name, f.Latest.Info.Size, ProtocolIndex.Messages(Text(f.Path)))).ToArray());
        _commands = new(() => Files.FirstOrDefault(f => f.Name.Equals("cmd_id", StringComparison.OrdinalIgnoreCase)) is { } cmd
            ? ProtocolIndex.Commands(Text(cmd.Path), Files.SelectMany(f => f.Messages)) : []);
    }

    public IReadOnlyList<ProtoFileItem> Files => _files.Value;
    public IReadOnlyList<Command> AllCommands => _commands.Value;

    public IReadOnlyList<Command> Commands(string? q = null) => string.IsNullOrEmpty(q) ? AllCommands : AllCommands.Where(c =>
        c.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || c.Id.ToString() == q ||
        c.Comment.Contains(q, StringComparison.OrdinalIgnoreCase) ||
        c.Message?.Contains(q, StringComparison.OrdinalIgnoreCase) == true).ToArray();

    public string Text(string path) => Path.GetExtension(path).Equals(".proto", StringComparison.OrdinalIgnoreCase)
        ? Encoding.UTF8.GetString(_library.Read(path)).TrimStart('﻿')
        : throw new ArgumentException($"not a .proto file: {path}");
}
