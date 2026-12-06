"""
DEDUCER Silver Palace Shader & World Profile for Blender 5.3 EEVEE Next.
Cleanly separated from blender_native_renderer.py host logic.
"""
import os
import bpy


def _load_image_cached(path, colorspace="sRGB"):
    if not path or not os.path.isfile(path):
        return None
    norm = os.path.abspath(path)
    for img in bpy.data.images:
        if img.filepath and os.path.abspath(bpy.path.abspath(img.filepath)) == norm:
            return img
    img = bpy.data.images.load(norm, check_existing=True)
    try:
        img.colorspace_settings.name = colorspace
    except Exception:
        pass
    return img


def _set_surface_method(mat, method):
    # Blender 4.2+/5.3 EEVEE Next uses surface_render_method ('DITHERED' or 'BLENDED')
    if hasattr(mat, "surface_render_method"):
        mat.surface_render_method = method
    if hasattr(mat, "blend_method"):
        mat.blend_method = "BLEND" if method == "BLENDED" else "HASHED"


def _find_existing_image(mat, keywords):
    if not mat.use_nodes:
        return None
    for node in mat.node_tree.nodes:
        if node.type == "TEX_IMAGE" and node.image:
            name = (node.image.name or "").lower()
            if any(k in name for k in keywords):
                return node.image
    # Fallback: check what's linked to Principled BSDF Base Color
    bsdf = next((n for n in mat.node_tree.nodes if n.type == "BSDF_PRINCIPLED"), None)
    if bsdf and bsdf.inputs["Base Color"].is_linked:
        src = bsdf.inputs["Base Color"].links[0].from_node
        if src.type == "TEX_IMAGE" and src.image:
            return src.image
    return None


def _resolve_tex(mat, mat_meta, bundle_dir, field_key, keywords, colorspace="sRGB"):
    rel = (mat_meta or {}).get(field_key)
    if rel:
        img = _load_image_cached(os.path.join(bundle_dir, rel), colorspace)
        if img:
            return img
    img = _find_existing_image(mat, keywords)
    if img:
        try:
            img.colorspace_settings.name = colorspace
        except Exception:
            pass
    return img


def _resolve_extra_tex(mat_meta, bundle_dir, key_substrings, colorspace="Non-Color"):
    extra = (mat_meta or {}).get("extraTextures") or {}
    for k, rel in extra.items():
        if any(sub in k.lower() for sub in key_substrings) and rel:
            img = _load_image_cached(os.path.join(bundle_dir, rel), colorspace)
            if img:
                return img
    return None


def _add_uv_mapping(nt, mat_meta, loc=(-1150, 180), sub_image_size=None):
    ext = (mat_meta or {}).get("engineExtensions") or {}
    uv = ext.get("uvTransform")
    su, sv, ou, ov, pu, pv = 1.0, 1.0, 0.0, 0.0, 0.0, 0.0
    has_uv = False
    if isinstance(uv, (list, tuple)) and len(uv) >= 4:
        su, sv, ou, ov = float(uv[0] or 1.0), float(uv[1] or 1.0), float(uv[2] or 0.0), float(uv[3] or 0.0)
        if len(uv) >= 6:
            pu, pv = float(uv[4] or 0.0), float(uv[5] or 0.0)
        has_uv = (abs(su - 1.0) > 1e-4 or abs(sv - 1.0) > 1e-4 or
                  abs(ou) > 1e-4 or abs(ov) > 1e-4 or abs(pu) > 1e-4 or abs(pv) > 1e-4)
    elif isinstance(uv, dict):
        su = float(uv.get("scaleU", 1.0) or 1.0)
        sv = float(uv.get("scaleV", 1.0) or 1.0)
        ou = float(uv.get("offsetU", 0.0) or 0.0)
        ov = float(uv.get("offsetV", 0.0) or 0.0)
        pu = float(uv.get("panU", 0.0) or 0.0)
        pv = float(uv.get("panV", 0.0) or 0.0)
        has_uv = (abs(su - 1.0) > 1e-4 or abs(sv - 1.0) > 1e-4 or
                  abs(ou) > 1e-4 or abs(ov) > 1e-4 or abs(pu) > 1e-4 or abs(pv) > 1e-4)

    has_sub = False
    if isinstance(sub_image_size, (list, tuple)) and len(sub_image_size) >= 2:
        cols = max(1, int(sub_image_size[0] or 1))
        rows = max(1, int(sub_image_size[1] or 1))
        if cols > 1 or rows > 1:
            su /= float(cols)
            sv /= float(rows)
            ov += (rows - 1.0) / float(rows)
            has_sub = True

    if not has_uv and not has_sub:
        return None, False, False

    tc = nt.nodes.new("ShaderNodeTexCoord")
    tc.location = (loc[0] - 200, loc[1])
    mp = nt.nodes.new("ShaderNodeMapping")
    mp.location = loc
    mp.inputs["Scale"].default_value = (su, sv, 1.0)
    mp.inputs["Location"].default_value = (ou + pu * 0.25, ov + pv * 0.25, 0.0)
    nt.links.new(tc.outputs["UV"], mp.inputs["Vector"])
    return mp.outputs["Vector"], has_uv, has_sub


def _add_dx_normal_chain(nt, norm_img, normal_strength=1.0, uv_sock=None):
    if not norm_img:
        return None
    tex = nt.nodes.new("ShaderNodeTexImage")
    tex.image = norm_img
    tex.location = (-900, -320)
    if uv_sock is not None:
        nt.links.new(uv_sock, tex.inputs["Vector"])

    sep = nt.nodes.new("ShaderNodeSeparateColor")
    sep.location = (-650, -320)
    nt.links.new(tex.outputs["Color"], sep.inputs["Color"])

    inv_g = nt.nodes.new("ShaderNodeMath")
    inv_g.operation = "SUBTRACT"
    inv_g.inputs[0].default_value = 1.0
    inv_g.location = (-460, -340)
    nt.links.new(sep.outputs["Green"], inv_g.inputs[1])

    comb = nt.nodes.new("ShaderNodeCombineColor")
    comb.location = (-280, -320)
    nt.links.new(sep.outputs["Red"], comb.inputs["Red"])
    nt.links.new(inv_g.outputs["Value"], comb.inputs["Green"])
    nt.links.new(sep.outputs["Blue"], comb.inputs["Blue"])

    nmap = nt.nodes.new("ShaderNodeNormalMap")
    nmap.inputs["Strength"].default_value = normal_strength
    nmap.location = (-100, -320)
    nt.links.new(comb.outputs["Color"], nmap.inputs["Color"])
    return nmap.outputs["Normal"]


def _build_toon_surface(mat, mat_meta, bundle_dir, shadow_tint=(0.56, 0.52, 0.64),
                        div_offset=0.5, div_smooth=0.12, rim_strength=0.18,
                        spec_strength=0.18, is_face=False, is_hair=False, is_front_hair=False):
    mat.use_nodes = True
    nt = mat.node_tree
    nt.nodes.clear()

    diag = {
        "name": mat.name,
        "profile": (mat_meta or {}).get("semanticClass") or (mat_meta or {}).get("shaderProfile") or "characterToon",
        "features": {},
    }

    out = nt.nodes.new("ShaderNodeOutputMaterial")
    out.location = (900, 0)

    base_img = _resolve_tex(mat, mat_meta, bundle_dir, "baseColorTexture", ["_d", "basemap", "albedo"], "sRGB")
    norm_img = None if is_face else _resolve_tex(mat, mat_meta, bundle_dir, "normalTexture", ["_n", "normal"], "Non-Color")
    orm_img = _resolve_tex(mat, mat_meta, bundle_dir, "ormTexture", ["_mra", "_orm"], "Non-Color")
    sdf_img = _resolve_extra_tex(mat_meta, bundle_dir, ["sdf shadow map", "sdfshadowmap", "_sdf"], "Non-Color") if is_face else None
    dyn_ao_img = _resolve_extra_tex(mat_meta, bundle_dir, ["dynamicallyao", "_dynao"], "Non-Color") if is_face else None
    lb_mask_img = _resolve_extra_tex(mat_meta, bundle_dir, ["lighting blend mask", "_lbmask"], "Non-Color")
    aniso_img = _resolve_extra_tex(mat_meta, bundle_dir, ["specularmask", "anisomask"], "Non-Color") if is_hair else None

    uv_vec_sock, has_uv_xform, _ = _add_uv_mapping(nt, mat_meta)
    if has_uv_xform:
        diag["features"]["uvTransform"] = "Reconstructed"

    tint = (mat_meta or {}).get("baseColorTint") or [1.0, 1.0, 1.0, 1.0]
    scalars = (mat_meta or {}).get("scalarParams") or {}
    div_offset = float(scalars.get("DividingLine Offset", div_offset))
    div_smooth = max(0.03, float(scalars.get("DividingLine Smooth", div_smooth)))
    norm_str = float(scalars.get("Normal Intensity", 1.0))

    # Base color node
    if base_img:
        tex_base = nt.nodes.new("ShaderNodeTexImage")
        tex_base.image = base_img
        tex_base.location = (-900, 180)
        if uv_vec_sock is not None:
            nt.links.new(uv_vec_sock, tex_base.inputs["Vector"])
        base_col_sock = tex_base.outputs["Color"]
        base_alpha_sock = tex_base.outputs["Alpha"]
    else:
        rgb = nt.nodes.new("ShaderNodeRGB")
        rgb.outputs[0].default_value = (tint[0], tint[1], tint[2], 1.0)
        rgb.location = (-900, 180)
        base_col_sock = rgb.outputs[0]
        base_alpha_sock = None

    # Tint multiply
    tint_mul = nt.nodes.new("ShaderNodeMix")
    tint_mul.data_type = "RGBA"
    tint_mul.blend_type = "MULTIPLY"
    tint_mul.inputs["Factor"].default_value = 1.0
    tint_mul.inputs[7].default_value = (min(tint[0], 1.15), min(tint[1], 1.15), min(tint[2], 1.15), 1.0)
    tint_mul.location = (-600, 180)
    nt.links.new(base_col_sock, tint_mul.inputs[6])
    lit_col_sock = tint_mul.outputs[2]

    # Normal chain
    norm_sock = _add_dx_normal_chain(nt, norm_img, min(norm_str, 1.2), uv_sock=uv_vec_sock)

    # Diffuse -> Shader to RGB -> Cel Step
    diff = nt.nodes.new("ShaderNodeBsdfDiffuse")
    diff.inputs["Color"].default_value = (1.0, 1.0, 1.0, 1.0)
    diff.location = (-400, -40)
    if norm_sock:
        nt.links.new(norm_sock, diff.inputs["Normal"])

    s2rgb = nt.nodes.new("ShaderNodeShaderToRGB")
    s2rgb.location = (-200, -40)
    nt.links.new(diff.outputs["BSDF"], s2rgb.inputs["Shader"])

    lum = nt.nodes.new("ShaderNodeRGBToBW")
    lum.location = (-20, -40)
    nt.links.new(s2rgb.outputs["Color"], lum.inputs["Color"])

    ramp = nt.nodes.new("ShaderNodeMapRange")
    ramp.clamp = True
    low = max(0.02, div_offset - div_smooth * 1.6)
    high = min(0.95, div_offset + div_smooth * 0.8)
    if is_face:
        low, high = 0.12, 0.36
    ramp.inputs["From Min"].default_value = low
    ramp.inputs["From Max"].default_value = high
    ramp.inputs["To Min"].default_value = 0.0
    ramp.inputs["To Max"].default_value = 1.0
    ramp.location = (160, -40)
    nt.links.new(lum.outputs["Val"], ramp.inputs["Value"])
    cel_factor_sock = ramp.outputs["Result"]

    # Face SDF shadow map reconstruction when _SDF texture is present
    if is_face and sdf_img:
        uv_node = nt.nodes.new("ShaderNodeTexCoord")
        uv_node.location = (-1150, -320)
        sdf_tex = nt.nodes.new("ShaderNodeTexImage")
        sdf_tex.image = sdf_img
        sdf_tex.location = (-900, -320)
        nt.links.new(uv_node.outputs["UV"], sdf_tex.inputs["Vector"])

        sdf_sep = nt.nodes.new("ShaderNodeSeparateColor")
        sdf_sep.location = (-650, -320)
        nt.links.new(sdf_tex.outputs["Color"], sdf_sep.inputs["Color"])

        # Blend SDF threshold with diffuse luminance for smooth directional anime face shadows
        sdf_avg = nt.nodes.new("ShaderNodeMath")
        sdf_avg.operation = "MULTIPLY_ADD"
        sdf_avg.inputs[1].default_value = 0.55
        sdf_avg.location = (-20, -200)
        nt.links.new(sdf_sep.outputs["Red"], sdf_avg.inputs[0])

        lum_scale = nt.nodes.new("ShaderNodeMath")
        lum_scale.operation = "MULTIPLY"
        lum_scale.inputs[1].default_value = 0.65
        lum_scale.location = (-20, -110)
        nt.links.new(lum.outputs["Val"], lum_scale.inputs[0])
        nt.links.new(lum_scale.outputs["Value"], sdf_avg.inputs[2])

        sdf_ramp = nt.nodes.new("ShaderNodeMapRange")
        sdf_ramp.clamp = True
        sdf_ramp.inputs["From Min"].default_value = 0.38
        sdf_ramp.inputs["From Max"].default_value = 0.58
        sdf_ramp.location = (160, -200)
        nt.links.new(sdf_avg.outputs["Value"], sdf_ramp.inputs["Value"])
        cel_factor_sock = sdf_ramp.outputs["Result"]
        diag["features"]["faceSdf"] = "Reconstructed"

    # Character Lighting Blend Mask (_LBMaskSP / _LBMaskPS)
    if lb_mask_img:
        tex_lb = nt.nodes.new("ShaderNodeTexImage")
        tex_lb.image = lb_mask_img
        tex_lb.location = (-900, -480)
        if uv_vec_sock is not None:
            nt.links.new(uv_vec_sock, tex_lb.inputs["Vector"])
        sep_lb = nt.nodes.new("ShaderNodeSeparateColor")
        sep_lb.location = (-650, -480)
        nt.links.new(tex_lb.outputs["Color"], sep_lb.inputs["Color"])
        lb_mix = nt.nodes.new("ShaderNodeMix")
        lb_mix.data_type = "FLOAT"
        lb_mix.inputs["Factor"].default_value = 0.35
        lb_mix.location = (260, -140)
        nt.links.new(cel_factor_sock, lb_mix.inputs[2])
        nt.links.new(sep_lb.outputs["Red"], lb_mix.inputs[3])
        cel_factor_sock = lb_mix.outputs[0]
        diag["features"]["lightingBlendMask"] = "Reconstructed"

    # Shadow color = lit_col * shadow_tint
    shad_mul = nt.nodes.new("ShaderNodeMix")
    shad_mul.data_type = "RGBA"
    shad_mul.blend_type = "MULTIPLY"
    shad_mul.inputs["Factor"].default_value = 1.0
    shad_mul.inputs[7].default_value = (shadow_tint[0], shadow_tint[1], shadow_tint[2], 1.0)
    shad_mul.location = (-250, 120)
    nt.links.new(lit_col_sock, shad_mul.inputs[6])

    cel_mix = nt.nodes.new("ShaderNodeMix")
    cel_mix.data_type = "RGBA"
    cel_mix.blend_type = "MIX"
    cel_mix.location = (360, 160)
    nt.links.new(cel_factor_sock, cel_mix.inputs["Factor"])
    nt.links.new(shad_mul.outputs[2], cel_mix.inputs[6])
    nt.links.new(lit_col_sock, cel_mix.inputs[7])
    final_col = cel_mix.outputs[2]

    # Face DynamicallyAO (_DynAO) subtle crevice modulation
    if is_face and dyn_ao_img:
        tex_dynao = nt.nodes.new("ShaderNodeTexImage")
        tex_dynao.image = dyn_ao_img
        tex_dynao.location = (-900, -640)
        if uv_vec_sock is not None:
            nt.links.new(uv_vec_sock, tex_dynao.inputs["Vector"])
        dynao_mul = nt.nodes.new("ShaderNodeMix")
        dynao_mul.data_type = "RGBA"
        dynao_mul.blend_type = "MULTIPLY"
        dynao_mul.inputs["Factor"].default_value = 0.45
        dynao_mul.location = (440, 160)
        nt.links.new(final_col, dynao_mul.inputs[6])
        nt.links.new(tex_dynao.outputs["Color"], dynao_mul.inputs[7])
        final_col = dynao_mul.outputs[2]
        diag["features"]["faceDynAo"] = "Reconstructed"

    # Full-channel MRA (R=Metallic, G=Roughness, B=AO)
    if orm_img and not is_face:
        tex_orm = nt.nodes.new("ShaderNodeTexImage")
        tex_orm.image = orm_img
        tex_orm.location = (-900, -100)
        if uv_vec_sock is not None:
            nt.links.new(uv_vec_sock, tex_orm.inputs["Vector"])
        sep_orm = nt.nodes.new("ShaderNodeSeparateColor")
        sep_orm.location = (-650, -100)
        nt.links.new(tex_orm.outputs["Color"], sep_orm.inputs["Color"])

        # AO crevice darkening from Blue channel
        ao_mul = nt.nodes.new("ShaderNodeMix")
        ao_mul.data_type = "RGBA"
        ao_mul.blend_type = "MULTIPLY"
        ao_mul.inputs["Factor"].default_value = 0.35
        ao_mul.location = (440, 160)
        nt.links.new(final_col, ao_mul.inputs[6])
        nt.links.new(sep_orm.outputs["Blue"], ao_mul.inputs[7])
        final_col = ao_mul.outputs[2]

        # Specular highlight via Glossy BSDF -> ShaderToRGB (G=Roughness, R=Metallic)
        glossy = nt.nodes.new("ShaderNodeBsdfGlossy")
        glossy.location = (-400, -180)
        spec_tint = nt.nodes.new("ShaderNodeMix")
        spec_tint.data_type = "RGBA"
        spec_tint.blend_type = "MIX"
        spec_tint.inputs[6].default_value = (1.0, 1.0, 1.0, 1.0)
        spec_tint.location = (-520, -180)
        nt.links.new(sep_orm.outputs["Red"], spec_tint.inputs["Factor"])
        nt.links.new(lit_col_sock, spec_tint.inputs[7])
        nt.links.new(spec_tint.outputs[2], glossy.inputs["Color"])
        nt.links.new(sep_orm.outputs["Green"], glossy.inputs["Roughness"])
        if norm_sock:
            nt.links.new(norm_sock, glossy.inputs["Normal"])

        gs2rgb = nt.nodes.new("ShaderNodeShaderToRGB")
        gs2rgb.location = (-200, -180)
        nt.links.new(glossy.outputs["BSDF"], gs2rgb.inputs["Shader"])

        met_fac = nt.nodes.new("ShaderNodeMath")
        met_fac.operation = "MULTIPLY_ADD"
        met_fac.inputs[1].default_value = 0.45
        met_fac.inputs[2].default_value = spec_strength
        met_fac.use_clamp = True
        met_fac.location = (360, -40)
        nt.links.new(sep_orm.outputs["Red"], met_fac.inputs[0])

        spec_mix = nt.nodes.new("ShaderNodeMix")
        spec_mix.data_type = "RGBA"
        spec_mix.blend_type = "ADD"
        spec_mix.location = (530, 160)
        nt.links.new(met_fac.outputs["Value"], spec_mix.inputs["Factor"])
        nt.links.new(final_col, spec_mix.inputs[6])
        nt.links.new(gs2rgb.outputs["Color"], spec_mix.inputs[7])
        final_col = spec_mix.outputs[2]
        diag["features"]["mraFullChannel"] = "Reconstructed"

    # Subtle Fresnel rim
    if rim_strength > 0.0:
        lw = nt.nodes.new("ShaderNodeLayerWeight")
        lw.inputs["Blend"].default_value = 0.28
        lw.location = (160, 320)
        rim_ramp = nt.nodes.new("ShaderNodeMapRange")
        rim_ramp.clamp = True
        rim_ramp.inputs["From Min"].default_value = 0.62
        rim_ramp.inputs["From Max"].default_value = 0.88
        rim_ramp.location = (340, 320)
        nt.links.new(lw.outputs["Facing"], rim_ramp.inputs["Value"])

        rim_mix = nt.nodes.new("ShaderNodeMix")
        rim_mix.data_type = "RGBA"
        rim_mix.blend_type = "SCREEN"
        rim_mix.inputs[7].default_value = (0.72, 0.78, 0.92, 1.0)
        rim_mix.location = (600, 220)
        rim_scale = nt.nodes.new("ShaderNodeMath")
        rim_scale.operation = "MULTIPLY"
        rim_scale.inputs[1].default_value = rim_strength
        rim_scale.location = (480, 320)
        nt.links.new(rim_ramp.outputs["Result"], rim_scale.inputs[0])
        nt.links.new(rim_scale.outputs["Value"], rim_mix.inputs["Factor"])
        nt.links.new(final_col, rim_mix.inputs[6])
        final_col = rim_mix.outputs[2]

    # Hair AnisoMaskPS specular ring highlight
    if is_hair and aniso_img:
        aniso_tex = nt.nodes.new("ShaderNodeTexImage")
        aniso_tex.image = aniso_img
        aniso_tex.location = (-400, 420)
        aniso_sep = nt.nodes.new("ShaderNodeSeparateColor")
        aniso_sep.location = (-180, 420)
        nt.links.new(aniso_tex.outputs["Color"], aniso_sep.inputs["Color"])

        lw_h = nt.nodes.new("ShaderNodeLayerWeight")
        lw_h.inputs["Blend"].default_value = 0.45
        lw_h.location = (-180, 560)
        band = nt.nodes.new("ShaderNodeMapRange")
        band.clamp = True
        band.inputs["From Min"].default_value = 0.25
        band.inputs["From Max"].default_value = 0.55
        band.location = (40, 520)
        nt.links.new(lw_h.outputs["Facing"], band.inputs["Value"])

        aniso_mul = nt.nodes.new("ShaderNodeMath")
        aniso_mul.operation = "MULTIPLY"
        aniso_mul.location = (260, 460)
        nt.links.new(aniso_sep.outputs["Red"], aniso_mul.inputs[0])
        nt.links.new(band.outputs["Result"], aniso_mul.inputs[1])

        aniso_scale = nt.nodes.new("ShaderNodeMath")
        aniso_scale.operation = "MULTIPLY"
        aniso_scale.inputs[1].default_value = 0.28
        aniso_scale.location = (430, 460)
        nt.links.new(aniso_mul.outputs["Value"], aniso_scale.inputs[0])

        aniso_add = nt.nodes.new("ShaderNodeMix")
        aniso_add.data_type = "RGBA"
        aniso_add.blend_type = "SCREEN"
        aniso_add.inputs[7].default_value = (0.95, 0.92, 1.0, 1.0)
        aniso_add.location = (600, 380)
        nt.links.new(aniso_scale.outputs["Value"], aniso_add.inputs["Factor"])
        nt.links.new(final_col, aniso_add.inputs[6])
        final_col = aniso_add.outputs[2]
        diag["features"]["anisoMask"] = "Reconstructed"

    # Output via Emission (already shaded by EEVEE light!) + Alpha clip / OpacityBrow approximation
    emis = nt.nodes.new("ShaderNodeEmission")
    emis.inputs["Strength"].default_value = 1.0
    emis.location = (680, 60)
    nt.links.new(final_col, emis.inputs["Color"])

    blend = (mat_meta or {}).get("blendMode") or "opaque"
    cutoff = float((mat_meta or {}).get("alphaCutoff") or 0.3333)
    if base_alpha_sock is not None and blend in ("masked", "translucent"):
        transp = nt.nodes.new("ShaderNodeBsdfTransparent")
        transp.location = (680, -80)
        if blend == "masked":
            gt = nt.nodes.new("ShaderNodeMath")
            gt.operation = "GREATER_THAN"
            gt.inputs[1].default_value = cutoff
            gt.location = (520, -140)
            nt.links.new(base_alpha_sock, gt.inputs[0])
            alpha_out_sock = gt.outputs["Value"]
            if is_front_hair:
                brow_light = float(scalars.get("OpacityBrow Light Opacity Intensity", 0.5))
                brow_shade = float(scalars.get("OpacityBrow Shade Opacity Intensity", 0.3))
                # Subtle single-pass translucency approximation (78%–88% opacity where bangs pass cutoff)
                # Honest note: true UE5 CustomStencil eyebrow pass is not native in single-pass EEVEE.
                brow_alpha = max(0.76, min(0.92, 0.65 + 0.35 * max(brow_light, brow_shade)))
                op_mul = nt.nodes.new("ShaderNodeMath")
                op_mul.operation = "MULTIPLY"
                op_mul.inputs[1].default_value = brow_alpha
                op_mul.location = (620, -180)
                nt.links.new(alpha_out_sock, op_mul.inputs[0])
                alpha_out_sock = op_mul.outputs["Value"]
                mix_sh = nt.nodes.new("ShaderNodeMixShader")
                mix_sh.location = (780, 0)
                nt.links.new(alpha_out_sock, mix_sh.inputs["Fac"])
                nt.links.new(transp.outputs["BSDF"], mix_sh.inputs[1])
                nt.links.new(emis.outputs["Emission"], mix_sh.inputs[2])
                nt.links.new(mix_sh.outputs["Shader"], out.inputs["Surface"])
                _set_surface_method(mat, "BLENDED")
                diag["features"]["opacityBrow"] = "Approximated (Single-Pass EEVEE; UE5 CustomStencil Not Native)"
            else:
                mix_sh = nt.nodes.new("ShaderNodeMixShader")
                mix_sh.location = (780, 0)
                nt.links.new(alpha_out_sock, mix_sh.inputs["Fac"])
                nt.links.new(transp.outputs["BSDF"], mix_sh.inputs[1])
                nt.links.new(emis.outputs["Emission"], mix_sh.inputs[2])
                nt.links.new(mix_sh.outputs["Shader"], out.inputs["Surface"])
                _set_surface_method(mat, "DITHERED")
        else:
            mix_sh = nt.nodes.new("ShaderNodeMixShader")
            mix_sh.location = (780, 0)
            nt.links.new(base_alpha_sock, mix_sh.inputs["Fac"])
            nt.links.new(transp.outputs["BSDF"], mix_sh.inputs[1])
            nt.links.new(emis.outputs["Emission"], mix_sh.inputs[2])
            nt.links.new(mix_sh.outputs["Shader"], out.inputs["Surface"])
            _set_surface_method(mat, "BLENDED")
    else:
        nt.links.new(emis.outputs["Emission"], out.inputs["Surface"])

    mat.use_backface_culling = not bool((mat_meta or {}).get("doubleSided", False)) and not is_hair
    return diag


def _build_eye_surface(mat, mat_meta, bundle_dir, mode):
    mat.use_nodes = True
    nt = mat.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    out.location = (650, 0)

    base_img = _resolve_tex(mat, mat_meta, bundle_dir, "baseColorTexture", ["_d", "pupil", "eyetrans"], "sRGB")
    emis_img = _resolve_tex(mat, mat_meta, bundle_dir, "emissiveTexture", ["_e"], "sRGB")
    transp = nt.nodes.new("ShaderNodeBsdfTransparent")
    transp.location = (250, -100)

    if mode == "eyeCornea":
        # Cornea lens: nearly transparent glossy reflection so iris/pupil stay crisp
        glossy = nt.nodes.new("ShaderNodeBsdfGlossy")
        glossy.inputs["Color"].default_value = (1.0, 1.0, 1.0, 1.0)
        glossy.inputs["Roughness"].default_value = 0.04
        glossy.location = (250, 120)
        mix_sh = nt.nodes.new("ShaderNodeMixShader")
        mix_sh.inputs["Fac"].default_value = 0.08
        mix_sh.location = (480, 0)
        nt.links.new(transp.outputs["BSDF"], mix_sh.inputs[1])
        nt.links.new(glossy.outputs["BSDF"], mix_sh.inputs[2])
        nt.links.new(mix_sh.outputs["Shader"], out.inputs["Surface"])
        _set_surface_method(mat, "BLENDED")
        mat.use_backface_culling = True
        return

    if mode == "eyeModulate":
        # Lash fake shadow: soft dark translucent multiply approximation
        shad = nt.nodes.new("ShaderNodeBsdfDiffuse")
        shad.inputs["Color"].default_value = (0.14, 0.09, 0.11, 1.0)
        shad.location = (250, 120)
        mix_sh = nt.nodes.new("ShaderNodeMixShader")
        mix_sh.location = (480, 0)
        if base_img:
            tex = nt.nodes.new("ShaderNodeTexImage")
            tex.image = base_img
            tex.location = (-200, 120)
            fac = nt.nodes.new("ShaderNodeMath")
            fac.operation = "MULTIPLY"
            fac.inputs[1].default_value = 0.35
            fac.location = (60, 120)
            nt.links.new(tex.outputs["Alpha"], fac.inputs[0])
            nt.links.new(fac.outputs["Value"], mix_sh.inputs["Fac"])
        else:
            mix_sh.inputs["Fac"].default_value = 0.25
        nt.links.new(transp.outputs["BSDF"], mix_sh.inputs[1])
        nt.links.new(shad.outputs["BSDF"], mix_sh.inputs[2])
        nt.links.new(mix_sh.outputs["Shader"], out.inputs["Surface"])
        _set_surface_method(mat, "BLENDED")
        mat.use_backface_culling = True
        return

    if mode == "eyeAdditive":
        # Iris ring additive glow
        emis = nt.nodes.new("ShaderNodeEmission")
        emis.inputs["Strength"].default_value = 0.45
        emis.location = (250, 120)
        add_sh = nt.nodes.new("ShaderNodeAddShader")
        add_sh.location = (480, 0)
        if base_img:
            tex = nt.nodes.new("ShaderNodeTexImage")
            tex.image = base_img
            tex.location = (-200, 120)
            nt.links.new(tex.outputs["Color"], emis.inputs["Color"])
        nt.links.new(transp.outputs["BSDF"], add_sh.inputs[0])
        nt.links.new(emis.outputs["Emission"], add_sh.inputs[1])
        nt.links.new(add_sh.outputs["Shader"], out.inputs["Surface"])
        _set_surface_method(mat, "BLENDED")
        mat.use_backface_culling = True
        return

    # characterEye (Pupil): crisp lit + subtle emissive iris
    emis = nt.nodes.new("ShaderNodeEmission")
    emis.inputs["Strength"].default_value = 0.95
    emis.location = (400, 60)
    if base_img:
        tex = nt.nodes.new("ShaderNodeTexImage")
        tex.image = base_img
        tex.location = (-250, 120)
        col_out = tex.outputs["Color"]
        if emis_img:
            etex = nt.nodes.new("ShaderNodeTexImage")
            etex.image = emis_img
            etex.location = (-250, -120)
            add_c = nt.nodes.new("ShaderNodeMix")
            add_c.data_type = "RGBA"
            add_c.blend_type = "ADD"
            add_c.inputs["Factor"].default_value = 0.35
            add_c.location = (100, 60)
            nt.links.new(col_out, add_c.inputs[6])
            nt.links.new(etex.outputs["Color"], add_c.inputs[7])
            col_out = add_c.outputs[2]
        nt.links.new(col_out, emis.inputs["Color"])
    nt.links.new(emis.outputs["Emission"], out.inputs["Surface"])


def _build_reactor_surface(mat, mat_meta, bundle_dir):
    mat.use_nodes = True
    nt = mat.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    out.location = (600, 0)

    vectors = (mat_meta or {}).get("vectorParams") or {}
    tint = vectors.get("Center Color Tint") or [0.37, 0.33, 1.0, 1.0]
    central_img = _resolve_extra_tex(mat_meta, bundle_dir, ["central tex", "flowlight_colortex"], "sRGB")

    bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
    bsdf.inputs["Base Color"].default_value = (tint[0] * 0.4, tint[1] * 0.4, tint[2] * 0.5, 1.0)
    bsdf.inputs["Roughness"].default_value = 0.12
    bsdf.inputs["Metallic"].default_value = 0.15
    if "Emission Color" in bsdf.inputs:
        bsdf.inputs["Emission Color"].default_value = (tint[0], tint[1], tint[2], 1.0)
        bsdf.inputs["Emission Strength"].default_value = 1.6
    bsdf.location = (250, 0)

    if central_img:
        tex = nt.nodes.new("ShaderNodeTexImage")
        tex.image = central_img
        tex.location = (-250, 0)
        mul = nt.nodes.new("ShaderNodeMix")
        mul.data_type = "RGBA"
        mul.blend_type = "MULTIPLY"
        mul.inputs["Factor"].default_value = 1.0
        mul.inputs[7].default_value = (tint[0], tint[1], tint[2], 1.0)
        mul.location = (0, 0)
        nt.links.new(tex.outputs["Color"], mul.inputs[6])
        if "Emission Color" in bsdf.inputs:
            nt.links.new(mul.outputs[2], bsdf.inputs["Emission Color"])

    nt.links.new(bsdf.outputs["BSDF"], out.inputs["Surface"])


def _is_vertex_color_node(node):
    return node is not None and node.type in ("VERTEX_COLOR", "ATTRIBUTE")


def _strip_vertex_color_from_base_color(nt, bsdf, mat_meta):
    base_in = bsdf.inputs.get("Base Color")
    if not base_in or not base_in.is_linked:
        return
    src_link = base_in.links[0]
    src_node = src_link.from_node

    if _is_vertex_color_node(src_node):
        nt.links.remove(src_link)
        bc = (mat_meta or {}).get("baseColor")
        if bc and len(bc) >= 3:
            r, g, b = float(bc[0]), float(bc[1]), float(bc[2])
            if max(r, g, b) > 0.05:
                base_in.default_value = (r, g, b, 1.0)
                return
        base_in.default_value = (0.62, 0.60, 0.57, 1.0)
        return

    if src_node.type in ("MIX", "MIX_RGB"):
        non_vc_socket = None
        has_vc = False
        for sock in src_node.inputs:
            if not sock.is_linked:
                continue
            upstream = sock.links[0].from_node
            if _is_vertex_color_node(upstream):
                has_vc = True
            elif upstream.type in ("MIX", "MIX_RGB"):
                sub_has_vc = any(
                    s.is_linked and _is_vertex_color_node(s.links[0].from_node)
                    for s in upstream.inputs
                )
                if sub_has_vc:
                    has_vc = True
                    for s in upstream.inputs:
                        if s.is_linked and not _is_vertex_color_node(s.links[0].from_node):
                            non_vc_socket = s.links[0].from_socket
                            break
                elif non_vc_socket is None:
                    non_vc_socket = sock.links[0].from_socket
            elif non_vc_socket is None:
                non_vc_socket = sock.links[0].from_socket

        if has_vc:
            nt.links.remove(src_link)
            if non_vc_socket is not None:
                nt.links.new(non_vc_socket, base_in)
            else:
                base_in.default_value = (0.62, 0.60, 0.57, 1.0)


def _collect_texarray_slices(mat_meta, bundle_dir, prefix="BaseMap_Slice"):
    extra = (mat_meta or {}).get("extraTextures") or {}
    slices = []
    for idx in range(8):
        key = f"{prefix}{idx}"
        rel = extra.get(key)
        if not rel:
            continue
        img = _load_image_cached(os.path.join(bundle_dir, rel), "sRGB")
        if img:
            slices.append((idx, img))
    return slices


def _wire_texarray_selector(nt, slices, mat_meta):
    # Drive slice selection via object customPrimitiveData (deducer_cpd0) + TexArrayIndex0Offset,
    # falling back to ObjectInfo.Random quantized across slices when CPD is absent.
    scalars = (mat_meta or {}).get("scalarParams") or {}
    offset = float(scalars.get("TexArrayIndex0Offset", 0.0))

    attr = nt.nodes.new("ShaderNodeAttribute")
    attr.attribute_type = "OBJECT"
    attr.attribute_name = "deducer_cpd0"
    attr.location = (-1350, 420)

    obj_info = nt.nodes.new("ShaderNodeObjectInfo")
    obj_info.location = (-1350, 260)

    rand_idx = nt.nodes.new("ShaderNodeMath")
    rand_idx.operation = "FLOOR"
    rand_idx.location = (-960, 260)
    rand_scale = nt.nodes.new("ShaderNodeMath")
    rand_scale.operation = "MULTIPLY"
    rand_scale.inputs[1].default_value = float(len(slices))
    rand_scale.location = (-1140, 260)
    nt.links.new(obj_info.outputs["Random"], rand_scale.inputs[0])
    nt.links.new(rand_scale.outputs["Value"], rand_idx.inputs[0])

    # Use CPD0 when > 0 else ObjectInfo.Random
    has_cpd = nt.nodes.new("ShaderNodeMath")
    has_cpd.operation = "GREATER_THAN"
    has_cpd.inputs[1].default_value = 0.001
    has_cpd.location = (-1140, 420)
    nt.links.new(attr.outputs["Fac"], has_cpd.inputs[0])

    sel_raw = nt.nodes.new("ShaderNodeMix")
    sel_raw.data_type = "FLOAT"
    sel_raw.location = (-780, 340)
    nt.links.new(has_cpd.outputs["Value"], sel_raw.inputs["Factor"])
    nt.links.new(rand_idx.outputs["Value"], sel_raw.inputs[2])
    nt.links.new(attr.outputs["Fac"], sel_raw.inputs[3])

    add_off = nt.nodes.new("ShaderNodeMath")
    add_off.operation = "ADD"
    add_off.inputs[1].default_value = offset
    add_off.location = (-600, 340)
    nt.links.new(sel_raw.outputs[0], add_off.inputs[0])

    mod_n = nt.nodes.new("ShaderNodeMath")
    mod_n.operation = "FLOORED_MODULO"
    mod_n.inputs[1].default_value = float(len(slices))
    mod_n.location = (-430, 340)
    nt.links.new(add_off.outputs["Value"], mod_n.inputs[0])

    tex_nodes = []
    for i, (s_idx, img) in enumerate(slices):
        tn = nt.nodes.new("ShaderNodeTexImage")
        tn.image = img
        tn.location = (-950, -80 * i)
        tex_nodes.append((i, tn))

    cur_sock = tex_nodes[0][1].outputs["Color"]
    for i, tn in tex_nodes[1:]:
        cmp_n = nt.nodes.new("ShaderNodeMath")
        cmp_n.operation = "COMPARE"
        cmp_n.inputs[1].default_value = float(i)
        cmp_n.inputs[2].default_value = 0.45
        cmp_n.location = (-260, 260 - 70 * i)
        nt.links.new(mod_n.outputs["Value"], cmp_n.inputs[0])

        mix_s = nt.nodes.new("ShaderNodeMix")
        mix_s.data_type = "RGBA"
        mix_s.blend_type = "MIX"
        mix_s.location = (-80, 220 - 70 * i)
        nt.links.new(cmp_n.outputs["Value"], mix_s.inputs["Factor"])
        nt.links.new(cur_sock, mix_s.inputs[6])
        nt.links.new(tn.outputs["Color"], mix_s.inputs[7])
        cur_sock = mix_s.outputs[2]
    return cur_sock


def _build_world_env_surface(mat, mat_meta, bundle_dir):
    # Clean PBR + TexArray multi-slice + ColorCard LUT + Dirt4LayerMask + WaterStain4LayerMask + DX normal
    diag = {
        "name": mat.name,
        "profile": (mat_meta or {}).get("semanticClass") or (mat_meta or {}).get("shaderProfile") or "worldEnv",
        "features": {},
    }
    if not mat.use_nodes:
        return diag
    nt = mat.node_tree
    bsdf = next((n for n in nt.nodes if n.type == "BSDF_PRINCIPLED"), None)
    if not bsdf:
        return diag

    _strip_vertex_color_from_base_color(nt, bsdf, mat_meta)
    base_in = bsdf.inputs.get("Base Color")
    scalars = (mat_meta or {}).get("scalarParams") or {}
    vectors = (mat_meta or {}).get("vectorParams") or {}

    # 1. Real UTexture2DArray multi-slice sampling when BaseMap_Slice* exist
    slices = _collect_texarray_slices(mat_meta, bundle_dir, "BaseMap_Slice")
    if base_in and len(slices) >= 2:
        if base_in.is_linked:
            nt.links.remove(base_in.links[0])
        slice_sock = _wire_texarray_selector(nt, slices, mat_meta)
        nt.links.new(slice_sock, base_in)
        diag["features"]["texArray"] = f"Reconstructed ({len(slices)} slices)"

    # 2. Real ColorCardTexture LUT sampling (UV-row lookup) when ColorCardTexture exists
    cc_img = _resolve_extra_tex(mat_meta, bundle_dir, ["colorcard"], "sRGB")
    if base_in and base_in.is_linked and cc_img is not None:
        prev_sock = base_in.links[0].from_socket
        nt.links.remove(base_in.links[0])

        cc_tex = nt.nodes.new("ShaderNodeTexImage")
        cc_tex.image = cc_img
        cc_tex.interpolation = "Closest"
        cc_tex.extension = "EXTEND"
        cc_tex.location = (-360, 480)

        cc_w = max(1, cc_img.size[0])
        cc_h = max(1, cc_img.size[1])
        cc_row = float(scalars.get("ColorCardRow", scalars.get("ColorCardIndex0Row", 0.0)))
        v_coord = max(0.02, min(0.98, 1.0 - (cc_row + 0.5) / float(cc_h)))

        # Sample ColorCard column from base luminance / object variation
        bw = nt.nodes.new("ShaderNodeRGBToBW")
        bw.location = (-740, 480)
        nt.links.new(prev_sock, bw.inputs["Color"])

        comb_uv = nt.nodes.new("ShaderNodeCombineXYZ")
        comb_uv.inputs["Y"].default_value = v_coord
        comb_uv.location = (-550, 480)
        nt.links.new(bw.outputs["Val"], comb_uv.inputs["X"])
        nt.links.new(comb_uv.outputs["Vector"], cc_tex.inputs["Vector"])

        cc_mul = nt.nodes.new("ShaderNodeMix")
        cc_mul.data_type = "RGBA"
        cc_mul.blend_type = "MULTIPLY"
        cc_mul.inputs["Factor"].default_value = 0.65
        cc_mul.location = (-120, 420)
        nt.links.new(prev_sock, cc_mul.inputs[6])
        nt.links.new(cc_tex.outputs["Color"], cc_mul.inputs[7])
        nt.links.new(cc_mul.outputs[2], base_in)
        diag["features"]["colorCardLut"] = f"Reconstructed ({cc_w}x{cc_h}, row={int(cc_row)})"
    elif base_in and base_in.is_linked and vectors:
        # Fallback vectorParams tint when no ColorCardTexture exists
        tint_vec = None
        for vk, vv in vectors.items():
            if any(tok in vk.lower() for tok in ("tint", "colorcard", "basecolor")) and len(vv) >= 3:
                r, g, b = float(vv[0]), float(vv[1]), float(vv[2])
                if 0.15 <= max(r, g, b) <= 1.25 and not (abs(r - 1.0) < 0.02 and abs(g - 1.0) < 0.02 and abs(b - 1.0) < 0.02):
                    tint_vec = (max(0.35, min(1.05, r)), max(0.35, min(1.05, g)), max(0.35, min(1.05, b)), 1.0)
                    break
        if tint_vec is not None:
            prev_sock = base_in.links[0].from_socket
            nt.links.remove(base_in.links[0])
            tint_mix = nt.nodes.new("ShaderNodeMix")
            tint_mix.data_type = "RGBA"
            tint_mix.blend_type = "MULTIPLY"
            tint_mix.inputs["Factor"].default_value = 0.45
            tint_mix.inputs[7].default_value = tint_vec
            tint_mix.location = (-180, 120)
            nt.links.new(prev_sock, tint_mix.inputs[6])
            nt.links.new(tint_mix.outputs[2], base_in)
            diag["features"]["colorCardLut"] = "Approximated (VectorTint)"

    # 3. Real Dirt4LayerMask & WaterStain4LayerMask UV blending
    dirt_img = _resolve_extra_tex(mat_meta, bundle_dir, ["dirt4layermask", "dirtmask"], "Non-Color")
    if base_in and base_in.is_linked and dirt_img is not None:
        prev_sock = base_in.links[0].from_socket
        nt.links.remove(base_in.links[0])

        d_tex = nt.nodes.new("ShaderNodeTexImage")
        d_tex.image = dirt_img
        d_tex.location = (-550, 680)
        d_sep = nt.nodes.new("ShaderNodeSeparateColor")
        d_sep.location = (-340, 680)
        nt.links.new(d_tex.outputs["Color"], d_sep.inputs["Color"])

        d_op = float(scalars.get("DirtMaskOpacity", scalars.get("DirtOpacity", 0.35)))
        d_scale = nt.nodes.new("ShaderNodeMath")
        d_scale.operation = "MULTIPLY"
        d_scale.inputs[1].default_value = max(0.05, min(0.85, d_op))
        d_scale.location = (-160, 680)
        nt.links.new(d_sep.outputs["Red"], d_scale.inputs[0])

        d_col = vectors.get("DirtColor") or [0.22, 0.24, 0.22, 1.0]
        d_mix = nt.nodes.new("ShaderNodeMix")
        d_mix.data_type = "RGBA"
        d_mix.blend_type = "MIX"
        d_mix.inputs[7].default_value = (min(1.0, float(d_col[0])), min(1.0, float(d_col[1])), min(1.0, float(d_col[2])), 1.0)
        d_mix.location = (40, 620)
        nt.links.new(d_scale.outputs["Value"], d_mix.inputs["Factor"])
        nt.links.new(prev_sock, d_mix.inputs[6])
        nt.links.new(d_mix.outputs[2], base_in)
        diag["features"]["dirtMask"] = "Reconstructed"

    leak_img = _resolve_extra_tex(mat_meta, bundle_dir, ["waterstain4layermask", "waterstain", "leak"], "Non-Color")
    if base_in and base_in.is_linked and leak_img is not None:
        prev_sock = base_in.links[0].from_socket
        nt.links.remove(base_in.links[0])

        l_tex = nt.nodes.new("ShaderNodeTexImage")
        l_tex.image = leak_img
        l_tex.location = (-550, 860)
        l_sep = nt.nodes.new("ShaderNodeSeparateColor")
        l_sep.location = (-340, 860)
        nt.links.new(l_tex.outputs["Color"], l_sep.inputs["Color"])

        l_scale = nt.nodes.new("ShaderNodeMath")
        l_scale.operation = "MULTIPLY"
        l_scale.inputs[1].default_value = 0.55
        l_scale.location = (-160, 860)
        nt.links.new(l_sep.outputs["Red"], l_scale.inputs[0])

        l_col = vectors.get("WaterStainColorMultiply") or [0.28, 0.25, 0.20, 1.0]
        l_mix = nt.nodes.new("ShaderNodeMix")
        l_mix.data_type = "RGBA"
        l_mix.blend_type = "MULTIPLY"
        l_mix.inputs[7].default_value = (min(1.0, float(l_col[0])), min(1.0, float(l_col[1])), min(1.0, float(l_col[2])), 1.0)
        l_mix.location = (180, 780)
        nt.links.new(l_scale.outputs["Value"], l_mix.inputs["Factor"])
        nt.links.new(prev_sock, l_mix.inputs[6])
        nt.links.new(l_mix.outputs[2], base_in)
        diag["features"]["waterStainMask"] = "Reconstructed"

    norm_img = _resolve_tex(mat, mat_meta, bundle_dir, "normalTexture", ["_n", "normal"], "Non-Color")
    if norm_img:
        for n in list(nt.nodes):
            if n.type == "NORMAL_MAP":
                nt.nodes.remove(n)
        norm_sock = _add_dx_normal_chain(nt, norm_img, 1.0)
        if norm_sock:
            nt.links.new(norm_sock, bsdf.inputs["Normal"])

    blend = (mat_meta or {}).get("blendMode") or "opaque"
    if blend == "masked":
        _set_surface_method(mat, "DITHERED")
    elif blend == "translucent":
        _set_surface_method(mat, "BLENDED")
    mat.use_backface_culling = not bool((mat_meta or {}).get("doubleSided", False))

    if "Emission Strength" in bsdf.inputs and bsdf.inputs["Emission Strength"].default_value > 3.0:
        bsdf.inputs["Emission Strength"].default_value = 2.0
    return diag


def _merge_lod_sibling_meta(clean_name, meta, materials_by_name):
    if not meta:
        return meta
    for suffix in ("_LOD2", "_LOD1", "_LOD0"):
        if clean_name.endswith(suffix):
            sib = materials_by_name.get(clean_name[:-len(suffix)])
            if not sib:
                return meta
            merged = dict(meta)
            for map_key in ("extraTextures", "scalarParams", "vectorParams"):
                base_dict = dict(sib.get(map_key) or {})
                cur_dict = dict(meta.get(map_key) or {})
                base_dict.update(cur_dict)
                if base_dict:
                    merged[map_key] = base_dict
            return merged
    return meta


def _build_emissive_effect_surface(mat, mat_meta, bundle_dir, sub_image_size=None):
    mat.use_nodes = True
    nt = mat.node_tree
    nt.nodes.clear()
    profile = (mat_meta or {}).get("semanticClass") or (mat_meta or {}).get("shaderProfile") or "emissiveFire"
    diag = {"name": mat.name, "profile": profile, "features": {"emissiveEffect": "Reconstructed"}}

    out = nt.nodes.new("ShaderNodeOutputMaterial")
    out.location = (680, 0)

    uv_vec_sock, has_uv_xform, has_sub = _add_uv_mapping(nt, mat_meta, sub_image_size=sub_image_size)
    if has_uv_xform:
        diag["features"]["uvTransform"] = "Reconstructed"
    if has_sub:
        diag["features"]["subUvFlipbook"] = "Reconstructed"

    base_img = _resolve_tex(mat, mat_meta, bundle_dir, "baseColorTexture", ["_d", "basemap", "albedo", "noise", "flame"], "sRGB")
    emis_img = _resolve_tex(mat, mat_meta, bundle_dir, "emissiveTexture", ["_e", "emissive", "flame", "fire"], "sRGB")
    opac_img = _resolve_tex(mat, mat_meta, bundle_dir, "opacityTexture", ["_a", "opacity", "alpha", "mask"], "Non-Color")

    scalars = (mat_meta or {}).get("scalarParams") or {}
    raw_emis = (mat_meta or {}).get("emissiveColor")
    emis_col = raw_emis if (raw_emis and sum(float(c) for c in raw_emis[:3]) > 0.05) else [1.0, 0.85, 0.65]
    raw_tint = (mat_meta or {}).get("baseColorTint")
    tint = raw_tint if (raw_tint and sum(float(c) for c in raw_tint[:3]) > 0.05) else [1.0, 1.0, 1.0, 1.0]
    intensity = float(scalars.get("EmissiveIntensity", scalars.get("Emissive Intensity", 4.5)) or 4.5)
    if profile.startswith("vfx") or mat.name.startswith("MI_FX_") or mat.name.startswith("VFX_"):
        intensity = max(4.5, min(12.0, intensity))
    else:
        intensity = max(2.0, min(8.0, intensity))

    col_sock = None
    alpha_sock = None
    src_img = emis_img or base_img
    if src_img:
        tex = nt.nodes.new("ShaderNodeTexImage")
        tex.image = src_img
        tex.location = (-450, 120)
        if uv_vec_sock is not None:
            nt.links.new(uv_vec_sock, tex.inputs["Vector"])
        col_src = tex.outputs["Color"]
        if profile.startswith("vfx") or mat.name.startswith("MI_FX_") or mat.name.startswith("VFX_"):
            # Ensure dark/packed mask textures still emit visible glowing energy tinted by emissiveColor
            boost = nt.nodes.new("ShaderNodeMix")
            boost.data_type = "RGBA"
            boost.blend_type = "SCREEN"
            boost.inputs["Factor"].default_value = 0.65
            boost.inputs[7].default_value = (1.0, 1.0, 1.0, 1.0)
            boost.location = (-280, 120)
            nt.links.new(tex.outputs["Color"], boost.inputs[6])
            col_src = boost.outputs[2]
        col_mul = nt.nodes.new("ShaderNodeMix")
        col_mul.data_type = "RGBA"
        col_mul.blend_type = "MULTIPLY"
        col_mul.inputs["Factor"].default_value = 1.0
        col_mul.inputs[7].default_value = (
            max(0.05, float(emis_col[0]) * float(tint[0])),
            max(0.05, float(emis_col[1]) * float(tint[1])),
            max(0.05, float(emis_col[2]) * float(tint[2])),
            1.0,
        )
        col_mul.location = (-120, 120)
        nt.links.new(col_src, col_mul.inputs[6])
        col_sock = col_mul.outputs[2]
        alpha_sock = tex.outputs["Alpha"]
    else:
        rgb = nt.nodes.new("ShaderNodeRGB")
        rgb.outputs[0].default_value = (float(emis_col[0]), float(emis_col[1]), float(emis_col[2]), 1.0)
        rgb.location = (-180, 120)
        col_sock = rgb.outputs[0]

    if opac_img:
        tex_op = nt.nodes.new("ShaderNodeTexImage")
        tex_op.image = opac_img
        tex_op.location = (-450, -140)
        if uv_vec_sock is not None:
            nt.links.new(uv_vec_sock, tex_op.inputs["Vector"])
        alpha_sock = tex_op.outputs["Color"]

    emis = nt.nodes.new("ShaderNodeEmission")
    emis.inputs["Strength"].default_value = intensity
    emis.location = (180, 80)
    nt.links.new(col_sock, emis.inputs["Color"])

    blend = (mat_meta or {}).get("blendMode") or "translucent"
    if alpha_sock is None and blend in ("translucent", "additive"):
        # Soft radial falloff when no opacity/base alpha texture is available
        tc_r = nt.nodes.new("ShaderNodeTexCoord")
        tc_r.location = (-680, -300)
        sub_c = nt.nodes.new("ShaderNodeVectorMath")
        sub_c.operation = "SUBTRACT"
        sub_c.inputs[1].default_value = (0.5, 0.5, 0.0)
        sub_c.location = (-500, -300)
        nt.links.new(tc_r.outputs["UV"], sub_c.inputs[0])
        len_c = nt.nodes.new("ShaderNodeVectorMath")
        len_c.operation = "LENGTH"
        len_c.location = (-320, -300)
        nt.links.new(sub_c.outputs["Vector"], len_c.inputs[0])
        rad_ramp = nt.nodes.new("ShaderNodeMapRange")
        rad_ramp.clamp = True
        rad_ramp.inputs["From Min"].default_value = 0.48
        rad_ramp.inputs["From Max"].default_value = 0.05
        rad_ramp.location = (-140, -300)
        nt.links.new(len_c.outputs["Value"], rad_ramp.inputs["Value"])
        alpha_sock = rad_ramp.outputs["Result"]

    if alpha_sock is not None and blend in ("translucent", "masked", "additive"):
        transp = nt.nodes.new("ShaderNodeBsdfTransparent")
        transp.location = (180, -100)
        mix_sh = nt.nodes.new("ShaderNodeMixShader")
        mix_sh.location = (440, 0)
        nt.links.new(alpha_sock, mix_sh.inputs["Fac"])
        nt.links.new(transp.outputs["BSDF"], mix_sh.inputs[1])
        nt.links.new(emis.outputs["Emission"], mix_sh.inputs[2])
        nt.links.new(mix_sh.outputs["Shader"], out.inputs["Surface"])
        _set_surface_method(mat, "DITHERED" if blend == "masked" else "BLENDED")
    else:
        nt.links.new(emis.outputs["Emission"], out.inputs["Surface"])

    mat.use_backface_culling = False
    return diag


def apply_silver_palace_materials(materials_by_name, bundle_dir, mode="character"):
    applied = 0
    material_reports = []
    counts = {
        "texArrayReconstructed": 0,
        "colorCardLutReconstructed": 0,
        "colorCardApproximated": 0,
        "dirtMaskReconstructed": 0,
        "waterStainMaskReconstructed": 0,
        "faceSdfReconstructed": 0,
        "anisoMaskReconstructed": 0,
        "opacityBrowApproximated": 0,
        "mraFullChannelReconstructed": 0,
        "faceDynAoReconstructed": 0,
        "lbMaskReconstructed": 0,
        "uvTransformReconstructed": 0,
        "emissiveEffectReconstructed": 0,
        "subUvFlipbookReconstructed": 0,
    }
    for mat in bpy.data.materials:
        clean_name = mat.name.split(".")[0]
        meta = materials_by_name.get(clean_name) or materials_by_name.get(mat.name)
        meta = _merge_lod_sibling_meta(clean_name, meta, materials_by_name)
        profile = (meta or {}).get("semanticClass") or (meta or {}).get("shaderProfile") or ""

        if mode == "world":
            d = _build_world_env_surface(mat, meta, bundle_dir)
        elif profile in ("characterFace", "characterSkin"):
            d = _build_toon_surface(mat, meta, bundle_dir, shadow_tint=(0.88, 0.72, 0.70), rim_strength=0.06, is_face=True)
        elif profile in ("characterEye", "eyeAdditive", "eyeCornea", "eyeModulate"):
            _build_eye_surface(mat, meta, bundle_dir, profile)
            d = {"name": mat.name, "profile": profile, "features": {"eyeLayering": "Reconstructed"}}
        elif profile in ("hair", "frontHair"):
            d = _build_toon_surface(mat, meta, bundle_dir, shadow_tint=(0.60, 0.56, 0.68), rim_strength=0.22,
                                    is_hair=True, is_front_hair=(profile == "frontHair"))
        elif profile == "characterReactor":
            _build_reactor_surface(mat, meta, bundle_dir)
            d = {"name": mat.name, "profile": profile, "features": {"reactor": "Reconstructed"}}
        elif profile in ("characterToon", "characterPantyhose"):
            d = _build_toon_surface(mat, meta, bundle_dir, shadow_tint=(0.56, 0.52, 0.64), rim_strength=0.18, spec_strength=0.16)
        elif profile in ("emissiveFire", "vfxAdditive", "vfxTranslucent", "vfxMasked", "vfxDissolve"):
            d = _build_emissive_effect_surface(mat, meta, bundle_dir)
        else:
            d = _build_world_env_surface(mat, meta, bundle_dir)

        feats = d.get("features") or {}
        if "texArray" in feats:
            counts["texArrayReconstructed"] += 1
        if str(feats.get("colorCardLut", "")).startswith("Reconstructed"):
            counts["colorCardLutReconstructed"] += 1
        elif "colorCardLut" in feats:
            counts["colorCardApproximated"] += 1
        if "dirtMask" in feats:
            counts["dirtMaskReconstructed"] += 1
        if "waterStainMask" in feats:
            counts["waterStainMaskReconstructed"] += 1
        if "faceSdf" in feats:
            counts["faceSdfReconstructed"] += 1
        if "anisoMask" in feats:
            counts["anisoMaskReconstructed"] += 1
        if "opacityBrow" in feats:
            counts["opacityBrowApproximated"] += 1
        if "mraFullChannel" in feats:
            counts["mraFullChannelReconstructed"] += 1
        if "faceDynAo" in feats:
            counts["faceDynAoReconstructed"] += 1
        if "lightingBlendMask" in feats:
            counts["lbMaskReconstructed"] += 1
        if "uvTransform" in feats:
            counts["uvTransformReconstructed"] += 1
        if "emissiveEffect" in feats:
            counts["emissiveEffectReconstructed"] += 1
        if "subUvFlipbook" in feats:
            counts["subUvFlipbookReconstructed"] += 1
        material_reports.append(d)
        applied += 1

    return {
        "mode": mode,
        "materialsProcessed": applied,
        "featureCounts": counts,
        "materials": material_reports[:250],
    }


def setup_daytime_sky(scene):
    world = scene.world or bpy.data.worlds.new("SilverPalaceSky")
    scene.world = world
    world.use_nodes = True
    nt = world.node_tree
    nt.nodes.clear()

    out = nt.nodes.new("ShaderNodeOutputWorld")
    out.location = (500, 0)
    bg = nt.nodes.new("ShaderNodeBackground")
    bg.inputs["Strength"].default_value = 0.85
    bg.location = (250, 0)

    sky = nt.nodes.new("ShaderNodeTexSky")
    for candidate in ("MULTIPLE_SCATTERING", "SINGLE_SCATTERING", "NISHITA", "PREETHAM"):
        try:
            sky.sky_type = candidate
            break
        except TypeError:
            continue
    for attr, val in (("sun_disc", False), ("sun_elevation", 0.62), ("sun_rotation", 0.85), ("air_density", 1.2), ("dust_density", 1.0)):
        if hasattr(sky, attr):
            setattr(sky, attr, val)
    sky.location = (-50, 0)

    nt.links.new(sky.outputs["Color"], bg.inputs["Color"])
    nt.links.new(bg.outputs["Background"], out.inputs["Surface"])
