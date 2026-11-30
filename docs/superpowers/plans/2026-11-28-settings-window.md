# VitalsCPU Settings Window Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A clickable gear on the overlay that opens a settings window, plus a compact/normal/large size setting — without giving up the click-through that makes the overlay unobtrusive.

**Architecture:** The overlay stops using `WS_EX_TRANSPARENT` and instead answers `WM_NCHITTEST` itself, returning `HTTRANSPARENT` everywhere except the gear's rectangle. Size is one scale factor applied as a `LayoutTransform` over the whole layout, so neither layout needs redesigning. The settings window is an ordinary WPF window that writes `config.json` on every change and lets the existing file watcher apply it — the same path the tray already uses.

**Tech Stack:** Unchanged — C# / .NET 10, WPF, Win32 interop.

**Spec:** the short design agreed in conversation on 2026-11-28, recorded here:
- `scale` = `compact` | `normal` | `large` → 0.85 / 1.0 / 1.25 via LayoutTransform; card lands at ~167 / 196 / 245 px wide.
- Gear 14 px at the card's top-right corner and the strip's right end, **always visible at 30% opacity**, brightening to 100% on hover.
- Settings window covers scale, layout, opacity, corner, monitor, interval, modules, thresholds, logging. No OK/Cancel — every change applies live.
- The tray gains a "Settings…" item and keeps everything it already has.

## Global Constraints

Everything in `2026-11-28-vitalscpu.md`'s Global Constraints still applies. Additionally:

- **Click-through survives everywhere except the gear's own rectangle.** `WS_EX_NOACTIVATE` and `WS_EX_TOOLWINDOW` stay on the overlay, so it still never takes focus and never appears in Alt+Tab.
- **The settings window is a normal window.** It may take focus and appear in Alt+Tab while open; that is correct for a window with controls in it.
- **No git operations** — this session is forbidden from committing. Where a step says commit, record the message instead.
- Verification remains `./scripts/selfcheck.ps1`.

## Review Focus

1. **The gear's hotspot must follow the window.** It is computed from the live window size, not a constant — a scale change or a layout swap resizes the card, and a stale hotspot means clicking the gear does nothing while some empty pixel elsewhere swallows clicks. → Task B.
2. **`WM_NCHITTEST` arrives in physical screen pixels; WPF lays out in DIPs.** On a 125% or 150% display an unconverted hotspot lands in the wrong place entirely. → Task B.
3. **Opening settings from the gear and from the tray must not stack two windows.** → Task C.
4. **The settings window writes on every slider tick, and the watcher reads back.** The window must not be re-bound from a reload while the user is dragging, or the control fights the hand holding it. → Task C.
5. **`scale` is user-editable text like every other key** — an unknown value must fall back rather than throwing or rendering a zero-sized window. → Task A.

---

### Task A: The scale setting

**Files:**
- Modify: `src/VitalsCPU/Config.cs`, `src/VitalsCPU/OverlayWindow.xaml.cs`, `src/VitalsCPU/SelfCheck.cs`

**Interfaces:**
- Consumes: `Config`, `ConfigStore.Normalize`.
- Produces: `Config.Scale` (string, default `"normal"`); `static double ConfigStore.ScaleFactor(string scale)`.

- [ ] **Step 1: Write the failing test**

```csharp
Check.Near(1.0, ConfigStore.ScaleFactor("normal"), 1e-9, "normal is unscaled");
Check.Near(0.85, ConfigStore.ScaleFactor("compact"), 1e-9, "compact");
Check.Near(1.25, ConfigStore.ScaleFactor("large"), 1e-9, "large");
Check.Near(1.0, ConfigStore.ScaleFactor("enormous"), 1e-9, "an unknown scale renders at 1x, never 0x");
Check.Equal("normal", new Config().Scale, "default scale");
Check.Equal("normal", ConfigStore.Normalize(new Config { Scale = "enormous" }).Scale, "unknown scale falls back");
Check.Equal("compact", ConfigStore.Normalize(new Config { Scale = "COMPACT" }).Scale, "scale matching ignores case");
```

- [ ] **Step 2: Run to verify it fails** — `./scripts/selfcheck.ps1`, expect CS1061/CS0103 on `Scale`/`ScaleFactor`.

- [ ] **Step 3: Implement**

Add `Scale` to `Config` with `"normal"`, add `"compact"/"normal"/"large"` to the `Pick` list in `Normalize`, and `ScaleFactor` returning 0.85 / 1.0 / 1.25 with 1.0 as the fallback. In `OverlayWindow.Apply`, set `Host.LayoutTransform = new ScaleTransform(f, f)` and leave `SizeToContent` to resize the window around it.

- [ ] **Step 4: Run to verify it passes** — expect PASS.

- [ ] **Step 5: Verify by eye** — run at each of the three scales and confirm the card stays in its corner and the text stays sharp.

- [ ] **Step 6: Commit** — `feat: compact / normal / large overlay scale` (record only; git forbidden).

---

### Task B: Hit-testing and the gear

**Files:**
- Create: `src/VitalsCPU/Interop/HitTest.cs`
- Modify: `src/VitalsCPU/Interop/WindowChrome.cs`, `src/VitalsCPU/OverlayWindow.xaml(.cs)`, `src/VitalsCPU/Views/CardLayout.xaml`, `src/VitalsCPU/Views/StripLayout.xaml`, `src/VitalsCPU/SelfCheck.cs`

**Interfaces:**
- Consumes: `WindowChrome`.
- Produces: `static class HitTest` with `bool IsOnGear(double xDip, double yDip, double widthDip, double heightDip, double gearDip)`; `WindowChrome.MakeClickThrough` no longer sets `WS_EX_TRANSPARENT`; `OverlayWindow.GearClicked` event.

- [ ] **Step 1: Write the failing test**

```csharp
// gear is a 20 dip square inset 4 dip from the top-right corner of a 196x147 card
Check.That(HitTest.IsOnGear(186, 10, 196, 147, 20), "dead centre of the gear");
Check.That(HitTest.IsOnGear(176, 4, 196, 147, 20), "the gear's top-left corner is on it");
Check.That(!HitTest.IsOnGear(100, 70, 196, 147, 20), "the middle of the card is not the gear");
Check.That(!HitTest.IsOnGear(170, 10, 196, 147, 20), "just left of the gear is not the gear");
Check.That(!HitTest.IsOnGear(186, 40, 196, 147, 20), "below the gear is not the gear");
Check.That(HitTest.IsOnGear(410, 11, 420, 22, 20), "the strip puts it at the right end too");
// Review Focus 1 — the hotspot is derived from the live size, so a scaled window moves it
Check.That(HitTest.IsOnGear(235, 10, 245, 184, 20), "a large-scale card has its gear further right");
Check.That(!HitTest.IsOnGear(186, 10, 245, 184, 20), "the normal-scale position is not the gear once scaled up");
```

- [ ] **Step 2: Run to verify it fails** — expect CS0103 on `HitTest`.

- [ ] **Step 3: Implement the hit-test and the chrome change**

`IsOnGear` is pure rectangle arithmetic: the gear occupies `[width - gear - 4, width - 4) × [4, 4 + gear)`.

In `WindowChrome.MakeClickThrough`, drop `WS_EX_TRANSPARENT` and keep `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`. In `OverlayWindow`, add an `HwndSource` hook for `WM_NCHITTEST` (0x0084): convert `lParam`'s screen pixels to client DIPs (`PointFromScreen`, which handles DPI — Review Focus 2), return `HTCLIENT` (1) when `IsOnGear`, `HTTRANSPARENT` (-1) otherwise, and mark the message handled. Handle `WM_LBUTTONUP` on the gear by raising `GearClicked`.

- [ ] **Step 4: Run to verify it passes** — expect PASS.

- [ ] **Step 5: Add the gear to both layouts**

A 20 dip `Border` (hit area) containing a 14 dip gear `Path`, `Opacity="0.3"`, rising to 1.0 on `IsMouseOver` via a trigger. Top-right of the card, right end of the strip. It uses `{StaticResource InkDim}`, never the accent — the accent means "past a threshold" and nothing else.

- [ ] **Step 6: Verify by hand — this is the whole point of the task**

Confirm and record: clicking the middle of the card still activates the window underneath; clicking the gear does not; the overlay still does not appear in Alt+Tab; typing focus is never stolen.

- [ ] **Step 7: Commit** — `feat: clickable gear without losing click-through` (record only).

---

### Task C: The settings window

**Files:**
- Create: `src/VitalsCPU/Views/SettingsWindow.xaml(.cs)`
- Modify: `src/VitalsCPU/App.xaml.cs`, `src/VitalsCPU/Tray.cs`, `src/VitalsCPU/SelfCheck.cs`

**Interfaces:**
- Consumes: `Config`, `ConfigStore`, `OverlayWindow.GearClicked`.
- Produces: `SettingsWindow` with `static SettingsWindow Open(Func<Config> current, Action<Config> save)` returning the single live instance.

- [ ] **Step 1: Write the failing test**

```csharp
// Review Focus 3 — one window, however it is opened
var first = SettingsWindow.Open(() => new Config(), _ => { });
var second = SettingsWindow.Open(() => new Config(), _ => { });
Check.That(ReferenceEquals(first, second), "opening settings twice reuses the one window");
first.Close();
var third = SettingsWindow.Open(() => new Config(), _ => { });
Check.That(!ReferenceEquals(first, third), "after closing, opening builds a fresh window");
third.Close();
```

- [ ] **Step 2: Run to verify it fails** — expect CS0103 on `SettingsWindow`.

- [ ] **Step 3: Implement**

A static field holds the live instance; `Open` shows and activates it if it exists, otherwise builds one and clears the field on `Closed`.

Controls, one row each: scale (three radio buttons), layout (two radio buttons), opacity (slider 0.1–1.0), corner (combo), monitor (combo built from `Screen.AllScreens`), interval (combo 500/1000/2000/5000), modules (three checkboxes), thresholds (three numeric boxes), logging enabled + retention days. Each change calls `save`, which is `ConfigStore.Save` — the existing watcher applies it to the overlay within ~300 ms, so the user sees the result live.

Review Focus 4: the window reads the config **once**, when it opens, into its own instance; it never re-reads on a watcher reload. Otherwise a save would bounce back and reset the slider under the user's finger.

- [ ] **Step 4: Run to verify it passes** — expect PASS.

- [ ] **Step 5: Wire it up**

`App` subscribes to `OverlayWindow.GearClicked` and adds a `Settings…` item to the tray, both calling `SettingsWindow.Open`.

- [ ] **Step 6: Verify by hand**

Open from the gear and from the tray; confirm one window; drag the opacity slider and watch the overlay follow without the slider jumping back; switch scale and layout and watch the card change; close and reopen.

- [ ] **Step 7: Update the README** — the config table gains `scale`, and the configuration section mentions the gear and the window.

- [ ] **Step 8: Commit** — `feat: settings window` (record only).
