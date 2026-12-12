# Attribution and scope

Huntsman Local is an independent, community-maintained project. Razer, Huntsman, Chroma and Synapse are names used to identify the device and compatible formats. There is no vendor sponsorship or endorsement.

Huntsman Local is free software. You may redistribute and modify it under the GNU General Public License as published by the Free Software Foundation, version 2 or any later version. It is distributed without warranty. See [LICENSE](LICENSE).

## Sources and dependencies

- [OpenRGB](https://github.com/CalcProgrammer1/OpenRGB/tree/81bbe18) supplies the separately downloaded Windows 1.0 runtime and SDK. The implementation references its [protocol and device mappings](https://github.com/CalcProgrammer1/OpenRGB/tree/326d2138e04503df602f685470abd64dc7e4ef8e), GPL-2.0-or-later. OpenRGB.json is an isolated detector allowlist for that pinned build. The upstream runtime includes other components under their respective licenses.
- [OpenRazer](https://github.com/openrazer/openrazer/tree/477f4d6d3ab7e9deb6310d5bd3742560c5cbe80d), GPL-2.0-or-later, provides model-specific protocol and keyboard references. No Linux daemon is installed.
- [NAudio Core and Wasapi 2.2.1](https://github.com/naudio/NAudio/tree/v2.2.1) provide Windows endpoint controls. See the [MIT notice](NAudio-LICENSE.txt).
- [HIDAPI for Windows](https://github.com/libusb/hidapi/tree/852cc68b8e0e4c7eba0815ef992951cd8b75c55b) was consulted as a reference. The companion calls the Windows APIs directly.
- [Razer's Huntsman TE manual](https://dl.razerzone.com/master-guides/RazerSynapse3/HUNTSMANTE-00000579-en.pdf) documents the onboard and function shortcuts.

## Design decisions

The app uses the [OpenRGB SDK](https://openrgb.org/sdk.html) for lighting and leaves frame construction to a local renderer. [Kanata](https://github.com/jtroo/kanata) offers richer keyboard layers. [PowerToys](https://learn.microsoft.com/windows/powertoys/keyboard-manager) offers general remapping. Neither needs to run alongside this app. A single input engine keeps pause, profile changes and key release in one place. [ChromaControl](https://github.com/ChromaControl/ChromaControl) is intended to extend Synapse and was excluded from this standalone design.

The public source tree contains no vendor binaries or user-supplied lighting profiles. Review all upstream distribution terms before redistributing a runtime bundle.
