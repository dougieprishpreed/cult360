# Cult360

Cult360 is an experimental port of **Cult of the Lamb** (Steam, Windows) to the Xbox 360, for consoles that run
homebrew (such as with ABadAvatar). It runs your own copy of the game: the game's compiled code runs unchanged, and
Unity's engine is replaced by a rewrite built for the console.

## Status

Early work. The first console test build exists; it hasn't run on a console yet.

- On the PC the game starts, plays its splash screens (including the Devolver intro video) and loads the main menu
  through its Addressables scene bundles. The menu takes controller input. Settings and saves are written in the
  game's own encrypted format, so saves move between the Steam game and the port.
- The console build's code reaches the same main menu in its headless check on the PC. Its code is large (about 180
  MB), which leaves the console little memory for the game; the first console runs will show how much.
- There is no sound yet: the game plays its sound through FMOD Studio, which the port doesn't emulate yet.
- The goal is a version that plays as close to full speed as the console allows. Whether it gets there is still an
  open question: Cult of the Lamb has a lot more game code and data than the earlier ports.

There is nothing to download or try yet. This page will say when there is.

## What you will need

- Cult of the Lamb from Steam (this port follows Steam build 25223484).
- An Xbox 360 that runs homebrew, and a USB drive or internal drive with about 5.5 GB free for the converted game.
- A Windows PC to convert your copy of the game.

## Acknowledgements

- Massive Monster and Devolver Digital, for Cult of the Lamb.
- The authors and contributors of xSDK and vulkan4xenon, which the console build is made with.
- The authors and contributors of NativeAOT-LLVM, w2c2, Mono.Cecil, UnityPy and stb_vorbis.

---

Cult360 is not affiliated with Massive Monster, Devolver Digital or Microsoft. Everything is built from your own copy
of the game. Keep what you build to yourself: don't share it or the converted game files.
