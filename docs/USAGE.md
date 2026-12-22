# Using VDGS

*[日本語版](USAGE.ja.md)*

How to install and operate the mod that renders 3D Gaussian Splatting captures inside
VelociDrone.

For internals, design decisions and the traps behind them, see
[ARCHITECTURE.md](ARCHITECTURE.md) and [AGENTS.md](../AGENTS.md). Adding a capture —
`.ply` and a collision mesh — is [SCENES.md](SCENES.md). This file is install and
operation.

---

## 1. What you need

**To run the mod:**

| | |
|---|---|
| VelociDrone | the December 2026 update or later (built on Unity 6000.3.26f1). The older Unity 2021 build does not load this mod |
| GPU | Windows: **D3D12 capable**. DX11 will not work — see §3 |
| BepInEx | 5.4.23.6 |

**To build the mod:**

| | |
|---|---|
| .NET SDK | to compile `src/VDGS` |
| Unity 6000.3.26f1 | to bake the shader AssetBundle. The D3D12 one **only on Windows** |
| Unity 2022.3.x | optional — only for the offline `.ply` converter |

The mod reads `.ply` files directly, so **converting a capture is optional**. Convert when
you want a smaller file on disk or a faster load.

---

## 2. Installing

**The companion app is the short way.** Start `VDGS.exe`, and in the setup strip at the top
press **Install mod** - the DLL, the baked shader bundle and the control UI all go in, since
the app carries them; there is no zip to find. Published and installed tracks share one
table below; press **Get** to install one. Making a new track from your own capture is
**Add track** (pick a `.ply`, name it, Create) — naming and binding finish there, then
**Fly** and **Tweak** for placement ([TRACKS.md](TRACKS.md)). **Fly** starts the game.
BepInEx is fetched and installed along with the mod.

By hand from a release: `vdgs-mod-<version>.zip` already contains the DLL,
a baked shader bundle and the control UI, so nothing has to be built:

1. Install BepInEx (2-1)
2. Unzip `vdgs-mod-*.zip` and copy its `BepInEx/` and `vdgs/` folders over the game's `app/`
3. Add a capture — unzip `vdgs-scene-*.zip` over the same `app/` (§4-7)

2-2 and 2-3 below are for building it yourself.

### 2-1. BepInEx

Unpack [BepInEx 5.4.23.6 win_x64](https://github.com/BepInEx/BepInEx/releases) into the
game folder.

```powershell
$app = '<VelociDrone>\app'
Invoke-WebRequest 'https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.6/BepInEx_win_x64_5.4.23.6.zip' -OutFile "$env:TEMP\bepinex.zip"
Expand-Archive "$env:TEMP\bepinex.zip" -DestinationPath $app -Force
```

Launch the game once and quit; that generates `BepInEx\config\BepInEx.cfg`.

**If you want logs**, append this (5.4.23 has disk logging off by default):

```ini
[Logging.Disk]
Enabled = true
LogLevel = Fatal, Error, Warning, Message, Info

[Logging]
UnityLogListening = false
```

`UnityLogListening = false` keeps the game's own messages in `Player.log` only, so an
exception the game repeats every frame cannot fill this log too.

### 2-2. The shader AssetBundle

**The D3D12 bundle can only be baked by Unity 6000.3.26f1 on Windows.** Unity on macOS refuses to run
DXC against D3D and emits empty shaders without raising an error.

```powershell
# open unity/VDGSBundler as a project and run two steps
Unity.exe -batchmode -quit -nographics -projectPath <VDGSBundler> `
          -executeMethod BuildBundles.SetGraphicsApis -logFile -
Unity.exe -batchmode -quit -nographics -projectPath <VDGSBundler> `
          -executeMethod BuildBundles.BuildWindows -vdgsOut <destination> -logFile -
```

Put the resulting `vdgs-shaders` at `<VelociDrone>\app\vdgs\vdgs-shaders`.

**Check that it is at least 1 MB.** Tens of kilobytes means it is empty — either the
graphics API was not set or it was baked on the wrong OS. The bundle still loads
perfectly; only `shader.isSupported` goes false, which is easy to miss.

From a Mac with SSH access, `bash tools/bake-shaders.sh` does the whole round trip and
checks the size for you.

### 2-3. The plugin

```bash
bash tools/deploy.sh          # build, ship over SSH, install
```

Without SSH: `dotnet build src/VDGS/VDGS.csproj -c Release` and copy `VDGS.dll` into
`<VelociDrone>\app\BepInEx\plugins\`.

---

## 3. Launching

The game picks Direct3D 12 by itself, so its own launcher, **Fly** and `velocidrone.exe` all
work. **Fly** also passes `-force-d3d12`, so that the game cannot fall back to DX11.

The compute shader that sorts splats needs Shader Model 6 wave intrinsics
(`WavePrefixSum` and friends, 41 uses). Those instructions do not exist in DX11, so
on DX11 nothing is drawn at all.

`-force-vulkan` **does not work**: VelociDrone itself is not built for Vulkan, so the
game's own shaders are missing and you get no picture.

### Launching over SSH

An SSH shell runs in session 0 and has no window station. DirectX cannot create a swap
chain there, and Unity dies before it has even finished loading Mono. The launch has to be
handed to the interactive session through the task scheduler.

`tools/launch-win.ps1` does that:

```bash
bash tools/launch-win.sh          # ships the script and runs it
```

The game stays running. Add `-Diagnose` to collect the log and stop it afterwards.

Windows-side scripts in this repo:

| File | Purpose |
|---|---|
| `bash tools/launch-win.sh` | launch in the interactive session and leave it running |
| `tools/capture-win.ps1` | launch, screenshot, quit — a smoke test |
| `tools/build-shaders-win.ps1` | bake the shader bundle and install it |
| `bash tools/bench-win.sh` | measure frame time on the real GPU |

---

## 4. Adding a capture

### 4-1. The quick way: drop in a .ply

```
<VelociDrone>\app\vdgs\myscene.ply
```

That is the whole procedure for the picture. Walls and floors need a collision mesh next
to it; that bake is [SCENES.md](SCENES.md). The mod parses the header for the splat count
and shows the file in the UI like any other scene; it is read and uploaded when you
display it.

Measured load times (RTX 3060): 0.32 s for 415k splats, 1.6 s for 2.17M, 2.3 s for 3.18M.
Rendering lands about 7% behind the best offline format. See
[ply-loading.md](ply-loading.md).

Placement, if you need it, goes next to the file as `myscene.placement.json`.

**`deploy.sh` will not put it on the remote Windows box.** That script only syncs
converted directories (`build/splats/<name>/` → `<game>\vdgs\<name>\`); a bare `.ply`
and its `.collision.bin` are not in scope. And **the game path contains spaces while the
remote default shell is PowerShell, which does not treat backslash as an escape** — hand
`scp` that destination and the file vanishes with no error. Do what `deploy.sh` does: scp
into a space-free `vdgs-stage\`, then `Copy-Item` it into place.

### 4-2. The converted way: smaller on disk, faster to load

```bash
bash tools/reprocess.sh [scene]
```

or by hand:

```bash
Unity -batchmode -quit -nographics -projectPath unity/VDGSConverter \
      -executeMethod PlyExporter.Run \
      -vdgsInput /abs/path/scene.ply \
      -vdgsOutput /abs/path/build/splats/<name> \
      -vdgsQuality High -logFile -
```

**Use `High`.** It is the converter's default now, 84 bytes per splat, the fastest tier
measured on the RTX 3060, and the most faithful. `VeryHigh` is 236 B/splat for no visual gain, and `Medium` and below
render some captures far too dark. The reasoning is in
[performance.md](performance.md).

The output directory holds `meta.json` plus five binaries; copy it to
`<VelociDrone>\app\vdgs\<name>\`.

### 4-3. Orientation and scale

**This is the fiddly part with real data.** COLMAP-derived captures come out mirrored,
often upside down or tilted, and one unit is not any particular number of metres.

The mirror is unconditional and has one fix:

```bash
python3 tools/align_ply.py in.ply out.ply --mirror y
```

Reflecting Y corrects the flip and the handedness together. `--rotate 180,0,0` cannot —
it is a rotation, and a mirror is not. Full reasoning in [alignment.md](alignment.md).

For everything else, use [SuperSplat](https://superspl.at/editor):

1. drag the `.ply` into the browser
2. **click the circle on the view cube** to switch to orthographic (front, side). Without
   perspective you can actually see whether the floor is level
3. select in the Scene Manager and type rotations into the **TRANSFORM panel**
4. scale so the room is life-sized — 2.4 to 2.7 m floor to ceiling
5. export as `.ply`

If the file is too heavy to work with, decide the angle on a thinned preview and then
apply the same numbers at full resolution:

```bash
python3 tools/align_ply.py big.ply preview.ply --sample 150000
python3 tools/align_ply.py in.ply out.ply --rotate -12,0,3 --ceiling 2.6
```

`--ceiling` derives scale from the stated height and drops the floor to y=0. Rotations are
**applied to each gaussian's orientation as well**; rotating positions alone leaves every
splat tilted.

Things to know:

- **SuperSplat exports with Y inverted.** A capture standing upright in the editor comes
  out upside down. `align_ply.py` checks the density profile and warns
- **`PlyExporter` never changes orientation.** If it looks wrong, the data or the export is
  wrong
- **SuperSplat reorders points on export**, so you cannot recover the rotation by diffing
  before and after. Write the TRANSFORM numbers down
- **Automatic floor detection (`--up`) does not work** — it finds walls. See
  [alignment.md](alignment.md)
- **Do not crop.** Percentile cropping deletes the walls of any room shot from the inside.
  If debris is in the way, state a box with `--bounds`
- **If you can see individual enormous splats**, that is 3DGS blowing up an unconstrained
  region, and a handful of them can be most of what gets drawn. Cut by size, not position:
  `--max-sigma 5`. Measure first — run it without an output path for a report. See
  [alignment.md](alignment.md)

**This section assumes catalog-quality output.** If a slight floor tilt does not matter and
all you need is the axis and the mirror right, drop the `.ply` in as-is and use the
**Tweak** screen: Up (six directions), Mirror, and Turn (a continuous
yaw) — see §4-4. SuperSplat's arbitrary-angle tilt correction is not something these three
controls replace.

### 4-4. Placement

`<VelociDrone>\app\vdgs\<name>\placement.json` (or `<name>.placement.json` beside a
`.ply`):

```json
{
    "position": [0.0, 0.0, 0.0],
    "rotation": [0.0, 0.0, 0.0],
    "scale": 1.0,
    "up": "+y",
    "turn": 0.0,
    "mirrorY": true
}
```

`up` is which of the capture's axes points at the sky (`+x -x +y -y +z -z`), `turn` is the
rotation about that axis in degrees, and `mirrorY` is whether the capture is flipped in Y
as it is read. **Scale, Height, X, Z, Up, Turn and Mirror are all driven from the
Tweak screen, and write straight back to this file** as you
move them. Hand-editing is the last resort for anything the controls do not cover.

**`mirrorY` has no effect on a converted capture** — the flip happens only while a `.ply` is
parsed, so the checkbox itself is not offered for a converted one. **A mirror and a rotation
are different things, and neither substitutes for the other** — the gap between
right-handed Y-down and left-handed Y-up is a determinant-(-1) transform that no rotation
can produce. Full reasoning in [AGENTS.md](../AGENTS.md), "placement.json's orientation
fields".

### 4-5. Collision

A capture with no mesh is a fly-through. Put `myscene.collision.bin` next to
`myscene.ply` (or `collision.bin` inside a converted directory). How to bake it:
[SCENES.md](SCENES.md).

In the UI: `solid` stops the drone; `show wire` / `show solid` draws the shell. Replacing
the file needs a reload, not a checkbox toggle.

### 4-6. Binding to tracks

**Which capture appears is decided by track name.**

`<VelociDrone>\app\vdgs\bindings.json`:

```json
{
  "Empty Scene Day": ["myscene"],
  "Split-S": ["myscene", "other"]
}
```

You can write it by hand, but **creating a new track with Add track writes
this in the same step**. Hand edits while the game is running are also picked up: the
plugin now watches `bindings.json` for changes once a second (see [AGENTS.md](../AGENTS.md),
"`TrackBindings.Load()` used to run only from the constructor").

**Laying your own course over a capture and publishing it** is [TRACKS.md](TRACKS.md) —
building, baking collision, exporting, publishing.

- **An unbound track shows nothing.** That is safer than showing the wrong capture
- one track may bind several captures
- binding is **per track, not per scenery**, because many tracks share one scenery

To fly a bound track without its capture, unbind it, or hide it from **Tweak**.

---

### 4-7. Installing a capture somebody sent you

Unzip `vdgs-scene-*.zip` and copy its `vdgs/` folder over the game's `app/`. Inside is a
converted scene directory plus, where they exist, `collision.bin` and `placement.json`.

**The one thing that trips people up: a binding is by track NAME.** The bundled
`bindings.sample.json` assumes the track still carries the name it shipped with. If you
renamed it after downloading it in Track Manager, bind it under **your** name instead —
edit `bindings.json` by hand; it takes effect within a second even while the game runs.
**Add track** with an existing track's name binds the new capture onto that track
without touching its gates.

`placement.json` positions the capture **for that track**. Building your own course means
adjusting it from **Tweak**, which saves as you go.

## 5. Tuning placement

**Scale, Height, X, Z, Up, Turn and Mirror are all driven from the companion's
Tweak screen** (a track row's **Tweak** button). It only works while the game is running
and the plugin reports that track as the one on screen; otherwise the button is greyed
with "fly this track first". Every change writes straight to `placement.json`. Tuning is a
fly-and-adjust screen, so the companion's own window is where it normally happens.

**Reach for the browser build only when a second screen genuinely helps.** Once the game is
running, the mod serves the same app at **`http://<host>:8777/`** — but a browser has no
Tauri folder picker or downloader, so the setup strip, the track table and Fly do not
appear there; **only the Tweak screen works** (it is not laid out for a phone yet, and the
companion does not show the address). Alt-tabbing out of a
fullscreen game is the worst possible move, so with both hands on the transmitter, open that
address from another device on the LAN (a phone, say) instead — the same setup as watching
the game on one screen and running Parsec on another. **On Windows the firewall asks about
`velocidrone.exe` the first time** — that is this server. The companion itself talks over
127.0.0.1 and works either way; another device needs Allow. After a UI-only change,
`bash tools/deploy.sh --ui` copies `web/dist/` to `<game>/vdgs/ui/` without rebuilding the
plugin.

```
┌ tweak · myscene ────────────────────────────────┐
│  myscene   1,916,379 splats                     │
│  [x] box  [x] solid  [hide mesh]                │
│  up    [+x][-x][+y][-y][+z][-z]                 │
│  [ ] mirror                                     │
│  Turn   ────│────  0°                           │
│  Scale  ────│────  1.00×                        │
│  Height ────│────  0.00m                        │
│  X      ────│────  0.00m                        │
│  Z      ────│────  0.00m                        │
└─────────────────────────────────────────────────┘
```

**No game key is taken.** The track editor's arrow keys and F7 keep working. The UI
refreshes every 1.5 seconds, so the capture list follows along when you change track
in-game.

**Binding is automatic.** Creating a track with **Add track** binds its
capture to that track name in the same step. To change binding on an existing track, edit
`bindings.json` (§4-6).

### Developer keys (kept)

| Key | Action |
|---|---|
| F9 | append environment info to `vdgs-probe.log` |
| F10 | dump the scene tree to `vdgs-hierarchy.txt` |
| F12 | dump the track-name search to `vdgs-track.txt` (needle in `vdgs/needle.txt`) |

F5, F6, F7 and F8 are **unused**. F7 is the track editor's save-scene and would collide.

### HTTP API

The same one the Tweak screen uses.

| | |
|---|---|
| `GET /api/status` | current track, what is shown, what is available, all bindings, placement and orientation |
| `POST /api/load` | `{"splat":"name"}` — show only that capture |
| `POST /api/unload` | `{}` — hide everything |
| `POST /api/bind` | `{"splats":["name"]}` — bind to the current track |
| `POST /api/unbind` | `{}` for the current track, `{"track":"name"}` for any |
| `POST /api/backdrop` | `{"splat":"name","on":true}` — black box around the capture (attaches only while it is upright) |
| `POST /api/blackout` | `{"splat":"name","on":true}` — hide the game's ground plane and sky; its colliders stay |
| `POST /api/fastcolour` | `{"on":true}` — blend every capture in 8 bits: faster on NVIDIA, slightly grainy, mostly slower on a Mac. Saved in `BepInEx/config` |
| `POST /api/dump` | `{}` — write every loaded scene's hierarchy to `<game>/vdgs-hierarchy.txt` (what F10 does; VelociDrone uses F10 itself on macOS) |
| `POST /api/collision` | `{"splat":"name","on":true}` — MeshCollider |
| `POST /api/collisionview` | `{"splat":"name","mode":"wire"}` — hide / solid / wire |
| `POST /api/transform` | `{"splat":"name","scale":1,"y":0,"x":0,"z":0,"up":"+y","turn":0,"mirror":true}` — send only what changed; writes `placement.json` |

**Always send a body with a POST.** `HttpListener` rejects a POST with no `Content-Length`
as `411 Length Required` before the mod's handler ever sees it, so
`curl -X POST .../api/unload` fails and `curl -X POST .../api/unload -d '{}'` succeeds.

---

## 6. Files the mod writes

Directly under `<VelociDrone>\app\`:

| File | Contents |
|---|---|
| `vdgs-probe.log` | environment, shader status, spawn results |
| `vdgs-perf.log` | frame time every 5 s (fps / avg / worst / splat count). Appends across launches, with `=== session` and `--- shown:` markers |
| `vdgs-track.log` | track detection, binding, show and hide history |
| `vdgs-hierarchy.txt` | scene tree, from F10 |
| `vdgs-track.txt` | track-name search, from F12 |
| `BepInEx\LogOutput.log` | BepInEx and plugin logs |

---

## 7. When it does not work

| Symptom | Cause and fix |
|---|---|
| nothing appears | the game is older than December 2026 (start it once from its own launcher), or it runs on DX11. Check `graphicsDeviceType` in `vdgs-probe.log`; no such file means the mod never loaded |
| `shaders NOT READY` | the bundle is empty, or older than the DLL. Under 1 MB means rebake (§2-2) |
| `shader.isSupported=false` | same. A D3D12 bundle baked on macOS is always like this |
| plugin never loads | check you did not launch over SSH (§3). No `BepInEx\config\` means the Chainloader never ran |
| scattered debris | a stale `chunk.bin` from a previous conversion — the deploy now deletes those, so re-deploy. Otherwise outliers in the source; bound them with `align_ply.py --bounds` |
| everything at the origin, in a blob | the opposite case: chunked data whose `chunk.bin` went missing |
| too small or too large | `scale` in `placement.json`. COLMAP scale is arbitrary |
| freezes the moment it appears | tens of MB going to the GPU at once. **Show it before you fly.** Measured 2.9 s |
| log fills with exceptions | `UnityLogListening = false` (§2-1). Harmless |

---

## 8. One caution

**Do not use this on leaderboards or in multiplayer.**

VelociDrone ships `ACTk.Runtime.dll` (Anti-Cheat Toolkit). Whether it is actually used for
detection is unverified, but submitting times from a modified client violates the terms.
Treat this as local flying only.

A PatchKit update wipes the plugin and the shaders. Re-run `tools/deploy.sh`. If BepInEx
itself is gone too, start again from §2-1.
