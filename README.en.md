<div align="center">

# DeskCast

**Lightweight native Windows 10/11 (x64) tray utility for multi-monitor workspace presets, Smart Snap zone grids, one-click titlebar monitor transfer, and per-preset audio switching.**

[![CI](https://github.com/owl-builds/deskcast/actions/workflows/ci.yml/badge.svg)](https://github.com/owl-builds/deskcast/actions/workflows/ci.yml)
[![Release v1.0.0](https://img.shields.io/github/v/release/owl-builds/deskcast?label=release&color=2563eb)](https://github.com/owl-builds/deskcast/releases/latest)
[![.NET 8](https://img.shields.io/badge/.NET-8.0%20Windows%20x64-512BD4)](https://dotnet.microsoft.com/)
[![Tests](https://img.shields.io/badge/xUnit%20Tests-105%2F105%20passed-16a34a)](#build--tests)
[![License: All Rights Reserved](https://img.shields.io/badge/License-All%20Rights%20Reserved-dc2626)](LICENSE)

[🇷🇺 Русская версия (основная)](README.md) · [⬇️ Download v1.0.0](https://github.com/owl-builds/deskcast/releases/latest)

</div>

<div align="center">
  <img src="docs/assets/screen-presets.png" alt="DeskCast Presets & Monitor Minimap" width="880" />
</div>

---

## Overview

**DeskCast** is built for multi-monitor setups (including mixed **landscape + portrait** configurations and 2–3 horizontal displays). It solves three daily workflow bottlenecks without background bloat or DLL injection:

1. **Instant Workspace Presets:** Save and restore window layouts across monitors—automatically launching missing apps, restoring exact Explorer folders and browser windows, switching the default audio output, and running custom actions.
2. **Smart Snap & Custom Zone Grid:** Snap windows to screen edges or hold a modifier key (`Shift` / `Ctrl` / `Alt`) while dragging to drop windows into landscape halves/quarters or **portrait 50/50 & vertical thirds**.
3. **One-Click Titlebar Transfer Button:** A subtle, non-activating overlay button next to the active window's caption controls that moves or maximizes the window onto the next monitor.

---

## Download & Requirements

- **OS:** Windows 10 / Windows 11 (x64), Per-Monitor DPI Aware v2
- **Runtime:** None required (self-contained `.NET 8` single-file binary)
- **Binary:** Download `DeskCast-v1.0.0-win-x64.exe` (~70.57 MB single-file) from [GitHub Releases](https://github.com/owl-builds/deskcast/releases/latest) and run it—no installer required.
- **SHA-256 (`DeskCast-v1.0.0-win-x64.exe`):** `79491DC269492AF31E1DFCF6B8C4C48925746E1D4900DC2DA1D29654DF215B5B`

---

## Key Features

- **Workspace Presets & Minimap:** One-click layout capture (coordinates, `Normal`/`Maximized`, Z-order, monitor ID), Shell COM Explorer folder restoration (`IShellWindows`), multi-window/incognito browser matching (PEB + title), UWP `AppUserModelId`, `Alt+~` Quick Switcher, and JSON import/export.
- **Per-Preset Audio & Actions:** Native Core Audio COM output switching (`IMMDeviceEnumerator` + `IPolicyConfig`), URL/script launch actions, tray Restore Last Preset, and `DisplaySettingsChanged` auto-restore (1.5s debounce).
- **Smart Snap:** Automatic landscape (50/50, 2×2 quarters, full) & portrait (top/bottom 50/50, 3 vertical thirds, full) zone grids, edge snap with seam guard, live Windows DWM accent color or 12 presets.
- **Titlebar Transfer Button:** Non-activating overlay via `SetWinEventHook` (zero DLL injection) with orientation-aware window sizing and per-app exclusions.

<div align="center">
  <img src="docs/assets/screen-windows.png" alt="DeskCast Window List" width="880" />
</div>

<div align="center">
  <img src="docs/assets/screen-actions.png" alt="DeskCast Audio & Preset Actions" width="880" />
</div>

<div align="center">
  <img src="docs/assets/screen-settings.png" alt="DeskCast Settings" width="880" />
</div>

---

## Under the Hood & Architecture

```mermaid
flowchart TB
    UI["Presentation Layer (WPF + WPF-UI 3.0.5 Mica)<br/>MainWindow · MonitorMinimapControl · QuickSwitcherWindow · SnapOverlayWindow · TitleButtonWindow"]
    SRV["Application Services & Math (DeskCast.Core)<br/>PresetApplier · WindowMatcher · SnapZoneCalculator · WindowRectMath · AudioDeviceService · DisplayChangeMonitorService"]
    NAT["Isolated Win32 / COM Layer (Core/Native/)<br/>DwmGetWindowAttribute · 2-pass SetWindowPos (DPI v2) · SetWinEventHook · IShellWindows · PEB · Core Audio IPolicyConfig"]
    DATA["Local Offline Storage (%AppData%\\DeskCast\\)<br/>presets.json · settings.json · Import/Export · Zero Telemetry"]

    UI --> SRV --> NAT --> DATA
```

## Build & Tests

```powershell
dotnet test DeskCast.sln -c Release
.\build-release.ps1
```

### Compact Build (Lite, ~6 MB)

If you already have [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) installed, you can build the compact framework-dependent binary locally:

```powershell
# Build both standalone and lite binaries
.\build-release.ps1 -IncludeLite

# Or build only Lite directly (~6 MB, requires .NET 8 Desktop Runtime x64)
dotnet publish src\DeskCast\DeskCast.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o publish\lite
```

## License

**All Rights Reserved (Source-Available)** © [Artem Efimenko (owl-builds)](LICENSE).  
Source code is publicly visible strictly for viewing and evaluation; copying, use, modification, or distribution without prior written permission is prohibited.
