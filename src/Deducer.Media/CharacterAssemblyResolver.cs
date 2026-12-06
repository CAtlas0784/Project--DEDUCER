using System.Text.RegularExpressions;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.UObject;

namespace Deducer.Media;

public sealed record CharacterMaterialSlotDiag(
    int SlotIndex,
    string SlotName,
    string? MaterialPath,
    string? ParentMaterial,
    string BlendMode,
    string ShaderProfile,
    string? AlphaTexture,
    IReadOnlyList<string> MissingTextures);

public sealed record CharacterComponentDiag(
    string Path,
    string Name,
    string Role,
    string Source, // folder | blueprint | npcModular
    bool DefaultActive,
    string State, // readable | locked | notFound | failed
    string? AttachSocket,
    int LodCount,
    int SelectedLod,
    int BoneCount,
    int MatchedBoneCount,
    IReadOnlyList<CharacterMaterialSlotDiag> MaterialSlots,
    IReadOnlyList<string> Warnings);

public sealed record CharacterVfxAttachment(
    string Path,
    string Name,
    string? AttachSocket,
    bool DefaultActive,
    string Source);

public sealed record CharacterDiagnosticsReport(
    string RootPath,
    string? SkeletonPath,
    int ExpectedCount,
    int ResolvedCount,
    int LoadedCount,
    int MissingCount,
    int RenderedByDefaultCount,
    IReadOnlyList<string> HelperMeshesExcluded,
    IReadOnlyList<string> BlueprintsInspected,
    IReadOnlyList<CharacterComponentDiag> Components,
    IReadOnlyList<CharacterVfxAttachment> AttachedVfx,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Discovers all modular character components across Hero/Boss folders, Character Blueprints,
/// and modular NPC subfolders (<c>Up/Down/Face/Hair/Hat</c>), tracing material slots, alpha textures,
/// skeleton bones, and attached Niagara VFX without silently dropping missing dependencies.
/// </summary>
public static partial class CharacterAssemblyResolver
{
    [GeneratedRegex(@"(_Physics_(Rendering|Shadow)|_PhysicsAsset|_Skeleton|_AnimBP|_IK|_Rig)$", RegexOptions.IgnoreCase)]
    private static partial Regex PhysicsHelperRegex();

    [GeneratedRegex(@"^(?<prefix>.+?)_(?<slot>Up|Down|Face|Hair|Hat|Body|Acc)(?<code1>[A-Za-z0-9_]*)$", RegexOptions.IgnoreCase)]
    private static partial Regex NpcModularPartRegex();

    private static readonly string[] NpcModularSlots = ["Up", "Down", "Face", "Hair", "Hat", "Body", "Acc"];

    public static bool IsHelperMesh(string path) =>
        PhysicsHelperRegex().IsMatch(Path.GetFileNameWithoutExtension(path));

    public static CharacterDiagnosticsReport Resolve(
        Packages packages,
        MaterialReader materials,
        IReadOnlyList<string> skeletalModels,
        IReadOnlyList<string> staticModels,
        string rootPath)
    {
        var warnings = new List<string>();
        var helpersExcluded = new List<string>();
        var blueprintsInspected = new List<string>();
        var attachedVfx = new List<CharacterVfxAttachment>();

        var cleanSkeletal = new List<string>(skeletalModels.Count);
        var rootFolder = Folder(rootPath);
        var charRoot = FindCharacterRoot(rootPath);

        foreach (var m in skeletalModels)
        {
            if (IsHelperMesh(m))
            {
                if (m.StartsWith(charRoot, StringComparison.OrdinalIgnoreCase))
                    helpersExcluded.Add(m);
                continue;
            }
            cleanSkeletal.Add(m);
        }

        // Base skeleton & bone set + socket set
        USkeletalMesh? rootSkelMesh = null;
        string? skeletonPath = null;
        var baseBones = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var baseSockets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            rootSkelMesh = packages.First<USkeletalMesh>(rootPath);
            skeletonPath = Packages.ObjectPath(rootSkelMesh?.Skeleton);
            if (rootSkelMesh?.ReferenceSkeleton?.FinalRefBoneInfo is { Length: > 0 } bones)
            {
                foreach (var b in bones)
                    if (!string.IsNullOrEmpty(b.Name.Text)) baseBones.Add(b.Name.Text);
            }
            if (rootSkelMesh?.Sockets != null)
            {
                foreach (var s in rootSkelMesh.Sockets)
                {
                    var sock = s?.Load<USkeletalMeshSocket>();
                    if (sock != null && !string.IsNullOrEmpty(sock.SocketName.Text))
                    {
                        baseSockets.Add(sock.SocketName.Text);
                        if (sock.SocketName.Text.StartsWith("soc_", StringComparison.OrdinalIgnoreCase))
                            baseSockets.Add(sock.SocketName.Text[4..]);
                    }
                }
            }
            var skelObj = rootSkelMesh?.Skeleton.Load<USkeleton>();
            if (skelObj?.Sockets != null)
            {
                foreach (var s in skelObj.Sockets)
                {
                    var sock = s?.Load<USkeletalMeshSocket>();
                    if (sock != null && !string.IsNullOrEmpty(sock.SocketName.Text))
                    {
                        baseSockets.Add(sock.SocketName.Text);
                        if (sock.SocketName.Text.StartsWith("soc_", StringComparison.OrdinalIgnoreCase))
                            baseSockets.Add(sock.SocketName.Text[4..]);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            warnings.Add($"Failed reading root SkeletalMesh {rootPath}: {ex.Message}");
        }

        var discovered = new Dictionary<string, (string Role, string Source, bool DefaultActive, string? Socket)>(StringComparer.OrdinalIgnoreCase);

        // 1. Standard Hero/Boss assembly (Body, Face, Hair01, Hair02, Hat, Fur)
        var baseRole = CharacterRules.Role(rootPath);
        if (baseRole == "body")
        {
            // Keep all CharacterRules parts active, plus any additional Hair02/Hat/Pet/Prop under the character root
            var stdParts = CharacterRules.Assemble(rootPath, cleanSkeletal);
            foreach (var p in stdParts)
                discovered[p.Path] = (p.Role, "folder", true, null);

            // Also include hatless/secondary hair (e.g. Hair02) & other parts in same stem/folder so user can toggle them!
            var stem = Path.GetFileNameWithoutExtension(rootPath);
            var idxBody = stem.LastIndexOf("_Body", StringComparison.OrdinalIgnoreCase);
            var charStem = idxBody > 0 ? stem[..idxBody] : stem;
            foreach (var m in cleanSkeletal)
            {
                if (!m.StartsWith(charRoot, StringComparison.OrdinalIgnoreCase)) continue;
                var role = CharacterRules.Role(m);
                if (role == "other")
                {
                    var fn = Path.GetFileNameWithoutExtension(m);
                    if (fn.Contains("Hair", StringComparison.OrdinalIgnoreCase)) role = "hair";
                    else if (fn.Contains("Hat", StringComparison.OrdinalIgnoreCase)) role = "hat";
                    else if (fn.Contains("Face", StringComparison.OrdinalIgnoreCase)) role = "face";
                    else if (fn.Contains("Pet", StringComparison.OrdinalIgnoreCase) || fn.Contains("Summon", StringComparison.OrdinalIgnoreCase)) role = "other";
                }
                if (discovered.ContainsKey(m)) continue;
                if (role != "body" && (Folder(m).Equals(rootFolder, StringComparison.OrdinalIgnoreCase) || m.Contains("/Pet/", StringComparison.OrdinalIgnoreCase) || m.Contains("/Weapon/", StringComparison.OrdinalIgnoreCase) || m.Contains("/Prop/", StringComparison.OrdinalIgnoreCase)))
                {
                    var fn = Path.GetFileNameWithoutExtension(m);
                    // Secondary hair (Hair02) starts inactive when Hat01 is active, and weapons/summons/props start inactive in rest pose.
                    var isWeaponOrProp = m.Contains("/Weapon/", StringComparison.OrdinalIgnoreCase)
                        || m.Contains("/Pet/", StringComparison.OrdinalIgnoreCase)
                        || m.Contains("/Prop/", StringComparison.OrdinalIgnoreCase)
                        || IsKnownPropOrWeaponName(fn);
                    var isSecondaryHair = role == "hair" && discovered.Values.Any(v => v.Role == "hair" && v.DefaultActive) && discovered.Values.Any(v => v.Role == "hat" && v.DefaultActive);
                    discovered[m] = (role, "folder", !isWeaponOrProp && !isSecondaryHair && fn.StartsWith(charStem, StringComparison.OrdinalIgnoreCase), null);
                }
            }
        }
        else if (IsNpcModularPath(rootPath))
        {
            // 2. Modular NPC (Class_B / Class_C): Up + Down + Face + Hair + Hat across sibling Meshes/<Slot> folders
            discovered[rootPath] = (ClassifyNpcSlot(rootPath), "npcModular", true, null);
            var meshesRoot = FindNpcMeshesRoot(rootPath);
            var rootMatch = NpcModularPartRegex().Match(Path.GetFileNameWithoutExtension(rootPath));
            var preferredNumber = ExtractFirstDigits(rootMatch.Groups["code1"].Value);

            var activeSlots = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ClassifyNpcSlot(rootPath) };
            foreach (var slot in NpcModularSlots)
            {
                var slotFolder = $"{meshesRoot}{slot}/";
                var candidates = cleanSkeletal
                    .Where(m => Folder(m).StartsWith(slotFolder, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(m => preferredNumber != null && m.Contains(preferredNumber, StringComparison.OrdinalIgnoreCase))
                    .ThenBy(m => m, StringComparer.OrdinalIgnoreCase)
                    .ToArray();

                var picked = 0;
                foreach (var cand in candidates)
                {
                    if (discovered.ContainsKey(cand)) continue;
                    // Verify compatible skeleton when available
                    if (skeletonPath != null)
                    {
                        try
                        {
                            var sk = Packages.ObjectPath(packages.First<USkeletalMesh>(cand)?.Skeleton);
                            if (sk != null && !sk.Equals(skeletonPath, StringComparison.OrdinalIgnoreCase))
                                continue;
                        }
                        catch { continue; }
                    }
                    var isDefault = !activeSlots.Contains(slot) && slot.ToLowerInvariant() is "up" or "down" or "face" or "hair" && picked == 0;
                    if (isDefault) activeSlots.Add(slot);
                    discovered[cand] = (MapNpcSlotToPartRole(slot), "npcModular", isDefault, null);
                    picked++;
                    if (picked >= 4) break; // keep UI crisp with top variants per slot
                }
            }
        }
        else
        {
            discovered[rootPath] = (baseRole, "folder", true, null);
        }

        // 3. Inspect Character Blueprints (BP_*_CharShow, BP_*) for additional meshes, sockets, visibility, and Niagara VFX
        InspectCharacterBlueprints(packages, charRoot, rootPath, blueprintsInspected, discovered, attachedVfx, warnings);

        // Ensure at most one body, one face, one hat, and one hair (preferring Hair01 when Hat01 is present)
        // are DefaultActive for hero/boss characters, preventing cross-variant or hat-clipping overlaps.
        if (baseRole == "body")
        {
            foreach (var kv in discovered.Where(kv => kv.Value.Role == "body" && kv.Value.DefaultActive && !kv.Key.Equals(rootPath, StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                var v = kv.Value;
                discovered[kv.Key] = (v.Role, v.Source, false, v.Socket);
            }

            void KeepSingleActive(string role, Func<string, int>? scoreFn = null)
            {
                var active = discovered
                    .Where(kv => kv.Value.Role == role && kv.Value.DefaultActive)
                    .OrderByDescending(kv => scoreFn != null ? scoreFn(kv.Key) : 0)
                    .ThenByDescending(kv => Folder(kv.Key).Equals(rootFolder, StringComparison.OrdinalIgnoreCase))
                    .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                for (var i = 1; i < active.Length; i++)
                {
                    var k = active[i].Key;
                    var v = active[i].Value;
                    discovered[k] = (v.Role, v.Source, false, v.Socket);
                }
            }

            KeepSingleActive("face");
            KeepSingleActive("hat");
            var hasActiveHat = discovered.Any(kv => kv.Value.Role == "hat" && kv.Value.DefaultActive);
            KeepSingleActive("hair", k =>
                (Path.GetFileNameWithoutExtension(k).Contains("Hair01", StringComparison.OrdinalIgnoreCase) ? 10 : 0) +
                (hasActiveHat && Path.GetFileNameWithoutExtension(k).Contains("Hair02", StringComparison.OrdinalIgnoreCase) ? -10 : 0));
        }

        // Also surface EffectRes/Char/<CharName> NiagaraSystems if present
        var charFolderName = ExtractHeroOrBossName(charRoot);
        if (!string.IsNullOrEmpty(charFolderName))
        {
            var effPrefix = $"SilverPalace/Content/ArtRes/EffectRes/Char/Hero/{charFolderName}/";
            var bossEffPrefix = $"SilverPalace/Content/ArtRes/EffectRes/Char/Monster/{charFolderName}/";
            foreach (var gf in packages.Provider.Files.Values)
            {
                if (!gf.Extension.Equals("uasset", StringComparison.OrdinalIgnoreCase)) continue;
                if (!gf.Path.StartsWith(effPrefix, StringComparison.OrdinalIgnoreCase) &&
                    !gf.Path.StartsWith(bossEffPrefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!Path.GetFileNameWithoutExtension(gf.Path).StartsWith("NS_", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (attachedVfx.Any(v => v.Path.Equals(gf.Path, StringComparison.OrdinalIgnoreCase))) continue;
                if (attachedVfx.Count >= 16) break;
                attachedVfx.Add(new CharacterVfxAttachment(
                    gf.Path,
                    Path.GetFileNameWithoutExtension(gf.Path),
                    null,
                    false,
                    "effectCatalog"));
            }
        }

        // 4. Trace full dependencies & material/alpha/bone diagnostics for every discovered component
        var components = new List<CharacterComponentDiag>(discovered.Count);
        var loadedCount = 0;
        var missingCount = 0;
        var renderedDefault = 0;

        foreach (var (compPath, meta) in discovered)
        {
            var effectiveActive = meta.DefaultActive;
            var state = packages.FilePath(compPath) != null ? "readable"
                : packages.State(compPath) == PackageState.Locked ? "locked" : "notFound";
            var compWarnings = new List<string>();
            var slots = new List<CharacterMaterialSlotDiag>();
            var lodCount = 0;
            var boneCount = 0;
            var matchedBones = 0;

            if (state != "readable")
            {
                missingCount++;
                compWarnings.Add($"Asset state is {state}.");
            }
            else
            {
                try
                {
                    var sk = packages.First<USkeletalMesh>(compPath);
                    if (sk != null)
                    {
                        loadedCount++;
                        lodCount = sk.LODModels?.Length ?? 0;
                        if (sk.ReferenceSkeleton?.FinalRefBoneInfo is { Length: > 0 } compBones)
                        {
                            boneCount = compBones.Length;
                            matchedBones = compBones.Count(b => baseBones.Contains(b.Name.Text));
                            var hasValidSocket = !string.IsNullOrWhiteSpace(meta.Socket) &&
                                (baseBones.Contains(meta.Socket) || baseSockets.Contains(meta.Socket));
                            if (baseBones.Count > 0 && matchedBones == 0 && meta.Socket == null)
                                compWarnings.Add("No bone names matched root skeleton and no attach socket specified.");

                            // Deactivate non-garment props/weapons (e.g. Warhead01, Donut01, Toast01, Stick01) that lack a valid socket
                            // or are not full-body skinned garments when DefaultActive was true.
                            if (effectiveActive && baseRole == "body" && meta.Role == "other")
                            {
                                var compFn = Path.GetFileNameWithoutExtension(compPath);
                                var isFullSkinnedGarment = boneCount > 8 && matchedBones >= boneCount * 0.8f && !IsKnownPropOrWeaponName(compFn);
                                if (!hasValidSocket && !isFullSkinnedGarment)
                                {
                                    effectiveActive = false;
                                    compWarnings.Add("Deactivated by default: no valid AttachSocket on root skeleton.");
                                }
                            }
                        }
                        if (sk.Materials != null)
                        {
                            for (var i = 0; i < sk.Materials.Length; i++)
                            {
                                var mIdx = sk.Materials[i];
                                slots.Add(InspectMaterialSlot(packages, materials, i, mIdx?.Name ?? $"slot {i}", mIdx));
                            }
                        }
                    }
                    else
                    {
                        var sm = packages.First<UStaticMesh>(compPath);
                        if (sm != null)
                        {
                            loadedCount++;
                            lodCount = sm.RenderData?.LODs?.Length ?? 1;
                            if (sm.StaticMaterials != null)
                            {
                                for (var i = 0; i < sm.StaticMaterials.Length; i++)
                                    slots.Add(InspectMaterialSlot(packages, materials, i, sm.StaticMaterials[i].MaterialSlotName?.Text ?? $"slot {i}", sm.StaticMaterials[i].MaterialInterface));
                            }
                        }
                        else
                        {
                            missingCount++;
                            state = "failed";
                            compWarnings.Add("Package contains neither USkeletalMesh nor UStaticMesh.");
                        }
                    }
                }
                catch (Exception ex)
                {
                    missingCount++;
                    state = "failed";
                    compWarnings.Add($"Load error: {ex.Message}");
                }
            }

            if (effectiveActive) renderedDefault++;
            components.Add(new CharacterComponentDiag(
                compPath,
                Path.GetFileNameWithoutExtension(compPath),
                meta.Role,
                meta.Source,
                effectiveActive,
                state,
                meta.Socket,
                lodCount,
                0,
                boneCount,
                matchedBones,
                slots,
                compWarnings));
        }

        return new CharacterDiagnosticsReport(
            rootPath,
            skeletonPath,
            discovered.Count,
            discovered.Count - missingCount,
            loadedCount,
            missingCount,
            renderedDefault,
            helpersExcluded,
            blueprintsInspected,
            components.OrderByDescending(c => c.Role == "body").ThenByDescending(c => c.DefaultActive).ThenBy(c => c.Role).ToArray(),
            attachedVfx,
            warnings);
    }

    private static CharacterMaterialSlotDiag InspectMaterialSlot(
        Packages packages,
        MaterialReader materials,
        int index,
        string slotName,
        FPackageIndex? matIndex)
    {
        var matObjPath = Packages.ObjectPath(matIndex);
        var matFilePath = packages.FilePath(matIndex) ?? matObjPath;
        var info = materials.Read(matIndex, slotName);
        var missingTex = new List<string>();
        if (matIndex != null && !matIndex.IsNull)
        {
            try
            {
                if (matIndex.TryLoad(out var obj) && obj is UMaterialInterface mi)
                {
                    var mp = MaterialReader.Collect(mi);
                    foreach (var (_, tPath) in mp.Textures)
                    {
                        if (packages.FilePath(tPath) == null)
                            missingTex.Add(tPath);
                    }
                }
            }
            catch { }
        }
        return new CharacterMaterialSlotDiag(
            index,
            slotName,
            matFilePath,
            info.ParentPath,
            info.Blend,
            info.ShaderProfile,
            info.Opacity,
            missingTex.Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToArray());
    }

    private static void InspectCharacterBlueprints(
        Packages packages,
        string charRoot,
        string rootPath,
        List<string> blueprintsInspected,
        Dictionary<string, (string Role, string Source, bool DefaultActive, string? Socket)> discovered,
        List<CharacterVfxAttachment> attachedVfx,
        List<string> warnings)
    {
        var heroName = ExtractHeroOrBossName(charRoot);
        var rootFn = Path.GetFileNameWithoutExtension(rootPath);
        var variantStem = rootFn.StartsWith("SK_", StringComparison.OrdinalIgnoreCase) ? rootFn[3..] : rootFn;
        var cutIdx = variantStem.IndexOf("_C_", StringComparison.OrdinalIgnoreCase);
        if (cutIdx < 0) cutIdx = variantStem.IndexOf("_U_", StringComparison.OrdinalIgnoreCase);
        if (cutIdx > 0) variantStem = variantStem[..cutIdx];

        var bpCandidates = packages.Provider.Files.Values
            .Where(f => f.Extension.Equals("uasset", StringComparison.OrdinalIgnoreCase) &&
                        f.NameWithoutExtension.StartsWith("BP_", StringComparison.OrdinalIgnoreCase) &&
                        !f.NameWithoutExtension.Contains("Hair02", StringComparison.OrdinalIgnoreCase) &&
                        (f.Path.StartsWith(charRoot, StringComparison.OrdinalIgnoreCase) ||
                         (!string.IsNullOrEmpty(variantStem) &&
                          (f.NameWithoutExtension.Equals($"BP_{variantStem}", StringComparison.OrdinalIgnoreCase) ||
                           f.NameWithoutExtension.StartsWith($"BP_{variantStem}_", StringComparison.OrdinalIgnoreCase)) &&
                          f.Path.Contains("/Templete_BP_Res/Char/", StringComparison.OrdinalIgnoreCase))))
            .OrderByDescending(f => f.NameWithoutExtension.Contains("CharShow", StringComparison.OrdinalIgnoreCase))
            .ThenBy(f => f.NameWithoutExtension.Length)
            .Take(3)
            .ToArray();

        foreach (var bp in bpCandidates)
        {
            blueprintsInspected.Add(bp.Path);
            try
            {
                var pkg = packages.Load(bp.Path);
                var exports = pkg.GetExports().ToArray();

                // Map component variable name -> AttachToName socket from SCS_Node
                var socketByVar = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var scs in exports.Where(e => e.ExportType == "SCS_Node"))
                {
                    var varName = scs.Properties.FirstOrDefault(p => p.Name.Text == "InternalVariableName")?.Tag?.GenericValue?.ToString();
                    var attachSocket = scs.Properties.FirstOrDefault(p => p.Name.Text == "AttachToName")?.Tag?.GenericValue?.ToString();
                    if (!string.IsNullOrEmpty(varName) && !string.IsNullOrEmpty(attachSocket) && attachSocket != "None")
                        socketByVar[varName] = attachSocket;
                }

                foreach (var comp in exports)
                {
                    if (comp.ExportType is not ("SkeletalMeshComponent" or "StaticMeshComponent" or "NiagaraComponent" or "GroomComponent"))
                        continue;

                    var visible = comp.Properties.FirstOrDefault(p => p.Name.Text == "bVisible")?.Tag?.GenericValue is not bool bv || bv;
                    var hiddenInGame = comp.Properties.FirstOrDefault(p => p.Name.Text == "bHiddenInGame")?.Tag?.GenericValue is bool bh && bh;
                    var isActive = visible && !hiddenInGame;

                    var varStem = comp.Name.EndsWith("_GEN_VARIABLE", StringComparison.OrdinalIgnoreCase)
                        ? comp.Name[..^"_GEN_VARIABLE".Length]
                        : comp.Name;
                    var socket = socketByVar.GetValueOrDefault(varStem);
                    if (socket == null && comp.Properties.FirstOrDefault(p => p.Name.Text == "AttachSocketName")?.Tag?.GenericValue?.ToString() is { } sn && sn != "None")
                        socket = sn;

                    if (comp.ExportType == "NiagaraComponent")
                    {
                        var assetIdx = comp.Properties.FirstOrDefault(p => p.Name.Text == "Asset")?.Tag?.GenericValue as FPackageIndex;
                        var assetFile = packages.FilePath(assetIdx);
                        if (assetFile != null && !attachedVfx.Any(v => v.Path.Equals(assetFile, StringComparison.OrdinalIgnoreCase)))
                        {
                            attachedVfx.Add(new CharacterVfxAttachment(assetFile, Path.GetFileNameWithoutExtension(assetFile), socket, isActive, "blueprint"));
                        }
                        continue;
                    }

                    var meshIdx = comp.Properties.FirstOrDefault(p => p.Name.Text is "SkeletalMesh" or "SkeletalMeshAsset" or "StaticMesh")?.Tag?.GenericValue as FPackageIndex;
                    var meshFile = packages.FilePath(meshIdx);
                    if (meshFile == null || IsHelperMesh(meshFile)) continue;

                    if (discovered.TryGetValue(meshFile, out var existing))
                    {
                        discovered[meshFile] = (existing.Role, "blueprint", existing.DefaultActive || isActive, socket ?? existing.Socket);
                    }
                    else
                    {
                        var role = CharacterRules.Role(meshFile);
                        var fnMesh = Path.GetFileNameWithoutExtension(meshFile);
                        if (role == "other" && fnMesh.Contains("Hair", StringComparison.OrdinalIgnoreCase)) role = "hair";
                        else if (role == "other" && fnMesh.Contains("Face", StringComparison.OrdinalIgnoreCase)) role = "face";
                        else if (role == "other" && fnMesh.Contains("Hat", StringComparison.OrdinalIgnoreCase)) role = "hat";
                        // Never auto-activate a second Body or Face mesh (e.g. State01_Body01 or U_Face01 alongside C_Face01).
                        var hasActiveBody = role == "body" && !meshFile.Equals(rootPath, StringComparison.OrdinalIgnoreCase);
                        var hasActiveFace = role == "face" && discovered.Values.Any(v => v.Role == "face" && v.DefaultActive);
                        var active = isActive && !hasActiveBody && !hasActiveFace;
                        discovered[meshFile] = (role, "blueprint", active, socket);
                    }
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"Blueprint {bp.NameWithoutExtension} parse warning: {ex.Message}");
            }
        }
    }

    private static string Folder(string path) => path[..(path.LastIndexOf('/') + 1)];

    private static string FindCharacterRoot(string path)
    {
        var idx = path.IndexOf("/Role/", StringComparison.OrdinalIgnoreCase);
        if (idx > 0) return path[..(idx + 1)];
        var mIdx = path.IndexOf("/Meshes/", StringComparison.OrdinalIgnoreCase);
        return mIdx > 0 ? path[..(mIdx + 1)] : Folder(path);
    }

    private static string ExtractHeroOrBossName(string charRoot)
    {
        var parts = charRoot.TrimEnd('/').Split('/');
        var heroIdx = Array.FindIndex(parts, p => p.Equals("Hero", StringComparison.OrdinalIgnoreCase) || p.Equals("Boss", StringComparison.OrdinalIgnoreCase));
        return heroIdx >= 0 && heroIdx + 1 < parts.Length ? parts[heroIdx + 1] : "";
    }

    private static bool IsNpcModularPath(string path) =>
        path.Contains("/CharRes/NPC/Class_", StringComparison.OrdinalIgnoreCase) &&
        path.Contains("/Meshes/", StringComparison.OrdinalIgnoreCase);

    private static string FindNpcMeshesRoot(string path)
    {
        var idx = path.IndexOf("/Meshes/", StringComparison.OrdinalIgnoreCase);
        return idx >= 0 ? path[..(idx + "/Meshes/".Length)] : Folder(path);
    }

    private static string ClassifyNpcSlot(string path)
    {
        var fn = Path.GetFileNameWithoutExtension(path);
        var m = NpcModularPartRegex().Match(fn);
        if (m.Success) return MapNpcSlotToPartRole(m.Groups["slot"].Value);
        if (path.Contains("/Hair/", StringComparison.OrdinalIgnoreCase)) return "hair";
        if (path.Contains("/Face/", StringComparison.OrdinalIgnoreCase)) return "face";
        if (path.Contains("/Hat/", StringComparison.OrdinalIgnoreCase)) return "hat";
        return "body";
    }

    private static string MapNpcSlotToPartRole(string slot) => slot.ToLowerInvariant() switch
    {
        "up" or "body" => "body",
        "face" => "face",
        "hair" => "hair",
        "hat" => "hat",
        _ => "other",
    };

    private static bool IsKnownPropOrWeaponName(string fn) =>
        fn.Contains("Sword", StringComparison.OrdinalIgnoreCase)
        || fn.Contains("Revolver", StringComparison.OrdinalIgnoreCase)
        || fn.Contains("Owl", StringComparison.OrdinalIgnoreCase)
        || fn.Contains("Pet", StringComparison.OrdinalIgnoreCase)
        || fn.Contains("Balloon", StringComparison.OrdinalIgnoreCase)
        || fn.Contains("Summon", StringComparison.OrdinalIgnoreCase)
        || fn.Contains("Hammer", StringComparison.OrdinalIgnoreCase)
        || fn.Contains("Whip", StringComparison.OrdinalIgnoreCase)
        || fn.Contains("BattleAxe", StringComparison.OrdinalIgnoreCase)
        || fn.Contains("Suitcase", StringComparison.OrdinalIgnoreCase)
        || fn.Contains("Warhead", StringComparison.OrdinalIgnoreCase)
        || fn.Contains("Donut", StringComparison.OrdinalIgnoreCase)
        || fn.Contains("Toast", StringComparison.OrdinalIgnoreCase)
        || fn.Contains("Stick", StringComparison.OrdinalIgnoreCase)
        || fn.Contains("Pistol", StringComparison.OrdinalIgnoreCase)
        || fn.Contains("Rifle", StringComparison.OrdinalIgnoreCase)
        || fn.Contains("Flamethrower", StringComparison.OrdinalIgnoreCase)
        || fn.Contains("Bucket", StringComparison.OrdinalIgnoreCase)
        || fn.Contains("Grenade", StringComparison.OrdinalIgnoreCase)
        || fn.Contains("Bomb", StringComparison.OrdinalIgnoreCase)
        || fn.Contains("Dagger", StringComparison.OrdinalIgnoreCase)
        || fn.Contains("Staff", StringComparison.OrdinalIgnoreCase)
        || fn.Contains("Spear", StringComparison.OrdinalIgnoreCase)
        || fn.Contains("Shield", StringComparison.OrdinalIgnoreCase)
        || fn.Contains("Umbrella", StringComparison.OrdinalIgnoreCase)
        || fn.Contains("Cane", StringComparison.OrdinalIgnoreCase)
        || fn.Contains("Cup", StringComparison.OrdinalIgnoreCase)
        || fn.Contains("Book", StringComparison.OrdinalIgnoreCase);

    private static string? ExtractFirstDigits(string s)
    {
        var m = Regex.Match(s, @"\d{4,}");
        return m.Success ? m.Value : null;
    }
}
