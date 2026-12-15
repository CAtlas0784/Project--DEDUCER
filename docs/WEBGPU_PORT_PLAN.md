# WebGPU port plan (roadmap row 0.8.4, feasibility spike of 2026-12-16)

Status: spike only. Default renderer is still WebGL and its code path is unchanged. This file records what the spike found; the
numbers below are from one machine (NVIDIA adapter in WebView2, `docs/proof/golden/webgpu_probe.json`) and one run each.

## 1. What the spike built

- `web/src/viewer/viewport.ts`: `prepareRenderer()` (async: `import('three/webgpu')`, `new WebGPURenderer`, `await init()`), used when
  `localStorage.deducerRenderer === 'webgpu'` or `window.deducerWebGPU === true`. `main.tsx` awaits it before the first render only
  when the localStorage flag is set; otherwise the app starts as before. If init throws, it logs and the viewport uses WebGL.
  A `Viewport` made while no prepared renderer exists (a second page open) also uses WebGL, and each use of the prepared one starts preparing the next.
- With a WebGPU renderer the viewport (a) skips the whole post chain (`EffectComposer`, `DofPass`, bloom, `FilmPass`, `GradePass`, `OutputPass`):
  the scene is drawn straight to the canvas with the renderer's own ACES tone mapping at the same exposure; (b) every 10th frame swaps each
  `ShaderMaterial` for one invisible material (the original is kept in `mesh.userData.webglMaterial`), because `WebGPURenderer` has no `ShaderMaterial`;
  (c) gets shims for `renderer.capabilities` and `renderer.extensions` (texture code reads them).
- `scripts/selftest/webgpu_compare.js` measures both renderers in one app run (see section 4).
- Bundle: `three/webgpu` is its own chunk (`three.webgpu-*.js`, 734 kB, 205 kB gzip), loaded by dynamic import only on the flag. The
  main chunk did not change in kind (`index-*.js` 1.13 MB). `npx tsc --noEmit` and `npm run build` are clean.

## 2. Inventory of WebGL-only dependencies (ranked, hardest first)

Counts are grep hits in `web/src` (approximate; one hit is a line).

| # | Dependency | Where | Hits | Difficulty |
|---|---|---|---|---|
| 1 | GLSL generated from Niagara DXIL (`gpuShader.ts`) and the VFX `ShaderMaterial`s with `defines` (`USE_INSTANCING`, `USE_VERTEX_ALPHA`), `InstancedBufferAttribute` for colour / sub-image / dynamic params | `vfx.ts` (12), `gpuShader.ts` (248 lines), `niagaraGpu.ts`, `material.ts` ~1028 (VFX fallback `ShaderMaterial`) | ~25 | Very hard: the translator must emit WGSL (or TSL `wgslFn`), instanced attributes become `instancedBufferAttribute()` nodes. This is also the way into the 0.8.5 compute particles. |
| 2 | `onBeforeCompile` string patches of MeshStandardMaterial / MeshBasicMaterial | `material.ts` (10 `onBeforeCompile`, 27 `#include` / `gl_FragColor` hits) | 12 | Hard, one by one (section 3). No `onBeforeCompile` in `WebGPURenderer`; the hook is never called, so the materials render as plain standard materials. |
| 3 | Post chain: `EffectComposer`, `RenderPass`, `UnrealBloomPass`, `OutputPass`, custom `DofPass` (depth texture, 4x MSAA half-float target with stencil, blur + combine `ShaderMaterial`s, "late" translucent pass), `FilmPass` (ACEScg colour correction), `GradePass` (vignette) | `viewport.ts` (18), `dof.ts` (12, 217 lines), `film.ts` (3, 158 lines), `grade.ts` (2, 47 lines) | 35 | Hard: rewrite as one `RenderPipeline` (r187 name; was `PostProcessing`) with TSL nodes. Bloom and a DOF node exist in `three/examples/jsm/tsl/display`, ours (Unreal-matched CoC, late translucents) do not. |
| 4 | Stencil use (eye / bangs see-through, `stencilWrite`, `stencilFunc`, marker material with `colorWrite:false`) | `material.ts` ~407-435 | ~12 | Medium: WebGPU supports stencil, but the renderer must be created with a stencil buffer and the post render target needs one too. Unproven. |
| 5 | `WebGLRenderTarget` users: scene target for DOF, `sceneTarget()` used by the shader warm-up, `renderer.compileAsync(batch, camera, scene)` per target, `renderer.info.programs` | `viewport.ts`, `warmup.ts` (8), `dof.ts` | ~12 | Medium: `RenderTarget` works, but `compileAsync` threw in the spike (section 4) and the warm-up counts programs; WebGPU has pipelines, so the "Preparing shaders" logic must be redone. |
| 6 | Compressed textures: capability tests with `WEBGL_compressed_texture_s3tc` / `rgtc` / `bptc` and `THREE.CompressedTexture` / `CompressedArrayTexture` / `DataArrayTexture` | `textures.ts` (8), `material.ts` (3) | 11 | Medium: the device has `texture-compression-bc` (probe). Replace the `extensions.has` checks with a format table from `device.features`. In the spike they answer "no", so every texture takes the host's PNG path (more memory, slower load). |
| 7 | `InstancedMesh` for world props and foliage | `world.ts` (6), `vfx.ts` (3), `warmup.ts` | 11 | Easy to medium: supported; per-instance colour and the foliage LUT row (customData5) go through node attributes. |
| 8 | Shadows: `light.castShadow`, `shadow.mapSize/bias/normalBias`, `renderer.shadowMap.enabled` read by the culler | `mapLights.ts` (3), `Timeline.tsx`, `World.tsx` | ~12 | Easy: `shadowMap.enabled` exists on `WebGPURenderer`; bias values must be re-tuned. Not exercised by the spike (shadows were not on in the two shots as far as checked). |
| 9 | `Points` / `LineSegments` helpers (skeleton, physics preview) | `viewport.ts` (4), `PhysicsPreview3D.tsx` (4), `world.ts` (3) | ~11 | Easy: `PointsNodeMaterial` / `LineBasicNodeMaterial` are auto-mapped; point size is limited to 1 px in WebGPU (no `gl_PointSize`) - check the skeleton overlay. |
| 10 | Tone mapping / colour space (`ACESFilmicToneMapping`, exposure 0.88, `SRGBColorSpace`) | `viewport.ts` | 3 | Easy to set; the match to WebGL is not exact (see section 4) and `FilmPass` replaces it for graded maps. |
| 11 | `PMREMGenerator` + `RoomEnvironment` | `viewport.ts` | 2 | Easy: `three/webgpu` has its own `PMREMGenerator` (used in the spike). |
| 12 | Context calls: `forceContextLoss`, `getContext`, `readPixels`, `toDataURL` | `viewport.ts`; `TimelineExport.tsx` has one `getContext` | 3 | Easy: none use WebGL `readPixels`; `forceContextLoss` does not exist on `WebGPURenderer` (guarded). Video export reads `toDataURL` / the canvas: check it. |

Nothing in the viewer reads `gl` directly or calls `readPixels`.

## 3. The `material.ts` patches as TSL nodes

All are applied through `material.onBeforeCompile`, which `WebGPURenderer` never calls. Rank: E easy, M medium, H hard.

| Patch (name in the code) | What it does | TSL way | |
|---|---|---|---|
| Eye / lash modulate (`deducer-eye-modulate`) | Multiply blend, transparent texels become 1.0 | `MeshBasicNodeMaterial` with `colorNode = mix(1, map*tint, a)`, `opacityNode = 1`, same custom blending | E |
| Brow marker (`deducer-brow-marker`) | Discard where `vMapUv.y < 0.7`, stencil write only | `opacityNode`/`discard()` with `uv().y`, same stencil settings | E |
| ORM channel layout | roughness / metalness / AO channel choice, smoothness inverted | `roughnessNode`, `metalnessNode`, `aoNode` from `texture(orm).g` etc. | E |
| Alpha map channel (`.g` to `.r`) | | `opacityNode = texture(alphaMap).r` | E |
| BC5 normal z reconstruction | `mapN.z = sqrt(1 - dot(xy,xy))` | `normalMap` of a node built from the two channels | E |
| Camera fade (`uCameraFade`) | alpha *= smoothstep(0, fade, view distance) | `opacityNode` times `smoothstep(0, u, positionView.length())` | E |
| Front hair opacity (`uFrontHairOpacity`) | least opacity for the see-through copy | uniform in `opacityNode` | E |
| Hair alpha to coverage | `material.alphaToCoverage = true` | supported with MSAA; check it still smooths | E/M |
| Animated UV and flipbook (`uUvScaleOffset`, `uUvPan`, `uFlipbook`, `uTime`) | vertex-stage UV change | `uv()` node with `time`/uniform maths | M |
| Texture arrays (`uBaseArray`, `uNormalArray`, `uOrmArray`, layer from vertex colour alpha, flat varying) | layer picked per vertex | `texture(arrayTexture).depth(layerNode)`, layer from `attribute('color').a` as a flat varying | M (flat interpolation in TSL is the open point) |
| Emissive mask + fire + Fresnel rim (`uEmissiveMask`, `uEmissiveCol`, `uFresnel`) | extra emissive terms | `emissiveNode` | M |
| Foliage LUT (`uLutRow`, per-customData5 clones) | colour from a LUT row chosen by species | `texture(lut, vec2(DA.r, row))` in `colorNode`; the clone cache stays | M |
| Stencil see-through (`stencilWrite/Ref/Func`) | bangs over eyes | property copy, plus stencil buffer in the renderer and the post target | M |
| Sheen matcap and rim (`uMatcap`, `uRim`, injected after `lights_fragment_end`, reads `directionalLights[]`, `reflectedLight.*`) | view-space matcap added as indirect specular weighted by received light | needs a custom `LightingModel` or an `outputNode`/`contextNode` that can see the light result; no equivalent of the GLSL loop over lights | H |
| `driveMaterial` uniforms (timeline material parameter tracks write `uniforms` objects) | cross-cutting | uniforms become `uniform()` nodes held in `userData`; every writer in `sequence.ts` and `textures.ts` (`.uniforms` access) must change | M |

Plan: write the node builders in a new file (for example `web/src/viewer/materialNodes.ts`) next to `material.ts`, chosen by
`viewport.gpu`; `material.ts` gets one branch at the top and the GLSL path stays untouched until the default flips.
Another agent edits `material.ts` for the grass colour (Q20), so the branch should be added after that lands.

## 4. Measurements (the two golden cuts, 1280x720, window at device scale 1)

Script: `scripts/selftest/webgpu_compare.js`. Median over 120 `renderNow()` calls (CPU time of the JS call, not GPU time), the
median `requestAnimationFrame` delta, and draw calls / triangles from `renderer.info` for one frame with `autoReset` off.

| Shot | Renderer | CPU ms per render | rAF median ms | Draw calls | Triangles | Textures (info) | Geometries (info) |
|---|---|---|---|---|---|---|---|
| Cut020_H at 12 s | WebGL | 8.4 | 7.0 | 481 | 1.38 M | 1371 | 1216 |
| Cut020_H at 12 s | WebGPU | 11.7 | 13.9 | 64 | 0.20 M | 1275 | 174 |
| Ch001 Cut011_H at 9.7 s | WebGL | 8.2 | 7.0 | 381 | 1.34 M | 1242 | 1482 |
| Ch001 Cut011_H at 9.7 s | WebGPU | 5.5 | 7.0 | 88 | 0.31 M | 1198 | 430 |

**These are not a fair comparison and must not be read as WebGPU being faster.** The WebGPU frame draws only 15-25 % of the WebGL
triangles (see "missing"), has no post chain, no VFX and no shadows, and the rAF median of 13.9 ms in one cell shows the display / vsync
jitter of the run (the other cells sit at 7 ms, the refresh interval). GPU time was not measured (no timestamp queries were used,
although the adapter offers `timestamp-query`); one run per cell.

Screenshots (full window, at `...\scratchpad\webgpu\cmp\{webgl,webgpu}_{cut020h_12s,ch001cut011h}.png`, not committed).

What the WebGPU image shows and misses:

- Draws: the airship cut's character (skinned mesh, face and cloth as plain standard materials) in dark, flat lighting; the open-world cut's
  character and props with textures. Both render without a WebGPU validation error visible in the log.
- Missing or different: all Niagara VFX (the panel shows "Niagara VFX (0)" in WebGPU against 4 / 0 in WebGL for Cut020; the 116 and 199
  meshes swapped out are the VFX and other `ShaderMaterial`s); bloom, depth of field, film grade, vignette, fog volume (all part of the
  composer); the map is largely absent: `info.geometries` is 174 against 1216 for Cut020, and I did not find out why (candidates: the world
  streamer / culler reading WebGL-only state, `ShaderMaterial` terrain or water swapped out, or errors during mesh upload). The airship
  scene looks much darker and flatter than WebGL; the open-world shot is hotter and more contrasty than the WebGL one (which has the
  film grade). Textures took the PNG path (BC disabled), so image detail may differ from the BC version.
- Errors: `renderer.compileAsync` (called by `Viewport.show` / warm-up with a plain group) throws `Cannot read properties of undefined
  (reading 'test')` inside the frustum culling of WebGPU's `compileAsync`; it printed as "unhandled TypeError" about ten times in the
  second cut. The picture still renders; the warm-up counter path is not usable as it is.

Memory and textures: the spike cannot say. Texture and geometry counts are in the table; GPU memory use was not measured. With BC
disabled in the shim, every texture arrives as RGBA8 from the host (about 4x the memory of BC7 per texel, 8x of BC1), so the
spike's memory is worse than a finished port. With the format table in section 2 (row 6) the budget in `textures.ts`
(`mipBytes`, `textureMemory`, 0.8.1) keeps working because it counts bytes by format, not by API.

## 5. Post chain

Rewrite as one `RenderPipeline` with a scene pass (`pass(scene, camera)` with MSAA and a depth texture) feeding TSL nodes, in this order:
DOF (own node: the Unreal CoC and the "late" pass that keeps translucent effects sharp need a second scene pass with the depth of the first;
the stock `DepthOfFieldNode` is a fallback only), bloom (`BloomNode`; shot bloom scaling `shotBloomScale` stays in `viewport.ts`),
then either the output transform (ACES + sRGB) or `FilmPass` as a node (ACEScg colour correction, 158 lines of GLSL to TSL maths), then
vignette (`GradePass`, 47 lines, easy). The pass order and the `enabled` flags of `render()` become node `mix` factors, so nothing recompiles
per shot. Do `grade.ts` first (smallest), then `film.ts`, then `dof.ts`. Expect `OutputPass` to be replaced by the pipeline's own output.

## 6. Golden check

- `scripts/selftest/golden.mjs` baselines (`docs/proof/golden/*.png`) stay valid for WebGL and are not touched; WebGL stays the default
  so `golden.mjs check` keeps passing at mean < 3.
- A WebGPU run needs its own baselines in `docs/proof/golden-webgpu/` and its own switch (`golden.mjs check --renderer webgpu`: the script
  sets `localStorage.deducerRenderer` and calls `window.deducerPrepareRenderer()` before the first `page('timeline')`, as `webgpu_compare.js`
  does). Different rasterisation, tone mapping and MSAA make a pixel-exact match to the WebGL baselines unrealistic: the roadmap
  "within threshold" needs a number. Proposal: first record WebGPU baselines (regression gate, mean < 3 against itself, as now), and
  separately report mean / percent-over of WebGPU against the WebGL baselines with a loose cross-renderer gate (mean < 8, to be set after
  the first full-parity run), tightened as nodes are ported.
- The runner must also pin the same look-state (`busy`, `lightsReady`) in WebGPU; the warm-up wait there depends on the `compileAsync`
  problem above.

## 7. Risks

- Every `ShaderMaterial` user is a rewrite, and the VFX one (translated GLSL from DXIL) is the largest; until it is done the VFX are absent.
- `WebGPURenderer` r187 is a moving API (names changed: `PostProcessing` to `RenderPipeline`); pin the three version during the port.
- No `onBeforeCompile`: the sheen patch (matcap and rim lit by the light result) has no direct equivalent.
- Silent fallback: when WebGPU init fails the app uses WebGL, so a golden run must assert `viewport.gpu === true` (the compare script logs it).
- WebView2 is Chromium 158 on this machine; the user's WebView2 runtime version may differ, so keep the WebGL path until parity.
- The world is missing most geometry in the spike (cause unknown); this could be a bigger blocker than any material.
- Two agents edit `material.ts` / `world.ts`; the port touches both.
- Per-frame CPU cost of the `ShaderMaterial` swap traversal (every 10th frame, thousands of nodes) is a spike-only cost.

## 8. Steps and estimate (0.8.N-sized steps; one step is one category)

1. Renderer switch hardening (keep the spike's switch; add `viewport.gpu` to the status bar, fix `compileAsync` by compiling a `Scene`, find why geometry is missing, texture format table from device features). 1 step.
2. Opaque materials as nodes: ORM layout, alpha, BC5 normals, camera fade, hair, eye modulate, brow marker, foliage LUT, texture arrays, animated UV; `driveMaterial` as `uniform()` nodes. 2 steps.
3. Stencil eyes and bangs, sheen matcap / rim (custom lighting model). 1 step.
4. Post chain as `RenderPipeline`: grade, film, bloom, DOF with late pass, fog. 2 steps.
5. VFX: translator emits WGSL, instanced attribute nodes, ribbons, `defines` replaced by node switches. 2 steps (overlaps 0.8.5 GPU particles).
6. Golden for WebGPU (own baselines, cross-renderer gate), `webgpu_compare.js` with GPU timestamps, memory numbers. 1 step.
7. Parity run on the full golden set, then the default flip (roadmap 0.8.5 says WebGPU becomes default there). 1 step.

Total about 9 steps; the first two give a lit, textured world without effects, the rest are what the plan row calls parity.
