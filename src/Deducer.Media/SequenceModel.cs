using Newtonsoft.Json.Linq;

namespace Deducer.Media;

public sealed record SequenceKey(double T, double V, string Interp);

/// <param name="Parent">Binding of the actor that owns this component.</param>
/// <param name="ModelSource">Where the model came from: <c>level</c>, <c>blueprint</c>, or <c>name</c> (a guess from the file name).</param>
/// <param name="Missing">Path of a model, level or actor that could not be read.</param>
/// <param name="Assemble">False when the parts of this character are separate bindings, so no other parts must be added.</param>
/// <param name="Level">For an actor placed in a level: the level's package (e.g. <c>/Game/…/Dun_Airship_Assets01</c>). The game only
/// binds it while that level is loaded.</param>
/// <param name="Actor">That actor's object name in the level (e.g. <c>StaticMeshActor_1260</c>).</param>
public sealed record SequenceBinding(string Id, string Name, string Kind, string? Parent, string? Model, string? ModelSource, string? Missing, bool Assemble,
    string? Level = null, string? Actor = null,
    /// <summary>The mesh component's OverrideMaterials per slot (file paths; null keeps the mesh's own).</summary>
    IReadOnlyList<string?>? Materials = null,
    /// <summary>Material indices the blueprint hides, per value of the actor's <c>Status</c>.</summary>
    IReadOnlyDictionary<int, int[]>? Hidden = null,
    /// <summary>The actor's <c>Status</c> where no track of the sequence sets it.</summary>
    int State = 0);

public sealed record PackageDiagnostic(string Reason, string? Status = null, string? Container = null, string? Detail = null);

/// <param name="Reason"><c>locked</c>, <c>knownPathOnly</c> or <c>notFound</c>.</param>
public sealed record SequenceMissing(string Path, string Reason, string? Status = null, string? Container = null, string? Detail = null);

public sealed class SequenceSection
{
    public double Start { get; set; }
    public double End { get; set; }
    public string? Anim { get; set; }
    public string? Vfx { get; set; }
    public string? Model { get; set; }
    public string? Binding { get; set; }
    public string? Socket { get; set; }
    public string? Sequence { get; set; }
    /// <summary>Seconds into the clip, or for a shot seconds from the start of the inner sequence.</summary>
    public double? StartOffset { get; set; }
    public double? PlayRate { get; set; }
    public Dictionary<string, List<SequenceKey>>? Channels { get; set; }
    /// <summary>Level visibility: the sublevels the section shows or hides (<c>Shown</c>) while it runs.</summary>
    public string[]? Levels { get; set; }
    public bool? Shown { get; set; }
    /// <summary>Event keys: what each calls on its bound actor (<c>Bound</c> is the Director's property name for it).</summary>
    public List<SequenceEventCall>? Calls { get; set; }
    /// <summary>Material tracks: the material slot (index into the mesh's slots) the section acts on.</summary>
    public int? Slot { get; set; }
    /// <summary>Material swap and mesh swap tracks: file paths of the assets the keys pick; the <c>index</c> channel holds an index into
    /// this list, or -1 for "none" (the component's own material or mesh).</summary>
    public string[]? Paths { get; set; }
}

public sealed record SequenceEventCall(double T, string? Bound, string Function, IReadOnlyList<string> Args);

public sealed record SequenceTrack(string Id, string? Binding, string Type, string RawType, string Name, List<SequenceSection> Sections);

public sealed record SequenceInfo(string Path, string Name, double Fps, double Start, double End, List<SequenceBinding> Bindings,
    List<SequenceTrack> Tracks, List<SequenceMissing> Missing);

public interface ISequenceExports
{
    int Count { get; }
    JToken? this[int index] { get; }
    int FindActor(string name);
    int FindType(string type);
    IReadOnlyList<int> Children(int outerIndex);
}

/// <summary>What the reader needs from the game files. Packages are given as the JSON CUE4Parse writes for their exports.</summary>
public interface ISequenceSource
{
    /// <summary>Exports of a package, or null when it cannot be read.</summary>
    JArray? Exports(string packagePath);
    ISequenceExports? OpenExports(string packagePath) => Exports(packagePath) is { } a ? SequenceReader.WrapExports(a) : null;
    PackageState State(string objectPath);
    /// <summary>File path as the rest of the API uses it, or null when the file cannot be opened.</summary>
    string? FilePath(string objectPath);
    /// <summary>A model whose file name matches, or null.</summary>
    string? ModelByName(string name);
    PackageDiagnostic? Diagnose(string objectPath) => null;
    /// <summary>The sections a blueprint hides on one of its mesh components per state, or null.</summary>
    MeshStates? States(string blueprint, string component, string mesh) => null;
    /// <summary>What an event key's Director blueprint entry point calls on its bound actor; null when unknown.</summary>
    IReadOnlyList<DirectorCall>? DirectorCalls(string package, string entry) => null;
}

/// <summary>A place in a scene: the scene's file and seconds on its clock.</summary>
public sealed record SceneLink(string Scene, double At);

/// <param name="Parts">Inner sequences by file.</param>
/// <param name="Anims">Clips by file.</param>
public sealed record SceneMap(Dictionary<string, SceneLink> Parts, Dictionary<string, SceneLink> Anims);
