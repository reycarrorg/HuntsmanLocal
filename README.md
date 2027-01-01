<div align="center">
  <img src="docs/branding/concepts/a.png" width="112" height="112" alt="Huntsman Local · Light well">
  <h1>Huntsman Local</h1>
  <p><strong>Explore a shortcut, remap a key or preview a lighting effect on your keyboard.</strong></p>
  <p>Windows x64 · Huntsman Tournament Edition · US ANSI</p>
  <p><a href="#choose-a-starting-point">Choose a starting point</a> · <a href="#start-on-windows">Start on Windows</a> · <a href="#everyday-controls">Everyday controls</a> · <a href="#privacy-and-input">Privacy and input</a> · <a href="#build-and-test">Build and test</a> · <a href="#project">Project</a></p>
</div>

## Choose a starting point

| Goal | First step | When you are done |
| --- | --- | --- |
| Inspect a shortcut | Select a key on the **Keyboard** screen. | Leave the assignment untouched or choose **Default** to undo a remap. |
| Try a lighting design | Preview the effect and adjust brightness. | **Apply to keyboard** writes the choice to the device and saves the local profile. |
| Review the code without hardware | Use the synthetic tests in [Build and test](#build-and-test) without `-WithLighting`. | Check the rendered previews separately from any physical lighting result. |

Before applying a profile, confirm the model and USB ID below. Keep **Restore Wave** accessible. Minimizing leaves profiles active, while quitting from the tray releases held inputs.

### Compatibility

A Windows companion for the **Razer Huntsman Tournament Edition** (US ANSI, 87 keys, USB `1532:0243`). Click a key to discover a shortcut, change its assignment, or paint it. Profiles live on your PC. No Synapse account, background service at startup, or replacement driver is required.

![Huntsman Local keyboard screen with a full tenkeyless layout and Wave preview](docs/home.png)

## Development and compatibility status

The documented preview targets the US ANSI Razer Huntsman Tournament Edition hardware identified above. Prior physical Wave and Static results do not establish support for other keyboards, per-key painting, or every imported effect. Use only the matching device and documented preview before applying a profile; preserve a recovery route and release held input on exit.

No new physical-device run or release was verified in the December 25, 2026 documentation review. [Issues](https://github.com/reycarrorg/HuntsmanLocal/issues) · [Pull requests](https://github.com/reycarrorg/HuntsmanLocal/pulls)

## Start on Windows

1. [Download the source](https://github.com/reycarrorg/HuntsmanLocal/archive/refs/heads/main.zip) and extract it to a writable folder.
2. Double-click **Start.cmd**. The first build uses the Windows .NET Framework 4.8 compiler and downloads checksum-verified NAudio and OpenRGB packages. Subsequent launches use the local build. No administrator rights are needed.
3. Select **Wave**, then **Apply to keyboard**. To customize the Menu key next to Fn, click it and choose **Remap key**. Select **Default** to undo the mapping.

This is an unsigned preview for Windows x64. Review the source before running. If your environment blocks scripts or unsigned apps, follow your organization's signing policy. No system protection changes are required by the project.

## Everyday controls

| You want to | Where to go |
| --- | --- |
| Check what a key does | Select it on **Keyboard**. The arrow keys and Enter also work. |
| Change lighting | Preview an effect and brightness. **Apply to keyboard** sends it and saves the local profile. |
| Recover from dark keys | Choose **Restore Wave** for the built-in wave at 71% brightness. |
| Paint individual keys | **Paint keys**, choose a color, click keys, then apply. **Undo** reverses the last paint or fill. |
| Use a second layer | In **Remaps**, choose a hold key, select **Edit secondary layer**, then add assignments. |
| Assign a shortcut | Choose **Actions**, press the trigger, select a function and save. Review and enable it under **Macros**. |
| Switch when an app opens | Create a profile, save the process name in **Profiles** and turn on automatic switching. The manual profile returns when you leave the app. |
| Pause everything | **Pause all** stops software input and streaming. Hardware presets can continue. Esc cancels macro playback. |

**Local and onboard profiles are separate.** Fn + Menu still cycles the keyboard's existing onboard slots. This project does not program those slots, remap physical Fn, write firmware or offer adjustable actuation.

**Lighting compatibility.** Wave and Static worked in prior physical testing. Per-key painting and host-rendered effects are experimental. A successful preview or SDK response cannot guarantee visible output. See [lighting diagnostics](docs/lighting.md). The importer supports a subset of advanced version 3 ChromaEffects XML or ZIP archives with the Cynosa Chroma layout 1 map. It adapts shared keys and approximates timing for static, wave, starlight and ripple layers. Other formats may be rejected.

## Privacy and input

- Lighting targets a single matching keyboard. OpenRGB starts on demand with an isolated detector configuration and a local SDK at `127.0.0.1:6743`. Do not run a competing controller on the same port.
- Software remaps can affect **every keyboard** attached to the PC. Macros are opt-in. Use **Only in app** to restrict a macro to a foreground process such as `notepad.exe`. Recording is explicit and stops when the window loses focus. Some games and elevated apps reject software input.
- Ambient lighting samples the primary screen in memory. Audio meter reads playback levels. Microphone actions only run when explicitly assigned. No screen or audio recordings are saved.
- Settings live in `%LOCALAPPDATA%\HuntsmanLocal`. For a separate portable setup, create an empty `portable.flag` next to the executable before first launch. It uses the adjacent `UserData` directory.
- Exported bundles include macro text, any action paths, and embedded lighting bytes. Review them before sharing. Imported bundles start with automation, app links and autoplay disabled.

## Build and test

From the project directory in PowerShell on Windows x64 with .NET Framework 4.8.

```powershell
./Build.ps1 -WithLighting -Test -Preview
./build/HuntsmanLocal.exe
```

Use `-Offline` after populating the cache. Omit `-WithLighting` for development without the hardware runtime. `-Test` runs synthetic tests without sending input or changing device settings. `-Preview` renders each screen with clean sample settings. Close other running copies before rendering.

To inspect a local animation without opening the keyboard, run this from the project folder.

```powershell
./build/HuntsmanLocal.exe --check-profile "C:\path\example.ChromaEffects" | Out-Host
```

Use `--import "path"` to import in the app, `--play` to apply the selected effect and `--tray` to start minimized. Minimize to keep profiles active. Quit from the tray to release held inputs and stop the local OpenRGB process started by this app.

## Project

[Contributing](CONTRIBUTING.md) · [Design decisions and attribution](NOTICE.md) · [GPL-2.0-or-later](LICENSE)

Independent project. Razer does not maintain or endorse Huntsman Local.
