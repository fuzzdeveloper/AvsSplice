# AvsSplice

**A free, lightweight video editor for Windows — powered by AviSynth+**

![Platform: Windows 10+ x64](https://img.shields.io/badge/platform-Windows%2010%2b%20x64-0040c0)
![Rendering: AviSynth+](https://img.shields.io/badge/rendering-AviSynth%2B-6e40c9)
![License: GPL-2.0-or-later](https://img.shields.io/badge/license-GPL--2.0--or--later-blue)

![AvsSplice showing video preview, animated overlays, and a multitrack timeline](images/screenshot.png)

You shouldn't need a powerful PC just to put a video together. AvsSplice allows
straightforward video editing with very low hardware requirements: it can handle
1080p edits on a basic laptop - no GPU required. It's a practical choice for
users who want to cut out unwanted footage, join clips, add titles and music,
then export a finished video.


## Simple if you want it, capable when you need it

**Simple Mode** keeps the focus on everyday edits. Timing is shown in seconds,
advanced controls stay out of the way, and export offers simplified options.

Switch to **Advanced Mode** for frame-based timing, overlays, animation,
**grouped/nested timelines**, custom AviSynth code, and far more export options.

You can **switch modes at any time**, switching modes doesnt change your project
and simple mode doesnt disable or remove any existing edits/effects.

A brief intro to using AvsSplice can be found [here](userguide/README.md).

## What it can do

- **Cut and assemble:** trim, split, reorder, and join clips; add fades and
  dissolves.
- **Add titles and sound:** style and position text, mix music, narration, or 
  other audio, adjust levels, or replace a source's audio entirely.
- **Layer your picture:** add video and image overlays, colour boxes, and blur
  regions, with opacity, fades, masks, and colour keying.
- **Position easily:** text and overlays can both be dragged in the video
  preview, with optional snapping to frame edge/center and current X/Y position.
- **Put things in motion:** animate text and overlay positions with keyframes
  and linear or eased movement, editing positions and motion paths in the
  preview.
- **Shape your footage:** crop and fit clips, change playback speed, loop
  sections, and create freeze frames.
- **Organise larger edits:** combine sections into groups with their own nested
  timelines. Work within each group as a single clip, then organise them within
  the project timeline, applying unified trims and transitions.
- **Work precisely:** preview sources before adding them, set in/out points, and
  use timeline snapping and audio waveforms to trim and position things exactly.
- **Bring your own encoders:** while the full installer bundles a fairly capable
  (GPLv2 compliant) ffmpeg build, it also supports encoders found in more
  expansive builds (eg: libfdk_aac) as well as qaac.

## AviSynth at its heart

AvsSplice uses **AviSynth+ as its rendering engine**. Your timeline becomes a
readable `.avs` script, and preview and export both render the same composition.

For AviSynth users, this means a visual editing workflow without leaving the
scripting ecosystem behind:

- Import video-producing `.avs` files as a new AvsSplice project.
- Import video-producing `.avs` files like normal video sources (to be used
  within the project).
- Inspect the generated script, and add custom AviSynth code to individual items
  or to the start/end of the project.
- Use filters and plugins to achieve effects beyond what the built-in editing
  tools provide.
- FFMS2 and L-SMASH Works are both supported for loading video/audio sources.

Projects are saved as `.avsproj` files with generated `.avs` alongside.

## Requirements

- Windows 10 or 11, 64 bit
- The **full** installer includes the needed dependencies, otherwise you need:
   - [.NET 10.0 x64 Runtime](https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe)
   - [AviSynth+ 3.7.6](https://github.com/AviSynth/AviSynthPlus/releases) (earlier versions may work too)
   - [FFMS2](https://github.com/ffms/ffms2/releases) or [L-SMASH Works](https://github.com/HomeOfAviSynthPlusEvolution/L-SMASH-Works/releases) AviSynth plugin
   - [ffmpeg](https://ffmpeg.org/download.html)

## Download

[**Find the latest release here**](https://github.com/fuzzdeveloper/AvsSplice/releases). Note that the lite version requires the dependencies listed above.

To build from source, install the .NET 10 SDK and run:

```sh
dotnet build AvsSplice.slnx
```

See [IMPLEMENTATION.md](IMPLEMENTATION.md) for runtime dependencies, build/run
details, and the source map, or [DESIGN.md](DESIGN.md) for architecture and
behaviour.

## Licence

Free and open source under [GPL-2.0-or-later](LICENSE.txt).

Third-party notices for the dependencies bundled in the full installer are found
in [installer/THIRD-PARTY-NOTICES.txt](installer/THIRD-PARTY-NOTICES.txt).
