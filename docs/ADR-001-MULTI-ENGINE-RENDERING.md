# ADR-001: Multi-Engine Asset Exploration & Native Rendering Architecture

**Status:** Accepted (Phase B). Scheduled in `docs/ROADMAP.md` (2026-12-14): native Unreal render 0.8.10-0.8.12, Unity/Genshin line 0.10.  
**Date:** 2026-12-05  
**Scope:** DEDUCER Core, Silver Palace (Unreal Engine 5.4), Future Unity Support (Genshin Impact / Unity 2017.4.30f1+), and Isolated Native Rendering Backends  

---

## 1. Context

DEDUCER's previous implementation coupled CUE4Parse asset extraction directly to an in-browser Three.js/WebGL2 renderer inside WebView2. While interactive and fast to prototype, visual inspection of Silver Palace 1.0.63.6 exposed systemic defects:
- Cooked Unreal Material graphs are stripped in shipping builds; naive parameter heuristics (`"color"` mapped to emissive, 4×4 Bayer hair dithering, and uncalibrated WebGL lights) caused severe overexposure, purple emissive bleed, and checkerboard hair.
- World Partition streaming lacked `ULandscapeComponent` heightmap reconstruction, accepted uninitialized `ContentBounds`, and framed before streaming cells settled.
- Timeline `*_MAINSEQ` sequences have `shot` tracks at root level and `transform` tracks in child shots, causing `SequenceEnvironmentResolver` to miss stage bounds and stream empty origin cells.
- The architecture had no clean boundary separating engine-agnostic Core systems from Unreal-specific asset/rendering logic, blocking future Unity titles (such as Genshin Impact).

---

## 2. Target Architecture

```text
ONE DEDUCER APPLICATION (C# / .NET 10 + React / TypeScript)
 ├── Engine-Agnostic Core (Deducer.Core.Engine)
 │     GameProfileRegistry, IAssetAdapter, IRendererBackend,
 │     NormalizedSceneGraph, NativeRendererProcessHost, SecureKeyStore, VFS, Pipeline
 ├── Game-Specific Asset Adapters
 │     ├── UnrealAssetAdapter (CUE4Parse + SilverPalaceFastGeoReader + LandscapeReader)
 │     └── UnityAssetAdapter (Contract + UnityInstallationProbe; NotValidated until real PoC)
 └── Isolated Renderer Backends
       ├── UnrealRendererBackend (UE 5.4 Bundle Export + Python Editor Importer / Live UE5.4)
       ├── BlenderNativeRendererBackend (Out-of-process Blender 5.3 EEVEE Next / Cycles GPU)
       ├── WebGlViewportBackend (Interactive WebView2 / Three.js viewport)
       └── UnityRendererBackend (Future Unity Built-in / URP / HDRP; NotValidated)
```

---

## 3. Comparison of Rendering Approaches (17 Criteria)

| Criterion | 1. Three.js / WebGL2 | 2. Unreal Engine 5.4 Native | 3. Unity Native | 4. Blender 5.3 Native GPU Process |
|---|---|---|---|---|
| **Visual Fidelity** | Medium (PBR approximation) | Highest (native UE5.4 Lumen/TSR/SM6) | High for Unity titles; mismatched for UE5.4 | High (AgX/Filmic, EEVEE Next, Cycles path tracing) |
| **Material Support** | Reconstructed PBR + custom GLSL | Native MaterialInstances; cooked HLSL still stripped | Unity ShaderLab/ShaderGraph (wrong for UE) | Principled BSDF node graphs + MaterialX |
| **Shader Support** | WebGL2 GLSL 3.00 ES | HLSL SM6 (requires unstripped source or reconstructed master materials) | HLSL/CG (URP/HDRP/Built-in distinct) | OSL / GLSL / Cycles SVM |
| **Lighting** | Basic directional/env IBL | Lumen GI, Virtual Shadow Maps, SkyAtmosphere | Unity GI / Lightmaps | Physical Sun/Sky, Area lights, Path-traced GI |
| **Post-Processing** | ACESFilmicToneMapping | Full UE5.4 PPV, Bloom, Auto-Exposure, Color Grading | Unity Post-Processing / Volume | OpenColorIO AgX / Filmic, Compositor |
| **Niagara Support** | Approximated (CPU/InstancedMesh) | Native Niagara VM/GPU (if source assets or reconstructed emitters available) | Not supported (Unity ParticleSystem instead) | Approximated / Geometry Nodes |
| **World Partition** | Custom `WorldSceneStreamer` | Native World Partition & HLOD | Not native (Unity Scenes/Addressables) | Multi-cell instanced scene assembly |
| **Landscape** | Reconstructed 16-bit heightmap mesh | Native `ULandscape` + weightmaps | Unity Terrain | Displaced/mesh terrain |
| **Animation** | Three.js `SkinnedMesh` + morphs | Native AnimSequence + ControlRig | Unity Animator / PlayableDirector | Armature + Shape Keys + NLA |
| **Sequencer** | Custom `SequencePlayer` | Native `ULevelSequence` | Unity Timeline | Camera/object keyframes |
| **Asset Import Complexity** | Low (DMDL/DTEX binary) | High (cooked assets cannot be directly mounted by UE5.4 Editor without reconstruction/import) | High (custom Unity AssetBundle decryption) | Low-Medium (glTF 2.0 + PNG + JSON manifest) |
| **C# Integration** | In-process WebView2 HTTP | Out-of-process CLI / IPC (`UnrealEditor-Cmd.exe`) | Out-of-process CLI / IPC | Out-of-process CLI / JSON IPC (`NativeRendererProcessHost`) |
| **Runtime Dependencies** | Bundled (WebView2 on Windows) | Requires ~40–60 GB UE 5.4 install (NOT present on this machine) | Requires Unity Editor/Player (NOT present) | Blender 5.3 installed locally on this machine |
| **Performance** | 60fps interactive; CPU-bound on huge draws | High GPU utilization; heavy startup | High GPU utilization | Fast offline GPU frames (EEVEE Next ~1-3s/frame on RTX 5060 Ti) |
| **Memory** | Shared browser heap (~0.5–2 GB) | Heavy (4–16 GB+) | Medium-Heavy (2–8 GB) | Isolated child process (~0.5–2 GB), freed on exit |
| **Maintenance** | Simple (TypeScript) | High (engine version lock, C++/Python plugin) | High (separate per render pipeline) | Low (single Python scene builder) |
| **Multi-Engine Support** | Engine-agnostic via normalized contracts | Unreal-only | Unity-only | Engine-agnostic via glTF/USD/JSON |

---

## 4. Cooked-Asset Pipeline & Machine Availability Findings

1. **Unreal Engine 5.4 cannot directly consume cooked Silver Palace `.ucas/.utoc/.pak` packages**:
   - Shipping UE 5.4 builds strip `UMaterial` expression graphs, editor-only `UWorld` metadata, and use Silver Palace-specific binary layouts (`StaticMesh` ray-tracing headers and `USPFastGeoContainer`).
   - Therefore, `CUE4Parse` + `Deducer.Media` (`StaticMeshReader`, `SilverPalaceFastGeoReader`, `LandscapeReader`, `MaterialReader`) MUST remain the extraction and normalization layer.
2. **Local Machine Reality**:
   - **UE 5.4 Editor**: Not installed (`LauncherInstalled.dat` is empty). `UnrealRendererBackend` therefore operates in `BundleExportOnly` mode — exporting complete `UnrealSceneManifest.json` + GLB/PNG/heightmap assets + `reconstruct_in_ue54.py` ready for UE 5.4, while honestly reporting live UE 5.4 execution as `BLOCKED`.
   - **Blender 5.3**: Installed locally (`C:\Program Files\Blender Foundation\Blender 5.3\blender.exe`) with NVIDIA RTX 5060 Ti (32 GB RAM). `BlenderNativeRendererBackend` provides immediate, isolated, physically-based native GPU rendering for our Proof of Concept!
   - **Genshin Impact**: Detected read-only at `D:\HoYoPlay\games\Genshin Impact game` (Game `7.2.0`, `Unity 2017.4.30f1`). `UnityAssetAdapter` and `UnityRendererBackend` are registered as `NotValidated` until a genuine Unity AssetBundle parser and Unity rendering PoC are built.

---

## 5. Licensing & Redistribution Analysis

- **Unreal Engine 5.4**: Epic Games EULA prohibits redistributing the Unreal Editor (`UnrealEditor.exe`). DEDUCER must NOT bundle UE 5.4 Editor binaries; instead, it probes for a user-installed UE 5.4 or exports reconstruction bundles. Shipping a custom UE runtime viewer would trigger Epic royalty/EULA obligations above threshold.
- **Unity**: Unity Personal/Pro runtime cannot be redistributed as a general-purpose asset editor without Unity licensing compliance; probe user-installed Unity or keep isolated.
- **Blender 5.3 (GPLv3)**: Invoking a user-installed `blender.exe` out-of-process over CLI + JSON/glTF files (`NativeRendererProcessHost`) preserves clean GPL separation without linking GPL code into DEDUCER's C#/.NET process.
- **Three.js (MIT) & CUE4Parse (Apache-2.0)**: Permissive, bundled cleanly in DEDUCER.

---

## 6. Process Isolation & IPC Decision

All native rendering backends implement `IRendererBackend` and execute out-of-process via `NativeRendererProcessHost`:
- **Startup/Shutdown**: Launched per render job or managed worker with explicit timeout and `Kill(entireProcessTree: true)` on cancel/dispose.
- **Crash Recovery**: Renderer exit codes, stderr, and timeouts are captured into `RenderProcessMetrics` (`CrashedRenders`, `LastError`) without crashing DEDUCER's WinForms/WebView2 host.
- **GPU & Memory Isolation**: OS reclaims all VRAM and working set immediately when the native render process exits.
