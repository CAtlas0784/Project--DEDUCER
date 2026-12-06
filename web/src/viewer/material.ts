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

  const [map, normal, orm, emissive, emissiveMask, opacity] = await Promise.all([
    load(info.baseColor, true),
    load(info.normal, false),
    load(info.orm, false),
    load(info.emissive, true),
    load(info.emissiveMask, false),
    load(info.opacity === info.baseColor ? null : info.opacity, false),
  ])

  material.map = map
  material.normalMap = normal
  if (orm) {
    if (layout.occlusion) material.aoMap = orm
    if (layout.roughness || layout.smoothness) { material.roughnessMap = orm; material.roughness = 1 }
    if (layout.metallic) { material.metalnessMap = orm; material.metalness = 1 }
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

  if (profile === 'frontHair' || profile === 'hair') {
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

  material.onBeforeCompile = (shader) => {
    shader.uniforms.uTime = timeUniform
    shader.uniforms.uEmissiveMask = { value: emissiveMask }
    shader.uniforms.uHasEmissiveMask = { value: emissiveMask ? 1 : 0 }
    shader.uniforms.uEmissiveCol = { value: new THREE.Vector4(emCol[0] ?? 1, emCol[1] ?? 0.5, emCol[2] ?? 0.1, Math.min(2.5, emCol[3] ?? 1)) }
    shader.uniforms.uUvScaleOffset = { value: new THREE.Vector4(uvTr[0] ?? 1, uvTr[1] ?? 1, uvTr[2] ?? 0, uvTr[3] ?? 0) }
    shader.uniforms.uUvPan = { value: new THREE.Vector2(uvTr[4] ?? 0, uvTr[5] ?? 0) }
    shader.uniforms.uFlipbook = { value: new THREE.Vector3(fb[0] ?? 1, fb[1] ?? 1, fb[2] ?? 0) }
    shader.uniforms.uFresnel = { value: new THREE.Vector4(fr[0] ?? 0, fr[1] ?? 0, fr[2] ?? 1, fr[3] ?? 1) }
    shader.uniforms.uFresnelB = { value: fr[4] ?? 1 }
    shader.uniforms.uFrontHairOpacity = { value: frontAlpha }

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
      `uniform vec4 uEmissiveCol;\nuniform vec4 uFresnel;\nuniform float uFresnelB;\nuniform float uFrontHairOpacity;\n` +
      shader.fragmentShader

    if (profile === 'emissiveFire' && !opacity) {
      shader.fragmentShader = shader.fragmentShader.replace(
        '#include <alphamap_fragment>',
        `#include <alphamap_fragment>
        float lumAlpha = clamp(max(diffuseColor.r, max(diffuseColor.g, diffuseColor.b)) * 1.4, 0.0, 1.0);
        diffuseColor.a *= lumAlpha;`,
      )
    }

    if (emissiveMask || profile === 'emissiveFire' || fr[0] > 0) {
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
      shader.fragmentShader = shader.fragmentShader.replace(
        '#include <emissivemap_fragment>',
        `#include <emissivemap_fragment>
        ${maskSnippet}
        #ifndef FLAT_SHADED
        if (uFresnel.x > 0.0 && uFresnel.y > 0.0) {
          float rim = pow(clamp(1.0 - abs(dot(normalize(vNormal), normalize(vViewPosition))), 0.0, 1.0), uFresnel.x) * uFresnel.y;
          totalEmissiveRadiance += vec3(uFresnel.z, uFresnel.w, uFresnelB) * rim;
        }
        #endif`,
      )
    }
  }

  material.customProgramCacheKey = () => `deducer-${profile}-${JSON.stringify(layout)}-${hasAnimUv ? 1 : 0}-${emissiveMask ? 1 : 0}-${fr[0] > 0 ? 1 : 0}`
  return material
}
