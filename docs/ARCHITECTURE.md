# DEDUCER architecture and contract

Read-only viewer for a local Silver Palace install. .NET 10 backend, React + three.js UI in WebView2.

How to add a feature or another game: [EXTENDING.md](EXTENDING.md) (Thai).

## Rules
- The game folder is read-only. Refuse any output/cache path inside it.
- No AES key, game data or game-derived names in git. Key sources, in order: env `DEDUCER_AES_KEY`, `aes_key`, then `key_from`
  (another JSON file, `aes_keys.SilverPalace` and optional `aes_keys_by_guid`) in `config/settings.json`, Windows DPAPI keystore (`%LOCALAPPDATA%\Deducer\keystore.dpapi` via `crypt32.dll`), and optional `config/keys.json`. Never log or return the key.
- No listening port. The UI talks to the host through WebView2 `WebResourceRequested` on `https://deducer.local/`.
- Packages only from nuget.org / npm (the approved list in the plan). No Oodle DLL: never call `OodleHelper.DownloadOodleDll*`;
  CUE4Parse falls back to the managed OodleSharp.

## Facts measured on 1.0.63.6
- Mount and parse with `EGame.GAME_UE5_4`. `GAME_SilverPalace` fails to mount the paks of this build (negative index offset).
- 38 pak + 251 utoc open (global.utoc has no directory, so CUE4Parse reports 250), 376 pak + 153 utoc locked. 215,206 game paths.
- The same path can exist in several archives. `_N_P` in the archive stem is the patch number (0 = base); the package folder
  (`BaseSpecial-1.0.63.2-001`) carries the version. `Saved/Paks/BaseResource` holds duplicates of PersistentDownloadDir copies: dedupe.
- `.data` = protobuf {1: string proto2 schema, 2: bytes payload, 3: repeated string, names of columns that hold lists}. Payload message is `<Name>_ARRAY { repeated <Name> items = 1; }`.
- Reading all archives takes about a second; pak entries may be Zlib or Oodle.
- SkeletalMesh, morph targets, ACL animation (CUE4Parse-Natives.dll ships in the package) and textures
  parse with CUE4Parse as is. `AN_*` assets may also be montages or curves.
- StaticMesh does not: the game adds ray tracing fields. Each LOD: strip(2 bytes) | int sections | per section 5 ints
  (material, firstIndex, tris, minV, maxV) + 5 int bools | float maxDeviation | int cookedOut | int inlined |
  **int hasRayTracing** | then, if not inlined: int bulkDataIndex | int depthOnlyTris | int packed | vertex metadata
  (uvs, nv, fullUV, hiTangent) | position (stride 12, nv) | color (stride, nv) | 5 index metadata pairs | **24 bytes raw RT header** | 12 bytes sizes.
  The bulk (or inline) block: strip | stride,nv,(elem,count) positions | strip | uvs,nv,fullUV,hiTangent,(8,nv) tangents,(4,nv*uvs) half UVs |
  strip | color stride,nv[,bulk] | 4 index buffers: int is32, (1,byteCount) bytes, int shouldExpand | **24 bytes RT header** | (elem,count) RT bulk | samplers.
  Strip flags are `05 00`. Because offsets before the LOD array vary, locate it by validated scan: every LOD must parse fully,
  header nv == bulk nv and max(index) < nv.

## Layout
`src/Deducer.Core` (archives, tables, patches, protocol, video), `src/Deducer.Media` (models, textures, animation, timelines, cache),
`src/Deducer.App` (WinForms + WebView2), `src/Deducer.Mcp` (AI tool server), `src/Shared` (compiled into both programs), `web` (UI), `tests/*`.


## HTTP-like contract (`https://deducer.local/api/...`, JSON camelCase, errors `{ "error": "..." }` with 4xx/5xx)
| Route | Result |
|---|---|
| GET `status` | `{ready, gameDir, version, counts:{paks,utocs,lockedPaks,lockedUtocs,files}, error?}` |
| GET `files?q=&ext=&dir=&patch=&offset=&limit=` | `{total, items:[{path,size,ext,patches:[{patch,version,package}]}]}` |
| GET `locked?q=` | `{packs:[{name,package,category,bytes,packages}], knownNames?:{total,items:[{pack,name}]}}` (known names from `output/reports/locked_known_names.tsv` if present) |
| GET `raw?path=&patch=` | bytes; `POST export {paths,kind}` writes under output_dir, returns `{written:[...],errors:[...]}` |
| GET `tables?q=&offset=&limit=` | `{total, items:[{path,name,patches}]}` |
| GET `table?path=&patch=&offset=&limit=&q=` | `{name, schema, columns:[{name,type,repeated}], total, rows:[object]}` |
| GET `text?lang=th&q=&offset=&limit=` | rows of the language table |
| GET `patches` | `[{patch, version, files:[{path,kind:'added'\|'changed'}]}]` |
| GET `patchdiff?path=&patch=` | `{path, from, to, key, added:[row], removed:[row], changed:[{key, fields:[{name,before,after}]}]}` ; text files give unified line hunks |
| GET `protocol/commands?q=` | `[{id,name,direction,comment,message?}]` |
| GET `protocol/files`, `protocol/file?path=` | list / text |
| GET `models?q=&kind=static\|skeletal&offset=&limit=` | `{total, items:[{path,name,kind,size}]}` |
| GET `model?path=` | binary DMDL (below) |
| GET `model/character?path=` | `{parts:[{path,role:'body'\|'face'\|'hair'\|'hat'\|'other'}], skeleton}` auto-assembly |
| GET `texture?path=&maxSize=` | binary DTEX (below); `texture.png?path=` PNG |
| GET `anims?model=&q=&offset=&limit=` | `{total, items:[{path,name,duration,frames,additive,timeline}]}` compatible with that model's skeleton; `timeline` is `{scene, at}` when a scene plays the clip |
| GET `anim?path=` | binary DANM |
| GET `sequences?q=` / `sequence?path=` | list / JSON (below) |
| GET `timelines?q=&group=&role=&sound=&offset=&limit=` | `{ready, lockedScenes, total, groups, items:[{path,name,group,role,hero,scene,at,sound}]}`. `role` is `scene` (listed in `DT_SPSequenceConfig`), `part` (reached through a scene's shot tracks) or `other`. Parts and sound counts are built once in the background; `ready` says when |
| GET `videos`, `video?path=` | list / WebM bytes with Range support, or 422 `{error,encrypted:true}` |
| GET `audio/status` | `{decoder, voices}` |
| GET `audio/events?q=`, `audio/voices?q=` | pages of Wwise events with their media / voice lines with a file per language |
| GET `audio/wav?path=` | WAV of a `.wem`, decoded by vgmstream into `cache/audio`; 422 when no decoder is set |
| GET `audio/cues?path=&voice=` or `?video=&voice=` | `{scenario, candidates, voice, voices, timing, cues:[{time,duration,kind,label,text?,path,readable,approximate,how}]}` |
| GET `settings`, PUT `settings` | `{language, outputDir, cacheDir, cacheBytes, blenderPath, unrealEnginePath, ...}` (never the key) |
| GET `environment/check` | `{wingetAvailable, items}` — probes Blender, vgmstream, UE 5.4, and render scripts |
| POST `environment/open-download` | Opens an allowlisted external tool download URL in the system browser |
| POST `environment/install-winget` | Runs `winget install` for an allowlisted tool (`blender`) and returns output + updated report |
| POST `environment/import-vgmstream-zip` | Safely extracts a user-selected vgmstream `.zip` to `tools/vgmstream/` and sets `audio_decoder` |
| POST `cache/clear` | `{freedBytes}` |
| GET/PUT/DELETE `poses?model=&name=` | pose JSON stored under `output/poses` |

### Binary formats (little endian): `magic[4] | u32 version=1 | u32 jsonLen | json (utf8, padded with spaces to 4) | blob`
Arrays are described in JSON as `{offset,count,type}` into the blob (`f32,u32,u16,u8`), each 4-byte aligned.
Coordinates are already converted to three.js: right-handed, Y up, metres. Conversion from Unreal (x,y,z cm) -> (x, z, y) / 100,
quaternion (x,y,z,w) -> (-x,-z,-y,w), scale (x,z,y); triangle winding flipped as needed so faces point outward.
- **DMDL** json: `{name,kind,bounds:{min,max},materials:[{name,baseColor,normal,orm,ormLayout,emissive,opacity,color:[r,g,b,a],metallic,roughness,blend,alphaCutoff,doubleSided}] (texture fields are package paths or null),
  lods:[{vertexCount, position,normal,tangent(vec4),uvs:[..],color?,skinIndex(u16x4),skinWeight(f32x4),index,sections:[{material,first,count}]}],
  bones:[{name,parent,t,r,s}], morphs:[{name,group:'eye'\|'brow'\|'mouth'\|'other', index(u32 vertex ids), delta(f32x3)}] (LOD0)}`
- **DTEX** json: `{format:'bc1'\|'bc3'\|'bc4'\|'bc5'\|'bc6h'\|'bc7'\|'rgba8', srgb, normal, width, height, mips:[{offset,length,width,height}]}`
- **DANM** json: `{name,duration,fps,frames,additive:'none'\|'local'\|'mesh',bones:[{name,t?,r?,s?}] (array refs, per frame or single key, parent-local), curves:[{name,times,values}] (drive morphs by name)}`
- **sequence** json: `{path,name,fps,start,end,bindings:[{id,name,kind:'actor'\|'camera'\|'spawnable',model?,missing?}],tracks:[{id,binding?,type:'transform'\|'animation'\|'cameraCut'\|'shot'\|'visibility'\|'float'\|'attach'\|'other',rawType,name,
  sections:[{start,end,anim?,model?,binding?,sequence?,startOffset?,playRate?,channels?:{name:[{t,v,interp}]}}]}],missing:[{path,reason:'locked'\|'notFound'}]}`, times in seconds.

## MCP server for AI assistants (user requirement; built by the integration step only, after Core and Media are done)
`src/Deducer.Mcp`: .NET console exe, MCP over stdio (newline-delimited JSON-RPC 2.0: `initialize`, `notifications/initialized`, `ping`,
`tools/list`, `tools/call`), written by hand without an extra package. stdout carries protocol only; logs go to stderr. No port.
Reuses Core and Media. Goal: let an AI answer questions about the game with as few tokens as possible.

Token rules
- Few tools, one-line descriptions, small schemas. Whole `tools/list` under 6 KB.
- Plain text / TSV output, column names once, empty columns dropped, floats trimmed. No pretty JSON.
- `limit` default 20, max 200; every reply is cut at `maxChars` (default 4000, max 20000) and ends with `more: offset=N total=M`.
- Callers choose `fields`; `filter` (field=value, field~text, >, <) runs on the server. Counts and grouping run on the server too.
- Bulky things (model, texture, raw file) are written to `output/` and only the path and a one-line summary are returned.

Tools
| Tool | Purpose |
|---|---|
| `status` | version, counts, what is locked |
| `find` | q, kind (file, table, model, anim, sequence, video, locked), offset, limit |
| `table` | path; schema only when no other argument; else fields, filter, groupBy, offset, limit |
| `text` | lang, q or ids: localised strings |
| `patch` | without path: changed files per patch; with path: row or line diff |
| `proto` | q for commands, or message name for its definition only |
| `info` | one-line facts of a model, anim, sequence or texture (bones, morphs, duration, bindings, missing files) |
| `export` | paths, kind: writes under output_dir, returns paths |

Rules above still apply: game folder read-only, the AES key is never returned, output paths checked with PathGuard.
Test with a scripted stdio client: handshake, every tool, bad arguments, unknown tool, truncation, and non-ASCII (Thai) text.
Document setup in README as a `claude mcp add` command; do not register it on the user's machine. Measure and report bytes for
typical questions against reading the same data through `raw`/`table` routes.

## Added while building
- Routes: `GET text/languages` -> `[{lang,path}]`. `export` kinds: raw, json, webm, protocol, glb, png.
- Integers above 2^53 are sent as text, because JavaScript cannot hold them exactly.
- `Deducer.exe --selftest OUT [--script FILE.js]` drives the real window and saves pictures and a log. It uses its own browser folder.
- Videos are not encrypted: all 13 decode in WebView2.
- `StaticMesh` index order is kept as stored; mirroring into three.js space already makes faces point outward.
- A second hair mesh is the version without a hat, so it is left out when a hat is present.
- Always take the game path from `game_dir`; installs move.
- Auto Pipeline, Known Asset Index & Container Diagnostics routes (`pipeline/*`, `system/*`, `known-assets*`, `containers`, `keys*`, `library/*`) documented in [LOCKED_AND_AUTO_PIPELINE.md](LOCKED_AND_AUTO_PIPELINE.md).

## Unified Visual Reconstruction (0.7.0)

- **Real Game World Reconstruction (`#/world`)**: `SilverPalaceFastGeoReader` (`USPFastGeoContainer` with Silver Palace 1.0.63.6 layout), `WorldSceneReader` (`BuildMapCatalog`, `ReadOverview`, `ReadPage`, `ResolveMaterialsBatch`), `GET world/maps`, `GET world/overview`, `POST world/materials`, and reusable progressive `WorldSceneStreamer` (`web/src/viewer/world.ts`) powering a 3-pane World Editor (`Scene Explorer`, `3D Viewport` with Lit/Unlit/Wireframe/Persp/Ortho/WASD/Frame/Selection/Fullscreen, `Details Inspector`, `Bottom Status Bar`).
- **Timeline Real Game Environment & Niagara VFX (`#/timeline`)**: `SequenceEnvironmentResolver` + `GET sequence/environment` resolves persistent Worlds/Sublevels/`ANIMap`s from `BindingReferences`, `SPPlayerLITransitionAssetUserData`, and sibling shot maps, computing 3D stage bounds and nearby `WorldPartition` cells. `Timeline.tsx` + `TimelineEnvPanel.tsx` stream real environments without interrupting playback/audio, with layer toggles, Manual Map Override, `Game camera` vs `Free camera`, and synchronized `MovieSceneNiagaraSystemTrack` (`"vfx"`) playback via `NiagaraVfxGroup`.
- **Complete Modular Character Loading (`#/models`)**: `CharacterAssemblyResolver` + `GET model/character/diagnostics` discovers all Hero/Boss/Blueprint/modular NPC components across subfolders (`Body/Face/Hair/Hat/Up/Down/Prop/Weapon`), excludes `_Physics_Rendering`/`_Skeleton` helper meshes, and exposes per-component visibility & diagnostics in `PartsPanel`.
- **Shaders, Materials & Niagara VFX**: Dedicated shader profiles (`eyeModulate` via unlit `CustomBlending`, `frontHair` Bayer-dithered eyebrow translucency, `hair` `alphaToCoverage`, `emissiveFire` animated pulse/UV pan/flipbook/Fresnel) + `MaterialPropertyClassification` in `MaterialPreview3D.tsx`, and deterministic `NiagaraVfxReader` + `NiagaraVfxGroup` + `VfxDebugPanel` (`GET vfx`, `GET vfx/catalog`).
- **Filesystem-Safe `DiskCache` & Zero-Emoji Desktop UI**: Windows-safe cache bucket names (`index-v2`, `model-v3`, `sequence-v3`, `seqmeta-v2`) with path sanitization in `DiskCache.cs`, and standardized `lucide-react` vector icons across all pages.
