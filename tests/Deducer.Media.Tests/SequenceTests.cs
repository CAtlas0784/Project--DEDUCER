using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace Deducer.Media.Tests;

public class SequenceTests
{
    private sealed class Fake(Dictionary<string, string> files, Func<string, PackageDiagnostic?>? diagnose = null) : ISequenceSource
    {
        public JArray? Exports(string p) => files.TryGetValue(p, out var j) ? JArray.Parse(j) : null;
        public PackageState State(string p) => p.Contains("Locked") ? PackageState.Locked : files.ContainsKey(p) ? PackageState.Readable : PackageState.NotFound;
        public string? FilePath(string p) => files.ContainsKey(Packages.PackageName(p)) || p.StartsWith("/G/Have") ? Packages.PackageName(p) : null;
        public string? ModelByName(string name) => null;
        public PackageDiagnostic? Diagnose(string p) => diagnose?.Invoke(p);
    }

    /// <summary>Expands the short forms used below: object references, frame ranges and key lists.</summary>
    private static string Json(params string[] exports) => Regex.Replace($"[{string.Join(",", exports)}]", "<([^<>]+)>", m =>
    {
        var p = m.Groups[1].Value.Split(' ');
        return p[0] switch
        {
            "frames" => new JObject
            {
                ["Value"] = new JObject { ["LowerBound"] = Bound(1, p[1]), ["UpperBound"] = Bound("ERangeBoundTypes::Exclusive", p[2]) },
            }.ToString(),
            "keys" => new JObject
            {
                ["Times"] = new JArray(p[2..].Select(k => Frame(k.Split(':')[0]))),
                ["Values"] = new JArray(p[2..].Select(k => new JObject
                {
                    ["Value"] = double.Parse(k.Split(':')[1]), ["InterpMode"] = int.Parse(p[1]),
                    ["Tangent"] = new JObject { ["ArriveTangent"] = 0.0, ["LeaveTangent"] = 0.0 },
                })),
            }.ToString(),
            _ => new JObject { ["ObjectName"] = "x", ["ObjectPath"] = p[0] }.ToString(),
        };
    });

    private static JObject Frame(string value) => new() { ["Value"] = int.Parse(value) };
    private static JObject Bound(JToken type, string value) => new() { ["Type"] = type, ["Value"] = Frame(value) };

    private static SequenceInfo Read()
    {
        string[] exports =
        [
            """{"Type":"LevelSequence","Name":"S","Properties":{"MovieScene":</G/S.1>,"BindingReferences":{"SortedReferences":[{"ID":"A-1","Locator":{"Fragments":[{"FragmentStruct":{"Path":{"AssetPathName":"/G/L.L","SubPathString":"PersistentLevel.Act_1"}}}]}}, {"ID":"C-1","Locator":{"Fragments":[{"FragmentStruct":{"PathWithinContext":"Comp"}}]}}, {"ID":"D-1","Locator":{"Fragments":[{"FragmentStruct":{"Path":{"AssetPathName":"/G/L.L","SubPathString":"PersistentLevel.Cam_1"}}}]}}]}}}""",
            """{"Type":"MovieScene","Name":"M","Properties":{"TickResolution":{"Numerator":24000},"DisplayRate":{"Numerator":30},"PlaybackRange":<frames 24000 72000>, "CameraCutTrack":</G/S.2>,"Tracks":[</G/S.4>,</G/S.14>], "Possessables":[{"Guid":"A-1","Name":"Actor","ParentGuid":"0-0"},{"Guid":"C-1","Name":"Comp","ParentGuid":"A-1"},{"Guid":"D-1","Name":"Camera","ParentGuid":"0-0"},{"Guid":"E-1","Name":"Lens","ParentGuid":"D-1"}], "ObjectBindings":[{"ObjectGuid":"C-1","Tracks":[</G/S.6>,</G/S.8>]},{"ObjectGuid":"A-1","Tracks":[</G/S.10>]},{"ObjectGuid":"E-1","Tracks":[</G/S.12>]}]}}""",
            """{"Type":"MovieSceneCameraCutTrack","Name":"cut","Properties":{"Sections":[</G/S.3>]}}""",
            """{"Type":"MovieSceneCameraCutSection","Properties":{"CameraBindingID":{"Guid":"D-1"},"SectionRange":<frames 24000 48000>}}""",
            """{"Type":"MovieSceneCinematicShotTrack","Name":"shots","Properties":{"Sections":[</G/S.5>]}}""",
            """{"Type":"MovieSceneCinematicShotSection","Properties":{"SubSequence":</G/LockedShot.0>,"Parameters":{"StartFrameOffset":{"Value":12000},"TimeScale":2.0},"SectionRange":<frames 48000 72000>}}""",
            """{"Type":"MovieSceneSkeletalAnimationTrack","Name":"anim","Properties":{"AnimationSections":[</G/S.7>]}}""",
            """{"Type":"MovieSceneSkeletalAnimationSection","Properties":{"Params":{"Animation":</G/HaveAnim.0>,"StartFrameOffset":{"Value":6000},"PlayRate":{"Type":0,"PlayRate":0.5}},"SectionRange":<frames 24000 72000>}}""",
            """{"Type":"MovieSceneVisibilityTrack","Name":"vis","Properties":{"Sections":[</G/S.9>]}}""",
            """{"Type":"MovieSceneVisibilitySection","Properties":{"BoolCurve":{"Times":[{"Value":24000},{"Value":48000}],"Values":[true,false]}}}""",
            """{"Type":"MovieScene3DTransformTrack","Name":"move","Properties":{"Sections":[</G/S.11>]}}""",
            """{"Type":"MovieScene3DTransformSection","Properties":{"Translation":<keys 0 24000:100 48000:300>,"Translation[1]":<keys 1 24000:700>,"Translation[2]":<keys 2 24000:0 48000:200>,"Rotation[2]":<keys 0 24000:0 48000:180>}}""",
            """{"Type":"MovieSceneFloatTrack","Name":"focal","Properties":{"PropertyBinding":{"PropertyPath":"CurrentFocalLength"},"Sections":[</G/S.13>]}}""",
            """{"Type":"MovieSceneFloatSection","Properties":{"FloatCurve":<keys 0 24000:18>}}""",
            """{"Type":"SPSequenceEventTrack","Name":"events","Properties":{"Sections":[</G/S.15>]}}""",
            """{"Type":"SPSequenceEventTriggerSection","Properties":{"EventChannel":{"KeyTimes":[{"Value":36000},{"Value":60000}],"KeyValues":[{"EventID":7},{"EventID":3}]}}}""",
        ];
        string[] level =
        [
            """{"Type":"Level","Name":"PersistentLevel"}""",
            """{"Type":"Act_C","Name":"Act_1","Properties":{"RootComponent":</G/L.2>}}""",
            """{"Type":"SceneComponent","Name":"Root","Outer":</G/L.1>,"Properties":{"RelativeLocation":{"X":100,"Y":200,"Z":300}}}""",
            """{"Type":"SkeletalMeshComponent","Name":"Comp","Outer":</G/L.1>,"Template":</G/BP.0>,"Properties":{"AttachParent":</G/L.2>,"RelativeLocation":{"X":0,"Y":0,"Z":50}}}""",
            """{"Type":"CineCameraActor","Name":"Cam_1","Properties":{"RootComponent":</G/L.5>}}""",
            """{"Type":"SceneComponent","Name":"CamRoot","Outer":</G/L.4>,"Properties":{"AttachParent":</G/L.2>}}""",
            """{"Type":"CineCameraComponent","Name":"Lens","Outer":</G/L.4>,"Properties":{"FieldOfView":70.0,"Filmback":{"SensorWidth":36.0}}}""",
        ];
        return new SequenceReader(new Fake(new()
        {
            ["/G/S"] = Json(exports), ["/G/L"] = Json(level),
            ["/G/BP"] = Json("""{"Type":"SkeletalMeshComponent","Properties":{"SkinnedAsset":</G/HaveMesh.0>}}"""),
        })).Read("/G/S");
    }

    private static SequenceTrack Track(SequenceInfo i, string type, string? binding) => i.Tracks.Single(t => t.Type == type && t.Binding == binding);

    [Fact] public void TimesAndBindings()
    {
        var i = Read();
        Assert.Equal((1, 3, 30), (i.Start, i.End, i.Fps));
        var comp = i.Bindings.Single(b => b.Id == "C-1");
        Assert.Equal(("/G/HaveMesh", "blueprint", "A-1", false), (comp.Model, comp.ModelSource, comp.Parent, comp.Assemble));
        Assert.Equal("camera", i.Bindings.Single(b => b.Id == "D-1").Kind);
        Assert.Equal(new SequenceMissing("/G/LockedShot", "locked"), Assert.Single(i.Missing));
    }

    [Fact] public void ShotCutAndClipSections()
    {
        var i = Read();
        Assert.Equal("D-1", Track(i, "cameraCut", null).Sections[0].Binding);
        var shot = Track(i, "shot", null).Sections[0];
        Assert.Equal((2, 3, .5, 2), (shot.Start, shot.End, shot.StartOffset, shot.PlayRate));
        var clip = Track(i, "animation", "C-1").Sections[0];
        Assert.Equal(("/G/HaveAnim", .25, .5), (clip.Anim, clip.StartOffset, clip.PlayRate));
    }

    [Fact] public void GameEventKeysKeepTheirIds()
    {
        var keys = Track(Read(), "event", null).Sections[0].Channels!["event"];
        Assert.Equal([(1.5, 7.0), (2.5, 3.0)], keys.Select(k => (k.T, k.V)));
    }

    // The curve stores "shown" (UE applies SetActorHiddenInGame(!value)); Cut022 hides its hall doors this way (01a4984).
    [Fact] public void VisibilityCurveStoresShown() =>
        Assert.Equal([1, 0], Track(Read(), "visibility", "C-1").Sections[0].Channels!["visible"].Select(k => k.V));

    [Fact] public void TransformIsConvertedAndBaked()
    {
        var c = Track(Read(), "transform", "A-1").Sections[0].Channels!;
        Assert.Equal([1, 3], c["tx"].Select(k => k.V));
        Assert.Equal((7, "constant"), (c["tz"][0].V, c["tz"][0].Interp));
        Assert.Equal(31, c["ty"].Count);
        Assert.Equal(1, SequenceCurves.Sample(c["ty"], 1.5), 6);
        // Yaw turns Unreal +X towards +Y, which is three.js +X towards +Z: a negative turn about Y.
        Assert.Equal(-Math.Sqrt(.5), SequenceCurves.Sample(c["qy"], 1.5), 4);
        Assert.All(c["qw"].Zip(c["qy"]), k => Assert.Equal(1, k.First.V * k.First.V + k.Second.V * k.Second.V, 4));
    }

    [Fact] public void LevelPlacementAndCameraAngle()
    {
        var i = Read();
        Assert.Equal(.5, Track(i, "transform", "C-1").Sections[0].Channels!["ty"][0].V, 5);
        Assert.Equal("A-1", Track(i, "attach", "C-1").Sections[0].Binding);
        // The camera hangs on the moving actor, so its own placement is relative to it.
        Assert.Equal("A-1", Track(i, "attach", "D-1").Sections[0].Binding);
        Assert.Equal(0, Track(i, "transform", "D-1").Sections[0].Channels!["ty"][0].V, 5);
        double Camera(string name) => i.Tracks.Single(t => t.Type == "float" && t.Binding == "D-1" && t.Name == name).Sections[0].Channels!["value"][0].V;
        Assert.Equal(90, Camera("FieldOfView"), 3);
        // The same camera carries its lens for depth of field, at Unreal's defaults where the level sets nothing.
        Assert.Equal(2.8, Camera("LensAperture"), 3);
    }

    [Fact] public void ChannelsWithoutKeysKeepTheLevelPlacement()
    {
        // The moving actor has no keys for pitch, roll or scale and starts at scale 1.
        var c = Track(Read(), "transform", "A-1").Sections[0].Channels!;
        Assert.Equal(10, c.Count);
        Assert.Equal(1, c["sx"][0].V);
        var empty = new SequenceCurves(24000, 30, 0).Transform(JObject.Parse("""{"Translation":{"Times":[],"Values":[]}}"""));
        Assert.Null(empty);
    }

    [Fact] public void Sequence_missing_distinguishes_known_path_from_missing_file()
    {
        var exports = Json(
            """{"Type":"LevelSequence","Name":"S","Properties":{"MovieScene":</G/S.1>}}""",
            """{"Type":"MovieScene","Name":"M","Properties":{"TickResolution":{"Numerator":24000},"DisplayRate":{"Numerator":30},"PlaybackRange":<frames 0 24000>,"Tracks":[</G/S.2>]}}""",
            """{"Type":"MovieSceneCinematicShotTrack","Name":"shots","Properties":{"Sections":[</G/S.3>,</G/S.4>]}}""",
            """{"Type":"MovieSceneCinematicShotSection","Properties":{"SubSequence":</G/KnownOnly.0>,"SectionRange":<frames 0 12000>}}""",
            """{"Type":"MovieSceneCinematicShotSection","Properties":{"SubSequence":</G/TrulyMissing.0>,"SectionRange":<frames 12000 24000>}}"""
        );
        var info = new SequenceReader(new Fake(
            new() { ["/G/S"] = exports },
            p => p.Contains("KnownOnly")
                ? new PackageDiagnostic("knownPathOnly", "KNOWN_PATH_ONLY", "pakchunk99", "Matched hash in TSV")
                : new PackageDiagnostic("notFound", "FILE_MISSING", null, "Not on disk")))
            .Read("/G/S");
        Assert.Equal(2, info.Missing.Count);
        Assert.Contains(info.Missing, m => m.Path == "/G/KnownOnly" && m.Status == "KNOWN_PATH_ONLY" && m.Container == "pakchunk99");
        Assert.Contains(info.Missing, m => m.Path == "/G/TrulyMissing" && m.Status == "FILE_MISSING");
    }

    [Fact] public void Group2TracksReadPlayedChannelsAndKeepUnplayedGrey()
    {
        var exports = Json(
            """{"Type":"LevelSequence","Name":"S","Properties":{"MovieScene":</G/S.1>}}""",
            """{"Type":"MovieScene","Name":"M","Properties":{"TickResolution":{"Numerator":24000},"DisplayRate":{"Numerator":30},"PlaybackRange":<frames 0 48000>,"Tracks":[</G/S.8>],"Possessables":[{"Guid":"A-1","Name":"Mesh","ParentGuid":"0-0"}],"ObjectBindings":[{"ObjectGuid":"A-1","Tracks":[</G/S.2>,</G/S.4>,</G/S.6>,</G/S.10>,</G/S.12>,</G/S.14>,</G/S.16>,</G/S.18>]}]}}""",
            """{"Type":"MovieSceneNiagaraVectorParameterTrack","Properties":{"Parameter":{"Name":"MeshSize"},"Sections":[</G/S.3>]}}""",
            """{"Type":"MovieSceneFloatVectorSection","Properties":{"ChannelsUsed":2,"Curves":<keys 0 0:1.5 24000:3.0>,"Curves[1]":<keys 0 0:2.0>}}""",
            """{"Type":"MovieSceneNiagaraBoolParameterTrack","Properties":{"Parameter":{"Name":"Startdisappear"},"Sections":[</G/S.5>]}}""",
            """{"Type":"MovieSceneBoolSection","Properties":{"BoolCurve":{"Times":[{"Value":12000}],"DefaultValue":true,"bHasDefaultValue":true,"Values":[false]}}}""",
            """{"Type":"MovieSceneNiagaraColorParameterTrack","Properties":{"Parameter":{"Name":"GlowColor"},"Sections":[</G/S.7>]}}""",
            """{"Type":"MovieSceneColorSection","Properties":{"RedCurve":<keys 0 0:0.2>,"GreenCurve":<keys 0 0:0.4>,"BlueCurve":<keys 0 0:0.6>,"AlphaCurve":<keys 0 0:1.0>}}""",
            """{"Type":"MovieSceneSlomoTrack","Properties":{"Sections":[</G/S.9>]}}""",
            """{"Type":"MovieSceneSlomoSection","Properties":{"FloatCurve":<keys 0 0:0.5>}}""",
            """{"Type":"MovieSceneBoolTrack","Properties":{"PropertyBinding":{"PropertyPath":"CastShadow"},"Sections":[</G/S.11>]}}""",
            """{"Type":"MovieSceneBoolSection","Properties":{"BoolCurve":{"bHasDefaultValue":true}}}""",
            """{"Type":"MovieSceneBoolTrack","Properties":{"PropertyBinding":{"PropertyPath":"OverrideMainLightParam.bUseTemperature"},"Sections":[</G/S.13>]}}""",
            """{"Type":"MovieSceneBoolSection","Properties":{"BoolCurve":{"Times":[{"Value":0}],"Values":[true]}}}""",
            """{"Type":"MovieSceneDoubleVectorTrack","Properties":{"PropertyBinding":{"PropertyPath":"Settings.ColorSaturation"},"Sections":[</G/S.15>]}}""",
            """{"Type":"MovieSceneDoubleVectorSection","Properties":{"ChannelsUsed":4,"Curves":<keys 0 0:1.2>,"Curves[1]":<keys 0 0:1.0>,"Curves[2]":<keys 0 0:0.8>,"Curves[3]":<keys 0 0:1.0>}}""",
            """{"Type":"MovieSceneDoubleVectorTrack","Properties":{"PropertyBinding":{"PropertyPath":"Settings.Para1Scale"},"Sections":[</G/S.17>]}}""",
            """{"Type":"MovieSceneDoubleVectorSection","Properties":{"ChannelsUsed":2,"Curves":<keys 0 0:0.3>}}""",
            """{"Type":"MovieSceneBoolTrack","Properties":{"PropertyBinding":{"PropertyPath":"bAffectDynamicIndirectLighting"},"Sections":[</G/S.19>]}}""",
            """{"Type":"MovieSceneBoolSection","Properties":{"BoolCurve":{"Times":[{"Value":0}],"Values":[false]}}}"""
        );
        var info = new SequenceReader(new Fake(new() { ["/G/S"] = exports })).Read("/G/S");

        var nvec = info.Tracks.Single(t => t.Type == "niagara" && t.Name == "MeshSize").Sections[0].Channels!;
        Assert.Equal([1.5, 3.0], nvec["x"].Select(k => k.V));
        Assert.Equal([2.0], nvec["y"].Select(k => k.V));
        Assert.False(nvec.ContainsKey("z"));

        var nbool = info.Tracks.Single(t => t.Type == "niagara" && t.Name == "Startdisappear").Sections[0].Channels!["bool"];
        Assert.Equal([(0.5, 0.0)], nbool.Select(k => (k.T, k.V)));

        var ncol = info.Tracks.Single(t => t.Type == "niagara" && t.Name == "GlowColor").Sections[0].Channels!;
        Assert.Equal((0.2, 0.4, 0.6, 1.0), (ncol["r"][0].V, ncol["g"][0].V, ncol["b"][0].V, ncol["a"][0].V));

        Assert.Equal(0.5, info.Tracks.Single(t => t.Type == "slomo").Sections[0].Channels!["value"][0].V);
        Assert.Equal(0.0, info.Tracks.Single(t => t.Type == "shadow" && t.Name == "CastShadow").Sections[0].Channels!["value"][0].V);
        Assert.Equal(1.0, info.Tracks.Single(t => t.Type == "lightBool").Sections[0].Channels!["value"][0].V);
        Assert.Equal(1.2, info.Tracks.Single(t => t.Type == "gradeVector" && t.Name == "Settings.ColorSaturation").Sections[0].Channels!["r"][0].V);
        Assert.Equal("other", info.Tracks.Single(t => t.Name == "Settings.Para1Scale").Type);
        Assert.Equal("other", info.Tracks.Single(t => t.Name == "bAffectDynamicIndirectLighting").Type);
    }
}
