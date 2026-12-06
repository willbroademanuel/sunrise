<p align="center"><img src="Sunrise/Assets/logo-512.png" width="112" alt="Sunrise logo"></p>

# Sunrise

**Record once. Ship it polished.** Sunrise is a free, open-source Windows screen recorder for software tutorials, in
the style of Screen Studio. It adds smooth zooms, a polished cursor, and click and whoosh sounds right on cue, so after
recording you only need to export.

A product of **[WatuLab Digital](https://watulab.com)**. MIT License: provided "as is", without warranty
(see [LICENSE](LICENSE)). Sunrise has no account, no ads and no tracking; your recordings stay on your computer.

A Windows screen recorder for software tutorials, in the style of Screen Studio. It gives you smooth zoom,
a polished cursor and ready-made sound cues, so after recording you only need to add sounds.

## Workflow

1. **Record.** On the home screen, pick *Microphone*, *System audio* (what the PC plays), *Countdown* and 30/60 fps,
   then press *Start recording* (Ctrl+N).
   - **Ctrl + Scroll up / down**: zoom in or out toward the cursor. The app you're recording does *not* also zoom.
   - **Ctrl + Shift + F10**, or the floating bar's *Stop* button: stop recording. The bar never appears in the video.
2. **Edit** (opens automatically). Every change **saves automatically**; the top bar shows *Saved*. Ctrl+S also works.
   - **Undo / Redo**: Ctrl+Z and Ctrl+Y (or Ctrl+Shift+Z). This covers everything: drags, cuts, trims and slider moves.
   - **Cut out mistakes**: drag on the ruler to select a range, then press Delete. Click a cut (red hatching) and press
     Delete to bring it back. Playback skips cuts, just like the export.
   - **Blur regions**: press B (or *Blur*) to hide part of the screen. Drag the box on the preview and its block on the
     timeline. Choose Blur, Pixelate or Solid, set intensity and soft edge, box or oval, or hide everything *outside* it.
     A region stays in place and does not follow scrolling content: press S to split it and move the second part. Use
     Solid for passwords. The original recording, the filmstrip and the home-screen thumbnail are not blurred.
   - **Zooms**: drag blocks to move them and their edges to resize. Z adds one at the playhead. Set the level in the panel.
     *Auto-zoom on clicks* is on when you didn't zoom by hand.
   - **Motion** (*Camera & motion* and *Cursor* panels):
     - *Motion blur* smears fast camera zooms and pans, and fast cursor moves, like a real camera shutter. The cursor
       blur shows in the preview; the camera blur is added in the export.
     - *Tilt with movement* makes the arrow lean into the direction it moves, then settle.
     - **Cursor tracking**: when zoomed in, the camera is set to *Centre cursor* by default, so it stays the focus point in
       the middle of the view (at the screen's edges the view stops at the edge). It aims slightly ahead of a moving
       cursor so it doesn't trail behind. Switch to *Pan at edges* for a camera that holds still until the cursor nears
       the edge.
     - *Always follow the cursor* keeps a gentle zoom (1.1–1.8×) on the cursor everywhere, which suits big or 4K screens.
   - **Trim**: the handles at each end of the timeline, or I / O.
   - **Split like CapCut**: S (or Ctrl+B) splits the video at the playhead. Click a piece of the filmstrip to select it,
     and Delete cuts it out. With a zoom block selected, S splits that block instead.
   - **Right-click** the timeline for more: cut out, *Zoom in on this part*, play or loop a part, split, remove a split,
     add or paste a zoom, or set a zoom block's level.
   - **Timeline**:
     - Lanes: video filmstrip, zooms, clicks and keys, and audio. They grow when you make the timeline taller.
     - Zoom it with the slider, Ctrl+scroll, or by **stretching the ends of the scrollbar**. *Fit* is Shift+Z, and        zooms to the selection.
     - A hover line shows the time under the mouse.
     - Snapping (the magnet button, or N) makes edges stick to the playhead, clicks, splits and other edges; Alt does the
       opposite while you drag.
     - Up / Down jumps between edit points. Ctrl+C / Ctrl+V copy and paste a zoom block.
   - **Layout**:
     - Drag the line between the preview and the timeline, or between the preview and the settings panel, to resize them.
     - Click a settings card's title to collapse it.
     - Sunrise remembers the layout; *View > Reset layout* restores it.
   - **Preview**: T hides the settings panel for a wide preview, F shows the preview full screen (Esc exits), and
     Ctrl+L loops the selected part while you review it.
   - **Sliders**: click anywhere on a slider to jump there, and keep dragging to fine-tune.
   - **Audio panel**: volume for voice, system audio, click sounds and zoom whooshes, plus *Clean up voice*.
     Pick the click, zoom-in and zoom-out sounds from the **sound library** (press ▷ to listen). Preview playback plays
     everything mixed.
   - **File menu**: New recording, Open recent, Save a copy (Ctrl+Shift+S), Rename (F2), Export (Ctrl+E).
     F1 shows every shortcut.
3. **Export** (Ctrl+E). Choose the name, folder, resolution, fps and quality. You get:
   - `<name>.mp4`, with trims and cuts applied and the audio mixed to your volume settings.
   - `<name> - sound cues.txt`: a plain list of every click, zoom (whoosh), typing moment and shortcut, with times in the
     *final* video.
   - `<name> - sound cues.srt`: import it into CapCut, DaVinci Resolve or Premiere as captions, and every cue shows on the
     timeline.
   - `<name> - click sounds.wav` and `<name> - whoosh sounds.wav`: in-sync effect tracks, so your editor can use them or
     swap in their own sounds.

The home screen lists every project with a thumbnail and a *Draft* / *Exported* badge. Right-click a project to open,
rename, duplicate, show it in Explorer, or move it to the Recycle Bin.

## How it works

| Stage | What happens |
|---|---|
| Capture | Desktop Duplication API (GPU). The real cursor is *not* baked in. Frames are converted to NV12 on the GPU (D3D11 video processor) and hardware-encoded (QSV / NVENC / AMF / MF, with libx264 as a fallback). |
| Event log | Cursor position is sampled on the same tick as every frame, so it's frame-exact. Low-level hooks log clicks, Ctrl+wheel zooms and keys. For normal typing **no characters are stored** (privacy); only shortcuts are logged by name. |
| Motion | `Scene` simulates the camera and cursor with critically damped springs (no overshoot), so preview and export match exactly. |
| Export | FFmpeg decodes NV12 → parallel workers convert to BGRA, composite with Skia (zoom crop, vector cursor, ripples, badges) and convert back to NV12 → one ordered writer feeds the hardware encoder. Output is BT.709 tagged, so colours aren't washed out. |

Projects are saved in `Videos\Sunrise\Recording <date>\`:
- the recording, which is never changed: `screen.mp4`, `mic.wav`, `system.wav` and `session.json`
- the edits, autosaved: `project.json`
- the home-screen preview: `thumb.jpg`

System audio is recorded with WASAPI loopback. Windows sends no audio while the PC is silent, so those gaps are filled
with silence by the clock to keep it in sync.

## Sound library

Built-in clicks and whooshes are synthesized (no sample files to license). Anyone can add their own: **Sounds** on the
home screen, **Edit > Sound library**, or *Add your own sound...* in a sound picker. Drop or choose an audio file
(WAV, MP3, M4A, AAC, WMA, FLAC, AIFF), then trim it:

- Silence at the start and end is cut automatically; drag the edges to adjust. Scroll to zoom the waveform.
- The orange **HIT** line is the instant that lands exactly on the click or the zoom. Sunrise puts it on a click's
  onset or a whoosh's loudest moment; drag it to change.
- *Even out the volume* normalizes the sound so every sound starts at the same level.

Sounds are kept in `%APPDATA%\Sunrise\Sounds` and work in every project. The last sounds picked become the default for
new recordings. If a sound is deleted, projects that used it fall back to the built-in one.

## Build and run

Requires the .NET 10 SDK and FFmpeg. If FFmpeg is missing, the home screen's main button becomes *Install FFmpeg*
(it runs `winget install Gyan.FFmpeg.Essentials`). The app also finds `ffmpeg.exe` placed next to it.

```
dotnet build Sunrise -c Release
Sunrise\bin\Release\net10.0-windows\Sunrise.exe
```

### Installer

```
.\build.ps1            # -> dist\Sunrise-Setup-<version>.exe
```

Needs Node.js (renders the artwork) and NSIS (`winget install NSIS.NSIS`). The script renders the icon and wizard art
from vectors (`installer\make-art.mjs`), publishes a self-contained x64 build (users don't need .NET), and compiles
`installer\sunrise.nsi`.

- **Install wizard**: Welcome (sunrise art) > Licence and terms (must be accepted) > Location > Options (desktop and
  Start menu shortcuts; download FFmpeg with winget if it's missing) > Finish (sun fully up).
- **Uninstall wizard**: Goodbye (dusk art) > Clean up (optionally delete settings and sound library, and separately
  the recordings; both off by default) > Finish.
- Per user, no admin prompt, into `%LOCALAPPDATA%\Programs\Sunrise`, listed in *Apps* as **Sunrise** by WatuLab Digital
  (id `com.watulab.sunrise`). Running a newer setup updates in place.
- Sharp at every display scale: the wizard is DPI-aware and every bitmap is rendered at 100–250%, and the script loads
  the one matching the real control size (NSIS would otherwise stretch them and they'd look pixelated).
- Silent install: `Sunrise-Setup-x.y.z.exe /S` (add `/NOFFMPEG` to skip FFmpeg; `/D=<folder>` must be last).

Diagnostics:
- `Sunrise.exe --selftest <empty folder> [fps] [seconds]` records 4 s (or `seconds`) and exports twice, writing `selftest.log`. Set `BR_MIC=1` to record the default mic too; the log then shows the mic length and any dropouts.
- `Sunrise.exe --bench <recording folder>` gives per-stage timings.
- `Sunrise.exe --open <recording folder>` opens a recording straight in the editor.
- `Sunrise.exe --add-sound <audio file>` opens the trim dialog for that file.

## Measured on the dev laptop (i7-8650U, Intel UHD 620, 1080p)

- Capture at 1080p60 with a full window changing every frame: **0 dropped frames**, and the capture loop is idle about 80% of the time.
- Export at 1080p60 with zoom and effects: about 35–46 fps (roughly 0.6–0.8× real time on this 15 W laptop CPU).

## Known limits / next steps

- Primary monitor only.
- Capture drops frames when another app is loading the same GPU heavily, for example Blender rendering on the Intel iGPU.
- The installer isn't code-signed yet, so Windows SmartScreen warns on first run.

## Repository layout

| Path | What |
|---|---|
| `Sunrise/` | The app (C# / .NET 10, WPF) |
| `installer/` | NSIS wizard script, licence text shown in setup, artwork generator |
| `build.ps1` | Builds `dist\Sunrise-Setup-<version>.exe` |
| `LICENSE`, `THIRD-PARTY-NOTICES.txt` | Licences (both are installed next to `Sunrise.exe` and shown in *Help > About*) |

Sunrise was called *Bright Recorder* before 0.1. On first start it moves `Videos\Bright Recorder` and its settings
over (once the old app is closed).
