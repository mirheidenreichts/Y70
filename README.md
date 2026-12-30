# Y70 Panel

A lightweight, touch-friendly hardware monitoring dashboard for the HYTE Y70 Touch. Built with C# and .NET for Windows. The interface is German.

**Pages:** overview · history (up to 6 h) · events and alarms · media and volume mixer · before/after cooling comparison · all sensors · settings. Tap CPU, GPU or drives on the overview for details. While a game is running, an extra page shows FPS, 1 % low and frame times.

**“Was war gerade los?”** ("What just happened?") saves the 60 seconds before and 30 seconds after a tap and lists what was unusual: frame spikes, load drops, disk bursts, busy programs.

## Install

Build first, then run `dist\Installieren.cmd`. It copies the app to Program Files and starts it at logon with administrator rights, which CPU temperature, fans and FPS need. `dist\Deinstallieren.cmd` removes it. Settings, events and saved moments stay in `%AppData%\Y70Panel`.

```
dotnet publish app -c Release -o dist\app
dotnet run --project tests
```

## Alarm limits are tuned to one PC

The limits in [`app/Alarms.cs`](app/Alarms.cs) are chosen for an i9-14900K, RTX 5090, MSI Z790, Kingston DDR5-6000, Samsung 980 Pro and WD SATA SSDs. Adjust them for other hardware. Fans connected to iCUE are not visible to the panel.

## Diagnostics

`Y70Panel.exe --diag <folder>` measures briefly and saves an image of every page without using the display. Add `--demo [normal|stress|hidden|bright|leer]` for made-up data, or `--fps <process id>` to test frame timing.

## Third-party software

[LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL 2.0), [PresentMon](https://github.com/GameTechDev/PresentMon) 2.6.1 by Intel (MIT, unmodified in `tools/`), [Outfit](https://github.com/Outfitio/Outfit-Fonts) font (OFL).
