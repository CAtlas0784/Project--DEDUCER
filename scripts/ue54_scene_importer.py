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
import json
import math
import os
import sys

try:
    import unreal  # type: ignore
except ImportError:
    unreal = None


SCHEMA_VERSION = "deducer.ue54.bundle.v2"

MASTER_MATERIALS = {
    "M_Deducer_CharacterToon": {"blend": "MASKED", "two_sided": False},
    "M_Deducer_Hair": {"blend": "MASKED", "two_sided": True},
    "M_Deducer_Eye": {"blend": "TRANSLUCENT", "two_sided": False},
    "M_Deducer_WorldEnv": {"blend": "OPAQUE", "two_sided": False},
}


def canonical_to_ue54_cm(pos_yup_m):
    """Canonical right-handed Y-up meters -> UE5 left-handed Z-up centimeters."""
    x, y, z = float(pos_yup_m[0]), float(pos_yup_m[1]), float(pos_yup_m[2])
    return (x * 100.0, -z * 100.0, y * 100.0)


def canonical_quat_to_ue54_rotator(quat_yup):
    """Canonical Y-up quaternion [x, y, z, w] -> UE5 FRotator (pitch, yaw, roll) in degrees."""
    qx, qy, qz, qw = float(quat_yup[0]), float(quat_yup[1]), float(quat_yup[2]), float(quat_yup[3])
    ux, uy, uz, uw = qx, -qz, qy, qw
    sinr_cosp = 2.0 * (uw * ux + uy * uz)
    cosr_cosp = 1.0 - 2.0 * (ux * ux + uy * uy)
    roll = math.degrees(math.atan2(sinr_cosp, cosr_cosp))

    sinp = 2.0 * (uw * uy - uz * ux)
    pitch = math.degrees(math.copysign(math.pi / 2.0, sinp) if abs(sinp) >= 1.0 else math.asin(sinp))

    siny_cosp = 2.0 * (uw * uz + ux * uy)
    cosy_cosp = 1.0 - 2.0 * (uy * uy + uz * uz)
    yaw = math.degrees(math.atan2(siny_cosp, cosy_cosp))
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
    if profile in ("hair", "fronthair"):
        return "M_Deducer_Hair"
    if profile in ("charactereye", "eyeadditive", "eyecornea", "eyemodulate"):
        return "M_Deducer_Eye"
    if profile.startswith("character"):
        return "M_Deducer_CharacterToon"
    return "M_Deducer_WorldEnv"


def ensure_master_materials(dest_root="/Game/DeducerImport/MasterMaterials"):
    masters = {}
    if unreal is None:
        return masters
    asset_tools = unreal.AssetToolsHelpers.get_asset_tools()
    factory = unreal.MaterialFactoryNew()
    mel = unreal.MaterialEditingLibrary

    for name, cfg in MASTER_MATERIALS.items():
        asset_path = f"{dest_root}/{name}"
        mat = None
        if unreal.EditorAssetLibrary.does_asset_exist(asset_path):
            mat = unreal.EditorAssetLibrary.load_asset(asset_path)
        if not mat:
            mat = asset_tools.create_asset(name, dest_root, unreal.Material, factory)
        if not mat:
            continue

        if cfg["blend"] == "MASKED":
            mat.set_editor_property("blend_mode", unreal.BlendMode.BLEND_MASKED)
        elif cfg["blend"] == "TRANSLUCENT":
            mat.set_editor_property("blend_mode", unreal.BlendMode.BLEND_TRANSLUCENT)
        mat.set_editor_property("two_sided", bool(cfg["two_sided"]))

        # Build clean parameterized graph if empty
        if hasattr(mel, "get_num_material_expressions") and mel.get_num_material_expressions(mat) == 0:
            bc = mel.create_material_expression(mat, unreal.MaterialExpressionTextureSampleParameter2D, -380, -120)
            bc.set_editor_property("parameter_name", "BaseColor")
            mel.connect_material_property(bc, "RGB", unreal.MaterialProperty.MP_BASE_COLOR)

            nrm = mel.create_material_expression(mat, unreal.MaterialExpressionTextureSampleParameter2D, -380, 120)
            nrm.set_editor_property("parameter_name", "Normal")
            mel.connect_material_property(nrm, "RGB", unreal.MaterialProperty.MP_NORMAL)

            orm = mel.create_material_expression(mat, unreal.MaterialExpressionTextureSampleParameter2D, -380, 340)
            orm.set_editor_property("parameter_name", "ORM")
            mel.connect_material_property(orm, "G", unreal.MaterialProperty.MP_ROUGHNESS)

            em = mel.create_material_expression(mat, unreal.MaterialExpressionTextureSampleParameter2D, -380, 540)
            em.set_editor_property("parameter_name", "Emissive")
            mel.connect_material_property(em, "RGB", unreal.MaterialProperty.MP_EMISSIVE_COLOR)

            if cfg["blend"] in ("MASKED", "TRANSLUCENT"):
                op = mel.create_material_expression(mat, unreal.MaterialExpressionTextureSampleParameter2D, -380, 740)
                op.set_editor_property("parameter_name", "Opacity")
                target_prop = unreal.MaterialProperty.MP_OPACITY_MASK if cfg["blend"] == "MASKED" else unreal.MaterialProperty.MP_OPACITY
                mel.connect_material_property(op, "R", target_prop)

            mel.recompile_material(mat)
        unreal.EditorAssetLibrary.save_loaded_asset(mat)
        masters[name] = mat
    return masters


def import_textures(bundle_dir, textures, dest_root="/Game/DeducerImport/Textures"):
    imported = {}
    if unreal is None:
        return imported
    asset_tools = unreal.AssetToolsHelpers.get_asset_tools()
    tasks = []
    tex_meta = []
    for tex in textures:
        rel = tex.get("exportedPngPath")
        if not rel:
            continue
        src = os.path.join(bundle_dir, rel)
        if not os.path.isfile(src):
            continue
        task = unreal.AssetImportTask()
        task.filename = src
        task.destination_path = dest_root
        task.destination_name = os.path.splitext(os.path.basename(rel))[0]
        task.replace_existing = True
        task.automated = True
        task.save = True
        tasks.append(task)
        tex_meta.append((rel, tex))
    if tasks:
        asset_tools.import_asset_tasks(tasks)
        for task, (rel, meta) in zip(tasks, tex_meta):
            if task.imported_object_paths:
                obj = unreal.EditorAssetLibrary.load_asset(task.imported_object_paths[0])
                if obj:
                    obj.set_editor_property("srgb", bool(meta.get("srgb", True)))
                    if meta.get("isNormalMap"):
                        obj.set_editor_property("compression_settings", unreal.TextureCompressionSettings.TC_NORMALMAP)
                    imported[rel] = obj
    return imported


def import_meshes(bundle_dir, geometries, dest_root="/Game/DeducerImport/Meshes"):
    imported = {}
    if unreal is None:
        return imported
    asset_tools = unreal.AssetToolsHelpers.get_asset_tools()
    for geom in geometries:
        rel = geom.get("glbAssetPath")
        if not rel:
            continue
        src = os.path.join(bundle_dir, rel)
        if not os.path.isfile(src):
            continue
        task = unreal.AssetImportTask()
        task.filename = src
        task.destination_path = dest_root
        task.destination_name = geom["name"][:60]
        task.replace_existing = True
        task.automated = True
        task.save = True
        asset_tools.import_asset_tasks([task])
        if task.imported_object_paths:
            imported[geom["meshId"]] = unreal.EditorAssetLibrary.load_asset(task.imported_object_paths[0])
    return imported


def reconstruct_materials(materials, imported_textures, master_materials, dest_root="/Game/DeducerImport/Materials"):
    reconstructed = {}
    if unreal is None:
        return reconstructed
    asset_tools = unreal.AssetToolsHelpers.get_asset_tools()
    factory = unreal.MaterialInstanceConstantFactoryNew()
    mel = unreal.MaterialEditingLibrary

    for mat in materials:
        name = f"MI_Deducer_{mat['name'][:50]}"
        mi = asset_tools.create_asset(name, dest_root, unreal.MaterialInstanceConstant, factory)
        if not mi:
            continue

        master_name = select_master_material_name(mat)
        master_mat = master_materials.get(master_name)
        if master_mat is not None:
            mi.set_editor_property("parent", master_mat)

        for k, v in (mat.get("scalarParams") or {}).items():
            mel.set_material_instance_scalar_parameter_value(mi, k, float(v))
        for k, rgba in (mat.get("vectorParams") or {}).items():
            if len(rgba) >= 4:
                mel.set_material_instance_vector_parameter_value(
                    mi, k, unreal.LinearColor(rgba[0], rgba[1], rgba[2], rgba[3]))
        for param_key, tex_key in (("BaseColor", "baseColorTexture"), ("Normal", "normalTexture"), ("ORM", "ormTexture"), ("Emissive", "emissiveTexture"), ("Opacity", "opacityTexture")):
            rel = mat.get(tex_key)
            if rel and rel in imported_textures:
                mel.set_material_instance_texture_parameter_value(mi, param_key, imported_textures[rel])

        if hasattr(mel, "update_material_instance"):
            mel.update_material_instance(mi)
        reconstructed[mat["name"]] = mi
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
        if k.lower() == low or low in k.lower() or k.lower() in low:
            return v
    return None


def assign_materials_to_meshes(mesh_map, reconstructed_materials):
    bound_slots = 0
    if unreal is None:
        return bound_slots
    for mesh_asset in mesh_map.values():
        if isinstance(mesh_asset, unreal.StaticMesh):
            mats = mesh_asset.get_editor_property("static_materials") or []
            for idx, sm_slot in enumerate(mats):
                slot_name = str(sm_slot.material_slot_name) if hasattr(sm_slot, "material_slot_name") else ""
                mi = _match_material(slot_name, reconstructed_materials)
                if mi is not None:
                    mesh_asset.set_material(idx, mi)
                    bound_slots += 1
        elif isinstance(mesh_asset, unreal.SkeletalMesh):
            mats = list(mesh_asset.get_editor_property("materials") or [])
            changed = False
            for idx, sk_slot in enumerate(mats):
                slot_name = str(sk_slot.material_slot_name) if hasattr(sk_slot, "material_slot_name") else ""
                mi = _match_material(slot_name, reconstructed_materials)
                if mi is not None:
                    sk_slot.set_editor_property("material_interface", mi)
                    changed = True
                    bound_slots += 1
            if changed:
                mesh_asset.set_editor_property("materials", mats)
    return bound_slots


def _apply_node_material_overrides(comp, node, reconstructed_materials):
    overrides = node.get("materialOverrides") or []
    for idx, ov in enumerate(overrides):
        if not ov:
            continue
        mi = _match_material(ov, reconstructed_materials)
        if mi is not None and hasattr(comp, "set_material"):
            comp.set_material(idx, mi)


def capture_shots(data, spawned_cameras, bundle_dir):
    report = {"captureMethod": "None", "shots": [], "warnings": []}
    if unreal is None:
        return report

    shots = data.get("shots") or []
    out_img = data.get("outputImagePath") or os.path.join(bundle_dir, "ue54_render.png")
    if not shots:
        shots = [{"name": "default", "outputPath": out_img}]

    # Attempt Movie Render Pipeline queue setup, with AutomationLibrary high-res fallback
    mrq_sub = None
    if hasattr(unreal, "get_editor_subsystem") and hasattr(unreal, "MoviePipelineQueueSubsystem"):
        try:
            mrq_sub = unreal.get_editor_subsystem(unreal.MoviePipelineQueueSubsystem)
        except Exception:
            mrq_sub = None

    width = int(data.get("width") or 1280)
    height = int(data.get("height") or 720)

    if mrq_sub is not None and hasattr(unreal, "MoviePipelineImageSequenceOutput_PNG"):
        try:
            queue = mrq_sub.get_queue()
            for idx, shot in enumerate(shots):
                shot_out = shot.get("outputPath") or out_img
                job = queue.allocate_new_job(unreal.MoviePipelineExecutorJob)
                job.job_name = f"DeducerShot_{shot.get('name', idx)}"
                cfg = job.get_configuration()
                cfg.find_or_add_setting_by_class(unreal.MoviePipelineDeferredPassBase)
                cfg.find_or_add_setting_by_class(unreal.MoviePipelineImageSequenceOutput_PNG)
                out_setting = cfg.find_or_add_setting_by_class(unreal.MoviePipelineOutputSetting)
                out_setting.output_directory = unreal.DirectoryPath(os.path.dirname(shot_out))
                out_setting.output_resolution = unreal.IntPoint(width, height)
                report["shots"].append({"name": shot.get("name", f"shot_{idx}"), "outputPath": shot_out, "mode": "MoviePipelineQueue"})
            if hasattr(mrq_sub, "render_queue_with_executor"):
                mrq_sub.render_queue_with_executor(unreal.MoviePipelinePIEExecutor)
            report["captureMethod"] = "MoviePipelineQueue"
            return report
        except Exception as exc:
            report["warnings"].append(f"MoviePipelineQueue setup fell back to HighResShot: {exc}")

    if hasattr(unreal, "AutomationLibrary"):
        for idx, shot in enumerate(shots):
            shot_out = shot.get("outputPath") or out_img
            unreal.AutomationLibrary.take_high_res_screenshot(width, height, shot_out, spawned_cameras[min(idx, len(spawned_cameras) - 1)] if spawned_cameras else None)
            report["shots"].append({"name": shot.get("name", f"shot_{idx}"), "outputPath": shot_out, "mode": "HighResScreenshot"})
        report["captureMethod"] = "AutomationLibrary.take_high_res_screenshot"
    else:
        report["warnings"].append("Neither MoviePipelineQueueSubsystem nor AutomationLibrary available in this UE environment.")
    return report


def spawn_lights(scene, editor_actor):
    lights = scene.get("lights") or []
    spawned = 0
    for l in lights:
        ltype = (l.get("kind") or l.get("lightType") or "directional").lower()
        tr = l.get("transform") or {}
        np = canonical_to_ue54_cm(tr.get("positionMetersYUp") or l.get("positionMetersYUp") or [0.0, 2.5, 0.0])
        rot = canonical_quat_to_ue54_rotator(tr.get("rotationQuatYUp") or l.get("rotationQuatYUp") or [0.0, 0.0, 0.0, 1.0])
        loc = unreal.Vector(np[0], np[1], np[2])
        ue_rot = unreal.Rotator(rot[0], rot[1], rot[2])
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
                comp.set_intensity(float(l.get("intensity") or 3.0))
                col = l.get("colorRgb") or l.get("color") or [1.0, 1.0, 1.0]
                if hasattr(unreal, "LinearColor"):
                    comp.set_light_color(unreal.LinearColor(float(col[0]), float(col[1]), float(col[2]), 1.0))
            spawned += 1
    return spawned


def spawn_scene(data, bundle_dir):
    scene = data["scene"]
    if unreal is None:
        print(f"[DEDUCER UE5.4 DryRun] Schema={data.get('schema')} Nodes={len(scene['nodes'])} Geometries={len(scene['geometries'])} Materials={len(scene['materials'])}")
        return {"dryRun": True}

    masters = ensure_master_materials()
    tex_map = import_textures(bundle_dir, scene.get("textures", []))
    mesh_map = import_meshes(bundle_dir, scene.get("geometries", []))
    mat_map = reconstruct_materials(scene.get("materials", []), tex_map, masters)
    bound_slots = assign_materials_to_meshes(mesh_map, mat_map)

    editor_actor = unreal.get_editor_subsystem(unreal.EditorActorSubsystem)
    root_skeletal_actor = None
    socket_attachments = 0
    socket_warnings = []

    for node in scene.get("nodes", []):
        mesh_id = node.get("meshId")
        mesh_asset = mesh_map.get(mesh_id)
        tr = node["transform"]
        inst_list = node.get("instanceTransforms") or []
        if inst_list and isinstance(mesh_asset, unreal.StaticMesh):
            holder = editor_actor.spawn_actor_from_class(unreal.Actor, unreal.Vector(0, 0, 0))
            ism = holder.add_component_by_class(unreal.InstancedStaticMeshComponent, False, unreal.Transform(), False)
            ism.set_static_mesh(mesh_asset)
            _apply_node_material_overrides(ism, node, mat_map)
            for itr in inst_list:
                np = itr.get("nativePosition") or canonical_to_ue54_cm(itr["positionMetersYUp"])
                rot = canonical_quat_to_ue54_rotator(itr["rotationQuatYUp"])
                ns = itr.get("nativeScale") or [itr["scaleYUp"][0], itr["scaleYUp"][2], itr["scaleYUp"][1]]
                ism.add_instance(unreal.Transform(unreal.Vector(np[0], np[1], np[2]), unreal.Rotator(rot[0], rot[1], rot[2]), unreal.Vector(ns[0], ns[1], ns[2])), True)
        else:
            np = tr.get("nativePosition") or canonical_to_ue54_cm(tr["positionMetersYUp"])
            rot = canonical_quat_to_ue54_rotator(tr["rotationQuatYUp"])
            loc = unreal.Vector(np[0], np[1], np[2])
            ue_rot = unreal.Rotator(rot[0], rot[1], rot[2])
            if isinstance(mesh_asset, unreal.SkeletalMesh):
                actor = editor_actor.spawn_actor_from_class(unreal.SkeletalMeshActor, loc, ue_rot)
                if actor:
                    actor.skeletal_mesh_component.set_skeletal_mesh_asset(mesh_asset)
                    _apply_node_material_overrides(actor.skeletal_mesh_component, node, mat_map)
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
                    actor.static_mesh_component.set_static_mesh(mesh_asset)
                    _apply_node_material_overrides(actor.static_mesh_component, node, mat_map)

    # Configure deterministic CineCameraActor shots with look-at rotation
    spawned_cameras = []
    shots = data.get("shots") or []
    if not shots and (data.get("cameraEye") or data.get("cameraTarget")):
        shots = [{"name": "default", "eye": data.get("cameraEye") or [0, 1.5, -2.5], "target": data.get("cameraTarget") or [0, 1.0, 0]}]

    for shot in shots:
        eye_cm = canonical_to_ue54_cm(shot.get("eye", [0, 1.5, -2.5]))
        tgt_cm = canonical_to_ue54_cm(shot.get("target", [0, 1.0, 0]))
        eye_v = unreal.Vector(eye_cm[0], eye_cm[1], eye_cm[2])
        tgt_v = unreal.Vector(tgt_cm[0], tgt_cm[1], tgt_cm[2])
        cam_rot = unreal.MathLibrary.find_look_at_rotation(eye_v, tgt_v) if hasattr(unreal, "MathLibrary") else unreal.Rotator(0, 0, 0)
        cam = editor_actor.spawn_actor_from_class(unreal.CineCameraActor, eye_v, cam_rot)
        if cam:
            cam.set_actor_label(f"Cam_{shot.get('name', 'default')}")
            spawned_cameras.append(cam)

    lights_spawned = spawn_lights(scene, editor_actor)

    capture_report = capture_shots(data, spawned_cameras, bundle_dir)
    summary = {
        "schema": data.get("schema"),
        "masterMaterials": sorted(masters.keys()),
        "texturesImported": len(tex_map),
        "meshesImported": len(mesh_map),
        "materialsReconstructed": len(mat_map),
        "meshMaterialSlotsBound": bound_slots,
        "socketAttachments": socket_attachments,
        "socketWarnings": socket_warnings,
        "lightsSpawned": lights_spawned,
        "camerasSpawned": len(spawned_cameras),
        "capture": capture_report,
    }
    report_path = os.path.join(bundle_dir, "ue54_capture_report.json")
    try:
        with open(report_path, "w", encoding="utf-8") as rf:
            json.dump(summary, rf, indent=2)
    except Exception:
        pass
    return summary


def main():
    manifest = sys.argv[1] if len(sys.argv) > 1 else os.environ.get("DEDUCER_UE54_MANIFEST", "")
    if not manifest or not os.path.isfile(manifest):
        print(f"[DEDUCER UE5.4] Manifest not found: {manifest}")
        return 1
    data = load_manifest(manifest)
    bundle_dir = data.get("bundleDir") or os.path.dirname(manifest)
    spawn_scene(data, bundle_dir)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
