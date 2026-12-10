"""
DEDUCER Isolated Native GPU Renderer (Blender 5.3 EEVEE Next / Cycles).
Consumes NormalizedSceneGraph JSON + exported GLB/PNG assets and renders a physically-lit,
ACES/AgX tone-mapped PNG frame (or multi-camera shot list) with automatic framing and diagnostics.
"""
import json
import math
import os
import sys
import time
import bpy
from mathutils import Quaternion, Vector

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import silver_palace_blender_profile as sp_profile


def clear_scene():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def parse_args():
    argv = sys.argv
    if "--" not in argv:
        raise RuntimeError("Missing '-- <manifest.json> <out.png>' arguments")
    idx = argv.index("--")
    return argv[idx + 1], argv[idx + 2]


def to_blender_loc(pos_yup):
    # Right-handed Y-up (x, y, z) -> Blender Z-up (x, -z, y)
    return Vector((float(pos_yup[0]), -float(pos_yup[2]), float(pos_yup[1])))


def to_blender_quat(q_yup):
    # Similarity transform from Y-up RH (x, y, z, w) to Blender Z-up RH: q_z = q_x90 @ q_y @ q_x90^-1
    q_rot = Quaternion((1.0, 0.0, 0.0), math.radians(90.0))
    q_in = Quaternion((float(q_yup[3]), float(q_yup[0]), float(q_yup[1]), float(q_yup[2])))
    return (q_rot @ q_in @ q_rot.inverted()).normalized()


def load_glb_objects(glb_path):
    before = set(bpy.data.objects)
    bpy.ops.import_scene.gltf(filepath=glb_path)
    after = set(bpy.data.objects)
    return [o for o in (after - before)]


def fix_materials_for_eevee():
    for mat in bpy.data.materials:
        if not mat.use_nodes:
            continue
        if hasattr(mat, "blend_method") and mat.blend_method in ("CLIP", "HASHED", "BLEND"):
            mat.use_backface_culling = False


def is_non_identity_transform(tr):
    p = tr.get("positionMetersYUp") or [0, 0, 0]
    q = tr.get("rotationQuatYUp") or [0, 0, 0, 1]
    return (abs(p[0]) + abs(p[1]) + abs(p[2]) > 1e-4) or (abs(q[3] - 1.0) > 1e-4)


def compute_scene_bounds(objs):
    depsgraph = bpy.context.evaluated_depsgraph_get()
    boxes = []
    for obj in objs:
        if obj.type != "MESH" or not obj.data or len(obj.data.vertices) == 0:
            continue
        eval_obj = obj.evaluated_get(depsgraph)
        mesh_mins = Vector((1e9, 1e9, 1e9))
        mesh_maxs = Vector((-1e9, -1e9, -1e9))
        for corner in eval_obj.bound_box:
            w = eval_obj.matrix_world @ Vector(corner)
            mesh_mins.x = min(mesh_mins.x, w.x)
            mesh_mins.y = min(mesh_mins.y, w.y)
            mesh_mins.z = min(mesh_mins.z, w.z)
            mesh_maxs.x = max(mesh_maxs.x, w.x)
            mesh_maxs.y = max(mesh_maxs.y, w.y)
            mesh_maxs.z = max(mesh_maxs.z, w.z)
        boxes.append(((mesh_mins + mesh_maxs) * 0.5, mesh_mins, mesh_maxs))

    if not boxes:
        return Vector((-1, -1, 0)), Vector((1, 1, 2))

    if len(boxes) >= 4:
        xs = sorted(b[0].x for b in boxes)
        ys = sorted(b[0].y for b in boxes)
        zs = sorted(b[0].z for b in boxes)
        med = Vector((xs[len(xs) // 2], ys[len(ys) // 2], zs[len(zs) // 2]))
        dists = sorted((b[0] - med).length for b in boxes)
        med_dist = dists[len(dists) // 2]
        cutoff = max(250.0, 2.5 * med_dist)
        filtered = [b for b in boxes if (b[0] - med).length <= cutoff]
        if filtered:
            boxes = filtered

    mins = Vector((1e9, 1e9, 1e9))
    maxs = Vector((-1e9, -1e9, -1e9))
    for _, bmin, bmax in boxes:
        mins.x = min(mins.x, bmin.x)
        mins.y = min(mins.y, bmin.y)
        mins.z = min(mins.z, bmin.z)
        maxs.x = max(maxs.x, bmax.x)
        maxs.y = max(maxs.y, bmax.y)
        maxs.z = max(maxs.z, bmax.z)
    return mins, maxs


def setup_compositor_bloom(scene, threshold=0.9):
    try:
        if hasattr(scene, "use_nodes"):
            scene.use_nodes = True
            nt = scene.node_tree
        else:
            nt = getattr(scene, "compositing_node_group", None)
        if nt is None:
            return False
        rl = next((n for n in nt.nodes if n.type == "R_LAYERS"), None)
        comp = next((n for n in nt.nodes if n.type == "COMPOSITE"), None)
        if rl and comp:
            glare = nt.nodes.new("CompositorNodeGlare")
            glare.glare_type = "FOG_GLOW"
            glare.quality = "MEDIUM"
            glare.threshold = float(threshold)
            glare.mix = 0.0
            glare.size = 7
            nt.links.new(rl.outputs["Image"], glare.inputs["Image"])
            nt.links.new(glare.outputs["Image"], comp.inputs["Image"])
            return True
    except Exception as exc:
        print(f"[DEDUCER NativeGPU] Compositor bloom skipped: {exc}")
    return False


def setup_scene_lighting(scene, scene_data, sky_mode):
    lights = scene_data.get("lights") or []
    custom = [l for l in lights if (l.get("name") or "") not in ("KeySun", "DefaultDirectional", "")]
    if len(lights) > 1 or custom:
        spawned = 0
        for idx, l in enumerate(lights):
            ltype = (l.get("kind") or l.get("lightType") or "directional").lower()
            col = l.get("colorRgb") or l.get("color") or [1.0, 0.96, 0.92]
            intensity = float(l.get("intensity") or 2.0)
            if ltype == "skylight":
                if scene.world and scene.world.use_nodes:
                    bg = scene.world.node_tree.nodes.get("Background")
                    if bg:
                        bg.inputs["Color"].default_value = (float(col[0]), float(col[1]), float(col[2]), 1.0)
                        bg.inputs["Strength"].default_value = max(0.2, min(3.0, intensity))
                continue
            btype = "SUN" if ltype == "directional" else ("SPOT" if ltype == "spot" else "POINT")
            ldata = bpy.data.lights.new(l.get("name") or f"Light_{idx}", type=btype)
            ldata.color = (float(col[0]), float(col[1]), float(col[2]))
            if btype == "SUN":
                ldata.energy = max(0.3, min(10.0, intensity))
            else:
                ldata.energy = max(10.0, intensity * 40.0 if intensity < 15.0 else intensity)
                if btype == "POINT":
                    ldata.shadow_soft_size = max(0.05, float(l.get("radiusMeters") or 0.25))
                elif btype == "SPOT":
                    ldata.spot_size = math.radians(max(10.0, min(170.0, float(l.get("outerConeAngleDeg") or 45.0))))
            lobj = bpy.data.objects.new(l.get("name") or f"Light_{idx}", ldata)
            tr = l.get("transform") or {}
            pos = tr.get("positionMetersYUp") or l.get("positionMetersYUp")
            if pos:
                lobj.location = to_blender_loc(pos)
            rot = tr.get("rotationQuatYUp") or l.get("rotationQuatYUp")
            if rot:
                lobj.rotation_mode = "QUATERNION"
                lobj.rotation_quaternion = to_blender_quat(rot)
            elif btype == "SUN":
                lobj.rotation_euler = (math.radians(48), math.radians(18), math.radians(32))
            scene.collection.objects.link(lobj)
            spawned += 1
        if spawned > 0:
            return spawned

    sun_data = bpy.data.lights.new("KeySun", type="SUN")
    sun_data.energy = 2.4 if sky_mode == "daytime" else 2.2
    sun_data.color = (1.0, 0.96, 0.92)
    sun_obj = bpy.data.objects.new("KeySun", sun_data)
    sun_obj.rotation_euler = (math.radians(48), math.radians(18), math.radians(32))
    scene.collection.objects.link(sun_obj)

    fill_data = bpy.data.lights.new("FillLight", type="AREA")
    fill_data.energy = 65.0
    fill_data.size = 6.0
    fill_data.color = (0.82, 0.88, 1.0)
    fill_obj = bpy.data.objects.new("FillLight", fill_data)
    fill_obj.location = (-3.5, -3.5, 2.5)
    scene.collection.objects.link(fill_obj)
    return 2


def aim_camera(cam_obj, cam_data, eye, target, fov_deg):
    cam_data.lens_unit = "FOV"
    cam_data.angle = math.radians(float(fov_deg))
    cam_obj.location = eye
    direction = (target - eye).normalized()
    cam_obj.rotation_euler = direction.to_track_quat("-Z", "Y").to_euler()


def main():
    t0 = time.perf_counter()
    manifest_path, out_png = parse_args()
    with open(manifest_path, "r", encoding="utf-8-sig") as f:
        req = json.load(f)

    bundle_dir = os.path.dirname(manifest_path)
    scene_data = req["scene"]
    opts = req.get("engineOptions") or {}
    game_profile = (opts.get("gameProfile") or req.get("gameProfile") or "principled_baseline").lower()
    sky_mode = (opts.get("skyMode") or "studio").lower()

    clear_scene()
    scene = bpy.context.scene

    # Configure Blender 5.3 EEVEE Next / Cycles
    quality = (req.get("qualityMode") or "eevee").lower()
    if quality == "cycles":
        scene.render.engine = "CYCLES"
        scene.cycles.samples = int(req.get("samples") or 32)
        scene.cycles.use_denoising = True
    else:
        scene.render.engine = "BLENDER_EEVEE_NEXT" if "BLENDER_EEVEE_NEXT" in [e.identifier for e in bpy.types.RenderSettings.bl_rna.properties["engine"].enum_items] else "BLENDER_EEVEE"
        if hasattr(scene, "eevee"):
            scene.eevee.taa_render_samples = int(req.get("samples") or 32)

    scene.render.resolution_x = int(req.get("width") or 1280)
    scene.render.resolution_y = int(req.get("height") or 720)
    scene.render.resolution_percentage = 100
    scene.render.image_settings.file_format = "PNG"
    scene.render.film_transparent = bool(req.get("transparentBackground", False))

    # Color management & renderSettings
    rs = opts.get("renderSettings") or {}
    if game_profile.startswith("silver-palace"):
        scene.view_settings.view_transform = rs.get("viewTransform") or ("Standard" if sky_mode == "studio" else "AgX")
        scene.view_settings.exposure = float(rs.get("exposure", 0.0))
    else:
        try:
            scene.view_settings.view_transform = rs.get("viewTransform") or "AgX"
            scene.view_settings.look = rs.get("look") or "AgX - Medium Contrast"
        except Exception:
            scene.view_settings.view_transform = "Filmic"
        scene.view_settings.exposure = float(rs.get("exposure", 0.0))
    if rs.get("look"):
        try:
            scene.view_settings.look = rs["look"]
        except Exception:
            pass
    if rs.get("enableBloom"):
        setup_compositor_bloom(scene, rs.get("bloomThreshold", 0.9))

    # World background
    if sky_mode == "daytime":
        sp_profile.setup_daytime_sky(scene)
    else:
        world = bpy.data.worlds.new("DeducerWorld")
        scene.world = world
        world.use_nodes = True
        bg = world.node_tree.nodes.get("Background")
        if bg:
            bg.inputs["Color"].default_value = (0.08, 0.095, 0.13, 1.0)
            bg.inputs["Strength"].default_value = 0.85

    # Import unique GLB geometries once and instance them across nodes
    geom_templates = {}
    geom_roots = {}
    for g in scene_data.get("geometries", []):
        glb_rel = g.get("glbAssetPath")
        if not glb_rel or not glb_rel.lower().endswith((".glb", ".gltf")):
            continue
        full = os.path.join(bundle_dir, glb_rel)
        if not os.path.isfile(full):
            continue
        try:
            imported = load_glb_objects(full)
        except Exception as exc:
            print(f"[DEDUCER NativeGPU] Skipping {glb_rel}: {exc}")
            continue
        meshes = [o for o in imported if o.type == "MESH"]
        roots = [o for o in imported if o.parent is None]
        geom_templates[g["meshId"]] = meshes
        geom_roots[g["meshId"]] = roots

    placed_objects = []
    spawned_by_id = {}
    nodes = scene_data.get("nodes", [])
    has_world_nodes = any(n.get("layer") not in ("character", "vfx", "materialPreview", "animation") for n in nodes)

    if nodes:
        for node in nodes:
            mid = node.get("meshId")
            nid = node.get("nodeId")
            tpl = geom_templates.get(mid)
            if not tpl:
                continue
            tr = node["transform"]
            loc = to_blender_loc(tr["positionMetersYUp"])
            quat = to_blender_quat(tr["rotationQuatYUp"])
            scl = tr["scaleYUp"]
            bscl = Vector((float(scl[0]), float(scl[2]), float(scl[1])))

            if node.get("layer") == "character":
                roots = geom_roots.get(mid, [])
                if is_non_identity_transform(tr):
                    for root_obj in roots:
                        root_obj.location = loc
                        root_obj.rotation_mode = "QUATERNION"
                        root_obj.rotation_quaternion = quat
                        root_obj.scale = bscl
                if nid and roots:
                    spawned_by_id[nid] = roots[0]
                placed_objects.extend(tpl)
                continue

            inst_list = node.get("instanceTransforms") or []
            node_ext = node.get("engineExtensions") or {}
            cpd_vals = node_ext.get("customPrimitiveData") or []
            if inst_list:
                for idx_i, itr in enumerate(inst_list[:10000]):
                    iloc = to_blender_loc(itr["positionMetersYUp"])
                    iquat = to_blender_quat(itr["rotationQuatYUp"])
                    iscl = itr["scaleYUp"]
                    ibscl = Vector((float(iscl[0]), float(iscl[2]), float(iscl[1])))
                    for src in tpl:
                        inst = bpy.data.objects.new(f"{node['name'][:45]}_{idx_i}", src.data)
                        inst.location = iloc
                        inst.rotation_mode = "QUATERNION"
                        inst.rotation_quaternion = iquat
                        inst.scale = ibscl
                        inst["deducer_tile_idx"] = float(idx_i)
                        for ci, cval in enumerate(cpd_vals[:8]):
                            inst[f"deducer_cpd{ci}"] = float(cval)
                        scene.collection.objects.link(inst)
                        placed_objects.append(inst)
            else:
                for src in tpl:
                    inst = bpy.data.objects.new(node["name"][:60], src.data)
                    inst.location = loc
                    inst.rotation_mode = "QUATERNION"
                    inst.rotation_quaternion = quat
                    inst.scale = bscl
                    inst["deducer_tile_idx"] = 0.0
                    for ci, cval in enumerate(cpd_vals[:8]):
                        inst[f"deducer_cpd{ci}"] = float(cval)
                    scene.collection.objects.link(inst)
                    placed_objects.append(inst)
                    if nid and nid not in spawned_by_id:
                        spawned_by_id[nid] = inst

        for node in nodes:
            pid = node.get("parentNodeId")
            nid = node.get("nodeId")
            if pid and nid and pid in spawned_by_id and nid in spawned_by_id and pid != nid:
                child_obj = spawned_by_id[nid]
                parent_obj = spawned_by_id[pid]
                if child_obj.parent is None:
                    child_obj.parent = parent_obj
                    child_obj.matrix_parent_inverse = parent_obj.matrix_world.inverted()

        for mid, tpl in geom_templates.items():
            if any(n.get("meshId") == mid and n.get("layer") != "character" for n in nodes):
                for src in tpl:
                    if src.name in scene.collection.objects:
                        scene.collection.objects.unlink(src)
    else:
        for tpl in geom_templates.values():
            placed_objects.extend(tpl)

    if bpy.data.actions:
        act = bpy.data.actions[0]
        fr0, fr1 = act.frame_range
        if fr1 > fr0:
            scene.frame_set(int((fr0 + fr1) * 0.5))

    # Apply Silver Palace Shader Profile or baseline Principled
    shader_report = None
    mats_by_name = {m["name"]: m for m in scene_data.get("materials", [])}
    if game_profile.startswith("silver-palace"):
        mode = "world" if (game_profile == "silver-palace-world" or has_world_nodes) else "character"
        shader_report = sp_profile.apply_silver_palace_materials(mats_by_name, bundle_dir, mode=mode)
        applied = shader_report["materialsProcessed"] if isinstance(shader_report, dict) else int(shader_report)
        print(f"[DEDUCER NativeGPU] Applied SilverPalace profile ({mode}) to {applied} materials")
    else:
        fix_materials_for_eevee()

    # Render Niagara VFX emitters AFTER profile pass so VFX_ materials are preserved
    vfx_systems = scene_data.get("vfxSystems", [])
    vfx_recon_mode = None
    has_vfx_mesh_nodes = any(n.get("layer") == "vfx" for n in nodes)
    if vfx_systems:
        vfx_recon_mode = "Material+Mesh+SubUV Approximated (No Native Niagara VM)"
        for vs in vfx_systems:
            for r_idx, r in enumerate(vs.get("renderers", [])):
                r_kind = (r.get("rendererKind") or "").lower()
                if r_kind == "mesh" and has_vfx_mesh_nodes:
                    continue
                mat_name = r.get("materialPath") or r.get("materialName")
                mat_meta = mats_by_name.get(mat_name) if mat_name else None
                col = r.get("colorRgba") or [1.0, 0.55, 0.15, 1.0]
                mat = bpy.data.materials.new(mat_name or f"VFX_{r_idx}")
                if game_profile.startswith("silver-palace"):
                    syn_meta = mat_meta or {
                        "name": mat.name,
                        "semanticClass": "vfxTranslucent",
                        "blendMode": "translucent",
                        "baseColorTint": col,
                        "emissiveColor": col[:3],
                        "scalarParams": {"EmissiveIntensity": 2.8},
                    }
                    vdiag = sp_profile._build_emissive_effect_surface(mat, syn_meta, bundle_dir, sub_image_size=r.get("subImageSize"))
                    if isinstance(shader_report, dict):
                        shader_report["materialsProcessed"] = shader_report.get("materialsProcessed", 0) + 1
                        shader_report.setdefault("materials", []).append(vdiag)
                        fc = shader_report.setdefault("featureCounts", {})
                        fc["emissiveEffectReconstructed"] = fc.get("emissiveEffectReconstructed", 0) + 1
                        if "subUvFlipbook" in (vdiag.get("features") or {}):
                            fc["subUvFlipbookReconstructed"] = fc.get("subUvFlipbookReconstructed", 0) + 1
                else:
                    mat.use_nodes = True
                    bsdf = mat.node_tree.nodes.get("Principled BSDF")
                    if bsdf:
                        bsdf.inputs["Base Color"].default_value = (col[0], col[1], col[2], 1.0)
                        if "Emission Color" in bsdf.inputs:
                            bsdf.inputs["Emission Color"].default_value = (col[0], col[1], col[2], 1.0)
                            bsdf.inputs["Emission Strength"].default_value = 3.5

                sz_raw = r.get("initialSize") or [0.35]
                sz = max(0.08, float(sz_raw[0] if len(sz_raw) > 0 and sz_raw[0] is not None else 0.35) * 0.55)
                sr_val = r.get("spawnRate")
                bc_val = r.get("burstCount")
                raw_count = sr_val if (sr_val is not None and sr_val > 0) else (bc_val if (bc_val is not None and bc_val > 0) else 10)
                count = min(20, max(1 if (bc_val is not None and bc_val > 0 and (sr_val is None or sr_val <= 0)) else 5, int(raw_count)))
                for pi in range(count):
                    u = pi / max(1, count)
                    ang = pi * 2.39996
                    rad = 0.28 * math.sqrt(u)
                    loc_pt = (math.cos(ang) * rad, math.sin(ang) * rad, 0.15 + u * 1.45)
                    if r_kind == "ribbon":
                        bpy.ops.mesh.primitive_plane_add(size=sz * 1.4, location=loc_pt)
                        pobj = bpy.context.active_object
                        pobj.scale = (0.35, 1.8, 1.0)
                        pobj.rotation_euler = (math.radians(75), 0.0, ang)
                    else:
                        bpy.ops.mesh.primitive_plane_add(size=sz * (0.65 + 0.65 * math.sin(u * math.pi)), location=loc_pt)
                        pobj = bpy.context.active_object
                        pobj.rotation_euler = (math.radians(90), 0.0, 0.0)
                    pobj.data.materials.append(mat)
                    placed_objects.append(pobj)

    # Lighting
    light_count = setup_scene_lighting(scene, scene_data, sky_mode)

    # Camera setup & auto-framing
    cam_data = bpy.data.cameras.new("RenderCam")
    cam_data.clip_start = 0.05
    cam_data.clip_end = 5000.0
    cam_obj = bpy.data.objects.new("RenderCam", cam_data)
    scene.collection.objects.link(cam_obj)
    scene.camera = cam_obj

    bpy.context.view_layer.update()
    mins, maxs = compute_scene_bounds(placed_objects if placed_objects else list(bpy.data.objects))
    if not has_world_nodes:
        geom_bounds = [g for g in scene_data.get("geometries", []) if g.get("boundsMin") and g.get("boundsMax")]
        if geom_bounds:
            gmins = Vector((1e9, 1e9, 1e9))
            gmaxs = Vector((-1e9, -1e9, -1e9))
            for g in geom_bounds:
                p0 = to_blender_loc(g["boundsMin"])
                p1 = to_blender_loc(g["boundsMax"])
                for p in (p0, p1):
                    gmins.x = min(gmins.x, p.x)
                    gmins.y = min(gmins.y, p.y)
                    gmins.z = min(gmins.z, p.z)
                    gmaxs.x = max(gmaxs.x, p.x)
                    gmaxs.y = max(gmaxs.y, p.y)
                    gmaxs.z = max(gmaxs.z, p.z)
            if (gmaxs.z - gmins.z) > 0.2:
                mins, maxs = gmins, gmaxs
    center = (mins + maxs) * 0.5
    radius = max((maxs - mins).length * 0.5, 0.02)

    shot_list = opts.get("shots")
    if shot_list and isinstance(shot_list, list):
        height_z = max(maxs.z - mins.z, 0.2)
        for shot in shot_list:
            if shot.get("frame") is not None:
                scene.frame_set(int(shot["frame"]))
                bpy.context.view_layer.update()
            elif shot.get("frameFraction") is not None and bpy.data.actions:
                act = bpy.data.actions[0]
                fr0, fr1 = act.frame_range
                scene.frame_set(int(fr0 + float(shot["frameFraction"]) * (fr1 - fr0)))
                bpy.context.view_layer.update()
            shot_out = shot["outputPath"]
            s_fov = float(shot.get("fovDeg") or req.get("cameraFovDeg") or 38.0)
            if shot.get("eye") and shot.get("target"):
                eye = to_blender_loc(shot["eye"])
                target = to_blender_loc(shot["target"])
            elif shot.get("preset") == "face_closeup":
                face_z = mins.z + height_z * 0.80
                target = Vector((center.x, center.y, face_z))
                eye = target + Vector((0.12, -0.85, -0.02))
            elif shot.get("preset") == "hair_closeup":
                hair_z = mins.z + height_z * 0.84
                target = Vector((center.x, center.y, hair_z))
                eye = target + Vector((0.14, -0.90, 0.03))
            elif shot.get("preset") == "3quarter":
                dist = (height_z * 0.72) / math.tan(math.radians(s_fov) * 0.5)
                target = Vector((center.x, center.y, mins.z + height_z * 0.52))
                eye = target + Vector((0.55, -0.85, 0.10)).normalized() * dist
            elif shot.get("preset") == "side":
                dist = (height_z * 0.72) / math.tan(math.radians(s_fov) * 0.5)
                target = Vector((center.x, center.y, mins.z + height_z * 0.52))
                eye = target + Vector((1.0, 0.05, 0.06)).normalized() * dist
            elif shot.get("preset") in ("back", "back_3quarter"):
                dist = (height_z * 0.72) / math.tan(math.radians(s_fov) * 0.5)
                target = Vector((center.x, center.y, mins.z + height_z * 0.52))
                vec = Vector((0.0, 1.0, 0.08)) if shot.get("preset") == "back" else Vector((-0.65, 0.85, 0.14))
                eye = target + vec.normalized() * dist
            elif shot.get("preset") == "world_isometric":
                dist = radius / math.sin(math.radians(s_fov) * 0.5) * 1.15
                target = Vector((center.x, center.y, mins.z + height_z * 0.35))
                eye = target + Vector((0.75, -0.85, 0.52)).normalized() * dist
            elif shot.get("preset") == "world_street":
                # Frame the dense district core (median mesh center) rather than sparse outer-ring void
                pts = [o.matrix_world.translation for o in (placed_objects or []) if o.type == "MESH"]
                if len(pts) >= 4:
                    med_x = sorted(p.x for p in pts)[len(pts) // 2]
                    med_y = sorted(p.y for p in pts)[len(pts) // 2]
                    core_c = Vector((med_x, med_y, mins.z + min(8.0, height_z * 0.16)))
                else:
                    core_c = Vector((center.x, center.y, mins.z + min(6.0, height_z * 0.15)))
                target = core_c
                eye = target + Vector((-18.0, -24.0, 4.5))
            elif shot.get("preset") == "world_detail":
                dist = radius / math.sin(math.radians(s_fov) * 0.5) * 0.42
                target = Vector((center.x, center.y, mins.z + min(8.0, height_z * 0.22)))
                eye = target + Vector((0.45, -0.80, 0.28)).normalized() * dist
            else:
                dist = (height_z * 0.72) / math.tan(math.radians(s_fov) * 0.5)
                target = Vector((center.x, center.y, mins.z + height_z * 0.52))
                eye = target + Vector((0.22, -1.0, 0.08)).normalized() * dist
            aim_camera(cam_obj, cam_data, eye, target, s_fov)
            scene.render.filepath = shot_out
            bpy.ops.render.render(write_still=True)
    else:
        fov = float(req.get("cameraFovDeg") or 40.0)
        eye_req = req.get("cameraEye")
        tgt_req = req.get("cameraTarget")
        if eye_req and tgt_req:
            eye = to_blender_loc(eye_req)
            target = to_blender_loc(tgt_req)
        elif scene_data.get("cameras") and len(scene_data["cameras"]) > 0:
            sc = scene_data["cameras"][0]
            tr = sc.get("transform") or {}
            eye = to_blender_loc(tr.get("positionMetersYUp") or sc.get("positionMetersYUp") or [0.0, 1.4, 3.2])
            target = to_blender_loc(sc["targetMetersYUp"]) if sc.get("targetMetersYUp") else center
            fov = float(sc.get("horizontalFovDegrees") or sc.get("fovDeg") or fov)
        else:
            is_single_char = len(placed_objects) <= 12 and radius < 5.0
            if is_single_char:
                height_z = max(maxs.z - mins.z, 0.2)
                dist = (height_z * 0.72) / math.tan(math.radians(fov) * 0.5)
                target = Vector((center.x, center.y, mins.z + height_z * 0.52))
                eye = target + Vector((0.22, -1.0, 0.08)).normalized() * dist
            else:
                dist = radius / math.sin(math.radians(fov) * 0.5) * 1.15
                eye = center + Vector((0.30, -1.0, 0.18)).normalized() * dist
                target = center
        aim_camera(cam_obj, cam_data, eye, target, fov)
        scene.render.filepath = out_png
        bpy.ops.render.render(write_still=True)

    unique_meshes = len(bpy.data.meshes)
    elapsed = time.perf_counter() - t0
    if shader_report is not None:
        if vfx_recon_mode:
            shader_report["vfxReconstructionMode"] = vfx_recon_mode
        shader_report["lightCount"] = light_count
        report_path = os.path.splitext(out_png)[0] + "_shader_report.json"
        try:
            with open(report_path, "w", encoding="utf-8") as rf:
                json.dump(shader_report, rf, indent=2)
        except Exception as exc:
            print(f"[DEDUCER NativeGPU] Failed writing shader report: {exc}")
    print(f"[DEDUCER NativeGPU] Rendered {out_png} in {elapsed:.2f}s (placed={len(placed_objects)}, unique_meshes={unique_meshes})")


if __name__ == "__main__":
    main()
