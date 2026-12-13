<div align="center">

# DeskCast

**Lightweight native Windows 10/11 (x64) tray utility for multi-monitor workspace presets, Smart Snap zone grids, one-click titlebar monitor transfer, and per-preset audio switching.**

[![CI](https://github.com/owl-builds/deskcast/actions/workflows/ci.yml/badge.svg)](https://github.com/owl-builds/deskcast/actions/workflows/ci.yml)
[![Release v1.2.0](https://img.shields.io/github/v/release/owl-builds/deskcast?label=release&color=2563eb)](https://github.com/owl-builds/deskcast/releases/latest)
[![.NET 8](https://img.shields.io/badge/.NET-8.0%20Windows%20x64-512BD4)](https://dotnet.microsoft.com/)
[![Tests](https://img.shields.io/badge/xUnit%20Tests-200%2F200%20passed-16a34a)](#build--tests)
[![License: All Rights Reserved](https://img.shields.io/badge/License-All%20Rights%20Reserved-dc2626)](LICENSE)

[🇷🇺 Русская версия (основная)](README.md) · [⬇️ Download v1.2.0](https://github.com/owl-builds/deskcast/releases/latest)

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
- **Binary:** Download `DeskCast.exe` (70.63 MB single-file) from [GitHub Releases](https://github.com/owl-builds/deskcast/releases/latest) and run it—no installer required (includes built-in one-click auto-updater with retry and rollback).
- **SHA-256 (`DeskCast.exe`):** `A4BC10E8D13558E562CD3A44A1CDAF0D049349E002C660BDC22688BCFC3D2DFF`

---

## Key Features

- **Workspace Presets, Themes & Minimap:** One-click layout capture (coordinates, `Normal`/`Maximized`, Z-order, monitor ID), Shell COM Explorer folder restoration (`IShellWindows`), multi-window/incognito browser matching (PEB + title), UWP `AppUserModelId`, preset search, drag-and-drop reordering, 5s undo delete, cancelable apply progress, instant `Alt+~` Quick Switcher search, Windows theme/accent support (`System`/`Dark`/`Light`), window bounds persistence, and JSON import/export.
- **Per-Preset Audio & Actions:** Native Core Audio COM output switching (`IMMDeviceEnumerator` + `IPolicyConfig`, all 3 roles including `eCommunications`), URL/script launch actions with Browse button and custom labels, tray Restore Last Preset, and wake-safe display change auto-restore.
- **Smart Snap:** Automatic landscape (50/50, 2×2 quarters, full) & portrait (top/bottom 50/50, 3 vertical thirds, full) zone grids, edge snap with seam guard, live Windows DWM accent color or 12 presets, and 2s zone preview.
- **Titlebar Transfer Button:** Non-activating overlay via `SetWinEventHook` (zero DLL injection) with automatic contrast adaptation for light/dark titlebars, orientation-aware window sizing, and per-app exclusions.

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
    DATA["Local Storage (%AppData%\\DeskCast\\)<br/>presets.json · settings.json · Import/Export · Zero Telemetry"]

    UI --> SRV --> NAT --> DATA
```

## Build & Tests

```powershell
dotnet test DeskCast.sln -c Release
.\build-release.ps1
```

## License

**All Rights Reserved (Source-Available)** © [Artem Efimenko (owl-builds)](LICENSE).  
Source code is publicly visible strictly for viewing and evaluation; copying, use, modification, or distribution without prior written permission is prohibited.
