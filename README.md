<img src="docs/icon/source.png" width="76" align="right" alt="" />

# VitalsCPU

**English** · [Português (BR)](README.pt-BR.md)

A click-through overlay for Windows that shows what your machine is doing right now — CPU,
memory, temperature, and the three heaviest processes for CPU and for memory — and keeps a
day's history small enough to paste into a conversation with an AI and ask what ate your day.

![The card layout over a desktop](docs/images/card.png)

It never takes focus and never appears in Alt+Tab. Drag it anywhere, or turn on
`clickThrough` and it becomes invisible to the mouse entirely — see
[Click-through, and what it costs](#click-through-and-what-it-costs).

## Two layouts

**`card`** — a small translucent panel, about 196 × 147 px at normal size, with all six readings
and a 60-sample sparkline under the CPU figure. The size setting takes it to 167 × 125 px
(compact) or 245 × 184 px (large).

**`strip`** — one line for the top edge of the screen, about 22 px tall, with the three
headline numbers and the CPU top list inline.

![The strip layout](docs/images/strip.png)

Amber means a value crossed its configured threshold, and that number also pulses — slowly,
not a strobe — because colour alone is easy to miss in the corner of your eye. Nothing else
in the widget is amber and nothing else moves; that is the whole point of it.

## Install

Portable. Download `VitalsCPU-win-x64.zip` (about 70 MB) from the
[releases](https://github.com/Danrrodrigues/VitalsCPU/releases), unzip it anywhere, run
`VitalsCPU.exe`. It is a single self-contained executable — no .NET runtime to install, no
installer, no registry writes unless you turn on "Start with Windows".

The unzipped exe is around 170 MB, because it carries the whole .NET runtime and WPF. It is
deliberately *not* compressed in place: an in-place compressed single file has to decompress
itself into RAM at launch, which measured at **+75 MB of private memory, permanently** — a
bad trade for a widget that exists to tell you what is eating your memory. The zip handles
compression for the download; the file on disk stays memory-mapped.

If you already have the .NET 10 Desktop Runtime and would rather have a ~5 MB executable,
build framework-dependent instead:

```powershell
dotnet publish src/VitalsCPU -c Release -r win-x64 --no-self-contained -o publish
```

### The one dialog

On the run where there is no settings file yet — a first launch, or a fresh unzip — it asks
two questions and never asks again:

![The first-run dialog](docs/images/welcome.png)

Both boxes start unchecked, because a pre-ticked box in a dialog that exists to ask is not
asking. Both are in Settings and in the tray afterwards either way. Nothing else about this
app is a prompt: no installer, no update nag, no elevation request.

To uninstall: click the **×** on the widget (or Exit from the tray) and delete the folder.
Settings and history live in `%LOCALAPPDATA%\VitalsCPU\` and can go with it. "Start with
Windows" leaves one value under `HKCU\…\Run` and the Start-menu entry leaves one `.lnk` in
`%APPDATA%\Microsoft\Windows\Start Menu\Programs` — untick both before deleting the folder,
or delete them by hand.

### Build from source

```powershell
git clone https://github.com/Danrrodrigues/VitalsCPU
cd VitalsCPU
./scripts/selfcheck.ps1            # the whole test suite
dotnet publish src/VitalsCPU -c Release -r win-x64 --self-contained -o publish
```

Requires the .NET 10 SDK. Windows 10 1809+ or Windows 11, x64.

## Why temperature often shows `—`, and how to fix it

**This is a Windows limitation, not a bug in this app.** Windows does not expose CPU
temperature to ordinary programs. Everything else here — CPU, memory, the process lists —
needs no privileges at all and always works.

**First thing to try: run the exe as administrator.** Both ways of reading a temperature
need it. VitalsCPU will never ask for elevation itself and never prompts; when it has no
reading it shows `—` and writes one line saying why to
`%LOCALAPPDATA%\VitalsCPU\vitalscpu.log`.

Two sources are tried, in this order:

1. **[LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)'s
   kernel driver** — the better reading, because it is the package sensor on the CPU die
   itself. It is also the one that most often cannot load: it needs administrator, some
   **game anti-cheat** systems treat it as suspicious, and on **Windows 11 with Memory
   Integrity (HVCI) enabled it is refused outright** — the driver is on Microsoft's
   vulnerable-driver blocklist.
2. **The ACPI thermal zone**, over WMI — no driver at all, so HVCI is irrelevant to it. Needs
   administrator like any `root\WMI` query. Most laptops publish a zone; many desktops
   publish none. It measures where the board put a thermistor rather than the die, so expect
   it to read a degree or two off what a dedicated tool reports.

   **A zone is only believed once it has been seen to change.** Publishing a zone and
   measuring something are different things: a VM answers a flat 0 °C, and a laptop this was
   tested on answered a flat 95.1 °C through 176 consecutive windows while its CPU wandered
   between 7% and 30% — a trip point, not a temperature. Nothing in a single reading tells
   you which one you have. So this source shows `—` until its number first moves, and stays
   at `—` forever on a machine whose zone is decorative.

So in practice:

| Your situation | What to do |
|---|---|
| Running unelevated | Run as administrator. Often that is the whole fix. |
| Elevated, Memory Integrity **on**, laptop | The ACPI zone may cover it. Give it a minute — the first reading is withheld until the number moves. |
| Elevated, still `—` after a few minutes | Your machine has no thermal zone, or has one that reports a constant. Turning Memory Integrity off (Windows Security → Device security → Core isolation, then reboot) lets the driver load. That is a real reduction in your machine's security — your call, not a recommendation. |

Check what your machine actually has, from an elevated PowerShell:

```powershell
Get-CimInstance -Namespace root/WMI -ClassName MSAcpi_ThermalZoneTemperature |
  ForEach-Object { "{0} => {1:N1} C" -f $_.InstanceName, ($_.CurrentTemperature/10 - 273.15) }
```

A number means source 2 will work for you. `Not supported` means it will not.

### Starting elevated every time

`startWithWindows` writes to `HKCU\…\Run`, which cannot elevate — that is a Windows rule, not
a choice made here. For a widget that starts elevated at logon without a UAC prompt each
time, use a scheduled task instead:

```powershell
schtasks /create /tn VitalsCPU /sc onlogon /rl highest /tr "C:\path\to\VitalsCPU.exe" /f
```

## History and the daily digest

Two files, in `%LOCALAPPDATA%\VitalsCPU\logs\`.

**`samples-YYYY-MM-DD.jsonl`** — the raw layer. One JSON object per 15-second window, not per
sample, at roughly 1.5 MB a day. The first line of each file is a header describing the
machine, so the file explains itself to whatever reads it next:

```json
{"h":1,"totalGb":31.8,"cores":12,"tz":"-03:00","app":"0.1.0","note":"cpu/mem in % of the whole machine; temp in C; cpuTop in %; memTop in GB; one record per rollup window"}
{"t":"2026-11-28T19:47:56-03:00","cpu":{"avg":26.7,"max":44.4},"mem":{"avg":94.1,"max":94.4,"usedGb":30.06},"temp":null,"cpuTop":[["node",8.7],["chrome",3.8]],"memTop":[["node",14.27],["chrome",5.58]]}
```

**`daily-YYYY-MM-DD.md`** — the point of the whole thing. A few KB of Markdown, written at
midnight for the day that ended, or on demand. **This is the file to paste into a chat with
an AI.** It is deliberately kept under 4 KB so it fits in a message without being truncated
or costing a fortune in tokens:

```markdown
# VitalsCPU — 2026-11-28

Units: cpu-s is core-seconds of CPU time (comparable to Task Manager); % is share of the whole machine; GB is GiB.
Machine: 12 cores, 31.8 GB RAM. Measured 0.8 min in 3 windows of 16.0 s.

CPU  avg 29.7%  p95 35.0%  max 63.1%
MEM  avg 95.1%  max 96.9%  peak 30.8 GB
TEMP unavailable

## Heaviest by CPU

| process | cpu-s | % | peak% | min |
|---|---|---|---|---|
| node | 67 | 11.6 | 17.6 | 0.8 |
| chrome | 27 | 4.8 | 6.7 | 0.8 |
```

The CPU table ranks by **core-seconds consumed**, not by average percentage. A process pinned
at 100% for two minutes beats one drifting at 3% for eight hours on the question "what cost
me the most", and an average of samples gets that backwards. Both columns are there.

Generate one yourself at any time:

```powershell
VitalsCPU.exe --digest              # today
VitalsCPU.exe --digest 2026-11-27   # a specific day
```

Files older than `retentionDays` (30 by default) are deleted automatically.

## Configuration

Two buttons sit in the overlay's top-right corner, faint until you point at them: a **gear**
that opens the settings window (also **Settings…** in the tray) and an **×** that quits.
Closing is a real quit, not a hide — hiding is in the tray, and the day's history is written
out before the process goes, so nothing is lost either way.

![The settings window](docs/images/settings.png)

Changes apply as you make them — there is no OK button, because the overlay is right there
and shows you the result. The same settings live in `%LOCALAPPDATA%\VitalsCPU\config.json`,
which is re-read about a second after you save it, so you can edit it by hand instead.

**Just drag it.** Grab it anywhere and move it; it re-anchors to whichever corner it lands
nearest, so the position survives a resolution change or an unplugged monitor instead of
being remembered as raw coordinates that stop meaning anything. Drag it onto another display
and it stays there too.

### Click-through, and what it costs

The two cannot both be true. Windows asks "is this pixel solid?" *before* it delivers a
click, so a surface that can be grabbed is a surface that swallows clicks — there is no
passing one through after the fact.

- **`clickThrough: false`** (the default) — a plain drag moves the widget from anywhere.
  Clicks on it do not reach the window underneath.
- **`clickThrough: true`** — the widget is invisible to the mouse, exactly like an overlay
  should be: click straight through it. Moving it then means dragging its **top edge** (the
  band the buttons sit in) or **holding Alt** and dragging from anywhere.

Either way the gear and the × stay clickable, and even the gap between them follows the
rule you picked.

| Key | Default | What it does |
|---|---|---|
| `layout` | `"card"` | `"card"` or `"strip"` |
| `scale` | `"normal"` | `"compact"`, `"normal"` or `"large"` — 0.85× / 1× / 1.25× over the whole widget |
| `opacity` | `0.85` | 0.1–1.0; real transparency — at 1.0 it is solid, at 0.2 you read the desktop through it |
| `monitor` | `0` | index into your displays; falls back to primary if it is gone |
| `corner` | `"topRight"` | `topLeft`, `top`, `topRight`, `bottomLeft`, `bottomRight` |
| `clickThrough` | `false` | true = clicks pass through and you drag by the top edge or with Alt; false = drag from anywhere |
| `offset` | `{x:16, y:16}` | pixels in from that corner; dragging the widget rewrites this and `corner` |
| `sampleIntervalMs` | `1000` | 250–5000 |
| `topCount` | `3` | 1–10 rows per list |
| `groupByName` | `true` | sums all of Chrome's processes into one row |
| `smoothingAlpha` | `0.3` | 0.05–1.0; lower means a calmer, slower top list |
| `modules` | all `true` | hide CPU, memory or temperature individually |
| `thresholds` | `85 / 85 / 80` | where a number turns amber |
| `logging` | on, 15 s, 30 days | recording, window length, retention |
| `startWithWindows` | `false` | writes one value under HKCU\…\Run |

The Start-menu entry is deliberately **not** in this table: it is a `.lnk` on disk, so the
file's presence is the setting. It lives in Settings and in the tray, and config.json never
hears about it.

A broken or hand-mangled config falls back to defaults instead of failing to start, and
out-of-range values are clamped rather than rejected.

Hiding the overlay from the tray does **not** stop recording. A clean screen while you work
is exactly when you still want the day measured. `logging.enabled` is the off switch.

## What it costs

Measured on the development machine — a 12-core box with 31.8 GB of RAM running about 410
processes — in a Release build, with process startup excluded:

| | Measured | Budget |
|---|---|---|
| CPU, steady state | **0.2–0.3% of the machine** (about 2.4% of one core) | 0.5% |
| Working set | **57 MB after startup, settling near 82 MB** | 80 MB |
| Private memory | **~90 MB** | — |
| One full sample | **~9 ms median** | 15 ms |

Notes, because round numbers hide things:

- **Startup is the expensive part.** The first minute runs at about 1.8% of the machine —
  JIT, XAML parsing, the sensor-driver probe. It settles to a fifth of that. Five seconds
  in, the app releases its startup pages back to the system, which is what takes the working
  set from 160 MB to 57 MB; it then drifts back to the low 80s as the pages it genuinely
  needs are faulted back. Over a ten-minute window it does not grow after that.
- **About 6.5 ms of each sample is `NtQuerySystemInformation` itself.** The kernel walks
  every process *and every thread* to build that table; nothing on the calling side changes
  it, and a machine with fewer processes pays proportionally less.
- **The 5 ms-per-sample figure in the design doc was a guess made before measuring**, as was
  the 80 MB. The per-sample budget was re-derived from measurement at 15 ms. The memory
  figure lands right at its budget rather than comfortably under it.

These are measurements from one machine, not promises about yours.

## Known limitations

- **A game in exclusive fullscreen covers any overlay.** This is how Windows works and no
  overlay avoids it. Borderless-windowed mode is fine.
- **Another always-on-top window can end up above this one.** The usual workaround is a timer
  that keeps re-asserting topmost; that was left out deliberately rather than burning a wake-up
  every few seconds to fight a rare case.
- **Memory per process is working set**, which reads slightly higher than Task Manager's
  "private working set" column.
- x64 only. No ARM64 build yet.

## Testing

There is no test project. The assertion harness is compiled into the executable:

```powershell
./scripts/selfcheck.ps1           # ~195 checks, exits non-zero on failure
```

It covers the CPU delta arithmetic, per-process attribution and grouping, EMA smoothing,
the pick rule for both temperature sources, the log rollup and retention, the digest aggregation including its 4 KB
ceiling, config clamping, window placement and the gear's hit area — plus the awkward cases:
a corrupt config, a process that exits between two samples, a recycled PID, a refused sensor
driver, a JSONL line torn in half by a power loss, and a monitor that was unplugged.

The sampling-cost check is asserted in **microseconds per process** rather than milliseconds
per sample. The cost is dominated by the kernel walking the process table, so a machine
running 500 processes inherently pays twice what one running 250 does, and a fixed
millisecond budget would really just record how busy the author's machine was that day.

(`selfcheck.ps1` exists because `VitalsCPU.exe --selfcheck` is a GUI-subsystem binary: a
shell neither waits for it nor captures its output. The script handles that.)

## Licence

MIT — see [LICENSE](LICENSE).

Temperature readings come from
[LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor),
which is licensed under the **MPL-2.0** and used here as an unmodified dependency.

The icon was generated with OpenAI's image model from the prompt kept in
[`docs/icon/prompt.txt`](docs/icon/prompt.txt), then turned into a multi-size `.ico` by
[`scripts/make-icon.py`](scripts/make-icon.py) — which is also the only step that makes its
corners transparent.


