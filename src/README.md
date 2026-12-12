# Source guide

Start with `Home.cs` for the main screen and `KeyboardPreview.cs` for physical key geometry. `MainForm.cs` coordinates profiles, the system tray and device lifecycle. `EffectPreview.cs` renders previews independently of the hardware.

`RazerDevice.cs` identifies the exact USB interface. `OpenRgbLighting.cs` owns the local lighting connection. Keep simulated tests separate from physical verification. Any new device writes need model-specific evidence and a documented recovery path.
