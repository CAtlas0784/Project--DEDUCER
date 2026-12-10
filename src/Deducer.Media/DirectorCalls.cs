using CUE4Parse.UE4.Kismet;
using CUE4Parse.UE4.Objects.UObject;

namespace Deducer.Media;

/// <summary>One call an event key makes on its bound actor, e.g. <c>StatSwich(1)</c>; <c>Args</c> are its constant arguments.</summary>
public sealed record DirectorCall(string Function, IReadOnlyList<string> Args);

/// <summary>
/// What a sequence event key does. A <c>MovieSceneEventTrack</c> key points at a function of the sequence's Director
/// blueprint (<c>SequenceEvent__ENTRYPOINT…</c>). That entry point calls a custom event (<c>X_Event</c>), which jumps into
/// the ubergraph at an offset; the statements from there to the block's end call functions on the bound actor.
/// The bytecode is read with <c>ReadScriptData</c>, as <see cref="BlueprintStates"/> does.
/// </summary>
internal sealed class DirectorCalls(Packages packages)
{
    private readonly Dictionary<string, UStruct[]> _functions = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    /// <param name="package">The sequence package (file path) holding the Director blueprint.</param>
    /// <param name="entry">The entry point function's name.</param>
    public IReadOnlyList<DirectorCall> Of(string package, string entry)
    {
        var functions = Functions(package);
        var start = functions.FirstOrDefault(f => f.Name.Equals(entry, StringComparison.OrdinalIgnoreCase));
        if (start?.ScriptBytecode is not { } code) return [];
        // Entry point -> custom event function -> ExecuteUbergraph(offset).
        var custom = code.Select(Called).OfType<string>().Select(n => functions.FirstOrDefault(f => f.Name == n)).FirstOrDefault(f => f != null);
        if (custom?.ScriptBytecode is not { } customCode) return [];
        var jump = customCode.OfType<EX_LocalFinalFunction>().FirstOrDefault(c => c.StackNode.Name.StartsWith("ExecuteUbergraph", StringComparison.Ordinal));
        if (jump?.Parameters.FirstOrDefault() is not EX_IntConst { Value: var offset }) return [];
        var graph = functions.FirstOrDefault(f => f.Name.StartsWith("ExecuteUbergraph", StringComparison.Ordinal));
        if (graph?.ScriptBytecode is not { } graphCode) return [];
        // Statements of the block that starts at the offset, up to its return or the next pop of the flow stack.
        var calls = new List<DirectorCall>();
        foreach (var statement in graphCode)
        {
            if (statement.StatementIndex < offset) continue;
            if (statement is EX_Return or EX_EndOfScript or EX_PopExecutionFlow or EX_PopExecutionFlowIfNot) break;
            if (statement is EX_Context { ContextExpression: { } call } && Called(call) is { } name)
                calls.Add(new DirectorCall(name, Arguments(call)));
        }
        return calls;
    }

    private UStruct[] Functions(string package)
    {
        lock (_gate)
        {
            if (_functions.TryGetValue(package, out var cached)) return cached;
            var provider = packages.Provider;
            var before = provider.ReadScriptData;
            provider.ReadScriptData = true;
            try { cached = packages.Load(package).GetExports().OfType<UStruct>().Where(s => s.ScriptBytecode != null).ToArray(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { cached = []; }
            finally { provider.ReadScriptData = before; }
            return _functions[package] = cached;
        }
    }

    private static string? Called(KismetExpression e) => e switch
    {
        EX_VirtualFunction v => v.VirtualFunctionName.Text,
        EX_FinalFunction f => f.StackNode.Name,
        _ => null,
    };

    private static string[] Arguments(KismetExpression e) => (e as EX_FinalFunction)?.Parameters.Select(Constant).ToArray()
        ?? (e as EX_VirtualFunction)?.Parameters.Select(Constant).ToArray() ?? [];

    private static string Constant(KismetExpression e) => e switch
    {
        EX_IntConst i => i.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
        EX_FloatConst f => f.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
        EX_ByteConst b => b.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
        EX_NameConst n => n.Value.Text,
        EX_StringConst s => s.Value,
        EX_True => "true",
        EX_False => "false",
        _ => "?",
    };
}
