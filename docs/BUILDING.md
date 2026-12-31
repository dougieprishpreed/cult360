# Building Cult360

Cult360 runs your own copy of Cult of the Lamb (Steam, Windows) on an Xbox 360 that runs homebrew. Everything is
built on your PC from your game's files; nothing of the game is downloaded or shared, and nothing built here may be
redistributed.

The game is a Unity 2022.3 Mono build: its .NET assemblies run unchanged, and Unity's engine is replaced by
Unity360.Engine (C#). Both are compiled ahead of time to WebAssembly (NativeAOT-LLVM), translated to C (w2c2) and built
for the console with the open xSDK and vulkan4xenon. The engine is shared with the Cuphead360 and Clover360 ports.
Unity 2022's engine bindings are mapped onto it by generated and hand-written adapters (`Impl/U22`).

The PC test player comes first (it is the reference the console build is checked against), then the console build.

## What you need

- Windows 10/11 with 16 GB of memory and about 15 GB free.
- Cult of the Lamb from Steam, Steam build 25223484 (Unity 2022.3.62f2): the folder holding `Cult Of The Lamb.exe`
  and `Cult Of The Lamb_Data`, linked or copied to `cult360\game\Cult of the Lamb` (or named with `--game`).
- Python 3.13 with `UnityPy==1.25.4 numpy Pillow texture2ddecoder lz4`; ffmpeg on PATH.
- The .NET 10 SDK; `ilspycmd` (dotnet tool) only for reading the game's code.
- For the console build: Spire360 checked out next to this folder (its wasm runtime and its w2c2 build), clang on
  PATH for the PC check, and the CTR360-XSDK WSL distro with xsdk, vulkan4xenon, glslang and the toolchain built in
  `/opt/ctr360-xsdk` (read only; this port builds into `/opt/cult360-xsdk`). About 25 GB free for the build.

## The PC test player

```
python tools\build_managed.py
python tools\convert_objects.py --game "game\Cult of the Lamb" --out work\GameData
python tools\convert_objects.py --game "game\Cult of the Lamb" --out work\GameData --files none --bundles
python tools\chob_reorder.py work\GameData\objects
python tools\convert_video.py --game "game\Cult of the Lamb" --out work\GameData
python tools\convert_fmod.py --game "game\Cult of the Lamb" --out work\GameData
dotnet work\managed\jit\Cult360.Player.dll run --frames 3000 --report 600
```

- `build_managed.py` runs every stage (patcher, publicize, adapt, gen, engine, redirect, jit, census, selftest): it
  patches the game's assemblies (every engine call redirected into Unity360.Engine), generates the engine's glue, builds the engine and the JIT player, then checks every method of the game against the engine
  (`census`) and runs the engine's own tests (`selftest`). Later builds only need the stages that changed:
  `--stage engine,redirect,jit` after an engine change, `adapt,gen,engine,redirect,jit` after adding glue that a
  generated stub already covers.
- `convert_objects.py` converts the game's serialized files to `work\GameData\objects`; with `--bundles` it converts
  the 3,421 Addressables bundles (about 4 minutes) and copies the Addressables catalog.
- `chob_reorder.py` lays each converted file's objects out prefab by prefab (a root GameObject, its components, its
  children depth first; the rest after), so a prefab's build reads one stretch of the file instead of objects
  scattered by their hashed path ids (about 2 minutes; `--check` compares every object before and after). Files done
  are listed in `objects\REORDERED.txt`; run it again after a new conversion.
- `convert_video.py` converts the video clips and the StreamingAssets videos to `work\GameData\video`: 640x360
  MPEG-1 (`.m360`, qscale 4, about 145 MB for all 14) with each soundtrack as Ogg. The PC player
  decodes them through ffmpeg, the console with pl_mpeg.
- `convert_fmod.py` converts the FMOD Studio banks: each bank's events, buses and parameters to
  `work\GameData\fmod\<bank>.json` and their samples to `work\GameData\audio\fmod_<hash>.ogg` (the Vorbis data as
  it is, not re-encoded; about 450 MB). It builds `tools\fmod_metadata` (FModBankParser, Fmod5Sharp) on first use.
  The engine (`Impl/Fmod`) plays the events as FMOD Studio does: timelines, transitions, parameters, 3D attenuation
  and the bus mix. Snapshots and VCAs don't apply yet.
- `run` plays the game headless (no window, no sound; `--audio-out <file.wav>` writes what it plays) for the given
  number of frames and writes its log to the console: scene loads, exceptions, engine methods the game reached that
  aren't written yet, and data problems.

### Trace switches

Set these environment variables for a run:

- `U360_TRACE_VIDEO=1`: each video player's state once a second.
- `U360_FMOD_TRACE=1`: every FMOD event that starts and stops. `U360_FMOD_JUMPS=1`: every timeline jump and
  transition.
- `U360_TRACE_COROUTINES=<part of a name>`: every step of the coroutines whose iterator type's name holds it, what
  they yield, and what they wait for every 30 frames.
- `U360_TRACE_ACT=1`: what each instantiation allocates during a scene's activation (slow).

Work kept from one frame to the next has checks that do it again and compare (PC only, each logs a running count):

- `U360_KEPT_CHECK=1`: each sprite's kept draw (`KEPT ... wrong`).
- `U360_HOST_CHECK=1`: what the console's player kept for each draw (`HOST DRAW ... wrong`).
- `U360_PHYS_CHECK=1`: the collision tests skipped for bodies at rest.
- `U360_GATHER_FAST=0` turns the sprites' keeping off, to compare times.

## The console build

```
python tools\convert_textures.py --game "game\Cult of the Lamb" --out work\GameData --bundles
python tools\convert_console.py --data work\GameData --workers 4
python tools\convert_audio.py --game "game\Cult of the Lamb" --out work\GameData --bundles
python tools\build_managed.py --stage wasm,c
python tools\build_console.py --stage native --jobs 3
python tools\stage_console.py --to work\stage_pc --no-xex
python tools\build_console.py --stage xsdk --jobs 4
python tools\stage_console.py --to E:\Apps\cult360
```

- `convert_textures.py` exports every Texture2D as the GPU uses it (Crunch unpacked to DXT; about 12 GB in
  `work\GameData\textures`). `convert_console.py` makes the console's textures from them (`work\GameData\ctex`: DXT1,
  DXT5, and BGRA8 only for icon-sized ones; about 2.5 GB, 10 minutes with 4 workers). Pages of 1024 px and more are
  resized to 720p: two thirds of the size the game draws them at 1080p (`--screen-scale 1` keeps them), and pages
  over 2048 are halved. SDF font atlases and lookup strips (colour LUTs) keep their size. The stager packs them with
  LZ4 into about 0.5 GB: the game's atlases are mostly empty space.
- `convert_audio.py` exports the few Unity AudioClips. The stager packs them with the FMOD samples into the audio
  pack.
- `build_managed.py --stage wasm,c` compiles the game and the engine ahead of time to WebAssembly (about 145 MB, 18
  minutes) and translates it to C (`work\managed\c`, about 760 MB in 400 files, and `PLAYER.DAT`, the module's data).
  The functions that `work\managed\hot_functions.txt` marks hot compile for speed (`-O2`), the rest for size. To make the
  list again: sample `host_native_map.exe` over a few routes with `tools/sample_native.py --raw --save-stacks`, then
  `tools/hot_functions.py` on the stacks. Without a list, pass `--all-cold` (everything for size).
  The C stage also pages code out (`tools/paging.py`): the functions that never ran in a coverage run, listed in
  `work\managed\ran_functions.txt`, move to `work\managed\c\paged` in groups the console loads when first called. The
  XEX keeps about 23 MB of code instead of about 150 MB. Without the list, or with `--no-paged`, every function stays in
  the XEX. To make the list again after large changes: `build_console.py --stage native --coverage`, run
  `work\console\native\host_native_cov.exe` to the first gameplay scene, then `tools/coverage.py` with `--out`.
- `build_console.py --stage native` builds `work\console\native\host_native.exe`, the console build's code as a
  headless PC program (about 10 minutes). Check it before every console build: from Git Bash,
  `MSYS_NO_PATHCONV=1 work/console/native/host_native.exe --root work/stage_pc --frames 3000 -- run --console 1 --data /GameData --save /save`
  should reach `scene=Main Menu`. It runs without a window or sound and never takes the keyboard focus.
  To see what the console's renderer is handed, set `U360_DUMP_DRAW=work/runs/x/frames.bin:60` (every 60th frame) and
  draw the file with `tools/draw_dump.py work/runs/x/frames.bin --out work/runs/x`: sprites, canvas graphics with their
  masks, text, videos and the game's particle shader, not the meshes the GPU transforms. `U360_TRACE_MASKS=1` in the guest's
  environment prints each canvas mask once, and what stays hidden because its mask drew nothing.
  `U360_TEST_FX3D=1` draws every blended mesh with the last canvas particle's shader values: the scene's own particle
  materials come late in the game, and this runs their path (modes 53 and 54) from the first gameplay scene.
- `build_console.py --stage xsdk` builds `default.xex` in the WSL distro (`console/xsdk/build.sh`), copied to
  `work\console\xsdk`. `--jobs` is the number of compilers at once (each takes 1-2 GB). The build runs in a memory
  limit of 12 GB, since other projects share the distro (`--no-cap` for one without systemd). With paged code it also
  writes `CODE.PAK` (`console/xsdk/page_pack.py`), the groups ready to load.
- `stage_console.py` puts `default.xex`, `GameData` (objects, the texture pack `CTEX0.PAK`, the audio pack, videos,
  the Addressables catalog, `PLAYER.DAT`, `CODE.PAK`, the FMOD banks' programs) and the licences in one folder: about
  3 GB. Copy it to the console's drive and start `default.xex`. Staging again copies only what changed. The XEX,
  `PLAYER.DAT` and `CODE.PAK` must come from the same build.
- The console writes its log to `cult360.txt` beside `default.xex`.
