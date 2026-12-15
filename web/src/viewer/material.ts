import * as THREE from 'three'
import type { MaterialInfo } from './binary'
import type { TextureStore } from './textures'

const animatedTimeUniforms = new Set<{ value: number }>()

export function tickAnimatedMaterials(timeSec: number) {
  for (const u of animatedTimeUniforms) u.value = timeSec
}

/** "orm" / "mra" ...: a letter's position is its texture channel (o or a = occlusion, s = smoothness); "n" is a normal's x and y. */
function readLayout(layout: string | null) {
  // "nr" keeps a mask in blue and roughness in alpha.
  const text = (layout || 'orm').toLowerCase().replace(/^nr$/, 'n-r').replace('n', 'nn')
  const find = (pattern: RegExp) => {
    const i = text.search(pattern)
    return i >= 0 && i < 4 ? 'rgba'[i] : null
  }
  return { occlusion: find(/[oa]/), roughness: find(/r/), smoothness: find(/s/), metallic: find(/m/) }
}

/** Stencil value of eye pixels. */
const eyeStencil = 1

export async function buildMaterial(info: MaterialInfo, textures: TextureStore): Promise<THREE.Material> {
  const [r, g, b, alpha] = info.color ?? [1, 1, 1, 1]
  const blend = (info.blend ?? 'opaque').toLowerCase()
  const profile = info.shaderProfile ?? 'standard'
  const load = (path: string | null | undefined, srgb: boolean) => (path ? textures.load(path, srgb) : Promise.resolve(null))

  // 1. BLEND_Modulate / Eye FakeShadow (e.g. MI_MuninDefault_C_LashShadow01_A):
  // Unlit multiply blend where transparent pixels multiply by 1.0 (never rendering white opaque sheets).
  if (blend === 'modulate' || profile === 'eyeModulate') {
    const map = await load(info.baseColor, true)
    const mat = new THREE.MeshBasicMaterial({
      name: info.name,
      color: new THREE.Color(r, g, b),
      map,
      transparent: true,
      depthWrite: false,
      side: info.doubleSided ? THREE.DoubleSide : THREE.FrontSide,
      blending: THREE.CustomBlending,
      blendEquation: THREE.AddEquation,
      blendSrc: THREE.DstColorFactor,
      blendDst: THREE.ZeroFactor,
      toneMapped: false,
    })
    mat.onBeforeCompile = (shader) => {
      shader.fragmentShader = shader.fragmentShader.replace(
        '#include <map_fragment>',
        `#include <map_fragment>
        diffuseColor.rgb = mix(vec3(1.0), diffuseColor.rgb, diffuseColor.a);
        diffuseColor.a = 1.0;`,
      )
    }
    mat.customProgramCacheKey = () => 'deducer-eye-modulate'
    return mat
  }

  const layout = readLayout(info.ormLayout)
  const material = new THREE.MeshStandardMaterial({
    name: info.name,
    color: new THREE.Color(r, g, b),
    metalness: info.metallic ?? 0,
    roughness: info.roughness ?? 0.7,
    side: info.doubleSided ? THREE.DoubleSide : THREE.FrontSide,
  })

  const [map, normal, orm, emissive, emissiveMask, opacity, lutTable] = await Promise.all([
    load(info.baseColor, true),
    load(info.normal, false),
    load(info.orm, false),
    load(info.emissive, true),
    load(info.emissiveMask, false),
    load(info.opacity === info.baseColor ? null : info.opacity, false),
    load(info.foliageLut?.lut, true),
  ])

  // Texture2DArray materials (M_PBR_Building "TexArray"): each vertex picks its slice with the raw byte in
  // vertex colour alpha (2 = slice 2 …). Base, normal and packed maps are sampled from that slice in the shader
  // below; a 1×1 stand-in keeps three.js's normal/ORM code switched on, and the shader swaps its lookup.
  const isArray = (t: THREE.Texture | null) => !!t && ((t as THREE.CompressedArrayTexture).isCompressedArrayTexture || (t as THREE.DataArrayTexture).isDataArrayTexture)
  const baseArray = isArray(map) ? map : null
  const normalArray = isArray(normal) ? normal : null
  const ormArray = isArray(orm) ? orm : null
  const anyArray = !!(baseArray || normalArray || ormArray)
  material.map = baseArray ? null : map
  material.normalMap = normalArray ? arrayStandIn() : normal
  if (orm) {
    const packed = ormArray ? arrayStandIn() : orm
    if (layout.occlusion) material.aoMap = packed
    if (layout.roughness || layout.smoothness) { material.roughnessMap = packed; material.roughness = 1 }
    if (layout.metallic) { material.metalnessMap = packed; material.metalness = 1 }
    else material.metalness = 0
  }
  if (emissive) {
    material.emissiveMap = emissive
    material.emissive.set(0xffffff)
    material.emissiveIntensity = Math.min(2.5, info.emissiveColor?.[3] ?? 1)
  } else if (info.emissiveColor && !emissiveMask && (profile === 'emissiveFire' || blend === 'additive')) {
    // Only flood global emissive when there is no emissiveMask and the material is genuinely fire/additive.
    material.emissive.setRGB(info.emissiveColor[0] ?? 1, info.emissiveColor[1] ?? 0.5, info.emissiveColor[2] ?? 0.1)
    material.emissiveIntensity = Math.min(2.5, info.emissiveColor[3] ?? 1)
  }
  material.alphaMap = opacity

  const cameraFade = info.cameraFadeDistance ?? 0
  if (cameraFade > 0) {
    // Fake cloud / light card (MIT_Fake_Cloud…): soft coverage from CloudMap, gone when the camera is inside it.
    material.transparent = true
    material.depthWrite = false
    material.side = THREE.DoubleSide
  } else if (profile === 'frontHair') {
    // MIT_NewHair_FrontHair: the bangs are solid, except over the eyes and brows, where they are only as solid as
    // the game's "OpacityBrow" value. Those mark the stencil; this material draws everywhere else, and the copy
    // made below draws the marked pixels see-through. Both are in the transparent list so the face is drawn first.
    material.stencilWrite = true
    material.stencilRef = eyeStencil
    material.stencilFunc = THREE.NotEqualStencilFunc
    material.transparent = true
    material.depthWrite = true
    material.side = THREE.DoubleSide
  } else if (profile === 'hair') {
    material.alphaTest = info.alphaCutoff ?? 0.35
    material.alphaToCoverage = true
    material.depthWrite = true
    material.side = THREE.DoubleSide
  } else if (profile === 'emissiveFire' && (blend === 'translucent' || blend === 'additive' || !opacity)) {
    material.transparent = true
    material.depthWrite = false
    material.side = THREE.DoubleSide
    if (blend === 'additive' || !opacity) material.blending = THREE.AdditiveBlending
  } else if (blend.includes('mask')) {
    material.alphaTest = info.alphaCutoff ?? 0.333
  } else if (/trans|add|alpha/.test(blend)) {
    material.transparent = true
    material.depthWrite = false
    material.opacity = alpha
    if (blend.includes('add')) material.blending = THREE.AdditiveBlending
  }

  if (/_Decal_/i.test(info.name)) {
    // Mesh decals lie on the surface they decorate; pull them forward so they do not z-fight with it.
    material.polygonOffset = true
    material.polygonOffsetFactor = -1
    material.polygonOffsetUnits = -4
  }

  const timeUniform = { value: 0 }
  const hasAnimUv = !!(info.uvTransform && (info.uvTransform[4] !== 0 || info.uvTransform[5] !== 0)) || !!info.flipbook
  if (hasAnimUv || profile === 'emissiveFire') {
    animatedTimeUniforms.add(timeUniform)
    const origDispose = material.dispose.bind(material)
    material.dispose = () => {
      animatedTimeUniforms.delete(timeUniform)
      origDispose()
    }
  }

  const uvTr = info.uvTransform ?? [1, 1, 0, 0, 0, 0]
  const fb = info.flipbook ?? [1, 1, 0]
  const emCol = info.emissiveColor ?? [1, 0.55, 0.15, 1]
  const fr = info.fresnel ?? [0, 0, 1, 1, 1]
  const frontAlpha = info.frontHairOpacity ?? 0.62

  const hasCharShader = Boolean(info.characterShader)
  const isSkinProfile = profile === 'characterSkin' || profile === 'characterFace'
  if (isSkinProfile && !orm) material.roughness = Math.max(material.roughness, 0.58)
  const cs = info.characterShader
  const divCol = cs?.dividingLineColor ?? [0.72, 0.49, 0.4, 1]
  const divOff = cs?.dividingLineOffset ?? 0.65
  const rimFrac = Math.min(0.12, Math.max(0, cs?.rimFraction ?? 0.04))
  const rimExp = Math.max(1, cs?.rimExponent ?? 4)

  // Uniform objects the sequence player drives later (see `driveMaterial`); the shader takes these very objects.
  const emissiveColUniform = { value: new THREE.Vector4(emCol[0] ?? 1, emCol[1] ?? 0.5, emCol[2] ?? 0.1, Math.min(2.5, emCol[3] ?? 1)) }
  // Foliage LUT: x = LutNum, y = first row, z = rows per slot, w = 1 / LUT height. The NR texture (normal + mask) is the roughness map of this material.
  const foliage = info.foliageLut && lutTable && map && orm && material.roughnessMap === orm ? info.foliageLut : null
  const lutRowUniform = { value: new THREE.Vector4(foliage?.lutNum ?? 1, foliage?.rowStart ?? 0, foliage?.rowsPerSlot ?? 4, 1 / Math.max(1, (lutTable?.image as { height?: number } | undefined)?.height || 1024)) }
  if (foliage) material.userData.foliageLut = { row: lutRowUniform, placeholderSpecies: foliage.placeholderSpecies }
  const cameraFadeUniform = { value: cameraFade }

  material.onBeforeCompile = (shader) => {
    if (anyArray) {
      shader.uniforms.uBaseArray = { value: baseArray }
      shader.uniforms.uNormalArray = { value: normalArray }
      shader.uniforms.uOrmArray = { value: ormArray }
      shader.vertexShader = shader.vertexShader
        .replace('#include <common>', `#include <common>
        #if !defined(USE_COLOR) && !defined(USE_COLOR_ALPHA)
        attribute vec4 color;
        #endif
        varying vec2 vArrayUv;
        flat varying float vArrayLayer;`)
        .replace('#include <uv_vertex>', `#include <uv_vertex>
        vArrayUv = uv;
        #if defined(USE_COLOR)
        vArrayLayer = 0.0;
        #else
        vArrayLayer = floor(color.a * 255.0 + 0.5);
        #endif`)
      shader.fragmentShader = shader.fragmentShader
        .replace('#include <common>', `#include <common>
        uniform sampler2DArray uBaseArray;
        uniform sampler2DArray uNormalArray;
        uniform sampler2DArray uOrmArray;
        varying vec2 vArrayUv;
        flat varying float vArrayLayer;`)
      if (baseArray) shader.fragmentShader = shader.fragmentShader.replace('#include <map_fragment>', `#include <map_fragment>
        diffuseColor *= texture(uBaseArray, vec3(vArrayUv, vArrayLayer));`)
    }
    shader.uniforms.uTime = timeUniform
    shader.uniforms.uEmissiveMask = { value: emissiveMask }
    shader.uniforms.uHasEmissiveMask = { value: emissiveMask ? 1 : 0 }
    shader.uniforms.uEmissiveCol = emissiveColUniform
    shader.uniforms.uUvScaleOffset = { value: new THREE.Vector4(uvTr[0] ?? 1, uvTr[1] ?? 1, uvTr[2] ?? 0, uvTr[3] ?? 0) }
    shader.uniforms.uUvPan = { value: new THREE.Vector2(uvTr[4] ?? 0, uvTr[5] ?? 0) }
    shader.uniforms.uFlipbook = { value: new THREE.Vector3(fb[0] ?? 1, fb[1] ?? 1, fb[2] ?? 0) }
    shader.uniforms.uFresnel = { value: new THREE.Vector4(fr[0] ?? 0, fr[1] ?? 0, fr[2] ?? 1, fr[3] ?? 1) }
    shader.uniforms.uFresnelB = { value: fr[4] ?? 1 }
    shader.uniforms.uFrontHairOpacity = { value: frontAlpha }
    shader.uniforms.uCharDivCol = { value: new THREE.Vector3(divCol[0] ?? 0.72, divCol[1] ?? 0.49, divCol[2] ?? 0.4) }
    shader.uniforms.uCharDivOff = { value: divOff }
    shader.uniforms.uCharRim = { value: new THREE.Vector2(rimExp, rimFrac) }

    const patch = (chunk: keyof typeof THREE.ShaderChunk, from: string, to: string) => {
      shader.fragmentShader = shader.fragmentShader.replace(`#include <${chunk}>`, THREE.ShaderChunk[chunk].replace(from, to))
    }

    // BC5 normal reconstruction & ORM channel mapping
    patch('normal_fragment_maps', 'mapN.xy *= normalScale;', 'mapN.z = sqrt( saturate( 1.0 - dot( mapN.xy, mapN.xy ) ) );\n\tmapN.xy *= normalScale;')
    const roughness = layout.roughness ?? layout.smoothness ?? 'g'
    patch('roughnessmap_fragment', 'texelRoughness.g', layout.roughness ? `texelRoughness.${roughness}` : `( 1.0 - texelRoughness.${roughness} )`)
    patch('metalnessmap_fragment', 'texelMetalness.b', `texelMetalness.${layout.metallic ?? 'b'}`)
    patch('aomap_fragment', 'vAoMapUv ).r', `vAoMapUv ).${layout.occlusion ?? 'r'}`)
    patch('alphamap_fragment', 'vAlphaMapUv ).g', 'vAlphaMapUv ).r')
    if (normalArray) shader.fragmentShader = shader.fragmentShader.split('texture2D( normalMap, vNormalMapUv )').join('texture( uNormalArray, vec3( vNormalMapUv, vArrayLayer ) )')
    if (ormArray) for (const [sampler, uv] of [['roughnessMap', 'vRoughnessMapUv'], ['metalnessMap', 'vMetalnessMapUv'], ['aoMap', 'vAoMapUv']])
      shader.fragmentShader = shader.fragmentShader.split(`texture2D( ${sampler}, ${uv} )`).join(`texture( uOrmArray, vec3( ${uv}, vArrayLayer ) )`)

    // Inject animated UV transform / SubUV flipbook in vertex shader if needed
    if (hasAnimUv) {
      shader.vertexShader = `uniform float uTime;\nuniform vec4 uUvScaleOffset;\nuniform vec2 uUvPan;\nuniform vec3 uFlipbook;\n` + shader.vertexShader
      shader.vertexShader = shader.vertexShader.replace(
        '#include <uv_vertex>',
        `#include <uv_vertex>
        #ifdef USE_MAP
          vMapUv = vMapUv * uUvScaleOffset.xy + uUvScaleOffset.zw + uUvPan * uTime;
          if (uFlipbook.x > 1.0 && uFlipbook.y > 1.0 && uFlipbook.z > 0.0) {
            float totalF = uFlipbook.x * uFlipbook.y;
            float idxF = mod(floor(uTime * uFlipbook.z), totalF);
            float colF = mod(idxF, uFlipbook.y);
            float rowF = floor(idxF / uFlipbook.y);
            vMapUv = vec2((vMapUv.x + colF) / uFlipbook.y, (vMapUv.y + rowF) / uFlipbook.x);
          }
        #endif`,
      )
    }

    // Fragment shader enhancements: EmissiveMask + Fire (with smooth luminance alpha if unmasked), Fresnel rim.
    // Smooth hair alpha-to-coverage is used instead of coarse 4x4 Bayer checkerboard discard.
    shader.fragmentShader =
      (emissiveMask ? `uniform sampler2D uEmissiveMask;\nuniform float uHasEmissiveMask;\n` : '') +
      (profile === 'emissiveFire' ? `uniform float uTime;\n` : '') +
      `uniform vec4 uEmissiveCol;\nuniform vec4 uFresnel;\nuniform float uFresnelB;\nuniform float uFrontHairOpacity;\nuniform vec3 uCharDivCol;\nuniform float uCharDivOff;\nuniform vec2 uCharRim;\n` +
      shader.fragmentShader

    if (foliage) {
      // M_Foliage with UseLut (pixel shader of MI_Gen_Foliage_Yard_Holly_A_Merge_Wood_03): where NR.b is on, the colour is the LUT at
      // (DA.r, row), else the DA colour as it is. Level 0 and a texel-centred row: no mixing of neighbouring rows (magenta rows lie between species).
      shader.uniforms.uLut = { value: lutTable }
      shader.uniforms.uLutRow = lutRowUniform
      shader.fragmentShader = 'uniform sampler2D uLut;\nuniform vec4 uLutRow;\n' + shader.fragmentShader.replace(
        '#include <map_fragment>',
        `#include <map_fragment>
        #if defined( USE_MAP ) && defined( USE_ROUGHNESSMAP )
        {
          float lutOn = texture2D( roughnessMap, vRoughnessMapUv ).b;
          float lutClass = floor( uLutRow.x * lutOn + 0.5 );
          float lutRow = uLutRow.y + max( lutClass - 1.0, 0.0 ) * uLutRow.z;
          vec2 lutUv = vec2( clamp( sampledDiffuseColor.r, 0.00390625, 0.99609375 ), ( lutRow + 0.5 ) * uLutRow.w );
          diffuseColor.rgb = diffuse * mix( sampledDiffuseColor.rgb, textureLod( uLut, lutUv, 0.0 ).rgb, clamp( lutClass, 0.0, 1.0 ) );
        }
        #endif`,
      )
    }

    // Alpha changes go before the alpha test: `patch` above has already written out `alphamap_fragment`, so its
    // include is no longer there to hook on (the bangs, cloud cards and flames silently lost these lines).
    if (cameraFade > 0) {
      shader.uniforms.uCameraFade = cameraFadeUniform
      shader.fragmentShader = 'uniform float uCameraFade;' + String.fromCharCode(10) + shader.fragmentShader.replace(
        '#include <alphatest_fragment>',
        `        #ifdef USE_MAP
        diffuseColor.a *= texture2D( map, vMapUv ).r;
        #endif
        diffuseColor.a *= smoothstep( 0.0, uCameraFade, length( vViewPosition ) );
        #include <alphatest_fragment>`,
      )
    }

    if (profile === 'frontHair') {
      shader.fragmentShader = shader.fragmentShader.replace(
        '#include <alphatest_fragment>',
        `        diffuseColor.a = uFrontHairOpacity;
        #include <alphatest_fragment>`,
      )
    }

    if (profile === 'emissiveFire' && !opacity) {
      shader.fragmentShader = shader.fragmentShader.replace(
        '#include <alphatest_fragment>',
        `        float lumAlpha = clamp(max(diffuseColor.r, max(diffuseColor.g, diffuseColor.b)) * 1.4, 0.0, 1.0);
        diffuseColor.a *= lumAlpha;
        #include <alphatest_fragment>`,
      )
    }

    if (hasCharShader && isSkinProfile) {
      shader.fragmentShader = shader.fragmentShader.replace(
        '#include <lights_fragment_end>',
        `#include <lights_fragment_end>
        float skinTerm = smoothstep(uCharDivOff - 0.25, uCharDivOff + 0.25, saturate(dot(normalize(vNormal), normalize(vec3(0.35, 0.75, 0.55))) * 0.5 + 0.5));
        reflectedLight.indirectDiffuse *= mix(mix(vec3(1.0), uCharDivCol, 0.35), vec3(1.0), skinTerm);`,
      )
    }

    if (emissiveMask || profile === 'emissiveFire' || fr[0] > 0 || (hasCharShader && !isSkinProfile)) {
      const firePulse = profile === 'emissiveFire' ? ' * (0.88 + 0.12 * sin(uTime * 6.0))' : ''
      const maskSnippet = emissiveMask
        ? `if (uHasEmissiveMask > 0.5) {
          #ifdef USE_MAP
            float eMask = texture2D(uEmissiveMask, vMapUv).r;
            totalEmissiveRadiance += uEmissiveCol.rgb * (uEmissiveCol.a * eMask)${firePulse};
          #endif
        }`
        : profile === 'emissiveFire'
          ? `totalEmissiveRadiance += uEmissiveCol.rgb * (uEmissiveCol.a * 0.35)${firePulse};`
          : ''
      const fireFresnel = profile === 'emissiveFire'
        ? `if (uFresnel.x > 0.0 && uFresnel.y > 0.0) {
          float rim = pow(clamp(1.0 - abs(dot(normalize(vNormal), normalize(vViewPosition))), 0.0, 1.0), uFresnel.x) * min(1.0, uFresnel.y);
          totalEmissiveRadiance += vec3(uFresnel.z, uFresnel.w, uFresnelB) * rim;
        }`
        : hasCharShader && !isSkinProfile
          ? `float upFacing = saturate(dot(normalize(vNormal), normalize(vec3(0.3, 0.8, 0.5))) * 0.5 + 0.35);
          float sdrRim = pow(clamp(1.0 - abs(dot(normalize(vNormal), normalize(vViewPosition))), 0.0, 1.0), uCharRim.x) * uCharRim.y * upFacing;
          totalEmissiveRadiance += diffuseColor.rgb * min(0.12, sdrRim);`
          : ''
      shader.fragmentShader = shader.fragmentShader.replace(
        '#include <emissivemap_fragment>',
        `#include <emissivemap_fragment>
        ${maskSnippet}
        #ifndef FLAT_SHADED
        ${fireFresnel}
        #endif`,
      )
    }
  }

  const sheen = info.sheen
  if (sheen) {
    const matcap = await load(sheen.matcap, true)
    const base = material.onBeforeCompile
    material.onBeforeCompile = (shader, renderer) => {
      base.call(material, shader, renderer)
      let code = '', reflect = ''
      if (matcap) {
        shader.uniforms.uMatcap = { value: matcap }
        shader.uniforms.uMatcapGain = { value: new THREE.Vector2(sheen.matcapShade, sheen.matcapLight) }
        // The lit side is the one a directional light (the shot's character key light) reaches.
        code += `
        vec3 sheenView = normalize(vViewPosition);
        vec3 sheenX = normalize(vec3(sheenView.z, 0.0, -sheenView.x));
        vec2 sheenUv = vec2(dot(sheenX, normal), dot(cross(sheenView, sheenX), normal)) * 0.495 + 0.5;
        float sheenLit = 0.0;
        #if NUM_DIR_LIGHTS > 0
        for (int i = 0; i < NUM_DIR_LIGHTS; i++)
          if (dot(directionalLights[i].color, vec3(1.0)) > 0.0) sheenLit = max(sheenLit, saturate(dot(normal, directionalLights[i].direction)));
        #endif
        vec3 sheenGlint = texture2D(uMatcap, vec2(sheenUv.x, 1.0 - sheenUv.y)).rgb * mix(uMatcapGain.x, uMatcapGain.y, smoothstep(0.0, 0.3, sheenLit));`
        // A reflection, not light of its own: weighted by what the surface reflects (4 % for a glazed non-metal,
        // its colour for the metal) and by the light that reaches it.
        reflect = `
        vec3 sheenF0 = ${sheen.metal ? 'vec3(1.0)' : 'mix(vec3(0.04), diffuseColor.rgb, metalnessFactor)'};
        const vec3 sheenLuma = vec3(0.2126, 0.7152, 0.0722);
        float sheenLight = saturate(dot(reflectedLight.directDiffuse + reflectedLight.indirectDiffuse, sheenLuma) * PI / max(dot(diffuseColor.rgb, sheenLuma), 0.05));
        reflectedLight.indirectSpecular += sheenGlint * sheenF0 * sheenLight;`
      }
      if (sheen.rimColor && sheen.rimStrength > 0) {
        shader.uniforms.uRimColor = { value: new THREE.Color(sheen.rimColor[0], sheen.rimColor[1], sheen.rimColor[2]) }
        shader.uniforms.uRim = { value: new THREE.Vector3(sheen.rimStrength, sheen.rimWidth, sheen.rimSmooth) }
        code += `
        float rimAt = 1.0 - saturate(dot(normal, normalize(vViewPosition)));
        totalEmissiveRadiance += uRimColor * uRim.x * smoothstep(1.0 - uRim.y, 1.0 - uRim.y + max(uRim.z, 0.01), rimAt);`
      }
      const declare = ['uniform sampler2D uMatcap;', 'uniform vec2 uMatcapGain;', 'uniform vec3 uRimColor;', 'uniform vec3 uRim;'].join(String.fromCharCode(10))
      // The lights are declared before main(), so the loop above can read them where emissive light is added.
      shader.fragmentShader = declare + String.fromCharCode(10) + shader.fragmentShader.replace('#include <emissivemap_fragment>', '#include <emissivemap_fragment>' + code)
        .replace('#include <lights_fragment_end>', '#include <lights_fragment_end>' + reflect)
    }
  }

  material.customProgramCacheKey = () => `deducer-${sheen ? (sheen.matcap ? (sheen.metal ? 'matcapmetal' : 'matcap') : 'rim') : ''}${cameraFade > 0 ? 'fade' : ''}${foliage ? 'lut' : ''}-${profile}-${JSON.stringify(layout)}-${hasAnimUv ? 1 : 0}-${emissiveMask ? 1 : 0}-${fr[0] > 0 ? 1 : 0}-${hasCharShader ? 1 : 0}-${baseArray ? 'arr' : ''}${normalArray ? 'n' : ''}${ormArray ? 'o' : ''}`
  if (profile === 'characterEye') {
    // Marks the eyes for the bangs in front of them (above).
    material.stencilWrite = true
    material.stencilRef = eyeStencil
    material.stencilZPass = THREE.ReplaceStencilOp
  }
  if (profile === 'characterFace' && map) {
    // Brows and lashes are their own strips of geometry, textured from the bottom of the face's atlas (the skin
    // ends near 0.66). They mark the stencil too: a second, colourless draw of the face that keeps only them.
    const marker = new THREE.MeshBasicMaterial({ name: info.name, map, side: material.side, colorWrite: false, depthWrite: false })
    marker.stencilWrite = true
    marker.stencilRef = eyeStencil
    marker.stencilZPass = THREE.ReplaceStencilOp
    marker.onBeforeCompile = (shader) => {
      shader.fragmentShader = shader.fragmentShader.replace('#include <map_fragment>', 'if (vMapUv.y < 0.7) discard;')
    }
    marker.customProgramCacheKey = () => 'deducer-brow-marker'
    material.userData.seeThrough = marker
  }
  if (profile === 'frontHair') {
    const compile = material.onBeforeCompile, key = material.customProgramCacheKey
    const through = material.clone()
    through.stencilFunc = THREE.EqualStencilFunc
    // One program for both: only the least opacity differs.
    for (const [m, least] of [[material, 1], [through, frontAlpha]] as const) {
      m.onBeforeCompile = (shader, renderer) => {
        compile.call(m, shader, renderer)
        shader.uniforms.uFrontHairOpacity = { value: least }
      }
      m.customProgramCacheKey = key
    }
    material.userData.seeThrough = through
  }

  // What a timeline's material parameter track can change on this material: only parameters the game material was
  // read from above (the same names `Materials.ToPbr` takes tint, emissive colour, emissive intensity and fade distance from).
  const emissiveFlood = !emissive && !!info.emissiveColor && !emissiveMask && (profile === 'emissiveFire' || blend === 'additive')
  const emissiveShader = !!emissiveMask || profile === 'emissiveFire'
  const through = material.userData.seeThrough as THREE.MeshStandardMaterial | undefined
  const base = { color: material.color.clone(), emissive: material.emissive.clone(), intensity: material.emissiveIntensity, uniform: emissiveColUniform.value.clone() }
  const scalarDrive = new Map<string, (v: number) => void>()
  const vectorDrive = new Map<string, (c: number[]) => void>()
  for (const name of cameraFade > 0 ? ['color', ...tintParameterNames] : tintParameterNames) vectorDrive.set(name, (c) => {
    material.color.setRGB(clamp(c[0], 0, 1.25), clamp(c[1], 0, 1.25), clamp(c[2], 0, 1.25))
    if (through?.color) through.color.copy(material.color)
  })
  if (emissiveShader || emissiveFlood) for (const name of emissiveTintParameterNames) vectorDrive.set(name, (c) => {
    if (emissiveShader) emissiveColUniform.value.set(c[0], c[1], c[2], emissiveColUniform.value.w)
    if (emissiveFlood) material.emissive.setRGB(c[0], c[1], c[2])
  })
  if (emissive || emissiveShader || emissiveFlood) for (const name of emissiveIntensityParameterNames) scalarDrive.set(name, (v) => {
    const intensity = clamp(v, 0, 2.5)
    if (emissive || emissiveFlood) material.emissiveIntensity = intensity
    if (emissiveShader) emissiveColUniform.value.w = intensity
  })
  if (cameraFade > 0) scalarDrive.set('fadedistance', (v) => { cameraFadeUniform.value = Math.max(1e-4, v / 100) })
  const drive: MaterialDrive = {
    scalar: (name, v) => { const f = scalarDrive.get(normalizeParameter(name)); if (f) f(v); return !!f },
    vector: (name, c) => { const f = vectorDrive.get(normalizeParameter(name)); if (f) f(c); return !!f },
    reset: () => {
      material.color.copy(base.color)
      if (through?.color) through.color.copy(base.color)
      material.emissive.copy(base.emissive)
      material.emissiveIntensity = base.intensity
      emissiveColUniform.value.copy(base.uniform)
      cameraFadeUniform.value = cameraFade
    },
  }
  material.userData.drive = drive
  return material
}

/**
 * Sets the species of a foliage LUT material from custom primitive data float 5 of the game's M_Foliage: the integer part is the
 * first LUT row, or the first block of 4 rows when the first decimal digit is 0; a digit k > 0 means k rows per colour slot.
 * The material is shared by all its placements, so this is only right for one species; per-placement species need the value as an
 * instance attribute (not wired). Returns false for a material that is no foliage LUT material.
 */
export function setFoliageSpecies(material: THREE.Material, customData5: number): boolean {
  const lut = material.userData.foliageLut as { row: { value: THREE.Vector4 }; placeholderSpecies: boolean } | undefined
  if (!lut || !Number.isFinite(customData5) || customData5 < 1) return false
  const first = Math.floor(customData5)
  const digit = Math.round((customData5 - first) * 10)
  lut.row.value.y = first * (digit === 0 ? 4 : 1)
  lut.row.value.z = digit === 0 ? 4 : digit
  lut.placeholderSpecies = false
  return true
}

/**
 * A copy of a foliage LUT material for one species (custom primitive data float 5 of a placement). The copy compiles the same
 * program but owns its LUT row uniform, so placements of other species keep theirs. Returns the material itself when it is no
 * foliage LUT material or the value is not a species (< 1). Copies are cached per source material and value in `cache`.
 */
export function foliageSpeciesVariant(material: THREE.Material, customData5: number, cache: Map<string, THREE.Material>): THREE.Material {
  const lut = material.userData.foliageLut as { row: { value: THREE.Vector4 } } | undefined
  if (!lut || !Number.isFinite(customData5) || customData5 < 1) return material
  const key = `${material.uuid}:${customData5.toFixed(3)}`
  let copy = cache.get(key)
  if (!copy) {
    copy = material.clone()
    const row = { value: lut.row.value.clone() }
    copy.userData = { ...material.userData, foliageLut: { row, placeholderSpecies: false } }
    // The clone keeps the source's onBeforeCompile (which closes over the source's row); swap in its own after it has run.
    const source = material.onBeforeCompile
    copy.onBeforeCompile = (shader, renderer) => {
      source.call(copy, shader, renderer)
      shader.uniforms.uLutRow = row
    }
    setFoliageSpecies(copy, customData5)
    cache.set(key, copy)
  }
  return copy
}

const clamp = (v: number, lo: number, hi: number) => Math.min(hi, Math.max(lo, Number.isFinite(v) ? v : lo))
/** The game's parameter names compared with case and separators ignored, as the C# material reader does. */
const normalizeParameter = (name: string) => name.toLowerCase().replace(/[^a-z0-9]/g, '')
const tintParameterNames = ['basecolortint', 'basemapcolor', 'basecolor', 'basecolorcolor', 'tint', 'colortint', 'diffusecolor', 'maincolor']
const emissiveTintParameterNames = ['emissivecolor', 'emissivetint', 'glowcolor', 'firecolor', 'flamecolor', 'emissive']
const emissiveIntensityParameterNames = ['emissiveintensitylight', 'emissiveintensity', 'emissiveboost', 'emissivestrength', 'glowintensity', 'burnintensity', 'fireintensity']

type MaterialDrive = { scalar: (name: string, v: number) => boolean; vector: (name: string, c: number[]) => boolean; reset: () => void }

/**
 * Sets the parameters a timeline keys on a material (by the game's parameter names). Everything this material can take is
 * reset first, so values the tracks no longer set return to the material's own. Returns the names it has no input for:
 * only tint, emissive colour and intensity, and a cloud card's fade distance are read from the game material into this
 * viewer's materials, so no other parameter can be shown.
 */
export function driveMaterial(material: THREE.Material, scalars: Record<string, number>, vectors: Record<string, number[]>): string[] {
  const drive = material.userData.drive as Partial<MaterialDrive> | undefined
  const skipped: string[] = []
  if (typeof drive?.reset !== 'function' || !drive.scalar || !drive.vector) return [...Object.keys(scalars), ...Object.keys(vectors)]
  drive.reset()
  for (const [name, v] of Object.entries(scalars)) if (!drive.scalar(name, v)) skipped.push(name)
  for (const [name, c] of Object.entries(vectors)) if (!drive.vector(name, c)) skipped.push(name)
  return skipped
}

/** Puts back what `driveMaterial` changed. */
export function resetDrivenMaterial(material: THREE.Material) {
  const drive = material.userData.drive as Partial<MaterialDrive> | undefined
  if (typeof drive?.reset === 'function') drive.reset()
}

export type ParticleMaterialOptions = {
  rendererKind: 'sprite' | 'mesh' | 'ribbon'
  instanced: boolean
  subImageSize: [number, number]
  subImageBlend?: boolean
  defaultColor?: [number, number, number, number]
  forceRadialFallback?: boolean
}

export type ParticleMaterialResult = {
  material: THREE.ShaderMaterial
  hasRealTexture: boolean
  usedRadialFallback: boolean
  usedMissingMaterialFallback: boolean
  updateSubImageSize: (cols: number, rows: number) => void
}

/**
 * Unlit HDR particle/ribbon/mesh-VFX material separate from PBR mesh `buildMaterial()`.
 * Preserves HDR emissive values (> 1.0) for selective/thresholded bloom, supports per-instance
 * `aParticleColor` (linear HDR RGBA) and `aSubImage` (flipbook frame), and uses radial falloff
 * ONLY when a sprite genuinely has no source texture.
 */
export async function buildParticleMaterial(
  info: MaterialInfo | null | undefined,
  options: ParticleMaterialOptions,
  textures: TextureStore,
): Promise<ParticleMaterialResult> {
  const load = (path: string | null | undefined, srgb: boolean) => (path ? textures.load(path, srgb) : Promise.resolve(null))
  const usedMissingMaterialFallback = !info

  const fx = info?.fxBaseNew ?? null
  const ash = info?.ash ?? (info?.shaderProfile === 'fxAsh' ? { colorDark: [0.149, 0.149, 0.149], colorBright: [0.486, 0.486, 0.486] } : null)
  const [map, opacityMap, emissiveMap, emissiveMaskMap, addColorMap, distortionMap, maskMap, dissolveMap] = info
    ? await Promise.all([
        load(info.baseColor, !ash),
        load(info.opacity && info.opacity !== info.baseColor && !ash ? info.opacity : null, false),
        load(info.emissive, true),
        load(info.emissiveMask, false),
        load(fx?.addColorTexture, true),
        load(fx?.distortionTexture, false),
        load(fx?.maskTexture, false),
        load(fx?.dissolveTexture, false),
      ])
    : [null, null, null, null, null, null, null, null]

  const hasRealTexture = Boolean(map || opacityMap || emissiveMap || emissiveMaskMap || addColorMap || maskMap || dissolveMap)
  const usedRadialFallback = Boolean(options.forceRadialFallback || (options.rendererKind === 'sprite' && !hasRealTexture))

  const blend = (info?.blend ?? (usedMissingMaterialFallback ? 'translucent' : 'translucent')).toLowerCase()
  const isAdditive = blend.includes('add')
  const isModulate = blend === 'modulate' || info?.shaderProfile === 'eyeModulate'
  const isMasked = blend.includes('mask')
  const isOpaque = blend === 'opaque'

  // Unmistakable magenta debug tint when source material could not be resolved.
  const baseTint = info?.color ?? options.defaultColor ?? (usedMissingMaterialFallback ? [1.0, 0.2, 0.85, 0.85] : [1, 1, 1, 1])
  const emCol = info?.emissiveColor ?? [1, 1, 1, 1]
  // Do NOT clamp emissive intensity to 2.5 for particles — let HDR (> 1.0) reach bloom!
  const emIntensity = info?.emissiveColor ? Math.max(0, info.emissiveColor[3] ?? 1) : 1
  const emissiveMul = info?.emissiveColor
    ? [Math.max(0, emCol[0] ?? 1) * emIntensity, Math.max(0, emCol[1] ?? 1) * emIntensity, Math.max(0, emCol[2] ?? 1) * emIntensity]
    : [1, 1, 1]

  const uvTr = info?.uvTransform ?? [1, 1, 0, 0, 0, 0]
  const fxHasPan = Boolean(
    fx &&
      ((fx.baseColorCtrl?.[2] ?? 0) !== 0 ||
        (fx.baseColorCtrl?.[3] ?? 0) !== 0 ||
        (fx.addColorCtrl?.[2] ?? 0) !== 0 ||
        (fx.addColorCtrl?.[3] ?? 0) !== 0 ||
        (fx.distortionCtrl?.[2] ?? 0) !== 0 ||
        (fx.distortionCtrl?.[3] ?? 0) !== 0 ||
        (fx.maskCtrl?.[2] ?? 0) !== 0 ||
        (fx.maskCtrl?.[3] ?? 0) !== 0 ||
        (fx.dissolveCtrl?.[2] ?? 0) !== 0 ||
        (fx.dissolveCtrl?.[3] ?? 0) !== 0),
  )
  const timeUniform = { value: 0 }
  const hasPan = (uvTr[4] ?? 0) !== 0 || (uvTr[5] ?? 0) !== 0 || fxHasPan
  if (hasPan) animatedTimeUniforms.add(timeUniform)

  const fbCols = options.subImageSize[0] <= 1 && options.subImageSize[1] <= 1 && info?.flipbook && info.flipbook[1] > 1 ? info.flipbook[1] : options.subImageSize[0]
  const fbRows = options.subImageSize[0] <= 1 && options.subImageSize[1] <= 1 && info?.flipbook && info.flipbook[0] > 1 ? info.flipbook[0] : options.subImageSize[1]
  const cols = Math.max(1, fbCols || 1)
  const rows = Math.max(1, fbRows || 1)
  const subUniform = { value: new THREE.Vector2(cols, rows) }

  const v4 = (arr: number[] | null | undefined, d0: number, d1: number, d2: number, d3: number) =>
    new THREE.Vector4(arr?.[0] ?? d0, arr?.[1] ?? d1, arr?.[2] ?? d2, arr?.[3] ?? d3)
  const v2 = (arr: number[] | null | undefined, d0: number, d1: number) =>
    new THREE.Vector2(arr?.[0] ?? d0, arr?.[1] ?? d1)
  const edgeColRaw = fx?.dissolveEdgeColor ?? [1, 0.6, 0.2, 1]
  // Keep dissolve edge HDR bounded (<= 8.0) so HalfFloat bloom never saturates the whole screen white.
  const edgeMax = Math.max(1, edgeColRaw[0] ?? 1, edgeColRaw[1] ?? 1, edgeColRaw[2] ?? 1)
  const edgeScale = edgeMax > 8 ? 8 / edgeMax : 1

  const uniforms: Record<string, THREE.IUniform> = {
    uMap: { value: map },
    uHasMap: { value: map ? 1 : 0 },
    uOpacityMap: { value: opacityMap },
    uHasOpacityMap: { value: opacityMap ? 1 : 0 },
    uEmissiveMap: { value: emissiveMap },
    uHasEmissiveMap: { value: emissiveMap ? 1 : 0 },
    uEmissiveMask: { value: emissiveMaskMap },
    uHasEmissiveMask: { value: emissiveMaskMap ? 1 : 0 },
    uBaseTint: { value: new THREE.Vector4(baseTint[0] ?? 1, baseTint[1] ?? 1, baseTint[2] ?? 1, baseTint[3] ?? 1) },
    uEmissiveMul: { value: new THREE.Vector3(emissiveMul[0], emissiveMul[1], emissiveMul[2]) },
    uParticleColor: { value: new THREE.Vector4(1, 1, 1, 1) },
    uSubImage: { value: 0 },
    uSubImageSize: subUniform,
    uSubImageBlend: { value: options.subImageBlend ? 1 : 0 },
    uUvScaleOffset: { value: new THREE.Vector4(uvTr[0] ?? 1, uvTr[1] ?? 1, uvTr[2] ?? 0, uvTr[3] ?? 0) },
    uUvPan: { value: new THREE.Vector2(uvTr[4] ?? 0, uvTr[5] ?? 0) },
    uTime: timeUniform,
    uAlphaCutoff: { value: info?.alphaCutoff ?? 0.333 },
    uUseRadialFallback: { value: usedRadialFallback ? 1 : 0 },
    uIsAdditive: { value: isAdditive ? 1 : 0 },
    uIsModulate: { value: isModulate ? 1 : 0 },
    uIsMasked: { value: isMasked ? 1 : 0 },
    uIsOpaque: { value: isOpaque ? 1 : 0 },
    uFlipSpriteV: { value: options.rendererKind === 'sprite' ? 1 : 0 },
    uHasFxBaseNew: { value: fx ? 1 : 0 },
    uBaseCtrl: { value: v4(fx?.baseColorCtrl, 1, 1, 0, 0) },
    uBaseOffset: { value: v2(fx?.baseOffset, 0, 0) },
    uBaseRadial: { value: fx?.baseRadialUv ? 1 : 0 },
    uBaseDistortion: { value: fx?.baseDistortion ?? 0 },
    uBaseDesat: { value: fx?.baseDesaturation ?? 0 },
    uAddColorMap: { value: addColorMap },
    uHasAddColorMap: { value: addColorMap ? 1 : 0 },
    uAddCtrl: { value: v4(fx?.addColorCtrl, 1, 1, 0, 0) },
    uAddOffset: { value: v2(fx?.addOffset, 0, 0) },
    uAddChannel: { value: v4(fx?.addChannelSelect, 1, 0, 0, 0) },
    uAddRadial: { value: fx?.addRadialUv ? 1 : 0 },
    uAddDistortion: { value: fx?.addDistortion ?? 0 },
    uAddAlphaMode: { value: fx?.addAlphaAddOrMulti ?? 1 },
    uAddColorMode: { value: fx?.addColorAddOrMulti ?? 1 },
    uDistortionMap: { value: distortionMap },
    uHasDistortionMap: { value: distortionMap ? 1 : 0 },
    uDistCtrl: { value: v4(fx?.distortionCtrl, 1, 1, 0, 0) },
    uDistRadial: { value: fx?.distortionRadialUv ? 1 : 0 },
    uDistIntensity: { value: v2(fx?.distortionIntensity, 0, 0) },
    uDistChannel: { value: v4(fx?.distortionChannelMask, 0, 1, 0, 0) },
    uMaskMap: { value: maskMap },
    uHasMaskMap: { value: maskMap ? 1 : 0 },
    uMaskCtrl: { value: v4(fx?.maskCtrl, 1, 1, 0, 0) },
    uMaskOffset: { value: v2(fx?.maskOffset, 0, 0) },
    uMaskChannel: { value: v4(fx?.maskChannelSelect, 1, 0, 0, 0) },
    uDissolveMap: { value: dissolveMap },
    uHasDissolveMap: { value: dissolveMap ? 1 : 0 },
    uDissolveCtrl: { value: v4(fx?.dissolveCtrl, 1, 1, 0, 0) },
    uDissolveRadial: { value: fx?.dissolveRadialUv ? 1 : 0 },
    uDissolveDistortion: { value: fx?.dissolveDistortion ?? 0 },
    uDissolveChannel: { value: v4(fx?.dissolveChannelSelect, 1, 0, 0, 0) },
    uDissolveControl: { value: fx?.dissolveControl ?? 0 },
    uDissolveEdgeSharpness: { value: Math.max(0.5, fx?.dissolveEdgeSharpness ?? 5) },
    uDissolveEdgeColor: { value: new THREE.Vector3((edgeColRaw[0] ?? 1) * edgeScale, (edgeColRaw[1] ?? 0.6) * edgeScale, (edgeColRaw[2] ?? 0.2) * edgeScale) },
    uFxFresnelFade: { value: fx?.fresnelFade ? 1 : 0 },
    uFxFresnelPower: { value: Math.max(0.2, fx?.fresnelPower ?? 2.5) },
    // One-hot selectors: which DynamicParameter channel the base material feeds into AddColor UV offset.
    uDynAddU: { value: dynChannel(fx?.dynamicParameterNames, 'AddColorOffsetU') },
    uDynAddV: { value: dynChannel(fx?.dynamicParameterNames, 'AddColorOffsetV') },
    uIsFxAsh: { value: ash ? 1 : 0 },
    uAshDark: { value: new THREE.Vector3(ash?.colorDark?.[0] ?? 0.149, ash?.colorDark?.[1] ?? 0.149, ash?.colorDark?.[2] ?? 0.149) },
    uAshBright: { value: new THREE.Vector3(ash?.colorBright?.[0] ?? 0.486, ash?.colorBright?.[1] ?? 0.486, ash?.colorBright?.[2] ?? 0.486) },
    uDynDissolve: { value: dynChannel(ash?.dynamicParameterNames, 'Dissolve') },
    uDynEdge: { value: dynChannel(ash?.dynamicParameterNames, 'EdgeSharpness') },
  }

  const vertexShader = /* glsl */ `
    uniform vec4 uParticleColor;
    uniform float uSubImage;
    uniform vec2 uSubImageSize;
    uniform float uSubImageBlend;
    uniform vec4 uUvScaleOffset;
    uniform vec2 uUvPan;
    uniform float uTime;
    uniform float uFlipSpriteV;

    #ifdef USE_INSTANCING
      attribute vec4 aParticleColor;
      attribute float aSubImage;
      attribute vec4 aDynamicParam;
    #endif
    #ifdef USE_VERTEX_ALPHA
      attribute vec4 color;
    #endif

    varying vec2 vUv;
    varying vec2 vUvNext;
    varying vec2 vRawUv;
    varying float vSubBlend;
    varying vec4 vColor;
    varying vec3 vViewNormal;
    varying vec3 vViewDir;
    varying vec4 vDyn;

    vec2 subUvAt(vec2 baseUv, float frameIdx, vec2 grid) {
      float total = max(1.0, grid.x * grid.y);
      float idx = mod(max(0.0, floor(frameIdx)), total);
      float col = mod(idx, grid.x);
      float row = floor(idx / grid.x);
      return vec2((baseUv.x + col) / grid.x, (baseUv.y + row) / grid.y);
    }

    void main() {
      vRawUv = uv;
      vec2 baseUv = vec2(uv.x, uFlipSpriteV > 0.5 ? (1.0 - uv.y) : uv.y);
      vec2 animUv = baseUv * uUvScaleOffset.xy + uUvScaleOffset.zw + uUvPan * uTime;

      #ifdef USE_INSTANCING
        float frame = aSubImage;
        vColor = aParticleColor;
        vDyn = aDynamicParam;
        vec4 worldPos = instanceMatrix * vec4(position, 1.0);
        vec3 instN = mat3(instanceMatrix) * normal;
        vViewNormal = normalize(normalMatrix * instN);
      #else
        float frame = uSubImage;
        vDyn = vec4(0.0);
        #ifdef USE_VERTEX_ALPHA
          vColor = uParticleColor * color;
        #else
          vColor = uParticleColor;
        #endif
        vec4 worldPos = vec4(position, 1.0);
        vViewNormal = normalize(normalMatrix * normal);
      #endif

      vec4 mvPos = modelViewMatrix * worldPos;
      vViewDir = normalize(-mvPos.xyz);

      if (uSubImageSize.x > 1.0 || uSubImageSize.y > 1.0) {
        float f0 = floor(frame);
        vSubBlend = uSubImageBlend > 0.5 ? fract(frame) : 0.0;
        vUv = subUvAt(animUv, f0, uSubImageSize);
        vUvNext = subUvAt(animUv, f0 + 1.0, uSubImageSize);
      } else {
        vSubBlend = 0.0;
        vUv = animUv;
        vUvNext = animUv;
      }

      gl_Position = projectionMatrix * mvPos;
    }
  `

  const fragmentShader = /* glsl */ `
    uniform sampler2D uMap;
    uniform float uHasMap;
    uniform sampler2D uOpacityMap;
    uniform float uHasOpacityMap;
    uniform sampler2D uEmissiveMap;
    uniform float uHasEmissiveMap;
    uniform sampler2D uEmissiveMask;
    uniform float uHasEmissiveMask;
    uniform vec4 uBaseTint;
    uniform vec3 uEmissiveMul;
    uniform float uAlphaCutoff;
    uniform float uUseRadialFallback;
    uniform float uIsAdditive;
    uniform float uIsModulate;
    uniform float uIsMasked;
    uniform float uIsOpaque;
    uniform float uTime;

    uniform float uHasFxBaseNew;
    uniform vec4 uBaseCtrl;
    uniform vec2 uBaseOffset;
    uniform float uBaseRadial;
    uniform float uBaseDistortion;
    uniform float uBaseDesat;
    uniform sampler2D uAddColorMap;
    uniform float uHasAddColorMap;
    uniform vec4 uAddCtrl;
    uniform vec2 uAddOffset;
    uniform vec4 uDynAddU;
    uniform vec4 uDynAddV;
    varying vec4 vDyn;
    uniform vec4 uAddChannel;
    uniform float uAddRadial;
    uniform float uAddDistortion;
    uniform float uAddAlphaMode;
    uniform float uAddColorMode;
    uniform sampler2D uDistortionMap;
    uniform float uHasDistortionMap;
    uniform vec4 uDistCtrl;
    uniform float uDistRadial;
    uniform vec2 uDistIntensity;
    uniform vec4 uDistChannel;
    uniform sampler2D uMaskMap;
    uniform float uHasMaskMap;
    uniform vec4 uMaskCtrl;
    uniform vec2 uMaskOffset;
    uniform vec4 uMaskChannel;
    uniform sampler2D uDissolveMap;
    uniform float uHasDissolveMap;
    uniform vec4 uDissolveCtrl;
    uniform float uDissolveRadial;
    uniform float uDissolveDistortion;
    uniform vec4 uDissolveChannel;
    uniform float uDissolveControl;
    uniform float uDissolveEdgeSharpness;
    uniform vec3 uDissolveEdgeColor;
    uniform float uFxFresnelFade;
    uniform float uFxFresnelPower;
    uniform float uIsFxAsh;
    uniform vec3 uAshDark;
    uniform vec3 uAshBright;
    uniform vec4 uDynDissolve;
    uniform vec4 uDynEdge;

    varying vec2 vUv;
    varying vec2 vUvNext;
    varying vec2 vRawUv;
    varying float vSubBlend;
    varying vec4 vColor;
    varying vec3 vViewNormal;
    varying vec3 vViewDir;

    vec4 sampleCrossfade(sampler2D tex, vec2 uvA, vec2 uvB, float blendT) {
      vec4 a = texture2D(tex, uvA);
      if (blendT <= 0.001) return a;
      return mix(a, texture2D(tex, uvB), blendT);
    }

    vec2 toRadialUv(vec2 uv) {
      vec2 d = uv - vec2(0.5);
      float r = length(d) * 2.0;
      float ang = atan(d.y, d.x) / 6.2831853 + 0.5;
      return vec2(ang, r);
    }

    vec2 fxUv(vec2 uv, vec4 ctrl, vec2 offset, float radial, vec2 distOffset) {
      vec2 base = radial > 0.5 ? toRadialUv(uv) : uv;
      return base * ctrl.xy + offset + ctrl.zw * uTime + distOffset;
    }

    float pickCh(vec4 s, vec4 mask) {
      float sum = mask.x + mask.y + mask.z + mask.w;
      if (sum <= 0.001) return s.r;
      return dot(s, mask) / sum;
    }

    void main() {
      vec3 rgb;
      float alpha;

      if (uIsFxAsh > 0.5) {
        // M_FX_Ash (DXIL shader_6019 / shader_6020): BaseTexture is linear RG packed (R=thickness, G=dissolve ramp).
        vec4 tex = uHasMap > 0.5 ? sampleCrossfade(uMap, vUv, vUvNext, vSubBlend) : vec4(1.0);
        bool hasDyn = dot(abs(vDyn), vec4(1.0)) > 0.001;
        float dynDiss = hasDyn && (uDynDissolve.x + uDynDissolve.y + uDynDissolve.z + uDynDissolve.w) > 0.5 ? dot(vDyn, uDynDissolve) : 0.5;
        float rawSharp = hasDyn && (uDynEdge.x + uDynEdge.y + uDynEdge.z + uDynEdge.w) > 0.5 ? dot(vDyn, uDynEdge) : 5.0;
        float sharp = rawSharp > 0.001 ? rawSharp : 5.0;
        float edgeRamp = clamp(tex.g * sharp + (1.0 + sharp) * dynDiss - sharp, 0.0, 1.0);
        rgb = clamp(mix(uAshBright, uAshDark, tex.r), 0.0, 1.0) * vColor.rgb;
        alpha = clamp(tex.r * 4.0 * edgeRamp, 0.0, 1.0) * vColor.a;
      } else if (uHasFxBaseNew > 0.5) {
        vec2 distOffset = vec2(0.0);
        if (uHasDistortionMap > 0.5) {
          vec2 dUv = fxUv(vUv, uDistCtrl, vec2(0.0), uDistRadial, vec2(0.0));
          vec4 dTex = texture2D(uDistortionMap, dUv);
          float dv = pickCh(dTex, uDistChannel) - 0.5;
          distOffset = vec2(dv * uDistIntensity.x, (dTex.g - 0.5) * uDistIntensity.y) * 0.15;
        }

        vec2 bUv = fxUv(vUv, uBaseCtrl, uBaseOffset, uBaseRadial, distOffset * uBaseDistortion);
        vec4 tex = uHasMap > 0.5 ? texture2D(uMap, bUv) : vec4(1.0);
        float lum = dot(tex.rgb, vec3(0.2126, 0.7152, 0.0722));
        tex.rgb = mix(tex.rgb, vec3(lum), clamp(uBaseDesat, 0.0, 1.0));

        rgb = tex.rgb * uBaseTint.rgb;
        alpha = tex.a * uBaseTint.a;

        if (uHasAddColorMap > 0.5) {
          vec2 aUv = fxUv(vUv, uAddCtrl, uAddOffset + vec2(dot(vDyn, uDynAddU), dot(vDyn, uDynAddV)), uAddRadial, distOffset * uAddDistortion);
          vec4 addSample = texture2D(uAddColorMap, aUv);
          float addVal = (uAddChannel.x + uAddChannel.y + uAddChannel.z + uAddChannel.w) > 0.01 ? pickCh(addSample, uAddChannel) : 1.0;
          vec3 addRgb = addSample.rgb * addVal;
          if (uAddColorMode > 0.5) rgb += addRgb * 0.35;
          else rgb *= mix(vec3(1.0), addRgb, 0.75);
          if (uAddAlphaMode > 0.5) alpha = clamp(alpha + addVal * 0.35, 0.0, 1.0);
          else alpha *= addVal;
        }

        if (uHasMaskMap > 0.5) {
          vec2 mUv = fxUv(vUv, uMaskCtrl, uMaskOffset, 0.0, vec2(0.0));
          vec4 mSample = texture2D(uMaskMap, mUv);
          alpha *= clamp(pickCh(mSample, uMaskChannel), 0.0, 1.0);
        } else if (uHasOpacityMap > 0.5) {
          alpha *= texture2D(uOpacityMap, bUv).r;
        }

        if (uHasDissolveMap > 0.5) {
          vec2 sUv = fxUv(vUv, uDissolveCtrl, vec2(0.0), uDissolveRadial, distOffset * uDissolveDistortion);
          vec4 sSample = texture2D(uDissolveMap, sUv);
          float dissTex = pickCh(sSample, uDissolveChannel);
          float thresh = clamp(uDissolveControl, 0.0, 0.95);
          float width = 1.0 / max(1.0, uDissolveEdgeSharpness);
          float dissMask = smoothstep(thresh - width, thresh + width, dissTex);
          float edgeBand = smoothstep(thresh - width, thresh, dissTex) * (1.0 - smoothstep(thresh, thresh + width, dissTex));
          // No dissolve, no edge: at control 0 the band would otherwise tint every dark texel of the sheet.
          if (thresh > 0.001) rgb += uDissolveEdgeColor * edgeBand * 0.65;
          alpha *= dissMask;
        }

        if (uFxFresnelFade > 0.5) {
          float ndv = abs(dot(normalize(vViewNormal), normalize(vViewDir)));
          alpha *= pow(clamp(ndv, 0.0, 1.0), uFxFresnelPower);
        }

        if (uHasMap > 0.5 && uHasOpacityMap < 0.5 && uHasMaskMap < 0.5 && uHasDissolveMap < 0.5 && uIsOpaque < 0.5 && uIsMasked < 0.5 && alpha > 0.98) {
          float maxC = max(tex.r, max(tex.g, tex.b));
          alpha *= smoothstep(0.03, 0.24, maxC);
        }

        rgb *= vColor.rgb * uEmissiveMul;
        // A particle alpha above 1 is the effect's brightness boost (a glow keyed 5): it lifts the colour and does not
        // make the surface more than opaque.
        rgb *= max(1.0, vColor.a);
        alpha *= vColor.a;
      } else {
        vec4 tex = uHasMap > 0.5 ? sampleCrossfade(uMap, vUv, vUvNext, vSubBlend) : vec4(1.0);
        float op = uHasOpacityMap > 0.5 ? sampleCrossfade(uOpacityMap, vUv, vUvNext, vSubBlend).r : tex.a;
        if (uHasMap > 0.5 && uHasOpacityMap < 0.5 && uIsOpaque < 0.5 && uIsMasked < 0.5 && tex.a > 0.98) {
          float maxC = max(tex.r, max(tex.g, tex.b));
          op *= smoothstep(0.03, 0.25, maxC);
        }

        vec3 emTex = vec3(0.0);
        if (uHasEmissiveMap > 0.5) {
          emTex = sampleCrossfade(uEmissiveMap, vUv, vUvNext, vSubBlend).rgb;
        } else if (uHasEmissiveMask > 0.5) {
          float m = sampleCrossfade(uEmissiveMask, vUv, vUvNext, vSubBlend).r;
          emTex = tex.rgb * m;
        }

        rgb = (uHasMap > 0.5 ? tex.rgb * uBaseTint.rgb : uBaseTint.rgb) * vColor.rgb;
        if (uHasEmissiveMap > 0.5 || uHasEmissiveMask > 0.5) {
          rgb += emTex * uEmissiveMul * vColor.rgb;
        } else {
          rgb *= uEmissiveMul;
        }

        alpha = op * uBaseTint.a * vColor.a;
      }

      if (uUseRadialFallback > 0.5) {
        float d = length(vRawUv - vec2(0.5)) * 2.0;
        alpha *= smoothstep(1.0, 0.1, d);
        if (alpha < 0.01) discard;
      }

      if (uIsMasked > 0.5 && alpha < uAlphaCutoff) {
        discard;
      }

      if (uIsModulate > 0.5) {
        rgb = mix(vec3(1.0), rgb, clamp(alpha, 0.0, 1.0));
        alpha = 1.0;
      } else if (uIsAdditive > 0.5) {
        rgb *= alpha;
        alpha = 1.0;
      } else if (uIsOpaque > 0.5) {
        alpha = 1.0;
      } else {
        // Normal blending on a float target does not clamp the source alpha: above 1 it subtracts the scene behind (black).
        alpha = min(alpha, 1.0);
      }

      gl_FragColor = vec4(rgb, alpha);
      #include <tonemapping_fragment>
      #include <colorspace_fragment>
    }
  `

  const material = new THREE.ShaderMaterial({
    name: info?.name ?? 'VFX_Fallback',
    uniforms,
    vertexShader,
    fragmentShader,
    transparent: !isOpaque && !isMasked,
    depthWrite: isOpaque || isMasked,
    depthTest: true,
    side: THREE.DoubleSide,
    toneMapped: true,
    defines: {
      ...(options.instanced ? { USE_INSTANCING: '' } : {}),
      ...(options.rendererKind === 'ribbon' ? { USE_VERTEX_ALPHA: '' } : {}),
    },
  })

  if (isModulate) {
    material.blending = THREE.CustomBlending
    material.blendEquation = THREE.AddEquation
    material.blendSrc = THREE.DstColorFactor
    material.blendDst = THREE.ZeroFactor
  } else if (isAdditive) {
    material.blending = THREE.AdditiveBlending
  } else {
    material.blending = THREE.NormalBlending
  }

  const origDispose = material.dispose.bind(material)
  material.dispose = () => {
    if (hasPan) animatedTimeUniforms.delete(timeUniform)
    origDispose()
  }

  return {
    material,
    hasRealTexture,
    usedRadialFallback,
    usedMissingMaterialFallback,
    updateSubImageSize: (c, r) => {
      subUniform.value.set(Math.max(1, c || 1), Math.max(1, r || 1))
    },
  }
}

/** One-hot vec4 for the DynamicParameter channel (X..W) whose authored name matches, or zero. */
function dynChannel(names: string[] | null | undefined, target: string): THREE.Vector4 {
  const i = (names ?? []).slice(0, 4).findIndex((n) => n.toLowerCase() === target.toLowerCase())
  const v = new THREE.Vector4(0, 0, 0, 0)
  if (i >= 0) v.setComponent(i, 1)
  return v
}

let standIn: THREE.DataTexture | null = null
/** A 1×1 texture in place of an array map, so three.js keeps the shader code that the array lookup replaces. */
function arrayStandIn(): THREE.DataTexture {
  if (!standIn) { standIn = new THREE.DataTexture(new Uint8Array([128, 128, 255, 255]), 1, 1); standIn.needsUpdate = true }
  return standIn
}
