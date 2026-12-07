using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.UObject;

namespace Deducer.Media;

/// <summary>A value the script reads from its parameter store, by name, at a byte offset inside the store.</summary>
public sealed record NiagaraVmParam(string Name, int Offset, string Type, string Lanes);

/// <summary>A data set attribute. <paramref name="Lanes"/> has one letter per 32-bit component: <c>f</c> float, <c>i</c> int.</summary>
public sealed record NiagaraVmAttribute(string Name, string Type, string Lanes);

/// <summary>
/// A data interface function the script calls. Inputs and outputs are counted in 32-bit components. Curves come as
/// their cooked LUT in Unreal's own space (Z up, centimetres), unlike the render-side curves.
/// </summary>
public sealed record NiagaraVmExternal(string Function, string Owner, string DataInterface, int Inputs, int Outputs,
    float[]? Lut = null, int LutChannels = 0, float LutMinTime = 0, float LutMaxTime = 1, int[]? SubImageSize = null, bool SubImageBlend = false,
    float[]? Values = null);

/// <param name="Code">Flattened ops: <c>op, consts, argCount, args…</c>, repeated.</param>
/// <param name="EngineBytes">Bytes of engine buffers before the parameter store in the constant table: 32 for system scripts
/// (global), 640 for particle scripts (global, system, owner, emitter), 1280 for interpolated spawn (current and previous).</param>
/// <param name="ParamData">The parameter store as cooked (for interpolated spawn: current then previous copy).</param>
/// <param name="Literals">The script's literal constants; they follow the parameter store in the constant table.</param>
public sealed record NiagaraVmScriptData(string Usage, int[] Code, int Temps, int EngineBytes, int ParamSize, byte[] ParamData, byte[] Literals,
    NiagaraVmParam[] Params, NiagaraVmAttribute[] Attributes, NiagaraVmExternal[] Externals)
{
    /// <summary>System scripts only: the layout of data set 1.</summary>
    public NiagaraVmInstanceParam[] InstanceParams { get; init; } = [];
}

/// <summary>One variable of a system script's second input set, which the engine refills every tick.</summary>
public sealed record NiagaraVmInstanceParam(string Name, int FloatStart, int Floats, int IntStart, int Ints);
public sealed record NiagaraVmEmitterData(string Name, string SimTarget, bool LocalSpace, bool Deterministic, int RandomSeed,
    NiagaraVmScriptData? Spawn, NiagaraVmScriptData? Update, string[] Renderers);

/// <param name="UserParams">The system's exposed <c>User.*</c> parameters: their defaults are in <paramref name="UserData"/> at each offset.</param>
public sealed record NiagaraVmProgramData(string Path, NiagaraVmScriptData? SystemSpawn, NiagaraVmScriptData? SystemUpdate,
    NiagaraVmEmitterData[] Emitters, NiagaraVmParam[] UserParams, byte[] UserData, string[] Warnings);

public sealed partial class NiagaraVfxReader
{
    /// <summary>The system's compiled VectorVM scripts with everything needed to run them, or null when the path is not a system.</summary>
    public NiagaraVmProgramData? ReadVmProgram(string path)
    {
        var filePath = packages.FilePath(path);
        if (filePath == null) return null;
        var exports = packages.Load(filePath).GetExports().ToArray();
        var primary = exports.FirstOrDefault(e => e.ExportType == "NiagaraSystem");
        if (primary == null) return null;
        var warnings = new List<string>();
        var missing = new List<string>();

        NiagaraVmScriptData? Script(UObject? script)
        {
            if (script == null) return null;
            try { return ReadVmScript(script, warnings); }
            catch (Exception e) when (e is InvalidDataException or InvalidCastException or IndexOutOfRangeException)
            {
                warnings.Add($"{script.Name}: {e.Message}");
                return null;
            }
        }

        var emitters = new List<NiagaraVmEmitterData>();
        foreach (var em in ResolveEmitters(primary, exports, missing, warnings))
        {
            if (em.StandardEmitter is not { } emitter) continue;
            object src = (object?)SelectVersionData(emitter, em.TargetVersion) ?? emitter;
            var simTarget = CleanEnum(PropVal(src, "SimTarget")?.ToString()) ?? "CPUSim";
            var renderers = CollectRendererProperties(emitter, PropVal(src, "RendererProperties") as UScriptArray, em.ScopeExports)
                .Select(r => r.Name).ToArray();
            emitters.Add(new NiagaraVmEmitterData(em.HandleName, simTarget, BoolProp(src, "bLocalSpace", false), BoolProp(src, "bDeterminism", false),
                PropVal(src, "RandomSeed") is int seed ? seed : 0,
                Script(ResolveScriptProp(src, "SpawnScriptProps")), Script(ResolveScriptProp(src, "UpdateScriptProps")), renderers));
        }
        warnings.AddRange(missing.Select(m => "missing " + m));
        var exposed = UnwrapStruct(PropVal(primary, "ExposedParameters"));
        var userParams = new List<NiagaraVmParam>();
        if (PropVal(exposed, "SortedParameterOffsets") is UScriptArray uo)
            foreach (var o in uo.Properties)
                if (Variable(o?.GenericValue) is { } v)
                    userParams.Add(new NiagaraVmParam(v.Name, v.Offset, v.Type, v.Lanes));
        var compiled = UnwrapStruct(PropVal(primary, "SystemCompiledData"));
        var spawn = Script(ResolveScriptProp(primary, "SystemSpawnScript"));
        var update = Script(ResolveScriptProp(primary, "SystemUpdateScript"));
        return new NiagaraVmProgramData(filePath,
            spawn == null ? null : spawn with { InstanceParams = InstanceParams(compiled, "SpawnInstanceParamsDataSetCompiledData") },
            update == null ? null : update with { InstanceParams = InstanceParams(compiled, "UpdateInstanceParamsDataSetCompiledData") },
            [.. emitters], [.. userParams], Bytes(PropVal(exposed, "ParameterData")) ?? [], [.. warnings.Distinct()]);
    }

    private static NiagaraVmInstanceParam[] InstanceParams(FStructFallback? compiled, string name)
    {
        var set = UnwrapStruct(PropVal(compiled, name));
        if (PropVal(set, "Variables") is not UScriptArray variables || PropVal(set, "VariableLayouts") is not UScriptArray layouts) return [];
        var list = new List<NiagaraVmInstanceParam>();
        for (var i = 0; i < Math.Min(variables.Properties.Count, layouts.Properties.Count); i++)
        {
            var layout = UnwrapStruct(layouts.Properties[i]?.GenericValue);
            var info = UnwrapStruct(PropVal(layout, "LayoutInfo"));
            int Number(FStructFallback? s, string key) => PropVal(s, key) is { } v ? Convert.ToInt32(v) : 0;
            if (Variable(variables.Properties[i]?.GenericValue) is not { } variable) continue;
            list.Add(new NiagaraVmInstanceParam(variable.Name,
                Number(layout, "FloatComponentStart"), Number(info, "NumFloatComponents"),
                Number(layout, "Int32ComponentStart"), Number(info, "NumInt32Components")));
        }
        return [.. list];
    }

    private static NiagaraVmScriptData? ReadVmScript(UObject script, List<string> warnings)
    {
        var vm = UnwrapStruct(PropVal(script, "CachedScriptVM"));
        if (vm == null || Bytes(PropVal(UnwrapStruct(PropVal(vm, "ByteCode")), "Data")) is not { Length: > 0 } code) return null;
        var usage = CleanEnum(PropVal(script, "Usage")?.ToString()) ?? "";

        var store = UnwrapStruct(PropVal(script, "ScriptExecutionParamStore"));
        var paramSize = PropVal(store, "ParameterSize") is int ps ? ps : 0;
        var paramData = Bytes(PropVal(store, "ParameterData")) ?? [];
        var @params = new List<NiagaraVmParam>();
        if (PropVal(store, "SortedParameterOffsets") is UScriptArray offsets)
            foreach (var o in offsets.Properties)
                if (Variable(o?.GenericValue) is { } v)
                    @params.Add(new NiagaraVmParam(v.Name, v.Offset, v.Type, v.Lanes));

        var attributes = new List<NiagaraVmAttribute>();
        if (PropVal(vm, "Attributes") is UScriptArray attrs)
            foreach (var a in attrs.Properties)
                if (Variable(a?.GenericValue) is { } v)
                {
                    if (v.Lanes.Contains('?')) warnings.Add($"{script.Name}: attribute {v.Name} has a type with an unknown layout ({v.Type})");
                    attributes.Add(new NiagaraVmAttribute(v.Name, v.Type, v.Lanes));
                }

        var externals = ReadExternals(script, vm, warnings);
        var decoded = NiagaraVm.Decode(code, externals.Select(x => x.Inputs + x.Outputs).ToArray());
        var flat = new List<int>(code.Length);
        foreach (var i in decoded)
        {
            flat.Add(i.Op);
            flat.Add(i.Consts);
            flat.Add(i.Args.Length);
            foreach (var arg in i.Args) flat.Add(arg);
        }
        var engineBytes = usage switch
        {
            "SystemSpawnScript" or "SystemUpdateScript" => 32,
            "ParticleSpawnScriptInterpolated" => 1280,
            _ => 640,
        };
        return new NiagaraVmScriptData(usage, [.. flat], PropVal(vm, "NumTempRegisters") is int t ? t : 0, engineBytes, paramSize, paramData,
            Bytes(PropVal(vm, "ScriptLiterals")) ?? [], [.. @params], [.. attributes], externals);
    }

    private static NiagaraVmExternal[] ReadExternals(UObject script, FStructFallback vm, List<string> warnings)
    {
        // The objects behind each data interface name, from the script itself.
        var objects = new Dictionary<string, UObject>(StringComparer.Ordinal);
        if (PropVal(script, "ResolvedDataInterfaces") is UScriptArray rdi)
            foreach (var item in rdi.Properties)
            {
                var st = UnwrapStruct(item?.GenericValue);
                if (PropVal(st, "ResolvedDataInterface") is not FPackageIndex idx || idx.IsNull || !idx.TryLoad(out var obj) || obj == null) continue;
                foreach (var key in new[] { StrProp(st, "CompileName"), StrProp(st, "Name") })
                    if (key != null) objects.TryAdd(key, obj);
            }

        var list = new List<NiagaraVmExternal>();
        if (PropVal(vm, "CalledVMExternalFunctions") is not UScriptArray fns) return [];
        foreach (var f in fns.Properties)
        {
            var st = UnwrapStruct(f?.GenericValue);
            var name = StrProp(st, "Name") ?? "";
            var owner = StrProp(st, "OwnerName") ?? "";
            var inputs = PropVal(st, "InputParamLocations") is UScriptArray ins ? ins.Properties.Count : 0;
            var outputs = PropVal(st, "NumOutputs") is int n ? n : 0;
            objects.TryGetValue(owner, out var di);
            var type = di?.ExportType ?? "?";
            var ext = new NiagaraVmExternal(name, owner, type, inputs, outputs);
            if (di != null && type.EndsWith("Curve", StringComparison.Ordinal) && PropVal(di, "ShaderLUT") is UScriptArray lut)
            {
                var channels = type switch
                {
                    "NiagaraDataInterfaceColorCurve" => 4,
                    "NiagaraDataInterfaceVectorCurve" => 3,
                    "NiagaraDataInterfaceVector2DCurve" => 2,
                    _ => 1,
                };
                var minT = NumProp(di, "LUTMinTime") ?? 0f;
                var invRange = NumProp(di, "LUTInvTimeRange");
                var maxT = NumProp(di, "LUTMaxTime") ?? (invRange is > 1e-5f ? minT + 1f / invRange.Value : 1f);
                ext = ext with { Lut = lut.Properties.Select(p => ToFloat(p?.GenericValue) ?? 0f).ToArray(), LutChannels = channels, LutMinTime = minT, LutMaxTime = maxT };
            }
            else if (di != null && type is "NiagaraDataInterfaceSpriteRendererInfo" or "NiagaraDataInterfaceMeshRendererInfo")
            {
                var rendererProp = type == "NiagaraDataInterfaceSpriteRendererInfo" ? "SpriteRenderer" : "MeshRenderer";
                if (PropVal(di, rendererProp) is FPackageIndex ri && !ri.IsNull && ri.TryLoad(out var renderer) && renderer != null)
                {
                    var size = Components(PropVal(renderer, "SubImageSize")).ToArray();
                    ext = ext with
                    {
                        SubImageSize = size.Length >= 2 ? [(int)size[0], (int)size[1]] : [1, 1],
                        SubImageBlend = BoolProp(renderer, "bSubImageBlend", false),
                    };
                }
            }
            else if (di != null && type.StartsWith("NiagaraDataInterfaceArray", StringComparison.Ordinal))
            {
                var data = PropVal(di, "FloatData", "IntData", "InternalFloatData", "VectorData", "Vector2DData", "Vector4Data", "ColorData");
                if (data is UScriptArray arr)
                    ext = ext with { Values = arr.Properties.SelectMany(p => Components(p?.GenericValue)).ToArray() };
            }
            else if (di == null) warnings.Add($"{script.Name}: no data interface object for {owner}");
            list.Add(ext);
        }
        return [.. list];
    }

    private static IEnumerable<float> Components(object? v)
    {
        if (v is FScriptStruct ss) v = ss.StructType;
        if (ToFloat(v) is { } f) { yield return f; yield break; }
        if (v is FStructFallback st)
        {
            foreach (var p in st.Properties)
                foreach (var c in Components(p.Tag?.GenericValue)) yield return c;
            yield break;
        }
        if (v == null) yield break;
        // Math structs (FVector2D, FVector, FLinearColor, …) are typed: their public numeric fields, in order.
        foreach (var fi in v.GetType().GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            if (fi.FieldType == typeof(float) || fi.FieldType == typeof(double)) yield return Convert.ToSingle(fi.GetValue(v));
    }

    private static byte[]? Bytes(object? v) =>
        v is UScriptArray a ? a.Properties.Select(p => p?.GenericValue is byte b ? b : (byte)0).ToArray() : null;

    private static (string Name, int Offset, string Type, string Lanes)? Variable(object? v)
    {
        // FNiagaraVariableBase / FNiagaraVariableWithOffset come through as typed objects.
        if (v is FScriptStruct wrapped) v = wrapped.StructType;
        if (v == null) return null;
        var t = v.GetType();
        var name = t.GetProperty("Name")?.GetValue(v)?.ToString() ?? t.GetField("Name")?.GetValue(v)?.ToString();
        if (name == null) return null;
        var offset = (t.GetProperty("Offset")?.GetValue(v) ?? t.GetField("Offset")?.GetValue(v)) is int o ? o : 0;
        var typeDef = t.GetProperty("TypeDef")?.GetValue(v) ?? t.GetField("TypeDef")?.GetValue(v);
        var cls = PropVal(typeDef, "ClassStructOrEnum")?.ToString() ?? "";
        var underlying = PropVal(typeDef, "UnderlyingType") is var u && u != null ? Convert.ToInt32(u) : 0;
        var typeName = cls.Split('.').Last().TrimEnd('\'');
        return (name, offset, typeName, LanesOf(typeName, underlying));
    }

    /// <summary>Components of a Niagara type, in member order. Data interfaces and other objects have none.</summary>
    private static string LanesOf(string type, int underlying) => type switch
    {
        _ when underlying == 1 => "",
        _ when underlying == 3 => "i",
        "NiagaraFloat" or "NiagaraHalf" => "f",
        "NiagaraInt32" or "NiagaraBool" => "i",
        "Vector2f" or "Vector2D" or "NiagaraHalfVector2" => "ff",
        "Vector3f" or "Vector" or "NiagaraPosition" or "NiagaraHalfVector3" => "fff",
        "Vector4f" or "Vector4" or "LinearColor" or "Quat4f" or "Quat" or "NiagaraHalfVector4" => "ffff",
        "NiagaraID" => "ii",
        "NiagaraSpawnInfo" => "iffi",
        "Matrix44f" or "Matrix" or "NiagaraMatrix" => new string('f', 16),
        _ => "?",
    };
}
