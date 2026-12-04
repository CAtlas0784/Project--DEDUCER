import * as THREE from 'three'
import type { MaterialInfo } from './binary'
import type { TextureStore } from './textures'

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

export async function buildMaterial(info: MaterialInfo, textures: TextureStore) {
  const [r, g, b, alpha] = info.color ?? [1, 1, 1, 1]
  const layout = readLayout(info.ormLayout)
  const material = new THREE.MeshStandardMaterial({
    name: info.name,
    color: new THREE.Color(r, g, b),
    metalness: info.metallic ?? 0,
    roughness: info.roughness ?? 0.7,
    side: info.doubleSided ? THREE.DoubleSide : THREE.FrontSide,
  })
  const load = (path: string | null, srgb: boolean) => (path ? textures.load(path, srgb) : Promise.resolve(null))
  const [map, normal, orm, emissive, opacity] = await Promise.all([
    load(info.baseColor, true), load(info.normal, false), load(info.orm, false), load(info.emissive, true),
    load(info.opacity === info.baseColor ? null : info.opacity, false),
  ])
  material.map = map
  // No tangents are used: three derives the frame from the UVs, which is right for Unreal's green-down
  // normal maps because the UVs are kept v-down as well.
  material.normalMap = normal
  if (orm) {
    if (layout.occlusion) material.aoMap = orm
    if (layout.roughness || layout.smoothness) { material.roughnessMap = orm; material.roughness = 1 }
    if (layout.metallic) { material.metalnessMap = orm; material.metalness = 1 }
    // The host's metallic of 1 only multiplies a map; a layout without one is not metal.
    else material.metalness = 0
  }
  if (emissive) { material.emissiveMap = emissive; material.emissive.set(0xffffff) }
  material.alphaMap = opacity

  const blend = (info.blend ?? 'opaque').toLowerCase()
  if (blend.includes('mask')) material.alphaTest = info.alphaCutoff ?? 0.333
  else if (/trans|add|alpha|modul/.test(blend)) {
    material.transparent = true
    material.depthWrite = false
    material.opacity = alpha
    if (blend.includes('add')) material.blending = THREE.AdditiveBlending
  }

  material.onBeforeCompile = (shader) => {
    const patch = (chunk: keyof typeof THREE.ShaderChunk, from: string, to: string) => {
      shader.fragmentShader = shader.fragmentShader.replace(`#include <${chunk}>`, THREE.ShaderChunk[chunk].replace(from, to))
    }
    // BC5 keeps only X and Y.
    patch('normal_fragment_maps', 'mapN.xy *= normalScale;', 'mapN.z = sqrt( saturate( 1.0 - dot( mapN.xy, mapN.xy ) ) );\n\tmapN.xy *= normalScale;')
    const roughness = layout.roughness ?? layout.smoothness ?? 'g'
    patch('roughnessmap_fragment', 'texelRoughness.g', layout.roughness ? `texelRoughness.${roughness}` : `( 1.0 - texelRoughness.${roughness} )`)
    patch('metalnessmap_fragment', 'texelMetalness.b', `texelMetalness.${layout.metallic ?? 'b'}`)
    patch('aomap_fragment', 'vAoMapUv ).r', `vAoMapUv ).${layout.occlusion ?? 'r'}`)
    patch('alphamap_fragment', 'vAlphaMapUv ).g', 'vAlphaMapUv ).r') // BC4 has red only
  }
  material.customProgramCacheKey = () => `deducer-${JSON.stringify(layout)}`
  return material
}
