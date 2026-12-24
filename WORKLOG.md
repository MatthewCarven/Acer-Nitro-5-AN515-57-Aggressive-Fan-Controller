# Fan Controller — worklog

## 2026-12-12 — Feasibility: how NitroSense drives the fans

**Machine:** Acer Nitro AN515-57 (Nitro 5), BIOS V1.20 (2023-07-06), i9-11900H,
RTX 3070 Laptop GPU. NitroSense 3.1.3056 (Store app), plus
`C:\Program Files\Acer\NitroSense Service` (`PSSvc.exe` runs as the "Predator
Service", and `PSAdminAgent.exe` is also running).

**How it works:** NitroSense never talks to the fan hardware itself. It calls a
firmware WMI interface that the BIOS exposes through its ACPI WMI device:

- namespace `root\WMI`, class **`AcerGamingFunction`**, instance `ACPI\PNP0C14\APGe_0`
- Linux's `acer-wmi` driver uses the same interface, so its source is a
  reference for the encodings.
- It needs admin rights. The Code tab already runs elevated here, because UAC is off.

### Decoded, using read-only getters only

I checked every value against NitroSense's own screen. It was on Custom, with the
CPU fan at 4347 RPM and the GPU fan at 5172 RPM; the getters returned exactly those numbers.

**Readings:** `GetGamingSysInfo(gmInput)`. In the output, bits 0-7 are the status
(0 = OK) and bits 8-23 hold the value.

| gmInput | reading                          | seen                          |
|---------|----------------------------------|-------------------------------|
| 0x0101  | CPU temperature, °C              | 70-74                         |
| 0x0201  | CPU fan, RPM                     | 4347                          |
| 0x0301  | second temperature sensor, °C    | 79                            |
| 0x0601  | GPU fan, RPM                     | 5172-5263 (live, moves in steps) |
| 0x0A01  | GPU temperature                  | 0 (always, it seems). Use NVML / nvidia-smi instead (54) |
| 0x0000  | supported-sensor mask, bits 24-40 | 0x227 = sensors 1, 2, 3, 6, 10 |

The newer Linux encoding, `(sensor << 8) | 0x02`, returns nothing useful on this BIOS.
This BIOS uses the older `(sensor << 8) | 0x01` form.

**Fan mode:** `GetGamingFanBehavior(mask)`, where the mask is CPU = 0x1 and GPU = 0x8.
The output holds the modes shifted left by 8: the CPU mode is in bits 8-9 and the GPU
mode in bits 14-15. The values are 1 = auto, 2 = max and 3 = custom. Both fans read 3,
which matches NitroSense's "Custom".

**Fan speed:** `GetGamingFanSpeed(index)`, where the index is CPU = 1 and GPU = 4.
Bits 8-15 hold the percent: the CPU fan read 50 and the GPU fan 40. Indexes 2 and 8
return status 1, an error.

**Firmware curve:** `GetGamingFanTable()` returns 0. Nothing suggests the EC will run
a custom curve for us, so the curve has to live in our program.

### Setters: not tried yet

These encodings are inferred from the getters above and from Linux `acer-wmi`:

- `SetGamingFanBehavior(mask | modes << 16)`. In the modes word, the CPU mode is in
  bits 0-1 and the GPU mode in bits 6-7.
  - all auto: `0x410009`
  - all max: `0x820009`
  - all custom: `0xC30009`
- `SetGamingFanSpeed(index | percent << 8)`. For example, CPU at 60% is `0x3C01` and
  GPU at 70% is `0x4604`.

The getter and setter layouts agree with each other, and `0x410009` is the "fans
back to auto" value that the Linux Predator modules use, so I'm fairly confident.
The first write test should still be small and easy to undo:
read the state, set custom, set the CPU fan to a speed it can hear change, read it
back, then return everything to auto (`0x410009`).

### What our own controller would look like

- A loop every 1-2 s. It reads the CPU temperature (WMI 0x0101) and the GPU
  temperature (NVML), maps each one through a fan curve with hysteresis, and calls
  `SetGamingFanSpeed` only when the target changes.
- NitroSense's own "Custom" mode is one fixed percent per fan, with no curve. A curve
  driven by temperature is the real gain. It's also relevant that the CPU holds about
  92 °C under any real load and lowers its clock to stay there (see the notebook's
  2026-10-21 note), so earlier, harder fan ramps might buy back clock speed.
- Failsafes: return to auto (`0x410009`) on exit, crash, or loss of readings; keep a
  minimum fan speed whenever the temperature is high; and reapply settings after
  sleep/resume and after switching between AC and battery.
- Conflict: NitroSense's service may overwrite our settings. We need to find out
  whether leaving NitroSense on Custom is enough, or whether `PSSvc` has to be stopped
  while ours runs.

## 2026-12-12 — First write test: the setters work

Matthew approved it in chat. The script was `fan-write-test.ps1` in the session scratchpad,
with `finally` set to return both fans to auto. The baseline was what NitroSense had left:
both fans on custom, CPU 50%, GPU 40%, 4347 / 5172 RPM.

| step | call | status | result |
|---|---|---|---|
| all custom | `SetGamingFanBehavior(0xC30009)` | 0 | modes read 3 / 3 (already custom, so no visible change) |
| CPU 80% | `SetGamingFanSpeed(0x5001)` | 0 | readback 80%; CPU fan 4347 → **5000 RPM within 1 s**, held for 12 s; Matthew heard it ramp up |
| all auto | `SetGamingFanBehavior(0x410009)` | 0 | modes read 1 / 1; CPU fan dropped to 3191-3488 RPM, GPU fan to 4285 RPM |

What it showed:
- **The inferred setter encodings are right.** Mode and speed setters both work, and so does
  the auto failsafe value.
- **NitroSense didn't overwrite our setting during the 12 s window.** That's only 12 s, so it
  doesn't yet tell us about resume, a switch between AC and battery, or opening the app.
- **The speed percent stays stored after a switch to auto.** CPU still reads 80%, while the
  fan follows the firmware's own curve. If Matthew picks Custom in NitroSense again,
  check whether it re-sends its slider value (50%) or uses the stored 80%.
- **RPM isn't linear in percent.** 50% gave 4347 RPM and 80% gave 5000; the notebook has
  "max" at about 5,800. The full curve still needs mapping.
- **The CPU temperature reading is very noisy.** At steady load it jumped 72 → 89 → 76 °C
  from one second to the next. The control loop needs smoothing (an EMA, or the max over a
  few seconds) plus hysteresis, or the fans will hunt.
- The GPU fan's speed setter (index 4) hasn't been exercised yet; only its mode was set.

## 2026-12-12 — Speed sweep, both fans, 100% → 0%

Matthew approved it in chat. The script was `fan-sweep.ps1` in the session scratchpad. It
set both fans to custom, then stepped both down 10% at a time, holding each step for 8
samples (about 1 s each). The RPM below is the median of each step's last 4 samples. A heat
guard would abort the sweep and return the fans to auto if the CPU read ≥ 95 °C, read
≥ 90 °C three times in a row, or the GPU read ≥ 87 °C. It never tripped. Every sample is in
`data/fan-sweep-2026-12-12.csv`.

| % | CPU RPM | GPU RPM |
|---|---|---|
| 100 | 5660 | 6666 |
| 90 | 5454 | 6122 |
| 80 | 5263 | 5882 |
| 70 | 5084 | 5769 |
| 60 | 5084 | 5454 |
| 50 | 4687 | 5263 |
| 40 | 4477 | 5000 |
| 30 | 4225 | 4838 |
| 20 | 3947 | 4545 |
| 10 | 3703 | 4347 |
| 0 | 3448 | 4109 |

Every set call returned status 0, and every readback matched the value set. **The GPU fan's
speed setter (index 4) works.**

What it showed:
- **Even 0% doesn't stop the fans.** The firmware keeps a floor: about 3450 RPM for the CPU
  fan and about 4100 for the GPU fan, at today's 70-77 °C. Custom mode only gives a fairly
  narrow band, about 3450-5660 RPM for the CPU fan and 4100-6670 for the GPU fan. Across
  it, speed rises roughly linearly, about 22 and 25 RPM per percent.
- **At 0%, the fans may simply be following the auto curve.** Auto, just before and just
  after the sweep, read 3448 / 4109: the same as the 0% step. But auto went as low as
  3191 RPM on the CPU fan after the first test. So 0% is either a fixed floor or the firmware
  falling back to its own curve. Telling them apart needs a cool machine, or one under load.
- **The same percent gives different RPM depending on where the fan came from.** At 80%,
  the CPU fan held 5000 RPM after ramping up from 50% in the first test, but 5263 after
  stepping down from 90% here. Treat the percent as a setting, not an exact RPM target.
- **RPM readings come in steps** (5660, 5454, 5263, 5084 …), so 60% and 70% can read
  the same.
- Temperatures barely moved over 8 s steps at this light load. The CPU spikes (up to 89 °C)
  came from the load, not from the fan setting.

## 2026-12-12 — Correction: the sweep's bottom isn't the fans' real minimum

Matthew says he has heard the laptop quieter than the sweep's 10% level, and today is a hot
day. A read-only check straight after the sweep: on auto, the fans sit at exactly
**3448 / 4109 RPM** (CPU 73-89 °C at 1-22% load, second sensor 81-83 °C), the same as the
sweep's 0% step. It's too neat that both fans' even trends land on the auto speed at 0%.
More likely, custom mode's bottom is tied to the firmware's auto curve, so on a cooler day
both fans go lower than the sweep shows. In chat I overstated it ("even 0% doesn't stop
the fans; the firmware keeps a floor"); the table's bottom rows are only today's numbers.

Three possible explanations, and how to tell them apart:
- **H1:** the percent scales from the current auto speed up to max.
- **H2:** custom speed = the higher of a fixed mapping and the auto curve, so auto works as a floor.
- **H3:** a fixed mapping, and today's match was chance.

The test: repeat 0 / 10 / 20% while auto runs at a different speed, either under CPU load
(auto faster) or from a cold start (auto slower). Under H3, 0% and 10% stay at 3448 / 3703.
Under H1 and H2 they move with auto. H1 and H2 part at 10-20%: H1 rises above auto, while H2
stays at auto until the fixed mapping passes it.

What this means for the design either way: the controller's bottom step should hand control
back to auto (mode 1) rather than set custom 0%, so it's never louder than Acer's own at low
temperatures.

## 2026-12-12 — First C# version: engine, fanctl, tests

Matthew picked C# and said it's fine to split the work into steps. This step covers the engine,
a command-line tool and tests. The tray app and start at logon are later steps (TODO.md).
The project layout follows CopyMaster: `FanController.slnx`, `src/FanController.Core`,
`src/FanController.Cli` (`fanctl.exe`, with a requireAdministrator manifest), and
`tests/FanController.Core.Tests` (xUnit). It targets net10.0-windows. The NuGet packages
(System.Management 10.0.0, xunit 2.9.3) were already cached.

- **Hardware/**: `AcerEncoding` holds the bit layouts as pure functions, tested against every
  value the laptop gave or accepted today. `AcerGamingWmi` makes the WMI calls through
  System.Management and checks each status byte. `NvmlGpuTemperature` reads the GPU over
  P/Invoke to `nvml.dll`. `DryRunFanHardware` reads for real but only pretends to write.
- **Control/**: `FanCurve` (straight lines between points, null below the first point, which
  means auto), `TemperatureFilter` (a median of N readings, then exponential smoothing),
  `FanPolicy` (the highest percent its rules ask for, plus hysteresis), and `FanControlLoop`
  (one tick: read, filter, decide, then write only what differs from what the firmware
  reports; it notices changes made by something else; any failure means auto).
- **Config/**: `FanConfig` is JSON with comments, and unknown keys are refused. The default
  curves start at 80 °C (CPU) and 70 °C (GPU), so idle is left to auto.

**Found in the first dry run:** starting fanctl heats the CPU sensor itself, to 85 °C raw
against 69 a second earlier, for about 2 s. Smoothing took the first reading as its starting
point, so a live run would have spun both fans to custom 65% / 40% for about 5 s. The fix was
a median-of-5 stage ahead of the smoothing, with smoothing starting from the first full
median and no fan writes until then. The second dry run filled its window over 4 readings,
ignored a 74 °C spike, and kept both fans on auto at 65 °C.

**Checks:** 76 tests pass. I planted six bugs one at a time: hysteresis ignored, writing
every tick, a fail-safe that repeats itself, misread GPU mode bits, smoothing starting from
the raw reading, and a curve starting one point late. Every one made tests fail. `status` and
two dry runs against the real firmware wrote nothing. **No live `run` has been done yet**:
it needs Matthew's OK, and needs some load, or the defaults just leave everything on auto.

Also seen: the firmware's second sensor (0x0301) runs well above the CPU at idle (83-87 °C
against 63-69 °C). It may sit near the VRM or the charger. Nothing uses it by default.

## 2026-12-12 — First live `fanctl run`, under CPU load

Matthew approved it in chat. `fanctl run --seconds 100` used the default config. A Python
load (`cpu_load.py` in the session scratchpad) kept all 16 threads busy from about 10 s to
about 60 s, and each worker stopped itself at a deadline. The full output is in
`data/live-run-2026-12-12.log`.

| time | raw CPU | smoothed | CPU fan | GPU fan |
|---|---|---|---|---|
| 08:07:37 | 59 | 60.0 | auto, 2631 rpm | auto, 3157 rpm |
| 08:07:45 | **90** (load starts) | 59.8 (median holds) | auto | auto |
| 08:07:49 | 92 | 80.7 | **43%** | auto |
| 08:07:55 | 92 | 90.1 | 100%, 5172 rpm | 80%, 5769 rpm |
| 08:07:57 → 08:08:33 | 92 | 90.7 → 92.0 | 100%, 5660 rpm | 80%, 6000-6122 rpm |
| 08:08:35 | **63** (load ends) | 92.0 (median holds) | 100% | 80% |
| 08:08:37 | 62 | 80.8 | 64% | auto |
| 08:08:38 | 62 | 75.4 | auto, 4761 rpm (coasting down) | auto |
| 08:09:12 | 59 | 59.0 | auto, 2654 rpm | auto, 3157 rpm |
| 08:09:13 | | | released to auto, status 0 | |

What it showed:
- **It works end to end.** The curve took over 4 s after the load began: 2 s in the median,
  then smoothing up to 80 °C. Both fans were at their curve maximum 10 s after the load
  began, and every write went through. The fans themselves take about 3-5 s to spin up.
- **Under full load the CPU sat at 92 °C, even with both fans at maximum.** That's the same
  92 the notebook recorded on auto in October. The CPU gives up clock speed to hold 92 °C,
  so **temperature can't show whether more fan helps; clock speed can.** The real test is
  the same load on auto and on fanctl, comparing `% Processor Performance`.
- **The fans slowed down fast.** From the end of the load, the CPU fan went 100% → 64% →
  auto in 3 s, and the GPU fan went to auto after 2 s. The die cools from 92 to 62 °C within
  a second, so a 4 °C hysteresis hardly delays anything. Bursty loads, such as games, may
  make the fans swing between auto and 100%. A hold time (keep the speed for N seconds after
  the curve asks for less) would be the fix; it's on the TODO list. It might be better to
  keep the fans up anyway while the heatsink is still hot.
- **Nothing interfered during the run.** fanctl never logged a change made behind its back.
- **At 59-60 °C idle, auto ran at 2631-2654 / 3157 RPM.** That's below the sweep's custom
  0% (3448 / 4109, measured at about 72 °C). This fits what Matthew heard; the
  H1/H2/H3 test (custom 0% at this idle temperature) still has to settle it.
- **NitroSense put its profile back after the run.** fanctl released the fans to auto at
  08:09:13 (status 0), and they coasted down on auto. By 08:09:35 they read **Custom, CPU 50%,
  GPU 40%**: NitroSense's own Custom setting, the one in Matthew's screenshot. NitroSense's
  window was in the foreground at 08:09:51. **Matthew had switched NitroSense back to Custom
  himself** once the run was over. So this says nothing about NitroSense acting on its own,
  and the interference question is still open.

## 2026-12-12 — Does more fan help? Auto against fanctl, same load

Matthew approved it in chat. There were three runs: auto, then fanctl with the default
config, then auto again. Each gave 60 s of load from a cool start (the CPU at or below 66 °C
for 5 s). The load (`cpu_bench.py`) busies all 16 threads with an empty Python loop and
counts its own work each second, which measures performance directly. `% Processor
Performance`, CPU temperature and fan RPM were sampled about once a second. Everything is in
`data/clock-compare-2026-12-12/`, with the scripts. To rerun it, use
`clock-compare.ps1 -OutDir <dir>`, then `analyse_compare.py <dir>`.

Sustained window (seconds 20-60):

| run | work (M/s) | clock from `% Processor Performance` | CPU °C | CPU fan | GPU fan |
|---|---|---|---|---|---|
| auto 1 | 549.4 (sd 13.3) | 3528 MHz | 92.0 | 3449 rpm | 4074 rpm |
| **fanctl** | **564.6** (sd 14.7) | 3542 MHz | 92.0 | **5682 rpm** | **6118 rpm** |
| auto 2 | 548.4 (sd 11.3) | 3466 MHz | 92.0 | 3468 rpm | 4094 rpm |

- **Acer's auto keeps the fans low even under full load:** about 3,450 / 4,080 RPM, roughly
  what custom 0% gives, with the CPU left at 92 °C. Its curve favours quiet.
- **fanctl ran the fans at 100% / 80% and did 2.9% more work** than the average of the two auto
  runs. The auto runs agree with each other to within 0.2%, and the difference is about 5
  standard errors of the per-second rates, so it's real, but small. In the first 20 s there
  was no difference (+0.3%): there the CPU is power-limited rather than heat-limited, and the
  fans were still spinning up.
- **The CPU sits at 92 °C either way.** About 65% more airflow bought about 3% of performance,
  so the bottleneck is mostly heat getting from the die into the heatsink, not the heatsink
  shedding it to the air.
- **`% Processor Performance` couldn't resolve this.** It showed +1.3% for the sustained window,
  and was *lower* under fanctl in the first 20 s (133 against 146 / 143) while the work done
  was identical. Sampled about every 1.3 s, it's too noisy for a difference of a few percent;
  the work count is what to trust.
- fanctl's own CPU use (WMI and NVML once a second) is counted inside its run, so the gain is,
  if anything, slightly understated.
- **What it means:** for long all-core jobs, such as the chess engine, the default curves trade
  a lot more fan noise for about 3% more throughput. Whether that's worth it is Matthew's
  call. GPU-heavy loads (games) are untested: the GPU stayed far below its limit here.

Afterwards, Matthew's NitroSense setting went back on: `fanctl set cpu 50`, then `fanctl set
gpu 40`. The first of these ran from auto/auto, so it wrote mixed modes (CPU custom, GPU
auto, `0x430009`) for the first time through `set`. It succeeded, and both fans then read
Custom 50% / 40%.

## 2026-12-12 — Idle test: custom percent counts up from auto

Matthew approved it in chat. At idle (CPU 49-54 °C, cooler than earlier in the day) the
sequence was: auto until it settled, custom 0% / 10% / 20% on both fans, then auto again, and
finally Custom 50 / 40 restored. The script and samples are in `data/idle-floor-2026-12-12/`.

| step | CPU fan rpm | GPU fan rpm | the same % on the hot day (CPU / GPU, auto then 3448 / 4109) |
|---|---|---|---|
| auto | 2238-2255 | 2521-2542 | |
| custom 0% | **2238-2255** | **2521-2542** | 3448 / 4109 |
| custom 10% | 2702 | 3061 | 3703 / 4347 |
| custom 20% | 3092-3125 | 3529 | 3947 / 4545 |
| auto again | 2238-2255 | 2521-2542 | |

- **Custom 0% equals auto's speed at that moment, on both days.** H3, a fixed mapping, is
  out: 0% wasn't 3448 today. H2, a fixed mapping with auto as a floor, is out too: it can't
  give 10% = 3703 on the hot day and 2702 today. **H1 fits: a custom percent counts from
  auto's current speed (0%) up to the maximum (100%).** It's roughly linear. Hot day, CPU at
  10%: 3448 + 10% of (5660 − 3448) = 3669 predicted, 3703 measured. Today the measured values
  sit 100-170 RPM above the straight line, since RPM isn't linear in the fan's drive.
- **So custom mode can never run a fan slower than Acer's auto.** A curve can't make the
  laptop quieter than stock. It also means that **fanctl, even with a bug or a hang in
  custom mode, can never cool less than stock**: a strong safety property, given Matthew's
  "life before quiet" rule.
- **Backing off at the bottom belongs to auto.** fanctl already drops its extra speed within
  about 3 s of the load ending. What remains is auto's own level following the temperature
  down. Auto can drop fast: from Custom 50 / 40 to its idle floor in about 1 s at 49 °C. In
  the live run, though, it eased from ~3,060 to ~2,650 over ~30 s at 59-62 °C, which looks
  like a step with hysteresis in its own curve. fanctl can't go below it.
- The percent → RPM table from the sweep only holds for the auto speed at the time. A curve's
  percent means "how far above Acer's auto, toward maximum".
- Also: auto at idle sat at 2238-2255 / 2521-2542 RPM at 49-50 °C, 2631-2654 / 3157 at
  59-60 °C, and 3448 / 4109 at about 70-77 °C.

Note: during the idle test Matthew had an external fan on (a "horizontal fan" in the room,
blowing on the laptop). That's the likely reason for the 49 °C idle, against 59-77 °C earlier
in the day. It doesn't affect the idle-test conclusion, since auto and custom were compared
seconds apart under the same conditions. It does mean absolute temperatures and RPMs can't be
compared across today's tests. Future auto-against-fanctl comparisons should keep the room fan
the same for the whole run, and note whether it's on.

## 2026-12-12 (evening) — Matthew's own tuning becomes the default

Matthew ran `publish/fanctl.exe run --config .\fan.config` from 08:34 into the night, with his
own `publish/fan.config`: `intervalMs` 500, `medianWindow` 5, `smoothing` 0.3, and the CPU curve
`[[40,0],[50,10],[60,30],[70,40],[77,50],[86,70],[90,100]]`, with the GPU rules unchanged. His
verdict: **"faster on the up, quicker on the down, overall temperature variance lower."** His
screenshot at 23:28 shows the CPU fan easing from 49% to 36% as the CPU cooled from 76 to 62 °C
over about 6 s, with no jumps.

A false alarm on my side first. A CPU fan at "Custom 37%" with the GPU fan on auto looked
foreign to my curves. fanctl's `TotalProcessorTime` didn't move in 4 s, or in 15 s, and I
called it frozen. It wasn't: Windows' per-process CPU time doesn't register a process doing
this little (the WMI work is done inside WmiPrvSE). The screenshot showed it alive. The
WMI-Activity log's 33 entries for NitroSense's `PSSvc` in 3 minutes were **event 5858, errors**:
`SELECT * FROM AcerGamingFunction` failing with ResultCode 0x8004…, not writes to the fans.
The 37% came from Matthew's curve at about 62 °C.

Changes:
- **Defaults are now Matthew's tuning.** That's 500 ms, median 5, smoothing 0.3 and his CPU
  curve; the GPU rules are unchanged.
- **`startupIgnoreMs`, 3000 by default.** For the first ticks, readings are checked but not
  used; a broken sensor still fails safe straight away. At 500 ms a window of 5 fills in 2.5 s,
  while fanctl's own startup spike lasts about 2.5 s (the dry run read 75 °C raw at the start,
  and 62 °C 2.5 s later), so without this the fans could rev briefly at every start.
- **Console output can't stall the loop.** Lines go through a thread of their own with a
  1,000-line cap (extra lines are dropped and counted), and QuickEdit is turned off while
  `run` is going. In a classic console window, a click that starts a selection pauses
  every write; Windows Terminal, which Matthew uses, doesn't.

Checks: 83 tests pass, and two new planted bugs were caught (the startup ignore skipped, and
its ms → ticks conversion rounding down). A 10 s dry run alongside Matthew's running fanctl
ignored the first 6 readings, filled the window, and settled on 32% at 62 °C: his curve,
and what his live fanctl had set. No live load test: these defaults are what he's used
all day, and one would mean stopping his running fanctl.

## 2026-12-12 (night) — On GitHub

Remote: https://github.com/MatthewCarven/Acer-Nitro-5-AN515-57-Aggressive-Fan-Controller
(public). The local `master` was renamed to `main` before the first push, to match Matthew's
other repos. Before pushing, I scanned the tracked files for local paths, the machine name and
personal details; there were none, beyond three path-free mentions of a "session scratchpad".

## 2026-12-12 (night) — The 95 °C turbo cap

Matthew asked for it: "should the CPU reach 95 degrees I'd want to heavily cap the turbo boost".

- **Trigger:** `TurboGuard` caps once the *smoothed* CPU temperature has been at or above 95 °C for
  3 s (6 ticks at 500 ms), and lifts the cap after 30 s below 85 °C. In between, the state holds.
- **While capped:** both fans run at 100%, whatever the curves say. The loop asks
  `ITurboControl.Cap()` every tick, so a power plan switched since (NitroSense's power modes)
  gets capped too, and so does turbo switched back on by something else.
- **The switch:** `TurboCap` sets the power plan's hidden "processor performance boost mode"
  (`SUB_PROCESSOR`/`PERFBOOSTMODE`) to 0 = Disabled on AC and DC, through powrprof
  (`PowerWriteACValueIndex`/`PowerWriteDCValueIndex`, then `PowerSetActiveScheme`), so the CPU
  runs at its 2.5 GHz base. This laptop has a single plan, Balanced
  (`381b4222-…`), with boost mode 2 = Aggressive on both AC and battery.
- **Crash safety:** the original values are written to
  `%ProgramData%\FanController\turbo-cap.json` *before* anything changes. A run that dies while
  capped leaves the file behind, and the next `fanctl run` (or `fanctl turbo restore`) puts
  the originals back. A restore that fails keeps the file for another try. Every way out of
  `run` restores turbo. A sensor failure doesn't: no reading is no reason to switch turbo
  back on.
- **Config:** `turboCap: { enabled, triggerC, triggerSeconds, releaseC, releaseSeconds }`, on by
  default. A config without it, like Matthew's `fan.config`, gets the default, so he's
  covered without editing anything.
- **fanctl:** `status` shows turbo on or OFF with the boost values. `turbo off` switches it off by
  hand (crash-safe the same way); `turbo restore` puts it back.

Checks: 109 tests. Five planted bugs were caught: the trigger made exclusive, originals never
saved, exit leaving turbo off, the cap asked for only on change, and the re-cap check skipped.
On the real laptop, `fanctl turbo` and `status` read boost 2/2, matching `powercfg /qh`. A dry
run with the trigger lowered to 60 °C fired after 1 s: it "would" switch turbo off and set
both fans to 100%, then "would" switch turbo back on at exit. The power plan stayed at 2/2.
**Not yet done: the real write**, which changes a Windows setting and waits for Matthew's OK
(TODO).

## 2026-12-13 — The turbo cap's real write works

Matthew approved it in chat. The test was `data/turbo-cap-2026-12-13/turbo-cap-test.ps1`: a
12 s all-core load with turbo on, `fanctl turbo off`, the same load again, then
`fanctl turbo restore` from a `finally`. The full output is in `results.txt` beside it.

| | boost mode | `% Processor Performance` under load | clock | work |
|---|---|---|---|---|
| turbo on | 2 / 2 (Aggressive) | 141 (140-143) | about 3,530 MHz | 544.7 M/s |
| **turbo off** | **0 / 0** | **100, every sample** | **about 2,490 MHz (base 2,496)** | 352.6 M/s (−35%) |

- powrprof's writes took effect at once: `powercfg /qh` read 0/0, and the clock sat exactly on
  base for the whole load.
- The state file held `{"Scheme": "381b4222-…", "Ac": 2, "Dc": 2}` while capped. `turbo
  restore` put back 2/2 and deleted it. The laptop ended exactly as it started.
- Temperature wasn't recorded in this short test. How much cooler the CPU runs at base clock
  under a sustained load is still to measure (TODO).
- The restore message ("an earlier run left turbo capped") was misleading after a manual
  `turbo off`, so it was reworded.

## 2026-12-13 — What turbo off buys: 22 °C

Matthew approved it in chat. The test was `data/turbo-temp-2026-12-13/turbo-temp.ps1`: three
3-minute all-core loads (`cpu_bench.py`), each from a cool start (the CPU was back under 66 °C
within 5 s each time). The runs were turbo on, turbo off (`fanctl turbo off`), then turbo on
again, to check for drift. Matthew's fanctl (his curves, with the 95 °C guard) drove the fans
throughout. Samples were taken every ~1.5 s: temperatures, `% Processor Performance`, fan modes,
percent and rpm. The output is `results.txt`.

| last 60 s of load | CPU °C | clock | work | CPU fan | GPU fan |
|---|---|---|---|---|---|
| A1 turbo on | 92.0 | ~3,480 MHz | 556.9 M/s | 5,726 rpm (100%) | 6,109 rpm |
| **B turbo off** | **70.0** | 2,491 MHz | 378.0 M/s | **4,123 rpm (41%)** | 4,287 rpm |
| A2 turbo on | 92.0 | ~3,470 MHz | 552.6 M/s | 5,744 rpm (100%) | 6,103 rpm |

- **Turbo off: −22 °C on the CPU**, the CPU fan ~1,600 rpm slower (41% against 100% on his
  curve), for −32% work and −28% clock. The two turbo-on runs agree to 0.0 °C, so there was
  no drift.
- With turbo on, the CPU sits at its 92 °C ceiling from the first 30 s; with it off, it
  settles at 70-71 °C. The system sensor barely moves (−0.3 °C).
- The guard never fired (the maximum was 92 °C).
- Matthew: turning it off "makes a huge difference to the heat generated". He wants a manual
  switch in the tray app (TODO).

## 2026-12-13 — Turbo holders: the shared state-file bug fixed

While thinking through the manual switch, I found that `fanctl turbo off` and a running
`fanctl run` shared one state file with no idea of each other. If the guard fired while turbo
was manually off, it read the manual 0/0 as "the original", overwrote the true 2/2, and on
release "restored" 0/0 and deleted the file: turbo off for good, silently. Matthew said to
fix it.

- `turbo-cap.json` now holds, per scheme, the original boost mode (recorded once, before
  anything changes) and its **holders**: `manual`, or a run identified by pid and process start
  time (so a reused pid doesn't count). A cap on a scheme that already has an entry joins its
  holders, and never re-reads the original. The original goes back only when the last
  holder lets go. Every fanctl that starts prunes holders whose process is gone, and puts
  back schemes nobody holds. A file from before holders existed counts as nobody's, so it's
  put back. Changes to the file happen under a named mutex.
- A manual `turbo off` now survives `fanctl run` starting, and `fanctl turbo restore` while the
  guard holds the cap leaves turbo off until the guard lets go. `fanctl turbo`, `status` and
  `run` say who holds it.
- The tests caught a second bug on the way: `File.Delete` throws when the folder doesn't exist,
  so a machine that had never capped turbo would have crashed at `fanctl run` start.
- Checks: 115 tests. Eight planted bugs were caught, the original bug included. On the real
  laptop: `turbo off` recorded the manual holder; `turbo`, `status` and a dry run reported it;
  `turbo restore` put back 2/2 and removed the file. A made-up dead run's record was flagged
  and put back.
- Noticed on the way: the turbo test's "an earlier run left turbo capped" message came from a
  stale Debug `fanctl.exe`. `dotnet test` rebuilds Core into the test folder, but not the Cli's
  copy, so build the solution after changing Core.

## 2026-12-13 — fantray, the tray app (step 2, first cut)

Matthew: "let's start on the tray app". `src/FanController.Tray` builds `fantray.exe`
(WinForms, net10.0-windows, requireAdministrator, PerMonitorV2).

- **Shape:** an `ApplicationContext` with a `NotifyIcon` and no window. The fan loop runs on a
  thread of its own, as fanctl's console output did, so a busy UI can't stall it. Each tick it
  posts a snapshot (the `TickResult` plus a `TurboStatus` read) to the UI. A UI that falls
  behind skips to the latest snapshot rather than queueing them.
- **Icon:** the smoothed CPU temperature drawn on a square: green < 70 °C, orange < 85, red
  above. A light-blue bar means turbo is off, grey means warming up, black "!" means a failed
  tick. It's redrawn only when what it shows changes, and the old HICON is destroyed after
  each swap. Rendered at 16-32 px into `docs/tray-icons.png`. The first render had a
  dark fringe from anti-aliasing the square; that was fixed.
- **Menu:** info lines (temperatures, fans, turbo). Fans: curves / firmware auto / max (100%
  custom, the tested path, not the firmware's untested max mode). A Turbo boost tick (the
  same manual hold as `fanctl turbo off`). Open config (writes the defaults first if there's
  no file), Reload config (the old loop releases, and a fresh one warms up), Open log, Exit.
- **Core changes:** `FanControlLoop.Mode` (`ControlMode`: Curves / Max / FirmwareAuto).
  The policies keep updating in every mode so their hysteresis is current, and the 95 °C
  guard overrides every mode. `ControlLock`: a global named mutex that a real `fantray` and
  `fanctl run` both take, so two loops never fight; a dead holder frees it. `TurboStatus`:
  the boost mode plus who holds it off. `TrayText`: every word and icon choice, kept out of
  the UI so it can be tested (the tooltip must stay within Windows' 127 characters).
- **Ways out:** Exit, `SessionEnded` (logoff/shutdown) and `ProcessExit` all release (fans to
  auto, turbo hold let go). A bug in a menu handler is logged, not fatal.
  `fantray.log` (events, plus a status line a minute) lives in `%ProgramData%\FanController`,
  capped at 1 MiB.
- **Checks:** 140 tests. Six planted bugs were caught: max ignored, firmware auto beating
  the guard, the lock never refusing, the tooltip cutting the turbo line, the hot threshold
  made exclusive, and the status ignoring the guard. The lock bug first showed up as a crashed
  test host (`ReleaseMutex` on a mutex the thread didn't own, thrown on a background thread).
  The test helper now brings that exception back to the test. A `--dry-run` fantray ran
  beside Matthew's fanctl: the loop ran, its would-set lines followed his curve, and the
  status line reached the log.
- **Not yet:** a real run. It needs fanctl stopped, and fanctl republished with the lock.

## 2026-12-13 — A GitHub build, so nobody has to compile

Matthew: "people cannot compile stuff for themselves". `.github/workflows/build.yml` runs on
`windows-latest` with .NET 10 for every push to main, every pull request and every `v*`
tag. It runs the tests and publishes both apps as **self-contained single files**
(compressed, native libraries included), plus `SHA256SUMS.txt`. The files are kept as a run
artifact; on a tag it runs `gh release create` with them and `.github/release-notes.md`.
Versions: a tag `v1.2.3` gives 1.2.3, anything else 0.0.0-ci.<run>.

- **Why single files:** a self-contained folder was 279 files (118 MB, a 49 MB zip), with
  `fantray.exe` lost among runtime DLLs. Single files: `fantray.exe` 49.4 MB, `fanctl.exe`
  36.1 MB, nothing to install. Both were checked locally: the single-file `fanctl status` and
  `turbo` read the real sensors, and a single-file `fantray --dry-run` started, found its
  (absent) `fan.config` beside the exe, and logged a status line.
- **Action versions** (checked with `gh api .../releases/latest`): checkout v7, setup-dotnet v6,
  upload-artifact v7.
- **Unsigned:** SmartScreen will warn, and the release notes say how to get past it. Signing
  costs money (TODO).

## 2026-12-13 — v0.1.0 released

Matthew: "publish v0.1.0". The first CI run on `main` (5824a5c) passed in 1 m 26 s, with all
140 tests green on GitHub's runner. Its artifact was downloaded and checked: the checksums
matched, the CI-built `fanctl status`/`turbo` read the real sensors, and a CI-built
`fantray --dry-run` started and logged a status line. Then the annotated tag `v0.1.0` went
up on the same commit, and the tag's run created
[the release](https://github.com/MatthewCarven/Acer-Nitro-5-AN515-57-Aggressive-Fan-Controller/releases/tag/v0.1.0)
(not a draft or prerelease) with `fantray.exe` (51.8 MB), `fanctl.exe` (37.8 MB) and
`SHA256SUMS.txt`. Downloaded without a GitHub login, as a visitor would: the checksums match,
both report version `0.1.0+5824a5c`, and the downloaded `fanctl status` works.

## 2026-12-17 — Start with Windows (step 3)

Matthew: "start with windows please".

**First, the log of four days' use** (12-13 01:06 to 12-17 20:07). There were no errors, no
fail-safes, no "behind our back" lines, and the 95 °C guard never fired. Matthew used turbo-off
by hand a lot, on and off, and once Max for a few seconds. There were no sleeps (no gaps in the
minute-by-minute status lines). The shutdown at 12-17 20:07 logged "Windows is ending the
session (SystemShutdown); fans back to auto": `SessionEnded` works. **One unexplained stop:**
the log ends at 12-16 07:09 with no "stopped" line, and fantray started again at 23:30. No
crash in the Application log, and no power event. At 07:10:26 the System log has the Claude
service reinstalled (the Claude desktop app updating). Most likely fantray had been started
from a terminal tab in the Claude app, and the app's update took that terminal and fantray
with it, a hard kill with no cleanup. The fans stayed at their last custom speeds, which can't
be slower than auto (H1). A logon task fixes exactly that: fantray then belongs to no
terminal.

**The logon task** (`Startup/StartupTask.cs` in Core): Task Scheduler through COM
(`Schedule.Service`, late-bound), task `\FanController\fantray`:
- a LogonTrigger and a Principal for the current user's SID; `InteractiveToken` (the user's
  session, so the icon shows); `HighestAvailable` (administrator rights, no UAC prompt, which
  a Run key or the Startup folder can't give);
- `ExecutionTimeLimit PT0S` (a task's default, PT72H, would end fantray after three days),
  `DisallowStartIfOnBatteries`/`StopIfGoingOnBatteries` false, `MultipleInstancesPolicy
  IgnoreNew`, priority 4 (normal; the default, 7, is below normal);
- the action runs `fantray.exe` from its own folder, plus `--config <file>` if fantray was
  started with one. Arguments are quoted by the Windows rules.

fantray: a **Start with Windows** tick (refreshed when the menu opens). It's ticked only if the
task exists, is enabled and starts this very exe, and it says so if the task starts another
copy. fanctl: `startup [on|off]`, which registers the `fantray.exe` beside it and says whether a
task points at an exe that's gone. fantray now also raises itself to **above-normal priority**,
so a full load can't starve the loop, and logs sleep, wake and AC/battery changes for the
sleep/resume half of step 3.

Checks: 153 tests. Six planted bugs were caught: 72 h limit, no admin rights, stop on
battery, below-normal priority, a trailing backslash eating the closing quote, and a
case-sensitive path compare. On the laptop: `fanctl startup` (query, no task) → `startup on`
→ `schtasks /Query /V` and `Get-ScheduledTask` read back Interactive only, RunLevel Highest,
priority 4, PT0S, battery flags false, "At logon time" for ID10TERROR-LAPT\Admin. Then
`Start-ScheduledTask`: fantray started from svchost (the Schedule service), in session 1,
AboveNormal, and drove the fans (firmware: CPU fan 12% custom).

## 2026-12-17 — v0.2.0 released

Matthew: "Publish v0.2.0". Tagged `v0.2.0` on `b2e8e3c` once main's build had passed; the
release run (50036962750) took 1 m 57 s. Checked the same way as v0.1.0: downloaded
`fantray.exe`, `fanctl.exe` and `SHA256SUMS.txt` without signing in, both checksums match,
both report version `0.2.0+b2e8e3c`, and the downloaded `fanctl status` read the laptop.
https://github.com/MatthewCarven/Acer-Nitro-5-AN515-57-Aggressive-Fan-Controller/releases/tag/v0.2.0

Matthew asked whether his latest `fan.config` is included. It isn't: a release ships no
config, and fantray uses the built-in defaults until someone picks "Open config". Those
defaults are his 2026-12-12 tuning, and the CPU curve and every setting still match his
`publish/fan.config`. But he changed the GPU rules on 2026-12-13 at 01:35, after they were
copied:
- GPU sensor: his `[[50,0],[55,20],[60,60],[65,70],[70,85],[75,100]]` against the default
  `[[70,40],[78,70],[84,100]]`.
- The CPU rule on the GPU fan: his `[[65,30],[88,90]]` against `[[85,40],[90,80]]`.
His own fantray reads his file (it sits beside the exe), so his laptop runs his curves. It
showed the GPU fan at 12% with the GPU at 52 °C, which the default curves wouldn't do. His
file has no `startupIgnoreMs` or `turboCap`, and both fall back to the defaults (3000 ms; the
guard on at 95 °C).

## 2026-12-17 — v0.2.1: Matthew's GPU curves are the defaults

Matthew: "Yes, publish v0.2.1". The built-in GPU rules are now the ones from his
`publish/fan.config`: the GPU sensor `[[50,0],[55,20],[60,60],[65,70],[70,85],[75,100]]` and
the CPU rule on the GPU fan `[[65,30],[88,90]]`. All three default curves now match his file,
compared with whitespace removed. `The_default_config_parses_and_builds` now pins both GPU
curves. With the old GPU curve planted back it fails (152 of 153 pass); restored, 153 pass.

Commit `8005f09`; main's build passed, then tag `v0.2.1` and the release run (50039158878,
1 m 22 s). Downloaded without signing in: both checksums match, both exes report
`0.2.1+8005f09`, the downloaded `fanctl config` prints the new curves, and `fanctl status` read
the laptop (CPU 60 °C, GPU 50 °C, GPU fan 8%, from Matthew's running fantray).
https://github.com/MatthewCarven/Acer-Nitro-5-AN515-57-Aggressive-Fan-Controller/releases/tag/v0.2.1

## 2026-12-19 — The fan-mode check was freezing the whole machine

Matthew: his USB digital microphone "skips every second or so when the application is open",
though file playback is fine. "Are we writing more often than we need be?"

It isn't the writes; it's one of the reads. A test pinned a spinning thread to each of four
physical cores and recorded every gap. A gap on all four at once is the whole machine stopping,
most likely the firmware's SMI handler. fantray was running throughout
(`data/firmware-stalls-2026-12-19`).

| Call | Every core stopped (median) |
|---|---|
| `GetGamingFanBehavior` (fan modes; both fans, or either alone) | **5.8 ms, every call** |
| `SetGamingFanBehavior` | 11.6 ms (two stops) |
| `SetGamingFanSpeed`, `GetGamingFanSpeed` | none |
| `GetGamingSysInfo` (temperatures, RPMs), NVML | none |

With only fantray running there were 1.8 such stops a second, one about every 0.56 s, which is
one per tick: the `GetModes` in `Apply`, there to notice something else changing the fans. In
120 s fantray changed a speed once. The write tests put back the values just read, so the fans
didn't change.

**Not proved yet:** that this is what the microphone hears. The size and the rhythm fit, but it
needs the fixed build and Matthew's microphone.

The fix: the loop remembers the modes it last read or set, and reads them back only
- when it doesn't know them (the start, or after a failed write);
- when asked (`RecheckModes`: fantray calls it on waking up and on a change of power source);
- when a fan's speed was changed behind its back, since that read is free;
- every tick while the 95 °C guard has turbo capped, where the fans matter more than audio;
- otherwise every `modeCheckSeconds`, 300 by default.

The cost: if something changes only the modes, it can now go unnoticed for up to 5 minutes, with
the fans on Acer's auto meanwhile. The log has no "behind our back" line since 17 December.

159 tests. Nine planted bugs: at first one survived (a failed hand-back to auto taken as done)
and one didn't compile. A new test covers the first, and all nine are now caught.

**The fixed build, measured** (same day). Matthew exited fantray; it was republished to
`publish` from `7b07e69` (his `fan.config` untouched) and started through its logon task.

| | Whole-machine stops over 1 ms |
|---|---|
| old fantray | 1.8 a second, steady, 5.8 ms each |
| no fantray (40 s) | none |
| fixed fantray (60 s) | none, but for 5 between 18 and 23 s, of 3 to 11 ms |

Those 5 line up with Matthew plugging the charger in at 17:16:21-26 (3 changes of power source,
5 reports of it). Each report also asks the loop for one mode check (5.8 ms), and 11 ms is more than
that, so at least part of it is probably the firmware handling the change. Not separated.

A 40 s interrupt trace (xperf) with the fixed fantray running: 6 of 32,106 DPCs took over 1 ms,
none over 2 ms, from ACPI.sys (4), Wdf01000.sys and dxgkrnl.sys. Nothing there like the mode check.

The power source changed 26 times on 19 December by Windows' record, 18 of them between 13:50 and
14:00. (fantray's log has more lines than that, because Windows reports the same source twice.)

**The microphone: clean so far, not confirmed.** Matthew first said "No, it's clean", then "So
far anyways i'm yet to test properly". v0.2.1 and earlier still have the check on every tick.

## 2026-12-19 — A warning for a charger that keeps cutting in and out

Matthew asked for a notification when mains and battery cycle "more than like 6" times in a
minute: fine if he's "messing around with the charger", "but otherwise check the connection". At
around 10 A "the port is my biggest concern", and he's noticed it before.

Windows logs every change itself (System log, Kernel-Power event 105), so the threshold could be
checked against 28 August to 19 December, 477 events. The most changes in any one minute:
- 10 on 19 December at 13:54 (15 changes in 92 s, then 3 more at 13:57);
- 6 on 23 September at 16:03, with 4 more at 16:35;
- 3 or 4 in every other burst, plugging in included.

So it warns at **6 or more**, not more than 6, which would have missed September's. `ChargerWatch`
in Core counts only real changes, and then stays quiet for 10 minutes. fantray feeds it on every
power event. By the time fantray hears of a change the power may have flipped again, so it saw
13 of those 15; it would still have warned at 13:54:37, 19 s in.

167 tests, two of them replaying fantray's own log from that day: the bad spell warns once, and
plugging in at 17:16 doesn't. Nine planted bugs, all caught (one, a text too long for Windows,
first had to be made really too long). The new build also ran as a dry run. The notification
itself hasn't been seen on screen yet.

## 2026-12-20 — v0.2.2 released

Matthew, after using the microphone with the fixed fantray: "mic seem great now please tag up a
new release". Tagged `v0.2.2` on `4b55a68`, whose build on main had passed; the release run
(50540942284) took 1 m 27 s. It has the microphone fix (no more checking the fan modes every
tick) and the charger warning.

Checked as before: the three files downloaded without signing in, both checksums match, both exes
report `0.2.2+4b55a68`, the downloaded `fanctl config` has `modeCheckSeconds` 300 and Matthew's
curves, and its `status` read the laptop.

fantray's log since the update (2026-12-19 17:25, 520 status lines): no errors, nothing changed
behind its back, no charger warnings. The laptop restarted in between, and the logon task brought
fantray back 21 s after Windows started (parent svchost, the Schedule service; session 1).

## 2026-12-22 — a graph in fantray

Matthew: "now i am dreaming of a graph over time and temperature and fan speed too", then
"lightweight if possible". The app he used before used about 7% of the CPU while it was open,
animating its fans.

"Show graph" in fantray's menu, or a double-click on the icon, opens a window with:
- the CPU and GPU temperatures on top and both fans' rpm below;
- the last 5 minutes, 15 minutes or hour;
- the heat guard's 95 °C as a dashed red line, and red shading where it held turbo off;
- breaks in the lines where readings stopped for more than 5 s (asleep, failing, starting).

The temperature axis is fixed at 30-100 °C and the fan axis at 0-7,000 rpm (the fastest yet is
6,666), so nothing jumps as the readings move.

What keeps it light:
- **It draws what the loop reads anyway**: the smoothed temperatures the fans follow, and the
  rpm, which comes from `GetGamingSysInfo`, a call that doesn't stop the machine. It asks the
  firmware for nothing more.
- **`ReadingHistory` is a fixed ring** of 14,400 readings: an hour at the fastest interval, two
  at the default. About 575 KB, and recording a tick allocates nothing.
- **The window redraws once a second, only while it's showing.** Closing it hides it and stops
  its timer, and it keeps its span and size for next time.
- **Lines come down to one point per pixel column**, so an hour costs no more to draw than five
  minutes.

Measured with a harness in the scratchpad that draws into a GDI double buffer like the window's
(760 × 440, an hour of readings):
- about 3 ms of CPU a redraw: 0.3% of one core, about 0.02% of the machine;
- text and grid take about 1 ms of that, and the antialiased lines about 2 ms;
- about 90 KB of short-lived garbage a redraw.

An earlier timing into a plain bitmap said 40 ms. That's because each GDI text call there copies
the whole bitmap, which the window doesn't do.

203 tests (36 new) cover the history and the graph's arithmetic (columns, gaps, guard stretches,
axes). 15 planted bugs were all caught. It was rendered off-screen at 100% and 150%, at the
smallest window size, and empty. The guard line first came out 1 px with short dashes and looked
grey, so it's now 2 px. Not yet seen on screen in fantray itself.

Seen in passing: fantray's log has no heat-guard firing in its whole history (since 13 December).
Under heavy load the CPU holds at 92 °C with both fans at full, just under the guard.

## 2026-12-23 — the graph on screen, and a clipped title

Matthew chose Exit (fans handed back at 07:14:57), and `2d04411` went into `publish` and started
from its logon task at 07:15:21, `fan.config` untouched. He sent screenshots of the window at all
three spans: it works, and the log has no errors.

His screenshots showed a mistake that was already in my previews: the patch of background behind
"heat guard 95 °C" cut off the bottom of the "Temperature (°C)" title. The guard's name now sits
beside the title, so there's no patch. Also fixed: a guard set above 100 °C (`triggerC` goes up to
105) had no line, because the axis stopped at 100; the axis now stretches to include it. Both
checked in off-screen renders. 203 tests pass, but none of them covers the drawing itself.

The real cost, measured on his running fantray for 30 s with the graph open, in processor cycles:
at most 5.9 ms of CPU a second for all of fantray (0.6% of one core, 0.04% of the machine). The UI
thread, which draws the graph and updates the icon, is 4.1 ms of that and the fan loop 1.5 ms.
`TotalProcessorTime` was no use for this: it counts in 15.6 ms ticks and read 0 to 0.5 ms a
second. The same measurement with the window closed hasn't been made yet.

## 2026-12-24 — the title fix installed; the first real sleep; the graph's cost settled

Matthew chose Exit (fans handed back at 14:41:49). `c1b8e76` went into `publish` and started at
14:42:07, `fan.config` untouched.

**CPU use**, in processor cycles over 30 s, on his running fantray:

| | UI thread | fan loop | all of fantray |
|---|---|---|---|
| graph open (2026-12-23) | 4.1 ms/s | 1.5 ms/s | 5.9 ms/s |
| graph minimised, a minute after starting | 0.7 ms/s | 1.8 ms/s | 2.6 ms/s |

So the open graph adds about 3.5 ms a second, which agrees with the harness. The graph was found
minimised at the end of the second run, so it may have been open for the start of it. A run 18 s
after starting read 17 ms/s, 11 of them on a thread that was gone from the next run: probably
.NET still compiling. Not measured with the graph closed, but that stops its timer too.

**The first real sleep**, from the log of 2026-12-23. Asleep at 19:35:56, awake at 19:42:03. The
first CPU reading was 0 °C, so the loop failed safe and handed the fans to auto. At 19:42:08 it
found the firmware had changed both speeds, set them again, and was back on the curves. The GPU
temperature was read throughout. The one flaw is a needless warning on waking (in the TODO).

Otherwise 1,875 status lines since the graph went in, with no other errors and no charger
warnings. Matthew reloaded the config ten times on the 23rd, between 08:03 and 10:02, tuning his
curves; they no longer match the built-in ones (in the TODO).

### New default curves

Matthew: "yeah about that we might adobt the new defaults". The built-in curves are now the ones in
Matthew's `publish/fan.config` (last changed 2026-12-23 10:02), compared key by key:

| | before | now |
|---|---|---|
| CPU fan, by CPU | 30% at 60 °C, 40% at 70, 50% at 77 | 40% at 60 °C, 50% at 70, 60% at 77 |
| GPU fan, by GPU | 20% at 55 °C, 60% at 60, 100% at 75 | 40% at 55 °C, 80% at 58, 100% at 60 |
| GPU fan, by CPU | from 30% at 65 °C to 90% at 88 | from 0% at 45 °C to 40% at 60, 80% at 90, 100% at 92 |

They're louder: the GPU fan is flat out once the GPU reaches 60 °C, which any game will do. The
config's comments say so, and say how to soften it. The test now pins every point of all three
curves; the old version of it failed on the change, as it should. 203 tests pass. Not released.

## 2026-12-24 — v0.3.0 released

Matthew: "Publish v0.3.0". It has the graph, the title fix and the new default curves. Tagged on
`92d6bb6`; the release run (51517572356) took 1 m 34 s.

The release page used to say the same thing every time. It now opens with "What's new", because
the curves are louder: it gives the 60 °C, how to soften it, and what updating does. A `fan.config`
beside the exe is kept, so its curves stay. fantray only writes one when "Open config" is chosen,
so anyone who never did gets the new curves at once.

Checked: the three files downloaded without signing in, both checksums match, both exes report
`0.3.0+92d6bb6`, "latest" points to v0.3.0, the downloaded `fanctl config` has the same curves as
Matthew's `fan.config`, and its `status` read the laptop. The downloaded `fantray.exe` wasn't
started.

## 2026-12-24 — a 65% minimum in the menu; a crash at Exit

Matthew: "65% minimum fan speed on the right click menu please". It's a fourth choice in the fan
list, "Fans: curves, minimum 65%". Each fan runs at its curve's percent or 65%, whichever is more,
and a fan its curve would leave on auto runs at 65% too. A choice rather than a separate tick, so
it can't be combined with "firmware auto" or "max", where it would mean nothing. The curves keep
their own state underneath, and the 95 °C guard and the fail-safe still come first. Like the other
choices, it isn't remembered: fantray starts on the plain curves.

In fantray's log, 65% has been about 4,500 rpm on the CPU fan and 5,200-5,600 on the GPU fan. It's
a percent of the way from auto's current speed to the maximum, as everywhere else.

While it's on, the fans never switch between auto and custom, so there are none of the
`SetGamingFanBehavior` stops that can make a USB microphone skip.

Checked: 214 tests (11 new); seven planted bugs, all caught; and the real tray app as a dry run on
the real sensors, clicking the menu's own entries (16% and 19% on the curves, 65% and 65% with the
minimum, and back). Not yet tried with real writes.

**The crash.** That dry run died at Exit with an ObjectDisposedException. Windows' event log has the
same crash for fantray at every Exit since 2026-12-19: WinForms disposes the ApplicationContext when
its message loop ends, then Program's `using` disposes it again. It came after "fantray stopped", so
the fans and turbo had already been handed back. The second clean-up is now skipped, and the same dry
run exits with code 0. No unit test covers it: the tray project has none.

Installed the same evening: Matthew chose Exit (fans handed back at 20:42:48, and the old build
crashed that one last time), `4a9bf28` went into `publish` and started from its logon task at
20:43:05, `fan.config` untouched.

Matthew switched the minimum on at 20:43:18. At 20:44:10, with the CPU at 46 °C and the GPU at
45 °C, both fans were at 65%: 4,225 rpm on the CPU fan and 5,263 on the GPU fan. (At 20:41:57, on
the plain curves and 49 °C, they were at 20% and 22%: 2,654 and 3,409 rpm.)

## 2026-12-24 — v0.4.0 released

Matthew: "Publish v0.4.0". It has the 65% minimum and the Exit fix. Tagged on `fb11ff3`; the release
run (51558592406) took 1 m 33 s.

Checked: the three files downloaded without signing in, both checksums match, both exes report
`0.4.0+fb11ff3`, "latest" points to v0.4.0, the downloaded `fanctl config` has the same curves as
Matthew's `fan.config`, and its `status` read the laptop, with both fans at 65% on the minimum. The
downloaded `fantray.exe` wasn't started. The installed fantray (`4a9bf28`) has the same code.
