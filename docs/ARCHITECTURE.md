# How VDGS is built

*[日本語版](ARCHITECTURE.ja.md)*

This file is about **why it is the way it is**. Procedure lives in [USAGE.md](USAGE.md);
environment-specific measurements and the traps behind them in [AGENTS.md](../AGENTS.md).

---

## The shape of it

```
  Mac (development)                   Windows (execution)
┌──────────────────────┐          ┌────────────────────────────────┐
│ .ply / .spz          │          │  VelociDrone (Unity 6000.3.26f1)│
│   │                  │          │  ┌──────────────────────────┐  │
│   │ verify_orient.py │          │  │ BepInEx 5.4 (Doorstop)   │  │
│   ▼                  │          │  │   └─ VDGS.dll            │  │
│ PlyExporter          │          │  │        ├ PlyLoader       │  │
│ (Unity 2022.3)       │          │  │        ├ SplatRenderer   │  │
│   │  (optional)      │          │  │        ├ TrackName       │  │
│   ▼                  │ deploy.sh│  │        ├ TrackBindings   │  │
│ meta.json + 5 .bin ──┼─────────▶│  │        └ WebControl :8777│  │
│ or the .ply itself   │   (scp)  │  └──────────────────────────┘  │
│                      │          │            ▲                    │
│ VDGSBundler          │          │            │ HTTP               │
│ (Unity 6000.3.26f1)  │          └────────────┼────────────────────┘
│   │ bake on Windows  │                       │
│   ▼                  │                a browser (any machine on the LAN)
│ vdgs-shaders ────────┼──────────────────────┘
└──────────────────────┘
```

Two Unity projects, deliberately:

| | Unity | Why |
|---|---|---|
| `unity/VDGSBundler` | **6000.3.26f1** | shaders have to match the engine the game was built with, and its render pipeline (URP) |
| `unity/VDGSConverter` | **2022.3.x** | only writes plain binaries, so it stayed on the version it was written for |

The converter's output is plain binary, so its version does not matter to anything
downstream. Only the bundler's is strict.

---

## Why an AssetBundle is not enough

Objects the track editor can place come from ordinary AssetBundles (`trees`, `gates`,
`barriers`…). **Splats cannot simply be added to that set.** Three reasons:

1. **The MonoBehaviour types do not exist in the game.** A component inside a bundle is
   restored only if a class of the same name exists in the game's assemblies.
   `SplatRenderer` does not, so any prefab carrying it comes back with broken references
2. **Nothing would dispatch the compute shaders.** Sorting runs every frame, and some C#
   has to drive it
3. **A render pass must be added to the camera.** Rendering is not one material; it
   interrupts the camera's pipeline

Hence code injection through BepInEx. The AssetBundle is used **only as a container for
shaders**.

---

## The data

### Why the ScriptableObject was dropped

Upstream (aras-p/UnityGaussianSplatting) stores everything in a `GaussianSplatAsset`
ScriptableObject — which is nothing but **metadata plus five raw binary TextAssets**.

Inside an injected assembly that does not work:

- `AssetDatabase` does not exist; it is Editor-only
- restoring a ScriptableObject from a bundle requires the game to resolve its type, and
  `GaussianSplatAsset` is not in the game

**Putting the same bytes on disk as plain files makes the problem disappear.**

```
<game>/vdgs/<name>/
  meta.json     splat count, formats, bounds
  chunk.bin     ChunkInfo[] (64 bytes each). Optional
  pos.bin       positions. GraphicsBuffer.Target.Raw
  other.bin     rotation and scale. Same
  color.bin     colour. Uploaded as a Texture2D
  sh.bin        spherical harmonics. Same
```

`SplatData.Load()` reads it; `SplatRenderer` pushes it into GPU buffers.

`meta.json` carries only what upstream's `GaussianSplatAsset` needed:

```json
{ "formatVersion": 20231020, "splatCount": 1234567, "chunkCount": 0,
  "boundsMin": [0,0,0], "boundsMax": [1,1,1],
  "posFormat": "Norm11", "scaleFormat": "Norm11",
  "colorFormat": "Norm8x4", "shFormat": "Norm6" }
```

`formatVersion` has to match `GaussianSplatAsset.kCurrentVersion` (2023_10_20). Only
`color.bin` is a Texture2D; its dimensions come from `CalcTextureSize(splatCount)` (width
fixed at 2048) and `ColorFormatToGraphics(colorFormat)`. The other three are
`GraphicsBuffer.Target.Raw` in 4-byte units.

**`JsonUtility` cannot write `bindings.json`** — it has no dictionaries and turns nested
types into `{}` **with no exception and no warning**, so the file writes cleanly and comes
back empty. Use the Newtonsoft.Json 13 that ships with the game
(`Managed/Newtonsoft.Json.dll`).

### Or just a .ply

`<game>/vdgs/<name>.ply` works as well. `PlyLoader` parses it at load time and produces
exactly the buffers `SplatData` would have held, through `SplatData.FromBuffers`.

The offline pipeline was the harder half of the workflow to distribute: it wants a second
Unity install, a Python script and an SSH round trip. Reading the `.ply` directly removes
all of it. The cost is 7% of frame time and a slightly larger footprint (132 B/splat);
details and the three silent traps in the parser are in [ply-loading.md](ply-loading.md).

### `ChunkInfo` is 64 bytes

```
uint   colR, colG, colB, colA     4 x 4 = 16
float2 posX, posY, posZ           3 x 8 = 24
uint   sclX, sclY, sclZ           3 x 4 = 12
uint   shR,  shG,  shB            3 x 4 = 12
                                        = 64
```

This has to match the HLSL exactly, and **getting it wrong raises no exception — the
rendering just quietly breaks**. Confirmed against a real conversion (640 splats → 3
chunks → 192 bytes).

### chunk.bin is dangerous in both directions

The shader decides whether to decode chunk-relative values **purely from whether a chunk
buffer is bound**. So:

- a **leftover** `chunk.bin` applied to absolute positions extrapolates the capture into
  space and raises scale to the eighth power — the "scattered debris" that cost a day
- a **missing** one leaves every splat at its 0..1 weight, collapsing the capture into a
  blob at the origin

**`posFormat` does not settle it.** `Float32` is a storage width, not a coordinate space;
chunked scenes store 0..1 weights in Float32 quite happily. A first attempt at guarding
this inferred otherwise and broke every chunked capture. Only the conversion knows, so
`PlyExporter` writes `chunkCount` into `meta.json` and `SplatData.AcceptChunks` compares
against it. `deploy.sh` also deletes files that no longer exist in the source, which is
what let the stale file survive in the first place.

**Validating the size is not enough.** drjohnson's stale `chunk.bin` was 794,432 bytes —
exactly `ceil(3177554/256) × 64`, as it had to be, having come from the same ply at a
different quality. Only the format-side rule rejects it.

---

## Rendering

`SplatRenderSystem` and `SplatRenderer` are ports of upstream with these removed:

- editing (selection, cutouts, export)
- the Built-in and HDRP paths (VelociDrone is URP since December 2026; `SplatPass.cs` is the URP pass)
- dependencies on `Unity.Mathematics`, `Unity.Collections` and `Burst`
- `Unity.Profiling`

What is left depends on UnityEngine and the game's own URP. `GpuSorting.cs` needs UnityEngine only.

### A frame

```
RenderPipelineManager.beginCameraRendering
  └ GatherSplatsForCamera      collect visible captures, front to back
  └ enqueue SplatPass          one URP pass per camera, per frame; it records:
       ├ GetTemporaryRT        a dedicated RT (R16G16B16A16_SFloat)
       ├ CalcDistances         camera distance per splat, plus frustum culling
       ├ SortPoints            GPU radix sort
       ├ PrepareDrawArgs       visible count split into 8 indirect draws
       ├ CalcViewData          screen-space data per splat, in compute
       ├ DrawProceduralIndirect  visible splats, front to back in 8 batches; opaque pixels closed in between
       └ Composite             blend the RT onto the camera target
  └ runs at RenderPassEvent.BeforeRenderingTransparents
```

`BeforeRenderingTransparents` puts it **after opaque geometry and before transparents**, which is
why depth against gates and the aircraft body comes out right.

### Culling happens in the distance pass

Without levels of detail, the visible splats are gathered in splat order and only they are
sorted. With levels, a culled splat is given the maximum sort key and lands past everything
visible. Either way the visible count feeds `DrawProceduralIndirect`. Worth 10.7% at zero cost to the image — the
derivation, and the two errors in it, are in [performance.md](performance.md).

### Why D3D12 is required

`DeviceRadixSort.hlsl` uses Shader Model 6 wave intrinsics (`WavePrefixSum`,
`WaveReadLaneAt`, 41 uses). DX11 has no such instructions.

`-force-vulkan` fails for a different reason: **the game itself** cannot render, because
VelociDrone is not built for Vulkan. So D3D12 is the only option.

### The backdrop

`SplatBackdrop` puts a black, inward-facing box around a capture so the game's skybox does
not show through the gaps. Two details worth knowing:

- **every face points inward**, and `AssertFacesInward` measures each normal against the
  centre rather than trusting the winding. The first version had all twelve triangles
  backwards
- **the floor sits at y = 0.01 in world space**, not at the box's own bottom, because the
  game's ground plane is at 0 and would otherwise hide it. It is pinned through
  `parent.InverseTransformPoint` so it stays there under any placement

### The blackout

`WorldBlackout` hides the game's world itself instead of boxing the capture in: the ground
plane's `Renderer` (and any Unity `Terrain`) goes off and every enabled camera clearing to
`Skybox` clears to solid black instead. Colliders are untouched, so a capture with no
collision mesh still lands on the game's floor. Unlike the box it does not depend on the
capture being upright and it holds past the capture's bounds.

- **Ground is found by root object name**, `Terrain`, in every loaded scene (BlankCanvas
  is `Terrain/Plane`, a MeshRenderer + BoxCollider, read out of `level6` with UnityPy). A
  scenery with no such root logs "no ground renderer found" and only the sky goes
- **it is world state, counted by capture name**: applied once when the first spawned
  capture asks, undone once when the last is despawned or switches it off. A scene reload
  (restart) brings a fresh visible Plane, so `Reapply` runs from `sceneLoaded` while anyone
  still wants it; it only adds to the records, so an additive load (the track editor on
  top of the flight scene) keeps what is already hidden restorable. The same sweep runs
  once a second from `PollTrack`, because the editor hands over to flight without a scene
  load and turns the ground and flight camera on as it does
- fog is not touched; it is off in BlankCanvas, the only scenery this has been used on

---

## Tracks and captures

### Track name decides what is shown

Not scenery. **One scenery carries many tracks**, so keying on the scene would put the
capture on every track that uses that map.

```
bindings.json:  { "<track name>": ["<capture name>", ...] }
```

An unbound track shows nothing — safer than showing the wrong capture.

### Why it polls

`SceneManager.sceneLoaded` is not enough: the in-game change-track dialog **swaps the
track without changing the Unity scene**. So the track name is read once a second and the
captures are swapped when it changes (`PollTrack`).

### Finding the track name took brute force

Assembly-CSharp is obfuscated — field names look like `glnoaiifnln` — and **the string
constants are shuffled**, so decompiling produces confident lies.

`TrackProbe` (F12) walks every live object, UI text, property and collection and reports
which fields contain a given string. Name a track something unique like `VDGSPROBE7777`
and it falls out immediately.

The carriers found:

| Where | Behaviour |
|---|---|
| `InGameChangeTrack.glnoaiifnln` | follows the loading track. **First choice** |
| a `Track Name` label under `Current Track/Table Entry` | the only UI element that claims to be the current track |
| `RaceInfo2/View - Gameplay/TrackName` (TMP) | the flight HUD. Correct while flying; **keeps the last flown name after returning to the editor**, so it goes last |

Three things not to use:

- **`EditorManager.nnpnlmbjocf`** — "the track last opened *in the editor*". It is found
  first and looks perfect, and it does not update when you fly a different one. In an
  obfuscated build, **one value looking right once is not evidence**
- **`Tracks Admin Entry(Clone)/TrackEntry/Track` labels** — every track the user owns, one
  per row. Not the current one
- **a `Track Name` label matched by name alone** — the same modal also has a *column
  header* whose text is literally `Track Name`. Match on the path

`TrackName.cs` tries the carriers in order and falls back to scanning every string field
in the class, so an update that renames obfuscated fields does not necessarily break it.

---

## Control

### Why a browser

In-game keys were tried, and **all of them were taken**:

| Key | Conflict |
|---|---|
| F7 | the track editor's save-scene |
| arrow keys | the track editor's object movement |
| numpad | absent on a laptop |

Worse, **there is nowhere in the game to draw a HUD**, so pressing a key gave no feedback
at all until you read a log.

Moving out of the process removes all of it, and adds control from another machine
(watching through Parsec, driving from a browser on the LAN).

```
HttpListener (:8777)
  ├ GET  /            static files from <game>/vdgs/ui/ (SPA; missing ui/ → WebUi fallback)
  ├ GET  /library     same index.html
  ├ GET  /api/status  current track / shown / available / all bindings
  ├ POST /api/load    show one capture
  ├ POST /api/unload  hide everything
  ├ POST /api/bind    bind to the current track
  ├ POST /api/unbind  remove a binding
  ├ POST /api/backdrop     black box around the capture
  ├ POST /api/blackout     hide the game's ground plane and sky
  ├ POST /api/fastcolour   blend in 8 bits, for every capture
  ├ POST /api/dump         hierarchy dump of every loaded scene (F10 without the key)
  ├ POST /api/collision    MeshCollider on/off
  ├ POST /api/collisionview  hide / solid / wire
  └ POST /api/transform    scale and Y; writes placement.json
```

### The thread boundary

`HttpListener` runs on its own thread, and **Unity objects may only be touched from the
main thread**. Requests are pushed onto a `Queue<Action>` and drained by `Pump()` from
`Update()`.

`GET /api/status` has to return a value, so it posts to the main thread and waits on a
`ManualResetEventSlim` with a 5-second timeout — otherwise a stalled game would hang the
HTTP thread.

### Security

**A track name is attacker-controlled text.** VelociDrone downloads community tracks and
their names go straight into the UI, and the server is open to the whole LAN.

Three defences:

1. **No `innerHTML` / `dangerouslySetInnerHTML`.** React text nodes only. Skipping this
   once left a state where downloading a single track named `<img src=x onerror=...>` ran
   arbitrary code
2. **No CORS header.** The UI is served from the same origin and does not need one. Adding
   it would let any site the user visits drive this API
3. **POST requires `Content-Type: application/json`.** A cross-origin page cannot set that
   header without a preflight, and there is no CORS policy to satisfy it. That is the CSRF
   barrier — 2 alone is escapable with a `text/plain` simple request

---

## Placement and collision

Rotation belongs in SuperSplat before the file arrives. **Scale and height are on the
Web UI** and write `placement.json`. The in-game key alignment (move / rotate / scale)
was deleted: there is nowhere in the game to display a number, and redoing it every
time a capture is replaced was the wrong tool.

A capture with no mesh is a fly-through. `SplatCollision` loads `collision.bin` (or
`<name>.collision.bin` next to a `.ply`) onto a `MeshCollider`. `SplatCollisionView`
draws the shell (solid or wire). Bake is OpenVDB; see [SCENES.md](SCENES.md).

---

## What each file does

| File | Responsibility |
|---|---|
| `Plugin.cs` | entry point, wiring, track polling |
| `SplatData.cs` | `meta.json` + five binaries → memory; the chunk guard |
| `PlyLoader.cs` | `.ply` → the same buffers, at load time |
| `SplatRenderer.cs` | GPU buffers, CommandBuffer construction, drawing, culling |
| `SplatPass.cs` | the URP render pass that puts those commands into a camera's frame |
| `GpuSorting.cs` | 8-bit radix sort (can take its count from the GPU) |
| `ShaderBundle.cs` | fetches shaders from the AssetBundle |
| `SplatScene.cs` | one capture's lifetime, discovery and placement |
| `SplatCollision.cs` | `collision.bin` → MeshCollider (Y-mirror on `.ply`) |
| `SplatCollisionView.cs` | the collision shell (solid / wire) |
| `SplatBackdrop.cs` | the inward-facing black box |
| `WorldBlackout.cs` | hides the game's ground plane and sky, keeps its colliders |
| `TrackName.cs` | the loading track's name, through several fallbacks |
| `TrackBindings.cs` | reads and writes `bindings.json` |
| `TrackProbe.cs` | hunts strings inside the obfuscated game (F12) |
| `WebControl.cs` | HTTP server, thread boundary, and static files from `vdgs/ui/` |
| `WebUi.cs` | fallback HTML when `vdgs/ui/` has not been deployed |
| `VdgsPaths.cs` | reserved `ui` name and path resolution that cannot leave that root |
| `SplatMetaFile.cs` | meta.json / .ply header without opening GPU buffers |
| `web/` | Vite + React control UI (gaussian particle field; Control / Library) |
| `Probe.cs` | runtime environment dump (F9) |
| `PerfLog.cs` | frame-time logging |

---

## If you extend it

- **Adding an API**: add a case to `WebControl.Handle()`, write the handler in `Plugin` and
  connect the delegate. Anything touching Unity must go through `QueueOnMain`
- **Adding UI**: edit `web/`, `bun run build`, `bash tools/deploy.sh --ui`. **Dynamic
  values are React text nodes. Never `dangerouslySetInnerHTML`.**
- **Reading game state**: change the needle and press F12. Do not trust constants from a
  decompile
- **Changing shaders**: rebake `unity/VDGSBundler` **on Windows**. A bundle under 1 MB
  means it failed
