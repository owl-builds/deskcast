<div align="center">

![DeskCast Hero Banner](docs/assets/hero-banner.png)

# DeskCast

**Lightweight native Windows 10/11 (x64) tray utility for multi-monitor workspace presets, Smart Snap zone grids, one-click titlebar monitor transfer, and per-preset audio switching.**

[![CI](https://github.com/owl-builds/deskcast/actions/workflows/ci.yml/badge.svg)](https://github.com/owl-builds/deskcast/actions/workflows/ci.yml)
[![Release v1.0.0](https://img.shields.io/github/v/release/owl-builds/deskcast?label=release&color=2563eb)](https://github.com/owl-builds/deskcast/releases/latest)
[![.NET 8](https://img.shields.io/badge/.NET-8.0%20Windows%20x64-512BD4)](https://dotnet.microsoft.com/)
[![Tests](https://img.shields.io/badge/xUnit%20Tests-105%2F105%20passed-16a34a)](#build--tests)
[![License: MIT](https://img.shields.io/badge/License-MIT-slate.svg)](LICENSE)

[🇷🇺 Русская версия (Russian)](README.ru.md) · [⬇️ Download v1.0.0](https://github.com/owl-builds/deskcast/releases/latest)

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
- **Runtime:** [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/8.0)
- **Binary:** Download `DeskCast-v1.0.0-win-x64.exe` (~6 MB single-file) from [GitHub Releases](https://github.com/owl-builds/deskcast/releases/latest) and run it—no installer required.
- **SHA-256 (`DeskCast-v1.0.0-win-x64.exe`):** `AF4FBA0EBCB9584136F2F3CA6F6EBC77DFE75DE7BE55190C10AB2F969FDD6EEB`

---

## Key Features

### 1. Window Layout Presets & Visual Minimap

<div align="center">
  <img src="docs/assets/screen-presets.png" alt="DeskCast Presets & Monitor Minimap" width="880" />
</div>

- **One-Click Snapshot ("Снять пресет"):** Captures all open user windows, exact coordinates, window state (`Normal` / `Maximized`), Z-order, target monitor (`DeviceId` / `DeviceName` / geometry), and executable path.
- **Smart Restoration:** Repositions already-running windows and automatically launches missing applications, placing their main window once it appears (configurable launch timeout).
- **Accurate Matching for Complex Windows:**
  - **Windows Explorer:** Restores exact open folder paths via Shell COM (`IShellWindows`).
  - **Browsers (Chrome, Edge, Brave, Firefox, etc.):** Distinguishes multiple windows and private/incognito sessions by reading command-line arguments from PEB and analyzing titles.
  - **UWP / Microsoft Store Apps:** Launches and matches by `AppUserModelId`.
- **Per-Preset Extra Windows Policy:**
  - *Keep* — leave unrelated windows untouched.
  - *Minimize* — minimize all windows outside the preset.
  - *Close* — gracefully close via `WM_CLOSE` (never force-kills).
- **Proportional Monitor Minimap:** Renders real display geometry (including vertical monitors and negative virtual-screen coordinates), taskbar strips, monitor model labels above frames, and Z-ordered window cards with app icons and detailed tooltips.
- **Quick Switcher (`Alt+~`):** Topmost overlay over all windows with preset list, minimap preview, and selection via arrows, `1–9` keys, or mouse.
- **Preset Editor & JSON Portability:** Rename presets, toggle/remove individual windows, re-capture layouts, assign global hotkeys (`Ctrl+Alt+1..9` or custom combos with conflict detection), and export/import presets in JSON with validation and safe merging.

---

### 2. Smart Snap — Edge Snap & Custom Zone Grid

<div align="center">
  <img src="docs/assets/smart-snap-zones.png" alt="DeskCast Smart Snap Zones" width="880" />
</div>

- **Automatic Orientation Detection:**
  - **Portrait Monitor:** Top / Bottom 50% halves, 3 vertical thirds (Top / Center / Bottom), Full Screen.
  - **Landscape Monitor:** Left / Right 50% halves, 2×2 quarters, Full Screen.
- **Two Independent Modes:**
  - **Edge Snap:** Dragging a window to a screen edge snaps it to the work area (taskbar-aware, with a seam guard between adjacent monitors to prevent accidental triggers).
  - **Custom Zone Grid:** Hold `Shift`, `Ctrl`, or `Alt` while dragging to reveal an interactive zone overlay with live target preview and `Esc` / release-outside cancellation hint.
- **Customization:** Uses the live **Windows DWM Accent Color** (`auto`) with fallback for overly dark shades, or choose from **12 preset swatches**, adjustable opacity (15%–85%), and per-group zone toggles.

---

### 3. Titlebar Monitor Transfer Button

- **Non-Activating Caption Overlay:** Attaches a compact translucent transfer button next to the active window's standard caption buttons via `SetWinEventHook`—**zero DLL injection**.
- **Orientation-Aware Adaptation:**
  - Maximized windows are re-maximized on the target monitor.
  - When moving between **landscape ↔ portrait** displays, oversized windows are neatly scaled into the target work area with comfortable padding and centered.
- **Exclusions:** Automatically hides in fullscreen games and system windows, plus right-click to exclude any app immediately (editable in Settings).

---

### 4. Per-Preset Audio, Actions & Auto-Restore

- **Native Audio Output Switching:** Switches the Windows default playback device (speakers, headphones, monitor audio) per preset via Core Audio COM (`IMMDeviceEnumerator` + `IPolicyConfig`, `eConsole` & `eMultimedia` roles).
- **Preset Actions:** Automatically open `http://`/`https://` URLs or launch auxiliary scripts/programs with arguments when activating a preset.
- **Restore Last Preset & Display Trigger:** Includes a tray menu action to restore the last applied preset and optional automatic re-apply when monitors connect/disconnect (`DisplaySettingsChanged` with 1.5s debounce).

---

## Under the Hood & Architecture

<div align="center">
  <img src="docs/assets/architecture-diagram.png" alt="DeskCast Architecture" width="880" />
</div>

- **Pixel-Accurate DWM Compensation:** Accounts for invisible `DWMWA_EXTENDED_FRAME_BOUNDS` borders and the 1 px translucent outer frame on Windows 10 (including the top edge of unfocused `WS_CAPTION | WS_THICKFRAME` windows) so snapped windows sit flush with zero gaps.
- **Per-Monitor DPI Aware v2:** Two-pass `SetWindowPos` positioning when moving windows across displays with different scaling factors (e.g., 100% ↔ 125% / 150%).
- **Safety & Isolation:**
  - Zero DLL injection—uses standard Win32/COM APIs isolated in `Core/Native/`.
  - Graceful UIPI handling (elevated windows are safely skipped with notification) and hung-window protection (`IsHungAppWindow` / `SendMessageTimeoutW`).
- **100% Offline & Private:** Zero telemetry; all presets and settings live locally in `%AppData%\DeskCast\` as readable JSON.

---

## Build & Tests

```powershell
# Run all 105 xUnit tests (Debug or Release)
dotnet test DeskCast.sln -c Release

# Build single-file Release binary (publish\DeskCast.exe)
.\build-release.ps1
```

### Known Limitations

- Windows belonging to elevated (Administrator) processes are skipped safely due to Windows UIPI when DeskCast runs as a standard user.
- For UWP apps that already have another window open with the same `AppUserModelId`, capturing the new window is bounded by `LaunchTimeoutMs` (default 10s).
- Command-line inspection from PEB is skipped for 32-bit (WoW64) browser processes; matching falls back to window title, `IsPrivateWindow`, and order.

---

## License

MIT © [Artem Efimenko (owl-builds)](LICENSE)
