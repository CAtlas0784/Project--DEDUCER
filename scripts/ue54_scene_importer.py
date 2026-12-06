"""
DEDUCER Unreal Engine 5.4 Scene Importer (deducer.ue54.bundle.v2).
Designed for UnrealEditor-Cmd.exe -ExecutePythonScript=... inside UE 5.4.

Phase 10 Readiness Fixes:
1. Creates & assigns Master Material parents (M_Deducer_CharacterToon, M_Deducer_Hair,
   M_Deducer_Eye, M_Deducer_WorldEnv) onto every MaterialInstanceConstant.
2. Assigns reconstructed MaterialInstanceConstant assets onto imported StaticMesh /
   SkeletalMesh material slots and applies per-node materialOverrides.
3. Attaches skeletal character parts/props via engineExtensions.attachSocket using
   SkeletalMeshComponent socket attachment (with fallback transform + warning).
4. Configures CineCameraActor look-at aim + headless MovieRenderPipeline / HighResShot
   PNG capture and writes ue54_capture_report.json.
"""
import hashlib
import json
import math
import os
import re
import subprocess
import sys
import time

try:
    import unreal  # type: ignore
except ImportError:
    unreal = None


SCHEMA_VERSION = "deducer.ue54.bundle.v2"
MASTER_SCHEMA_VERSION = "v7"

MASTER_MATERIALS = {
    "M_Deducer_CharacterToon": {"blend": "OPAQUE", "two_sided": False, "unlit": False, "ambient_floor": 0.14, "roughness": 0.58, "metallic": 0.05},
    "M_Deducer_Skin": {"blend": "OPAQUE", "two_sided": False, "unlit": False, "ambient_floor": 0.18, "roughness": 0.52, "metallic": 0.0},
    "M_Deducer_Hair": {"blend": "MASKED", "two_sided": True, "unlit": False, "ambient_floor": 0.15, "roughness": 0.45, "metallic": 0.0, "alpha_mask_bc": True},
    "M_Deducer_EyeModulate": {"blend": "TRANSLUCENT", "two_sided": False, "unlit": False, "opacity_bc_scale": 0.45, "roughness": 0.4},
    "M_Deducer_EyeAdditive": {"blend": "ADDITIVE", "two_sided": False, "unlit": True, "emissive_alpha": True},
    "M_Deducer_Eye": {"blend": "TRANSLUCENT", "two_sided": False, "unlit": False, "opacity_const": 0.08, "roughness": 0.05},
    "M_Deducer_FX_BaseNew": {"blend": "TRANSLUCENT", "two_sided": True, "unlit": True, "emissive": True},
    "M_Deducer_WorldEnv": {"blend": "OPAQUE", "two_sided": False, "unlit": False, "ambient_floor": 0.10, "roughness": 0.68, "metallic": 0.05},
    "M_Deducer_WorldMasked": {"blend": "MASKED", "two_sided": True, "unlit": False, "ambient_floor": 0.10, "roughness": 0.65, "metallic": 0.05, "alpha_mask_bc": True},
    "M_Deducer_WorldGlass": {"blend": "TRANSLUCENT", "two_sided": True, "unlit": False, "opacity_const": 0.28, "roughness": 0.10, "specular": 0.80},
}


def canonical_to_ue54_cm(pos_yup_m):
    """Canonical right-handed Y-up meters (Coord.Position inverse) -> UE5 left-handed Z-up cm."""
    x, y, z = float(pos_yup_m[0]), float(pos_yup_m[1]), float(pos_yup_m[2])
    return (x * 100.0, z * 100.0, y * 100.0)


def canonical_quat_to_ue54_rotator(quat_yup):
    """Canonical Y-up quaternion [x, y, z, w] (Coord.Rotation inverse) -> UE5 FRotator (pitch, yaw, roll) deg."""
    qx, qy, qz, qw = float(quat_yup[0]), float(quat_yup[1]), float(quat_yup[2]), float(quat_yup[3])
    ux, uy, uz, uw = -qx, -qz, -qy, qw
    sing = uz * ux - uw * uy
    pitch = math.degrees(math.asin(max(-1.0, min(1.0, 2.0 * sing))))
    yaw = math.degrees(math.atan2(2.0 * (uw * uz + ux * uy), 1.0 - 2.0 * (uy * uy + uz * uz)))
    roll = math.degrees(math.atan2(-2.0 * (uw * ux + uy * uz), 1.0 - 2.0 * (ux * ux + uy * uy)))
    return (pitch, yaw, roll)


def load_manifest(manifest_path):
    with open(manifest_path, "r", encoding="utf-8") as f:
        data = json.load(f)
    schema = data.get("schema", "")
    if not schema.startswith("deducer.ue54.bundle."):
        raise ValueError(f"Unsupported manifest schema: {schema}")
    return data


def select_master_material_name(mat_meta):
    profile = ((mat_meta or {}).get("semanticClass") or (mat_meta or {}).get("shaderProfile") or "").lower()
    mname = (mat_meta or {}).get("name", "").lower()
    if profile == "eyemodulate" or "lashshadow" in mname:
        return "M_Deducer_EyeModulate"
    if profile == "eyeadditive" or "irisring" in mname:
        return "M_Deducer_EyeAdditive"
    if profile == "eyecornea" or "cornea" in mname:
        return "M_Deducer_Eye"
    if profile == "charactereye" or "pupil" in mname:
        return "M_Deducer_CharacterToon"
    if profile in ("hair", "fronthair"):
        return "M_Deducer_Hair"
    if profile in ("characterskin", "characterface"):
        return "M_Deducer_Skin"
    if profile in ("emissivefire", "vfx", "fxbasenew") or "fx_" in mname:
        return "M_Deducer_FX_BaseNew"
    if profile.startswith("character"):
        return "M_Deducer_CharacterToon"
    if "glass" in mname:
        return "M_Deducer_WorldGlass"
    if ((mat_meta or {}).get("doubleSided")
            or "_mask" in mname or "_dither" in mname
            or "fabric" in mname or "cloth" in mname
            or "foliage" in mname or "leaf" in mname):
        return "M_Deducer_WorldMasked"
    return "M_Deducer_WorldEnv"


def ensure_master_materials(dest_root="/Game/DeducerImport/MasterMaterials"):
    masters = {}
    rebuilt_any = False
    if unreal is None:
        return masters, rebuilt_any
    asset_tools = unreal.AssetToolsHelpers.get_asset_tools()
    factory = unreal.MaterialFactoryNew()
    mel = unreal.MaterialEditingLibrary
    eal = unreal.EditorAssetLibrary

    marker_dir = os.path.join(unreal.Paths.project_content_dir(), "DeducerImport", "MasterMaterials")
    marker_file = os.path.join(marker_dir, "_deducer_schema.txt")
    existing_schema = ""
    if os.path.isfile(marker_file):
        try:
            with open(marker_file, "r", encoding="utf-8") as mf:
                existing_schema = mf.read().strip()
        except Exception:
            existing_schema = ""

    default_tex = (
        eal.load_asset("/Engine/EngineResources/WhiteSquareTexture")
        or eal.load_asset("/Engine/EngineResources/DefaultTexture")
    )
    default_normal = (
        eal.load_asset("/Engine/EngineMaterials/DefaultNormal")
        or eal.load_asset("/Engine/EngineMaterials/FlatNormal")
        or eal.load_asset("/Engine/EngineMaterials/T_Default_Normal")
    )

    for name, cfg in MASTER_MATERIALS.items():
        asset_path = f"{dest_root}/{name}"
        if existing_schema == MASTER_SCHEMA_VERSION and eal.does_asset_exist(asset_path):
            existing_mat = eal.load_asset(asset_path)
            if existing_mat is not None:
                has_exprs = not hasattr(mel, "get_num_material_expressions") or mel.get_num_material_expressions(existing_mat) > 0
                has_bc = not hasattr(mel, "get_texture_parameter_names") or ("BaseColor" in [str(x) for x in (mel.get_texture_parameter_names(existing_mat) or [])])
                if has_exprs and has_bc:
                    masters[name] = existing_mat
                    continue

        rebuilt_any = True
        print(f"[DEDUCER UE5.4] Rebuilding master {name} (existing_schema={existing_schema})")
        mat = eal.load_asset(asset_path) if eal.does_asset_exist(asset_path) else None
        if not mat:
            mat = asset_tools.create_asset(name, dest_root, unreal.Material, factory)
        if not mat:
            continue

        if cfg["blend"] == "MASKED":
            mat.set_editor_property("blend_mode", unreal.BlendMode.BLEND_MASKED)
            try:
                mat.set_editor_property("opacity_mask_clip_value", 0.35)
            except Exception:
                pass
        elif cfg["blend"] == "TRANSLUCENT":
            mat.set_editor_property("blend_mode", unreal.BlendMode.BLEND_TRANSLUCENT)
        elif cfg["blend"] == "ADDITIVE":
            mat.set_editor_property("blend_mode", unreal.BlendMode.BLEND_ADDITIVE)
        else:
            mat.set_editor_property("blend_mode", unreal.BlendMode.BLEND_OPAQUE)
        if cfg.get("unlit") and hasattr(unreal, "MaterialShadingModel"):
            mat.set_editor_property("shading_model", unreal.MaterialShadingModel.MSM_UNLIT)
        elif hasattr(unreal, "MaterialShadingModel"):
            mat.set_editor_property("shading_model", unreal.MaterialShadingModel.MSM_DEFAULT_LIT)
        mat.set_editor_property("two_sided", bool(cfg["two_sided"]))
        for usage_prop in ("used_with_skeletal_mesh", "used_with_instanced_static_meshes", "used_with_morph_targets"):
            try:
                mat.set_editor_property(usage_prop, True)
            except Exception:
                pass

        if hasattr(mel, "delete_all_material_expressions"):
            for _ in range(16):
                try:
                    if hasattr(mel, "get_num_material_expressions") and mel.get_num_material_expressions(mat) == 0:
                        break
                    mel.delete_all_material_expressions(mat)
                except Exception:
                    break
        if not hasattr(mel, "get_num_material_expressions") or mel.get_num_material_expressions(mat) == 0:
            bc = mel.create_material_expression(mat, unreal.MaterialExpressionTextureSampleParameter2D, -460, -140)
            bc.set_editor_property("parameter_name", "BaseColor")
            if default_tex is not None:
                bc.set_editor_property("texture", default_tex)

            tint = mel.create_material_expression(mat, unreal.MaterialExpressionVectorParameter, -460, -320)
            tint.set_editor_property("parameter_name", "BaseColorTint")
            if hasattr(unreal, "LinearColor"):
                tint.set_editor_property("default_value", unreal.LinearColor(1.0, 1.0, 1.0, 1.0))
            bc_tinted = mel.create_material_expression(mat, unreal.MaterialExpressionMultiply, -240, -180)
            mel.connect_material_expressions(bc, "RGB", bc_tinted, "A")
            mel.connect_material_expressions(tint, "", bc_tinted, "B")

            if cfg.get("emissive_alpha"):
                em_mul = mel.create_material_expression(mat, unreal.MaterialExpressionMultiply, -120, -140)
                mel.connect_material_expressions(bc_tinted, "", em_mul, "A")
                mel.connect_material_expressions(bc, "A", em_mul, "B")
                mel.connect_material_property(em_mul, "", unreal.MaterialProperty.MP_EMISSIVE_COLOR)
            elif cfg.get("emissive"):
                mel.connect_material_property(bc_tinted, "", unreal.MaterialProperty.MP_EMISSIVE_COLOR)
            else:
                mel.connect_material_property(bc_tinted, "", unreal.MaterialProperty.MP_BASE_COLOR)

            if not cfg.get("unlit"):
                rough = mel.create_material_expression(mat, unreal.MaterialExpressionScalarParameter, -260, 120)
                rough.set_editor_property("parameter_name", "RoughnessVal")
                rough.set_editor_property("default_value", float(cfg.get("roughness", 0.65)))
                mel.connect_material_property(rough, "", unreal.MaterialProperty.MP_ROUGHNESS)

                metal = mel.create_material_expression(mat, unreal.MaterialExpressionScalarParameter, -260, 200)
                metal.set_editor_property("parameter_name", "MetallicVal")
                metal.set_editor_property("default_value", float(cfg.get("metallic", 0.0)))
                mel.connect_material_property(metal, "", unreal.MaterialProperty.MP_METALLIC)

                spec = mel.create_material_expression(mat, unreal.MaterialExpressionConstant, -260, 280)
                spec.set_editor_property("r", float(cfg.get("specular", 0.35)))
                mel.connect_material_property(spec, "", unreal.MaterialProperty.MP_SPECULAR)

                if default_normal is not None:
                    try:
                        nrm = mel.create_material_expression(mat, unreal.MaterialExpressionTextureSampleParameter2D, -460, 360)
                        nrm.set_editor_property("parameter_name", "Normal")
                        if hasattr(unreal, "MaterialSamplerType"):
                            nrm.set_editor_property("sampler_type", unreal.MaterialSamplerType.SAMPLERTYPE_NORMAL)
                        nrm.set_editor_property("texture", default_normal)
                        mel.connect_material_property(nrm, "RGB", unreal.MaterialProperty.MP_NORMAL)
                    except Exception as exc:
                        print(f"[DEDUCER UE5.4] Normal expression skipped on {name}: {exc}")

                if "ambient_floor" in cfg and not cfg.get("emissive"):
                    amb_k = mel.create_material_expression(mat, unreal.MaterialExpressionConstant, -380, 40)
                    amb_k.set_editor_property("r", float(cfg["ambient_floor"]))
                    amb_mul = mel.create_material_expression(mat, unreal.MaterialExpressionMultiply, -180, 20)
                    mel.connect_material_expressions(bc_tinted, "", amb_mul, "A")
                    mel.connect_material_expressions(amb_k, "", amb_mul, "B")
                    mel.connect_material_property(amb_mul, "", unreal.MaterialProperty.MP_EMISSIVE_COLOR)

            if cfg["blend"] == "MASKED" and cfg.get("alpha_mask_bc"):
                mel.connect_material_property(bc, "A", unreal.MaterialProperty.MP_OPACITY_MASK)
            elif cfg["blend"] == "TRANSLUCENT":
                if "opacity_const" in cfg:
                    op_c = mel.create_material_expression(mat, unreal.MaterialExpressionConstant, -260, 440)
                    op_c.set_editor_property("r", float(cfg["opacity_const"]))
                    mel.connect_material_property(op_c, "", unreal.MaterialProperty.MP_OPACITY)
                elif "opacity_bc_scale" in cfg:
                    op_k = mel.create_material_expression(mat, unreal.MaterialExpressionConstant, -360, 440)
                    op_k.set_editor_property("r", float(cfg["opacity_bc_scale"]))
                    op_m = mel.create_material_expression(mat, unreal.MaterialExpressionMultiply, -200, 440)
                    mel.connect_material_expressions(bc, "A", op_m, "A")
                    mel.connect_material_expressions(op_k, "", op_m, "B")
                    mel.connect_material_property(op_m, "", unreal.MaterialProperty.MP_OPACITY)
                else:
                    mel.connect_material_property(bc, "A", unreal.MaterialProperty.MP_OPACITY)

            mel.recompile_material(mat)
        if hasattr(mel, "get_texture_parameter_names"):
            tp_names = [str(x) for x in (mel.get_texture_parameter_names(mat) or [])]
            if "BaseColor" not in tp_names:
                print(f"[DEDUCER UE5.4] WARNING: Master material {name} missing BaseColor param! exprs={mel.get_num_material_expressions(mat)}")
        eal.save_loaded_asset(mat)
        masters[name] = mat
    if rebuilt_any:
        try:
            os.makedirs(marker_dir, exist_ok=True)
            with open(marker_file, "w", encoding="utf-8") as mf:
                mf.write(MASTER_SCHEMA_VERSION)
        except Exception:
            pass
    return masters, rebuilt_any


def _is_normal_tex(rel, meta):
    if meta and meta.get("isNormalMap"):
        return True
    low = (rel or "").lower()
    return "_n_uasset" in low or "_nrm_uasset" in low or "_normal" in low


def import_textures(bundle_dir, textures, dest_root="/Game/DeducerImport/Textures", force_reimport=False):
    imported = {}
    if unreal is None:
        return imported
    asset_tools = unreal.AssetToolsHelpers.get_asset_tools()
    eal = unreal.EditorAssetLibrary
    tasks = []
    tex_meta = []
    for tex in textures:
        rel = tex.get("exportedPngPath")
        if not rel:
            continue
        raw_stem = re.sub(r"[^A-Za-z0-9_]", "_", os.path.splitext(os.path.basename(rel))[0])
        h8 = hashlib.sha1(rel.encode("utf-8")).hexdigest()[:8]
        dest_name = f"T_{h8}_{raw_stem[-44:]}" if len(raw_stem) > 48 else raw_stem
        dest_pkg = f"{dest_root}/{dest_name}"
        is_norm = _is_normal_tex(rel, tex)
        if not force_reimport and eal.does_asset_exist(dest_pkg):
            existing = eal.load_asset(dest_pkg)
            if existing is not None:
                if is_norm:
                    try:
                        if existing.get_editor_property("compression_settings") != unreal.TextureCompressionSettings.TC_NORMALMAP:
                            existing.set_editor_property("srgb", False)
                            existing.set_editor_property("compression_settings", unreal.TextureCompressionSettings.TC_NORMALMAP)
                            eal.save_loaded_asset(existing)
                    except Exception:
                        pass
                imported[rel] = existing
                continue
        src = os.path.join(bundle_dir, rel)
        if not os.path.isfile(src):
            continue
        task = unreal.AssetImportTask()
        task.filename = src
        task.destination_path = dest_root
        task.destination_name = dest_name
        task.replace_existing = True
        task.automated = True
        task.save = True
        tasks.append(task)
        tex_meta.append((rel, tex, is_norm))
    if tasks:
        asset_tools.import_asset_tasks(tasks)
        for task, (rel, meta, is_norm) in zip(tasks, tex_meta):
            if task.imported_object_paths:
                obj = eal.load_asset(task.imported_object_paths[0])
                if obj:
                    if is_norm:
                        obj.set_editor_property("srgb", False)
                        obj.set_editor_property("compression_settings", unreal.TextureCompressionSettings.TC_NORMALMAP)
                    else:
                        obj.set_editor_property("srgb", bool(meta.get("srgb", True)))
                    eal.save_loaded_asset(obj)
                    imported[rel] = obj
    return imported


def _pick_imported_mesh_and_anim(imported_paths):
    eal = unreal.EditorAssetLibrary
    mesh_obj = None
    anim_obj = None
    fallback = None
    for p in imported_paths or []:
        obj = eal.load_asset(p)
        if obj is None:
            continue
        if mesh_obj is None and isinstance(obj, (unreal.StaticMesh, unreal.SkeletalMesh)):
            mesh_obj = obj
        elif anim_obj is None and isinstance(obj, unreal.AnimSequence):
            anim_obj = obj
        if fallback is None:
            fallback = obj
    return (mesh_obj or fallback), anim_obj


def import_meshes(bundle_dir, geometries, dest_root="/Game/DeducerImport/Meshes", force_reimport=False, batch_limit=0):
    imported = {}
    imported_anims = {}
    newly_imported = 0
    batch_incomplete = False
    if unreal is None:
        return imported, imported_anims, batch_incomplete, newly_imported
    asset_tools = unreal.AssetToolsHelpers.get_asset_tools()
    eal = unreal.EditorAssetLibrary
    for geom in geometries:
        rel = geom.get("glbAssetPath")
        if not rel:
            continue
        is_anim_pair = "::" in str(geom.get("meshId", ""))
        raw_base = os.path.splitext(os.path.basename(rel))[0] if is_anim_pair else geom["name"]
        clean_base = re.sub(r"[^A-Za-z0-9_]", "_", raw_base)
        h8 = hashlib.sha1(str(geom.get("meshId", rel)).encode("utf-8")).hexdigest()[:8]
        dest_name = f"M_{h8}_{clean_base[-40:]}" if len(clean_base) > 48 else (clean_base or "Mesh")
        import_dest = f"{dest_root}/{dest_name}" if is_anim_pair else dest_root
        if not force_reimport and is_anim_pair and eal.does_directory_exist(import_dest):
            dir_assets = [ap.split(".")[0] for ap in (eal.list_assets(import_dest, recursive=False) or [])]
            mesh_obj, anim_obj = _pick_imported_mesh_and_anim(dir_assets)
            if mesh_obj is not None and anim_obj is not None:
                imported[geom["meshId"]] = mesh_obj
                imported_anims[geom["meshId"]] = anim_obj
                continue
        elif not force_reimport and not is_anim_pair:
            dest_pkg = f"{dest_root}/{dest_name}"
            if eal.does_asset_exist(dest_pkg):
                existing = eal.load_asset(dest_pkg)
                if isinstance(existing, (unreal.StaticMesh, unreal.SkeletalMesh)):
                    imported[geom["meshId"]] = existing
                    continue
        src = os.path.join(bundle_dir, rel)
        if not os.path.isfile(src):
            continue
        if batch_limit > 0 and newly_imported >= batch_limit:
            batch_incomplete = True
            break
        task = unreal.AssetImportTask()
        task.filename = src
        task.destination_path = import_dest
        task.destination_name = dest_name
        task.replace_existing = True
        task.automated = True
        task.save = True
        asset_tools.import_asset_tasks([task])
        newly_imported += 1
        mesh_obj, anim_obj = _pick_imported_mesh_and_anim(task.imported_object_paths)
        if mesh_obj is not None:
            imported[geom["meshId"]] = mesh_obj
        if anim_obj is not None:
            imported_anims[geom["meshId"]] = anim_obj
        if newly_imported % 15 == 0:
            try:
                unreal.SystemLibrary.collect_garbage()
            except Exception:
                pass
    return imported, imported_anims, batch_incomplete, newly_imported


def reconstruct_materials(materials, imported_textures, master_materials, dest_root="/Game/DeducerImport/Materials", master_rebuilt=False):
    reconstructed = {}
    if unreal is None:
        return reconstructed
    asset_tools = unreal.AssetToolsHelpers.get_asset_tools()
    factory = unreal.MaterialInstanceConstantFactoryNew()
    mel = unreal.MaterialEditingLibrary
    eal = unreal.EditorAssetLibrary

    for mat in materials:
        name = re.sub(r"[^A-Za-z0-9_]", "_", f"MI_Deducer_{mat['name'][:50]}")
        pkg_path = f"{dest_root}/{name}"
        mi = eal.load_asset(pkg_path) if eal.does_asset_exist(pkg_path) else None
        is_new = mi is None
        if is_new:
            mi = asset_tools.create_asset(name, dest_root, unreal.MaterialInstanceConstant, factory)
        if not mi:
            continue

        master_name = select_master_material_name(mat)
        master_mat = master_materials.get(master_name)
        desired_bc = imported_textures.get(mat.get("baseColorTexture")) if mat.get("baseColorTexture") else None
        desired_nrm = imported_textures.get(mat.get("normalTexture")) if mat.get("normalTexture") else None
        if desired_nrm is not None:
            try:
                if desired_nrm.get_editor_property("compression_settings") != unreal.TextureCompressionSettings.TC_NORMALMAP:
                    desired_nrm = None
            except Exception:
                desired_nrm = None

        if not is_new and not master_rebuilt and master_mat is not None:
            try:
                cur_parent = mi.get_editor_property("parent")
                if cur_parent == master_mat:
                    existing_tp = {}
                    for tp in (mi.get_editor_property("texture_parameter_values") or []):
                        existing_tp[str(tp.parameter_info.name)] = tp.parameter_value
                    bc_ok = (desired_bc is None and "BaseColor" not in existing_tp) or (desired_bc is not None and existing_tp.get("BaseColor") == desired_bc)
                    nrm_ok = (desired_nrm is None) or (existing_tp.get("Normal") == desired_nrm)
                    if bc_ok and nrm_ok:
                        reconstructed[mat["name"]] = (mi, desired_bc is not None)
                        continue
            except Exception:
                pass

        if master_mat is not None:
            try:
                cur_parent = mi.get_editor_property("parent")
            except Exception:
                cur_parent = None
            if cur_parent != master_mat:
                mi.set_editor_property("parent", master_mat)

        for k, v in (mat.get("scalarParams") or {}).items():
            mel.set_material_instance_scalar_parameter_value(mi, k, float(v))
        for k, rgba in (mat.get("vectorParams") or {}).items():
            if len(rgba) >= 4:
                mel.set_material_instance_vector_parameter_value(
                    mi, k, unreal.LinearColor(rgba[0], rgba[1], rgba[2], rgba[3]))
        if mat.get("roughness") is not None:
            rval = min(max(float(mat["roughness"]), 0.15), 0.95)
            mel.set_material_instance_scalar_parameter_value(mi, "RoughnessVal", rval)
        if mat.get("metallic") is not None:
            mval = min(max(float(mat["metallic"]), 0.0), 1.0)
            mel.set_material_instance_scalar_parameter_value(mi, "MetallicVal", mval)
        tint_rgba = mat.get("baseColor") or mat.get("color")
        if isinstance(tint_rgba, (list, tuple)) and len(tint_rgba) >= 3:
            tr = min(max(float(tint_rgba[0]), 0.0), 1.0)
            tg = min(max(float(tint_rgba[1]), 0.0), 1.0)
            tb = min(max(float(tint_rgba[2]), 0.0), 1.0)
            ta = min(max(float(tint_rgba[3]) if len(tint_rgba) > 3 else 1.0, 0.0), 1.0)
            mel.set_material_instance_vector_parameter_value(
                mi, "BaseColorTint", unreal.LinearColor(tr, tg, tb, ta))
        has_base_tex = False
        for param_key, tex_key in (("BaseColor", "baseColorTexture"), ("Normal", "normalTexture")):
            rel = mat.get(tex_key)
            if rel and rel in imported_textures:
                tex_obj = imported_textures[rel]
                if param_key == "Normal":
                    try:
                        if tex_obj.get_editor_property("compression_settings") != unreal.TextureCompressionSettings.TC_NORMALMAP:
                            continue
                    except Exception:
                        continue
                mel.set_material_instance_texture_parameter_value(mi, param_key, tex_obj)
                if param_key == "BaseColor":
                    has_base_tex = True

        if hasattr(mel, "update_material_instance"):
            mel.update_material_instance(mi)
        eal.save_loaded_asset(mi)
        reconstructed[mat["name"]] = (mi, has_base_tex)
    return reconstructed


def _match_material(slot_name, reconstructed_materials):
    if not slot_name:
        return None
    if slot_name in reconstructed_materials:
        return reconstructed_materials[slot_name]
    base = os.path.splitext(os.path.basename(slot_name))[0]
    if base in reconstructed_materials:
        return reconstructed_materials[base]
    low = base.lower()
    for k, v in reconstructed_materials.items():
        if k.lower() == low:
            return v
    return None


def assign_materials_to_meshes(mesh_map, reconstructed_materials):
    bound_slots = 0
    if unreal is None:
        return bound_slots
    eal = unreal.EditorAssetLibrary
    for mesh_asset in mesh_map.values():
        if isinstance(mesh_asset, unreal.StaticMesh):
            mats = mesh_asset.get_editor_property("static_materials") or []
            changed = False
            for idx, sm_slot in enumerate(mats):
                slot_name = str(sm_slot.material_slot_name) if hasattr(sm_slot, "material_slot_name") else ""
                matched = _match_material(slot_name, reconstructed_materials)
                if matched is not None:
                    mi, has_tex = matched
                    cur_mat = sm_slot.material_interface if hasattr(sm_slot, "material_interface") else None
                    cur_name = cur_mat.get_name() if cur_mat else ""
                    if has_tex or cur_mat is None or "WorldGridMaterial" in cur_name:
                        mesh_asset.set_material(idx, mi)
                        changed = True
                        bound_slots += 1
            if changed:
                eal.save_loaded_asset(mesh_asset)
        elif isinstance(mesh_asset, unreal.SkeletalMesh):
            mats = list(mesh_asset.get_editor_property("materials") or [])
            changed = False
            for idx, sk_slot in enumerate(mats):
                slot_name = str(sk_slot.material_slot_name) if hasattr(sk_slot, "material_slot_name") else ""
                matched = _match_material(slot_name, reconstructed_materials)
                if matched is not None:
                    mi, has_tex = matched
                    cur_mat = sk_slot.get_editor_property("material_interface") if hasattr(sk_slot, "get_editor_property") else None
                    cur_name = cur_mat.get_name() if cur_mat else ""
                    if has_tex or cur_mat is None or "WorldGridMaterial" in cur_name:
                        sk_slot.set_editor_property("material_interface", mi)
                        changed = True
                        bound_slots += 1
            if changed:
                mesh_asset.set_editor_property("materials", mats)
                eal.save_loaded_asset(mesh_asset)
    return bound_slots


def _apply_node_material_overrides(comp, node, reconstructed_materials):
    overrides = node.get("materialOverrides") or []
    for idx, ov in enumerate(overrides):
        if not ov:
            continue
        matched = _match_material(ov, reconstructed_materials)
        if matched is not None and hasattr(comp, "set_material"):
            mi, has_tex = matched
            if has_tex:
                comp.set_material(idx, mi)
    # Also ensure every slot on the spawned component uses our compiled MI_Deducer_* when available
    if hasattr(comp, "get_num_materials") and hasattr(comp, "get_material_slot_names") and hasattr(comp, "set_material"):
        try:
            slot_names = comp.get_material_slot_names() or []
            for idx, sname in enumerate(slot_names):
                matched = _match_material(str(sname), reconstructed_materials)
                if matched is not None:
                    mi, has_tex = matched
                    cur = comp.get_material(idx)
                    cur_name = cur.get_name() if cur else ""
                    if has_tex or cur is None or "WorldGridMaterial" in cur_name:
                        comp.set_material(idx, mi)
        except Exception:
            pass


def _get_editor_world():
    if hasattr(unreal, "get_editor_subsystem") and hasattr(unreal, "UnrealEditorSubsystem"):
        try:
            ue_sub = unreal.get_editor_subsystem(unreal.UnrealEditorSubsystem)
            w = ue_sub.get_editor_world()
            if w is not None:
                return w
        except Exception:
            pass
    if hasattr(unreal, "EditorLevelLibrary") and hasattr(unreal.EditorLevelLibrary, "get_editor_world"):
        return unreal.EditorLevelLibrary.get_editor_world()
    return None


def _resolve_shot_eye_target(shot, data):
    if shot.get("eye"):
        return shot["eye"], shot.get("target") or data.get("cameraTarget") or [0.0, 1.0, 0.0]
    preset = (shot.get("preset") or "").lower()
    presets = {
        "front": ([0.0, 1.35, 2.65], [0.0, 1.0, 0.0]),
        "3quarter": ([1.75, 1.40, 2.25], [0.0, 1.0, 0.0]),
        "side": ([2.65, 1.35, 0.0], [0.0, 1.0, 0.0]),
        "back": ([0.0, 1.35, -2.65], [0.0, 1.0, 0.0]),
        "face_closeup": ([0.0, 1.56, 0.85], [0.0, 1.52, 0.0]),
        "hair_closeup": ([0.45, 1.65, 0.95], [0.0, 1.58, 0.0]),
    }
    if preset in presets:
        return presets[preset]
    return data.get("cameraEye") or [0.0, 1.4, 2.6], data.get("cameraTarget") or [0.0, 1.0, 0.0]


def _export_rt_to_image(world, rt, shot_out, warnings, fmt="png"):
    os.makedirs(os.path.dirname(shot_out), exist_ok=True)
    if os.path.isfile(shot_out):
        try:
            os.remove(shot_out)
        except Exception:
            pass

    if hasattr(unreal, "ImageWriteBlueprintLibrary") and hasattr(unreal, "ImageWriteOptions"):
        try:
            opts = unreal.ImageWriteOptions()
            if fmt.lower() in ("jpg", "jpeg") and hasattr(unreal.DesiredImageFormat, "JPG"):
                opts.format = unreal.DesiredImageFormat.JPG
            else:
                opts.format = unreal.DesiredImageFormat.PNG
            opts.overwrite_file = True
            opts.async_ = False
            opts.compression_quality = 95
            unreal.ImageWriteBlueprintLibrary.export_to_disk(rt, shot_out, opts)
            if os.path.isfile(shot_out) and os.path.getsize(shot_out) > 1024:
                return "ImageWriteBlueprintLibrary.export_to_disk"
        except Exception as exc:
            warnings.append(f"ImageWriteBlueprintLibrary.export_to_disk failed: {exc}")

    if hasattr(unreal, "RenderingLibrary") and hasattr(unreal.RenderingLibrary, "export_render_target"):
        try:
            out_dir = os.path.dirname(shot_out)
            out_name = os.path.basename(shot_out)
            unreal.RenderingLibrary.export_render_target(world, rt, out_dir, out_name)
            if os.path.isfile(shot_out) and os.path.getsize(shot_out) > 1024:
                return "RenderingLibrary.export_render_target"
        except Exception as exc:
            warnings.append(f"RenderingLibrary.export_render_target failed: {exc}")

    return None


def _export_rt_to_png(world, rt, shot_out, warnings):
    return _export_rt_to_image(world, rt, shot_out, warnings, fmt="png")


def capture_shots(data, spawned_cameras, bundle_dir, seq_actor_records=None, fill_actor=None):
    report = {"captureMethod": "None", "shots": [], "warnings": [], "verifiedOnDisk": False, "framesRendered": 0, "framesDir": None, "fps": 0}
    if unreal is None:
        return report

    shots = data.get("shots") or []
    out_img = data.get("outputImagePath") or os.path.join(bundle_dir, "ue54_render.png")
    if not shots:
        shots = [{"name": "default", "outputPath": out_img}]

    width = int(data.get("width") or 1280)
    height = int(data.get("height") or 720)
    world = _get_editor_world()
    editor_actor = unreal.get_editor_subsystem(unreal.EditorActorSubsystem)

    if world is not None and hasattr(unreal, "SceneCapture2D") and hasattr(unreal, "RenderingLibrary"):
        rt_fmt = getattr(unreal.TextureRenderTargetFormat, "RTF_RGBA8_SRGB", unreal.TextureRenderTargetFormat.RTF_RGBA8)
        rt = unreal.RenderingLibrary.create_render_target2d(world, width, height, rt_fmt)
        cap_actor = editor_actor.spawn_actor_from_class(unreal.SceneCapture2D, unreal.Vector(0, 0, 0), unreal.Rotator(0, 0, 0))
        try:
            comp = cap_actor.capture_component2d
            if hasattr(unreal, "SceneCaptureSource") and hasattr(unreal.SceneCaptureSource, "SCS_FINAL_COLOR_LDR"):
                comp.set_editor_property("capture_source", unreal.SceneCaptureSource.SCS_FINAL_COLOR_LDR)
            comp.set_editor_property("capture_every_frame", False)
            comp.set_editor_property("capture_on_movement", False)
            comp.set_editor_property("texture_target", rt)
            try:
                ps = comp.get_editor_property("post_process_settings")
                if ps is not None:
                    ps.set_editor_property("override_auto_exposure_min_brightness", True)
                    ps.set_editor_property("auto_exposure_min_brightness", 0.2)
                    ps.set_editor_property("override_auto_exposure_max_brightness", True)
                    ps.set_editor_property("auto_exposure_max_brightness", 2.0)
                    ps.set_editor_property("override_auto_exposure_bias", True)
                    ps.set_editor_property("auto_exposure_bias", 0.2)
                    ps.set_editor_property("override_bloom_intensity", True)
                    ps.set_editor_property("bloom_intensity", 0.2)
                    ps.set_editor_property("override_bloom_threshold", True)
                    ps.set_editor_property("bloom_threshold", 2.0)
                    comp.set_editor_property("post_process_settings", ps)
            except Exception:
                pass

            seq_tl = ((data.get("scene") or {}).get("engineExtensions") or {}).get("sequenceTimeline")
            if data.get("renderVideo") and seq_tl and seq_tl.get("cameraFrames"):
                cam_frames = seq_tl["cameraFrames"]
                actor_frames = seq_tl.get("actorFrames") or {}
                fps = float(seq_tl.get("fps") or 30.0)
                frames_dir = os.path.join(bundle_dir, "frames")
                os.makedirs(frames_dir, exist_ok=True)
                for stale_name in os.listdir(frames_dir):
                    if stale_name.startswith("frame_") and (stale_name.endswith(".png") or stale_name.endswith(".jpg")):
                        try:
                            os.remove(os.path.join(frames_dir, stale_name))
                        except Exception:
                            pass
                actor_by_seq_key = {}
                for rec_actor, rec_node, rec_anim in (seq_actor_records or []):
                    sk = ((rec_node.get("engineExtensions") or {}).get("seqNodeKey"))
                    if sk:
                        actor_by_seq_key.setdefault(sk, []).append((rec_actor, rec_anim))

                use_jpg = len(cam_frames) > 300
                frame_ext = "jpg" if use_jpg else "png"
                mid_idx = len(cam_frames) // 2
                rendered_paths = []
                for idx, cf in enumerate(cam_frames):
                    c_pos = canonical_to_ue54_cm(cf.get("pos") or [0, 1.5, -2.5])
                    c_rot = canonical_quat_to_ue54_rotator(cf.get("rot") or [0, 0, 0, 1])
                    cap_actor.set_actor_location(unreal.Vector(c_pos[0], c_pos[1], c_pos[2]), False, False)
                    cap_actor.set_actor_rotation(unreal.Rotator(pitch=c_rot[0], yaw=c_rot[1], roll=c_rot[2]), False)
                    comp.set_editor_property("fov_angle", float(cf.get("fov") or 40.0))
                    if fill_actor is not None:
                        try:
                            fill_actor.set_actor_location(unreal.Vector(c_pos[0], c_pos[1], c_pos[2] + 200.0), False, False)
                        except Exception:
                            pass

                    for sk, rec_list in actor_by_seq_key.items():
                        flist = actor_frames.get(sk)
                        if flist is None:
                            continue
                        af = flist[idx] if idx < len(flist) else None
                        vis = bool(af and af.get("visible", True))
                        for rec_actor, rec_anim in rec_list:
                            try:
                                rec_actor.set_actor_hidden_in_game(not vis)
                                if hasattr(rec_actor, "set_is_temporarily_hidden_in_editor"):
                                    rec_actor.set_is_temporarily_hidden_in_editor(not vis)
                                for cname in ("skeletal_mesh_component", "static_mesh_component"):
                                    mcomp = getattr(rec_actor, cname, None)
                                    if mcomp is not None and hasattr(mcomp, "set_visibility"):
                                        mcomp.set_visibility(vis, True)
                            except Exception:
                                pass
                            if not vis or not af:
                                continue
                            ap = canonical_to_ue54_cm(af.get("pos") or [0, 0, 0])
                            ar = canonical_quat_to_ue54_rotator(af.get("rot") or [0, 0, 0, 1])
                            ascl = af.get("scale") or [1, 1, 1]
                            at = float(af.get("animTime", -1.0))
                            rec_actor.set_actor_location(unreal.Vector(ap[0], ap[1], ap[2]), False, False)
                            rec_actor.set_actor_rotation(unreal.Rotator(pitch=ar[0], yaw=ar[1], roll=ar[2]), False)
                            rec_actor.set_actor_scale3d(unreal.Vector(ascl[0] or 1.0, ascl[2] or 1.0, ascl[1] or 1.0))
                            if rec_anim is not None and at >= 0.0 and hasattr(rec_actor, "skeletal_mesh_component"):
                                try:
                                    skc = rec_actor.skeletal_mesh_component
                                    if hasattr(skc, "override_animation_data"):
                                        skc.override_animation_data(rec_anim, is_looping=False, is_playing=False, position=at, play_rate=0.0)
                                    else:
                                        skc.set_position(at, False)
                                except Exception:
                                    pass

                    if idx == 0:
                        comp.capture_scene()
                    comp.capture_scene()
                    frame_file = os.path.join(frames_dir, f"frame_{idx:05d}.{frame_ext}")
                    _export_rt_to_image(world, rt, frame_file, report["warnings"], fmt=frame_ext)
                    if os.path.isfile(frame_file) and os.path.getsize(frame_file) > 1024:
                        rendered_paths.append(frame_file)
                    if idx == mid_idx:
                        os.makedirs(os.path.dirname(out_img), exist_ok=True)
                        _export_rt_to_image(world, rt, out_img, report["warnings"], fmt="png")
                    if (idx + 1) % 250 == 0 or (idx + 1) == len(cam_frames):
                        print(f"[DEDUCER UE5.4] Video capture progress: {idx + 1}/{len(cam_frames)}")

                if rendered_paths and not os.path.isfile(out_img):
                    import shutil
                    os.makedirs(os.path.dirname(out_img), exist_ok=True)
                    shutil.copyfile(rendered_paths[len(rendered_paths) // 2], out_img)
                report["framesDir"] = frames_dir
                report["framesRendered"] = len(rendered_paths)
                report["fps"] = fps
                report["captureMethod"] = "SceneCapture2D+VideoFrames"
                report["verifiedOnDisk"] = len(rendered_paths) > 0 and os.path.isfile(out_img)
                report["shots"].append({
                    "name": "video",
                    "outputPath": out_img,
                    "mode": "SceneCapture2D+VideoFrames",
                    "verifiedOnDisk": report["verifiedOnDisk"],
                    "fileSizeBytes": os.path.getsize(out_img) if os.path.isfile(out_img) else 0,
                })
                return report

            all_ok = True
            method_used = "SceneCapture2D"
            for idx, shot in enumerate(shots):
                shot_out = shot.get("outputPath") or out_img
                cam = spawned_cameras[min(idx, len(spawned_cameras) - 1)] if spawned_cameras else None
                if cam is not None:
                    cap_actor.set_actor_location(cam.get_actor_location(), False, False)
                    cap_actor.set_actor_rotation(cam.get_actor_rotation(), False)
                    try:
                        cine_comp = cam.get_cine_camera_component()
                        fov = float(cine_comp.get_editor_property("field_of_view") or 45.0)
                        comp.set_editor_property("fov_angle", fov)
                    except Exception:
                        comp.set_editor_property("fov_angle", float(data.get("cameraFovDeg") or 45.0))
                else:
                    shot_eye, shot_tgt = _resolve_shot_eye_target(shot, data)
                    eye_cm = canonical_to_ue54_cm(shot_eye)
                    tgt_cm = canonical_to_ue54_cm(shot_tgt)
                    eye_v = unreal.Vector(eye_cm[0], eye_cm[1], eye_cm[2])
                    tgt_v = unreal.Vector(tgt_cm[0], tgt_cm[1], tgt_cm[2])
                    rot = unreal.MathLibrary.find_look_at_rotation(eye_v, tgt_v) if hasattr(unreal, "MathLibrary") else unreal.Rotator(0, 0, 0)
                    cap_actor.set_actor_location(eye_v, False, False)
                    cap_actor.set_actor_rotation(rot, False)
                    comp.set_editor_property("fov_angle", float(shot.get("fovDeg") or data.get("cameraFovDeg") or 45.0))

                comp.capture_scene()
                comp.capture_scene()
                export_mode = _export_rt_to_png(world, rt, shot_out, report["warnings"])
                ok = os.path.isfile(shot_out) and os.path.getsize(shot_out) > 1024
                size_bytes = os.path.getsize(shot_out) if os.path.isfile(shot_out) else 0
                if not ok:
                    all_ok = False
                if export_mode:
                    method_used = f"SceneCapture2D+{export_mode}"
                report["shots"].append({
                    "name": shot.get("name", f"shot_{idx}"),
                    "outputPath": shot_out,
                    "mode": method_used,
                    "verifiedOnDisk": ok,
                    "fileSizeBytes": size_bytes,
                })
            report["captureMethod"] = method_used
            report["verifiedOnDisk"] = all_ok and len(report["shots"]) > 0
            return report
        finally:
            try:
                editor_actor.destroy_actor(cap_actor)
            except Exception:
                pass
    else:
        report["warnings"].append("SceneCapture2D or RenderingLibrary unavailable in this UE environment.")
    return report


def spawn_lights(scene, editor_actor):
    lights = scene.get("lights") or []
    spawned = 0
    has_directional = False
    has_skylight = False
    for l in lights:
        ltype = (l.get("kind") or l.get("lightType") or "directional").lower()
        if ltype == "directional":
            if has_directional:
                continue
            has_directional = True
        if ltype == "skylight":
            if has_skylight:
                continue
            has_skylight = True
        tr = l.get("transform") or {}
        np = canonical_to_ue54_cm(tr.get("positionMetersYUp") or l.get("positionMetersYUp") or [0.0, 2.5, 0.0])
        rot = canonical_quat_to_ue54_rotator(tr.get("rotationQuatYUp") or l.get("rotationQuatYUp") or [0.0, 0.0, 0.0, 1.0])
        if ltype == "directional" and abs(rot[0]) < 2.0 and abs(rot[1]) < 2.0 and abs(rot[2]) < 2.0:
            rot = (-38.0, -115.0, 0.0)
        loc = unreal.Vector(np[0], np[1], np[2])
        ue_rot = unreal.Rotator(pitch=rot[0], yaw=rot[1], roll=rot[2])
        cls = {
            "directional": getattr(unreal, "DirectionalLight", None),
            "point": getattr(unreal, "PointLight", None),
            "spot": getattr(unreal, "SpotLight", None),
            "skylight": getattr(unreal, "SkyLight", None),
        }.get(ltype, getattr(unreal, "PointLight", None))
        if cls is None:
            continue
        actor = editor_actor.spawn_actor_from_class(cls, loc, ue_rot)
        if actor:
            comp = getattr(actor, "light_component", None)
            if comp:
                if hasattr(comp, "set_mobility") and hasattr(unreal, "ComponentMobility"):
                    try:
                        comp.set_mobility(unreal.ComponentMobility.MOVABLE)
                    except Exception:
                        pass
                base_intensity = float(l.get("intensity") or 8.0)
                if ltype == "directional":
                    base_intensity = min(max(base_intensity, 6.0), 10.0)
                    try:
                        comp.set_editor_property("atmosphere_sun_light", True)
                    except Exception:
                        pass
                comp.set_intensity(base_intensity)
                col = l.get("colorRgb") or l.get("color") or [1.0, 1.0, 1.0]
                if hasattr(unreal, "LinearColor"):
                    comp.set_light_color(unreal.LinearColor(float(col[0]), float(col[1]), float(col[2]), 1.0))
            spawned += 1
    return spawned, has_directional, has_skylight


def _compute_auto_camera_frame(char_positions, actor_positions, scene):
    pts = char_positions if char_positions else actor_positions
    if pts:
        cx = sum(p[0] for p in pts) / len(pts)
        cy = sum(p[1] for p in pts) / len(pts)
        cz = sum(p[2] for p in pts) / len(pts)
        tgt = unreal.Vector(cx, cy, cz + (90.0 if char_positions else 0.0))
        eye = unreal.Vector(cx + 220.0, cy - 320.0, cz + 170.0)
        return eye, tgt
    bmin = scene.get("boundsMin")
    bmax = scene.get("boundsMax")
    if bmin and bmax and len(bmin) >= 3 and len(bmax) >= 3:
        cmin = canonical_to_ue54_cm(bmin)
        cmax = canonical_to_ue54_cm(bmax)
        cx = 0.5 * (cmin[0] + cmax[0])
        cy = 0.5 * (cmin[1] + cmax[1])
        cz = 0.5 * (cmin[2] + cmax[2])
        span = max(200.0, math.hypot(cmax[0] - cmin[0], cmax[1] - cmin[1]) * 0.45)
        return unreal.Vector(cx + span * 0.65, cy - span * 0.85, cz + span * 0.45), unreal.Vector(cx, cy, cz)
    return unreal.Vector(250.0, -350.0, 180.0), unreal.Vector(0.0, 0.0, 90.0)


def spawn_scene(data, bundle_dir, manifest_dir=None):
    scene = data["scene"]
    if unreal is None:
        print(f"[DEDUCER UE5.4 DryRun] Schema={data.get('schema')} Nodes={len(scene['nodes'])} Geometries={len(scene['geometries'])} Materials={len(scene['materials'])}")
        return {"dryRun": True}

    req_id = re.sub(r"[^A-Za-z0-9_]", "_", str(data.get("requestId") or "scene"))[:32] or "scene"
    level_pkg = f"/Game/DeducerImport/Maps/DeducerScene_{req_id}"
    if unreal.EditorAssetLibrary.does_asset_exist(level_pkg):
        try:
            unreal.EditorAssetLibrary.delete_asset(level_pkg)
        except Exception:
            pass
    level_sub = unreal.get_editor_subsystem(unreal.LevelEditorSubsystem) if hasattr(unreal, "get_editor_subsystem") and hasattr(unreal, "LevelEditorSubsystem") else None
    if level_sub is not None and hasattr(level_sub, "new_level"):
        level_sub.new_level(level_pkg)
    elif hasattr(unreal, "EditorLevelLibrary") and hasattr(unreal.EditorLevelLibrary, "new_level"):
        unreal.EditorLevelLibrary.new_level(level_pkg)

    force_reimport = bool(data.get("forceReimport", False))
    masters, master_rebuilt = ensure_master_materials()
    tex_map = import_textures(bundle_dir, scene.get("textures", []), force_reimport=force_reimport)
    import_batch_limit = int(os.environ.get("DEDUCER_UE54_IMPORT_BATCH_LIMIT") or "0")
    mesh_map, anim_map, batch_incomplete, newly_imported = import_meshes(bundle_dir, scene.get("geometries", []), force_reimport=force_reimport, batch_limit=import_batch_limit)
    if batch_incomplete:
        print(f"[DEDUCER UE5.4] Import batch limit ({import_batch_limit}) reached after importing {newly_imported} meshes; saving and exiting cleanly for next batch...")
        batch_summary = {
            "schema": data.get("schema"),
            "importBatchIncomplete": True,
            "newlyImported": newly_imported,
            "masterMaterialsRebuilt": bool(master_rebuilt),
        }
        for out_dir in {d for d in (bundle_dir, manifest_dir) if d}:
            report_path = os.path.join(out_dir, "ue54_capture_report.json")
            try:
                with open(report_path, "w", encoding="utf-8") as rf:
                    json.dump(batch_summary, rf, indent=2)
            except Exception:
                pass
        try:
            unreal.SystemLibrary.quit_editor()
        except Exception:
            pass
        return batch_summary
    mat_map = reconstruct_materials(scene.get("materials", []), tex_map, masters, master_rebuilt=master_rebuilt)
    bound_slots = assign_materials_to_meshes(mesh_map, mat_map)

    editor_actor = unreal.get_editor_subsystem(unreal.EditorActorSubsystem)
    # Remove OpenWorld template lighting/volumes (and template floor/landscape for world/sequence scenes)
    has_env_nodes = len(scene.get("nodes", [])) > 10
    try:
        for existing_actor in list(editor_actor.get_all_level_actors()):
            cls_name = existing_actor.get_class().get_name() if hasattr(existing_actor, "get_class") else ""
            lbl = existing_actor.get_actor_label() if hasattr(existing_actor, "get_actor_label") else ""
            if cls_name in ("DirectionalLight", "SkyLight", "SkyAtmosphere", "ExponentialHeightFog", "PostProcessVolume"):
                editor_actor.destroy_actor(existing_actor)
            elif has_env_nodes and (cls_name in ("Landscape", "LandscapeStreamingProxy") or "Floor" in lbl or "SM_Plane" in lbl):
                editor_actor.destroy_actor(existing_actor)
    except Exception:
        pass
    root_skeletal_actor = None
    socket_attachments = 0
    socket_warnings = []
    actor_positions = []
    char_positions = []
    spawned_actors = 0
    seq_actor_records = []

    for node in scene.get("nodes", []):
        mesh_id = node.get("meshId")
        mesh_asset = mesh_map.get(mesh_id)
        if mesh_asset is None:
            continue
        tr = node["transform"]
        inst_list = node.get("instanceTransforms") or []
        if inst_list and isinstance(mesh_asset, unreal.StaticMesh):
            for idx_i, itr in enumerate(inst_list[:64]):
                np = itr.get("nativePosition") or canonical_to_ue54_cm(itr["positionMetersYUp"])
                rot = canonical_quat_to_ue54_rotator(itr["rotationQuatYUp"])
                sy = itr.get("scaleYUp") or [1.0, 1.0, 1.0]
                ns = itr.get("nativeScale") or [sy[0], sy[2], sy[1]]
                actor = editor_actor.spawn_actor_from_class(
                    unreal.StaticMeshActor,
                    unreal.Vector(np[0], np[1], np[2]),
                    unreal.Rotator(pitch=rot[0], yaw=rot[1], roll=rot[2]),
                )
                if actor:
                    actor.set_actor_label(f"{str(node.get('name') or mesh_id)[:48]}_{idx_i}")
                    actor.set_actor_scale3d(unreal.Vector(ns[0] or 1.0, ns[1] or 1.0, ns[2] or 1.0))
                    actor.static_mesh_component.set_static_mesh(mesh_asset)
                    _apply_node_material_overrides(actor.static_mesh_component, node, mat_map)
                    actor_positions.append((np[0], np[1], np[2]))
                    spawned_actors += 1
        else:
            np = tr.get("nativePosition") or canonical_to_ue54_cm(tr["positionMetersYUp"])
            rot = canonical_quat_to_ue54_rotator(tr["rotationQuatYUp"])
            sy = tr.get("scaleYUp") or [1.0, 1.0, 1.0]
            ns = tr.get("nativeScale") or [sy[0], sy[2], sy[1]]
            loc = unreal.Vector(np[0], np[1], np[2])
            ue_rot = unreal.Rotator(pitch=rot[0], yaw=rot[1], roll=rot[2])
            ue_scale = unreal.Vector(ns[0] or 1.0, ns[1] or 1.0, ns[2] or 1.0)
            if isinstance(mesh_asset, unreal.SkeletalMesh):
                actor = editor_actor.spawn_actor_from_class(unreal.SkeletalMeshActor, loc, ue_rot)
                if actor:
                    actor.set_actor_label(str(node.get("name") or mesh_id)[:64])
                    actor.set_actor_scale3d(ue_scale)
                    skc = actor.skeletal_mesh_component
                    skc.set_skeletal_mesh_asset(mesh_asset)
                    if hasattr(skc, "set_bounds_scale"):
                        try:
                            skc.set_bounds_scale(500.0)
                        except Exception:
                            pass
                    if hasattr(unreal, "VisibilityBasedAnimTickOption"):
                        try:
                            skc.set_editor_property("visibility_based_anim_tick_option", unreal.VisibilityBasedAnimTickOption.ALWAYS_TICK_POSE_AND_REFRESH_BONES)
                        except Exception:
                            pass
                    if hasattr(skc, "set_update_animation_in_editor"):
                        try:
                            skc.set_update_animation_in_editor(True)
                        except Exception:
                            pass
                    _apply_node_material_overrides(skc, node, mat_map)
                    anim_seq = anim_map.get(mesh_id)
                    if anim_seq is not None:
                        try:
                            anim_t = float((node.get("engineExtensions") or {}).get("animLocalTime") or 0.0)
                            if hasattr(skc, "override_animation_data"):
                                skc.override_animation_data(anim_seq, is_looping=False, is_playing=False, position=anim_t, play_rate=0.0)
                            elif hasattr(skc, "set_animation"):
                                if hasattr(unreal, "AnimationMode"):
                                    skc.set_animation_mode(unreal.AnimationMode.ANIMATION_SINGLE_NODE)
                                skc.set_animation(anim_seq)
                                skc.set_position(anim_t, False)
                        except Exception:
                            pass
                    seq_actor_records.append((actor, node, anim_seq))
                    char_positions.append((np[0], np[1], np[2]))
                    actor_positions.append((np[0], np[1], np[2]))
                    spawned_actors += 1
                    if root_skeletal_actor is None and (node.get("componentClass") == "body" or "Body" in node.get("name", "")):
                        root_skeletal_actor = actor
                    attach_socket = (node.get("engineExtensions") or {}).get("attachSocket")
                    if attach_socket and root_skeletal_actor is not None and actor is not root_skeletal_actor:
                        try:
                            actor.attach_to_component(
                                root_skeletal_actor.skeletal_mesh_component,
                                unreal.Name(attach_socket),
                                unreal.AttachmentRule.SNAP_TO_TARGET,
                                unreal.AttachmentRule.SNAP_TO_TARGET,
                                unreal.AttachmentRule.KEEP_WORLD,
                                False,
                            )
                            socket_attachments += 1
                        except Exception as exc:
                            socket_warnings.append(f"Socket attach '{attach_socket}' on {node.get('name')} fell back to resolved transform: {exc}")
            elif isinstance(mesh_asset, unreal.StaticMesh):
                actor = editor_actor.spawn_actor_from_class(unreal.StaticMeshActor, loc, ue_rot)
                if actor:
                    actor.set_actor_label(str(node.get("name") or mesh_id)[:64])
                    actor.set_actor_scale3d(ue_scale)
                    actor.static_mesh_component.set_static_mesh(mesh_asset)
                    _apply_node_material_overrides(actor.static_mesh_component, node, mat_map)
                    if node.get("layer") == "sequence":
                        char_positions.append((np[0], np[1], np[2]))
                        seq_actor_records.append((actor, node, None))
                    actor_positions.append((np[0], np[1], np[2]))
                    spawned_actors += 1

    # Configure deterministic CineCameraActor shots with look-at rotation
    spawned_cameras = []
    for c_idx, cam_meta in enumerate(scene.get("cameras") or []):
        tr = cam_meta.get("transform") or {}
        np = tr.get("nativePosition") or canonical_to_ue54_cm(tr.get("positionMetersYUp") or [0, 1.5, -2.5])
        rot = canonical_quat_to_ue54_rotator(tr.get("rotationQuatYUp") or [0, 0, 0, 1])
        cam = editor_actor.spawn_actor_from_class(unreal.CineCameraActor, unreal.Vector(np[0], np[1], np[2]), unreal.Rotator(pitch=rot[0], yaw=rot[1], roll=rot[2]))
        if cam:
            cam.set_actor_label(f"SeqCam_{cam_meta.get('name', c_idx)}"[:64])
            fov = cam_meta.get("horizontalFovDegrees") or cam_meta.get("fovDeg")
            if fov:
                try:
                    cam.get_cine_camera_component().set_field_of_view(float(fov))
                except Exception:
                    pass
            spawned_cameras.append(cam)

    shots = data.get("shots") or []
    if not shots and not spawned_cameras and (data.get("cameraEye") or data.get("cameraTarget")):
        shots = [{"name": "default", "eye": data.get("cameraEye") or [0, 1.5, -2.5], "target": data.get("cameraTarget") or [0, 1.0, 0]}]

    for shot in shots:
        shot_eye, shot_tgt = _resolve_shot_eye_target(shot, data)
        eye_cm = canonical_to_ue54_cm(shot_eye)
        tgt_cm = canonical_to_ue54_cm(shot_tgt)
        eye_v = unreal.Vector(eye_cm[0], eye_cm[1], eye_cm[2])
        tgt_v = unreal.Vector(tgt_cm[0], tgt_cm[1], tgt_cm[2])
        cam_rot = unreal.MathLibrary.find_look_at_rotation(eye_v, tgt_v) if hasattr(unreal, "MathLibrary") else unreal.Rotator(0, 0, 0)
        cam = editor_actor.spawn_actor_from_class(unreal.CineCameraActor, eye_v, cam_rot)
        if cam:
            cam.set_actor_label(f"Cam_{shot.get('name', 'default')}"[:64])
            if shot.get("fovDeg"):
                try:
                    cam.get_cine_camera_component().set_field_of_view(float(shot["fovDeg"]))
                except Exception:
                    pass
            spawned_cameras.append(cam)

    if not spawned_cameras:
        eye_v, tgt_v = _compute_auto_camera_frame(char_positions, actor_positions, scene)
        cam_rot = unreal.MathLibrary.find_look_at_rotation(eye_v, tgt_v) if hasattr(unreal, "MathLibrary") else unreal.Rotator(0, 0, 0)
        cam = editor_actor.spawn_actor_from_class(unreal.CineCameraActor, eye_v, cam_rot)
        if cam:
            cam.set_actor_label("DeducerAutoCam")
            spawned_cameras.append(cam)

    if hasattr(unreal, "SkyAtmosphere"):
        try:
            editor_actor.spawn_actor_from_class(unreal.SkyAtmosphere, unreal.Vector(0, 0, 0), unreal.Rotator(0, 0, 0))
        except Exception:
            pass

    lights_spawned, has_directional, has_skylight = spawn_lights(scene, editor_actor)
    if not has_directional and hasattr(unreal, "DirectionalLight"):
        key = editor_actor.spawn_actor_from_class(unreal.DirectionalLight, unreal.Vector(200, 400, 400), unreal.Rotator(pitch=-35.0, yaw=-115.0, roll=0.0))
        if key and getattr(key, "light_component", None):
            if hasattr(key.light_component, "set_mobility") and hasattr(unreal, "ComponentMobility"):
                try:
                    key.light_component.set_mobility(unreal.ComponentMobility.MOVABLE)
                except Exception:
                    pass
            key.light_component.set_intensity(7.0)
            try:
                key.light_component.set_editor_property("atmosphere_sun_light", True)
            except Exception:
                pass
            lights_spawned += 1

    if not has_skylight and hasattr(unreal, "SkyLight"):
        sky = editor_actor.spawn_actor_from_class(unreal.SkyLight, unreal.Vector(0, 0, 300), unreal.Rotator(0, 0, 0))
        if sky and getattr(sky, "light_component", None):
            if hasattr(sky.light_component, "set_mobility") and hasattr(unreal, "ComponentMobility"):
                try:
                    sky.light_component.set_mobility(unreal.ComponentMobility.MOVABLE)
                except Exception:
                    pass
            sky.light_component.set_intensity(1.2)
            try:
                sky.light_component.set_editor_property("real_time_capture", False)
                if hasattr(sky.light_component, "set_editor_property"):
                    try:
                        sky.light_component.set_editor_property("lower_hemisphere_is_black", False)
                    except Exception:
                        pass
                if hasattr(sky.light_component, "recapture_sky"):
                    sky.light_component.recapture_sky()
            except Exception:
                pass
            lights_spawned += 1

    fill_actor = None
    if hasattr(unreal, "PointLight"):
        fill_loc = unreal.Vector(0.0, 0.0, 400.0)
        if spawned_cameras:
            c0 = spawned_cameras[0].get_actor_location()
            fill_loc = unreal.Vector(c0.x, c0.y, c0.z + 250.0)
        fill = editor_actor.spawn_actor_from_class(unreal.PointLight, fill_loc, unreal.Rotator(0, 0, 0))
        if fill and getattr(fill, "light_component", None):
            fill_actor = fill
            lc = fill.light_component
            if hasattr(lc, "set_mobility") and hasattr(unreal, "ComponentMobility"):
                try:
                    lc.set_mobility(unreal.ComponentMobility.MOVABLE)
                except Exception:
                    pass
            try:
                lc.set_editor_property("cast_shadows", False)
            except Exception:
                pass
            try:
                lc.set_editor_property("use_inverse_squared_falloff", False)
            except Exception:
                pass
            try:
                lc.set_editor_property("attenuation_radius", 100000.0)
            except Exception:
                pass
            lc.set_intensity(1.6)
            if hasattr(unreal, "LinearColor"):
                lc.set_light_color(unreal.LinearColor(1.0, 0.96, 0.90, 1.0))
            fill.set_actor_label("DeducerSoftFill")
            lights_spawned += 1

    if hasattr(unreal, "ExponentialHeightFog"):
        try:
            fog = editor_actor.spawn_actor_from_class(unreal.ExponentialHeightFog, unreal.Vector(0, 0, 0), unreal.Rotator(0, 0, 0))
            if fog and getattr(fog, "component", None):
                fog.component.set_editor_property("fog_density", 0.002)
                fog.component.set_editor_property("volumetric_fog", False)
        except Exception:
            pass

    if hasattr(unreal, "PostProcessVolume"):
        try:
            ppv = editor_actor.spawn_actor_from_class(unreal.PostProcessVolume, unreal.Vector(0, 0, 0), unreal.Rotator(0, 0, 0))
            if ppv:
                ppv.set_editor_property("unbound", True)
                settings = ppv.get_editor_property("settings")
                if settings:
                    settings.set_editor_property("override_bloom_intensity", True)
                    settings.set_editor_property("bloom_intensity", 0.2)
                    settings.set_editor_property("override_bloom_threshold", True)
                    settings.set_editor_property("bloom_threshold", 2.0)
                    settings.set_editor_property("override_auto_exposure_min_brightness", True)
                    settings.set_editor_property("auto_exposure_min_brightness", 0.2)
                    settings.set_editor_property("override_auto_exposure_max_brightness", True)
                    settings.set_editor_property("auto_exposure_max_brightness", 2.0)
                    settings.set_editor_property("override_auto_exposure_bias", True)
                    settings.set_editor_property("auto_exposure_bias", 0.2)
        except Exception:
            pass

    saved_sequence_path = None
    seq_tl = (scene.get("engineExtensions") or {}).get("sequenceTimeline")
    if (seq_tl or any(a[2] is not None for a in seq_actor_records)) and hasattr(unreal, "LevelSequence") and hasattr(unreal, "LevelSequenceFactoryNew"):
        try:
            seq_pkg = f"/Game/DeducerImport/Sequences/LS_{req_id}"
            if unreal.EditorAssetLibrary.does_asset_exist(seq_pkg):
                unreal.EditorAssetLibrary.delete_asset(seq_pkg)
            ls = unreal.AssetToolsHelpers.get_asset_tools().create_asset(f"LS_{req_id}", "/Game/DeducerImport/Sequences", unreal.LevelSequence, unreal.LevelSequenceFactoryNew())
            if ls is not None:
                fps_val = int(round(float((seq_tl or {}).get("fps") or 30)))
                ls.set_display_rate(unreal.FrameRate(fps_val, 1))
                frame_cnt = int((seq_tl or {}).get("frameCount") or max(fps_val * 5, 150))
                ls.set_playback_start(0)
                ls.set_playback_end(frame_cnt)
                for rec_actor, rec_node, rec_anim in seq_actor_records:
                    try:
                        b = ls.add_possessable(rec_actor)
                        if rec_anim is not None and hasattr(unreal, "MovieSceneSkeletalAnimationTrack"):
                            tr = b.add_track(unreal.MovieSceneSkeletalAnimationTrack)
                            sec = tr.add_section()
                            sec.set_range(0, frame_cnt)
                            sec.params.animation = rec_anim
                    except Exception:
                        pass
                if spawned_cameras:
                    try:
                        cb = ls.add_possessable(spawned_cameras[0])
                        if hasattr(unreal, "MovieSceneCameraCutTrack"):
                            cut_tr = ls.add_master_track(unreal.MovieSceneCameraCutTrack)
                            cut_sec = cut_tr.add_section()
                            cut_sec.set_range(0, frame_cnt)
                    except Exception:
                        pass
                unreal.EditorAssetLibrary.save_loaded_asset(ls)
                saved_sequence_path = seq_pkg
        except Exception:
            pass

    saved_level_path = None
    save_warnings = []
    try:
        if level_sub is not None and hasattr(level_sub, "save_current_level"):
            level_sub.save_current_level()
        elif hasattr(unreal, "EditorLevelLibrary") and hasattr(unreal.EditorLevelLibrary, "save_current_level"):
            unreal.EditorLevelLibrary.save_current_level()

        world = _get_editor_world()
        if world is not None and not unreal.EditorAssetLibrary.does_asset_exist(level_pkg):
            if hasattr(unreal, "EditorLoadingAndSavingUtils"):
                unreal.EditorLoadingAndSavingUtils.save_map(world, level_pkg)

        unreal.EditorAssetLibrary.save_directory("/Game/DeducerImport", only_if_is_dirty=True, recursive=True)
        content_dir = unreal.Paths.project_content_dir()
        umap_disk = os.path.join(content_dir, "DeducerImport", "Maps", f"DeducerScene_{req_id}.umap")
        if os.path.isfile(umap_disk) and os.path.getsize(umap_disk) > 1024:
            saved_level_path = level_pkg
        else:
            save_warnings.append(f"Level umap not found or empty on disk: {umap_disk}")
    except Exception as exc:
        save_warnings.append(f"Level save error: {exc}")

    first_cam_pos = None
    first_cam_rot = None
    if spawned_cameras:
        cp = spawned_cameras[0].get_actor_location()
        cr = spawned_cameras[0].get_actor_rotation()
        first_cam_pos = [round(cp.x, 3), round(cp.y, 3), round(cp.z, 3)]
        first_cam_rot = [round(cr.pitch, 3), round(cr.yaw, 3), round(cr.roll, 3)]
    first_pelvis = None
    for rec_actor, _, rec_anim in seq_actor_records:
        if rec_anim is not None and hasattr(rec_actor, "skeletal_mesh_component"):
            try:
                bp = rec_actor.skeletal_mesh_component.get_socket_location(unreal.Name("pelvis"))
                first_pelvis = [round(bp.x, 3), round(bp.y, 3), round(bp.z, 3)]
                break
            except Exception:
                pass
    base_summary = {
        "schema": data.get("schema"),
        "savedLevelPath": saved_level_path,
        "savedSequencePath": saved_sequence_path,
        "masterMaterials": sorted(masters.keys()),
        "masterMaterialsRebuilt": bool(master_rebuilt),
        "texturesImported": len(tex_map),
        "meshesImported": len(mesh_map),
        "actorsSpawned": spawned_actors,
        "materialsReconstructed": len(mat_map),
        "meshMaterialSlotsBound": bound_slots,
        "socketAttachments": socket_attachments,
        "socketWarnings": socket_warnings,
        "lightsSpawned": lights_spawned,
        "camerasSpawned": len(spawned_cameras),
        "firstCameraPosUe": first_cam_pos,
        "firstCameraRotUe": first_cam_rot,
        "firstSkeletalBonePelvisUe": first_pelvis,
    }

    defer_capture = os.environ.get("DEDUCER_UE54_DEFER_CAPTURE") == "1" and hasattr(unreal, "register_slate_post_tick_callback")
    if not defer_capture:
        capture_report = capture_shots(data, spawned_cameras, bundle_dir, seq_actor_records, fill_actor=fill_actor)
        capture_report["warnings"].extend(save_warnings)
        return _finalize_and_write_report(bundle_dir, manifest_dir, capture_report, base_summary)

    _warmup_scene_capture(data, spawned_cameras)
    state = {"ticks": 0, "quiet_ticks": 0, "t0": time.monotonic(), "last_check": 0.0, "workers": True, "warmed2": False, "done": False}
    handle_box = [None]

    def _on_tick(delta_time):
        if state["done"]:
            return
        state["ticks"] += 1
        now = time.monotonic()
        elapsed = now - state["t0"]
        if state["ticks"] == 12 and not state["warmed2"]:
            state["warmed2"] = True
            _warmup_scene_capture(data, spawned_cameras)
        if state["ticks"] == 5 or (now - state["last_check"]) >= 0.5:
            state["last_check"] = now
            state["workers"] = _has_shader_compile_workers()
        if state["workers"]:
            state["quiet_ticks"] = 0
        else:
            state["quiet_ticks"] += 1
        ready = (state["ticks"] >= 30 and state["quiet_ticks"] >= 20 and elapsed >= 2.5 and not state["workers"]) or elapsed >= 180.0
        if not ready:
            return
        state["done"] = True
        try:
            if handle_box[0] is not None and hasattr(unreal, "unregister_slate_post_tick_callback"):
                unreal.unregister_slate_post_tick_callback(handle_box[0])
        except Exception:
            pass
        try:
            print(f"[DEDUCER UE5.4] Shaders settled after {state['ticks']} ticks ({elapsed:.2f}s); starting capture...")
            capture_report = capture_shots(data, spawned_cameras, bundle_dir, seq_actor_records, fill_actor=fill_actor)
            capture_report["shaderWaitTicks"] = state["ticks"]
            capture_report["shaderWaitSeconds"] = round(elapsed, 2)
            capture_report["warnings"].extend(save_warnings)
            _finalize_and_write_report(bundle_dir, manifest_dir, capture_report, base_summary)
        finally:
            try:
                unreal.SystemLibrary.quit_editor()
            except Exception:
                pass

    handle_box[0] = unreal.register_slate_post_tick_callback(_on_tick)
    return {"deferred": True}


def _has_shader_compile_workers():
    try:
        r = subprocess.run(
            ["tasklist", "/FI", "IMAGENAME eq ShaderCompileWorker.exe", "/NH"],
            capture_output=True, text=True, timeout=5,
            creationflags=0x08000000 if os.name == "nt" else 0,
        )
        return "ShaderCompileWorker.exe" in (r.stdout or "")
    except Exception:
        return False


def _warmup_scene_capture(data, spawned_cameras):
    if unreal is None:
        return
    world = _get_editor_world()
    if world is None or not hasattr(unreal, "SceneCapture2D") or not hasattr(unreal, "RenderingLibrary"):
        return
    editor_actor = unreal.get_editor_subsystem(unreal.EditorActorSubsystem)
    rt_fmt = getattr(unreal.TextureRenderTargetFormat, "RTF_RGBA8_SRGB", unreal.TextureRenderTargetFormat.RTF_RGBA8)
    rt = unreal.RenderingLibrary.create_render_target2d(world, 128, 128, rt_fmt)
    cap_actor = editor_actor.spawn_actor_from_class(unreal.SceneCapture2D, unreal.Vector(0, 0, 0), unreal.Rotator(0, 0, 0))
    if not cap_actor:
        return
    try:
        comp = cap_actor.capture_component2d
        if hasattr(unreal, "SceneCaptureSource") and hasattr(unreal.SceneCaptureSource, "SCS_FINAL_COLOR_LDR"):
            comp.set_editor_property("capture_source", unreal.SceneCaptureSource.SCS_FINAL_COLOR_LDR)
        comp.set_editor_property("capture_every_frame", False)
        comp.set_editor_property("capture_on_movement", False)
        comp.set_editor_property("texture_target", rt)
        if spawned_cameras:
            cam = spawned_cameras[0]
            cap_actor.set_actor_location(cam.get_actor_location(), False, False)
            cap_actor.set_actor_rotation(cam.get_actor_rotation(), False)
        else:
            eye_cm = canonical_to_ue54_cm(data.get("cameraEye") or [0.0, 1.4, 2.6])
            tgt_cm = canonical_to_ue54_cm(data.get("cameraTarget") or [0.0, 1.0, 0.0])
            eye_v = unreal.Vector(eye_cm[0], eye_cm[1], eye_cm[2])
            tgt_v = unreal.Vector(tgt_cm[0], tgt_cm[1], tgt_cm[2])
            rot = unreal.MathLibrary.find_look_at_rotation(eye_v, tgt_v) if hasattr(unreal, "MathLibrary") else unreal.Rotator(0, 0, 0)
            cap_actor.set_actor_location(eye_v, False, False)
            cap_actor.set_actor_rotation(rot, False)
        comp.capture_scene()
    except Exception:
        pass
    finally:
        try:
            editor_actor.destroy_actor(cap_actor)
        except Exception:
            pass


def _finalize_and_write_report(bundle_dir, manifest_dir, capture_report, base_summary):
    summary = dict(base_summary)
    summary["capture"] = capture_report
    for out_dir in {d for d in (bundle_dir, manifest_dir) if d}:
        report_path = os.path.join(out_dir, "ue54_capture_report.json")
        try:
            with open(report_path, "w", encoding="utf-8") as rf:
                json.dump(summary, rf, indent=2)
        except Exception:
            pass
    return summary


def main():
    manifest = sys.argv[1] if len(sys.argv) > 1 else os.environ.get("DEDUCER_UE54_MANIFEST", "")
    if not manifest:
        candidate = os.path.join(os.path.dirname(os.path.abspath(__file__)), "UnrealSceneManifest.json")
        if os.path.isfile(candidate):
            manifest = candidate
    if not manifest or not os.path.isfile(manifest):
        print(f"[DEDUCER UE5.4] Manifest not found: {manifest}")
        return 1
    data = load_manifest(manifest)
    manifest_dir = os.path.dirname(os.path.abspath(manifest))
    bundle_dir = data.get("bundleDir") or manifest_dir
    spawn_scene(data, bundle_dir, manifest_dir)
    return 0


if __name__ == "__main__":
    rc = main()
    if rc != 0 and os.environ.get("DEDUCER_UE54_DEFER_CAPTURE") != "1":
        raise SystemExit(rc)
