# Building Cult360

Cult360 runs your own copy of Cult of the Lamb (Steam, Windows) on an Xbox 360 that runs homebrew. Everything is
built on your PC from your game's files; nothing of the game is downloaded or shared, and nothing built here may be
redistributed.

The game is a Unity 2022.3 Mono build: its .NET assemblies run unchanged, and Unity's engine is replaced by
Unity360.Engine (C#). Both are compiled ahead of time to WebAssembly (NativeAOT-LLVM), translated to C (w2c2) and built
for the console with the open xSDK and vulkan4xenon. The engine is shared with the Cuphead360 and Clover360 ports.
Unity 2022's engine bindings are mapped onto it by generated and hand-written adapters (`Impl/U22`).

So far only the PC test player is set up. The console steps will be added here as they work.

## What you need

- Windows 10/11 with 16 GB of memory and about 15 GB free.
- Cult of the Lamb from Steam, Steam build 25223484 (Unity 2022.3.62f2): the folder holding `Cult Of The Lamb.exe`
  and `Cult Of The Lamb_Data`, linked or copied to `cult360\game\Cult of the Lamb` (or named with `--game`).
- Python 3.13 with `UnityPy==1.25.4 numpy Pillow texture2ddecoder lz4`; ffmpeg on PATH.
- The .NET 10 SDK; `ilspycmd` (dotnet tool) only for reading the game's code.
- For the console build later: wasi-sdk 29, Spire360's w2c2 build, and the CTR360-XSDK WSL distro with xsdk,
  vulkan4xenon and glslang in `/opt/cult360-xsdk`.

## The PC test player

```
python tools\build_managed.py
python tools\convert_objects.py --game "game\Cult of the Lamb" --out work\GameData
python tools\convert_objects.py --game "game\Cult of the Lamb" --out work\GameData --files none --bundles
python tools\convert_video.py --game "game\Cult of the Lamb" --out work\GameData
dotnet work\managed\jit\Cult360.Player.dll run --frames 3000 --report 600
```

- `build_managed.py` runs every stage (patcher, publicize, adapt, gen, engine, redirect, jit, census, selftest): it
  patches the game's assemblies (every engine call redirected into Unity360.Engine), generates the engine's glue, builds the engine and the JIT player, then checks every method of the game against the engine
  (`census`) and runs the engine's own tests (`selftest`). Later builds only need the stages that changed:
  `--stage engine,redirect,jit` after an engine change, `adapt,gen,engine,redirect,jit` after adding glue that a
  generated stub already covers.
- `convert_objects.py` converts the game's serialized files to `work\GameData\objects`; with `--bundles` it converts
  the 3,421 Addressables bundles (about 4 minutes) and copies the Addressables catalog.
- `convert_video.py` converts the video clips and the StreamingAssets videos to `work\GameData\video` (about 3 GB at
  640x360).
- `run` plays the game headless (no window, no sound) for the given number of frames and writes its log to the
  console: scene loads, exceptions, engine methods the game reached that aren't written yet, and data problems.

### Trace switches

Set these environment variables for a run:

- `U360_TRACE_VIDEO=1`: each video player's state once a second.
- `U360_TRACE_COROUTINES=<part of a name>`: every step of the coroutines whose iterator type's name holds it, what
  they yield, and what they wait for every 30 frames.
- `U360_TRACE_ACT=1`: what each instantiation allocates during a scene's activation (slow).
