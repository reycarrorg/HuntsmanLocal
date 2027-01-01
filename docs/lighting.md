# Huntsman TE lighting

Choose **Wave** or **Static** to check that the keyboard lights up. These two presets worked in prior physical testing. For a static test, choose a bright color and raise brightness above zero. If a custom effect leaves the keys dark, switch back to Wave. Close any other apps controlling the same keyboard and reconnect before trying again.

**Per-key output is experimental.** Earlier testing showed inconsistent results on the same model. A moving preview proves that the renderer runs. It cannot tell you whether the keyboard actually lights up.

## On-screen lighting check

In **Keyboard**, select **Lighting check**. Try **Preview Wave** or **Solid magenta**, then select **Return to original** to show the exact frame captured when the check opened. The simulation leaves the current effect and profile untouched. A build without the OpenRGB runtime also supports the standalone `--lighting-check` command.

If a saved import is missing, the editor shows a neutral keyboard with a message and disables **Apply to keyboard** for that effect. Restore the lighting file or select **Import lighting** and choose the original archive. The on-screen check can still show Wave and magenta. Returning to the original view shows the file's unavailable state.

In the standalone check, **Open lighting file** sets a new starting frame. Canceling keeps the current source and color test. If the file changes or returns while you are testing, select **Reload starting frame**. The current color test continues, and **Return to original** shows the updated frame or the unavailable state.

## How a frame reaches the keyboard

The app uses the [OpenRGB SDK](https://openrgb.org/sdk.html) on local port 6743. It requests protocol 3, checks the controller name and USB product identity, and reads the LED map. Only one matching keyboard is allowed. The US ANSI map has 87 physical keys in a 6 × 18 matrix. The pinned runtime exposes 108 slots. Empty cells stay black.

When an effect changes, the app includes brightness in the new mode request. This avoids briefly reapplying the previous preset. Direct mode gets a brightness request even when the server initially reports Direct as active. Subsequent frames send colors without reselecting the mode. Idle dimming and restoration can still send a separate brightness change. Breathing requests the selected palette explicitly, even if the previous setting used random colors.

OpenRGB queues device updates on a worker thread. A controller-count reply checks connectivity and controller-list stability. It cannot prove USB delivery or visible light. The companion leaves custom row programming and effect selection to OpenRGB.

## Reproduction

Run `./Build.ps1 -Test` on Windows. The transport tests use synthetic controller data and a temporary loopback port. They verify switching from Wave, starting in Direct, two consecutive frames, blank cells, first and last key colors, dimming and restoring brightness, and a two-color preset. They also simulate timeouts, disconnects, and controller list changes. The tests do not start OpenRGB.

For a physical report, include keyboard model, keyboard layout, firmware version if known, chosen colors, brightness, which preset worked first and whether Wave recovered. Omit USB paths, serial numbers and personal profiles.

## Source reference

The build pins OpenRGB 1.0 revision `81bbe18`. Recheck the detector list, protocol and LED layout when updating the [runtime](https://openrgb.org/releases.html).

- [Razer device table](https://github.com/CalcProgrammer1/OpenRGB/blob/81bbe18/Controllers/RazerController/RazerDevices.cpp#L2984) defines the TE matrix.
- [Razer mode handling](https://github.com/CalcProgrammer1/OpenRGB/blob/81bbe18/Controllers/RazerController/RazerController/RGBController_Razer.cpp#L306) applies the mode and brightness.
- [Razer frame handling](https://github.com/CalcProgrammer1/OpenRGB/blob/81bbe18/Controllers/RazerController/RazerController/RazerController.cpp#L293) sends rows and selects custom lighting.
- [Controller update worker](https://github.com/CalcProgrammer1/OpenRGB/blob/81bbe18/RGBController/RGBController.cpp#L1993) separates SDK requests from device I/O.
