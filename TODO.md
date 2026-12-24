# Fan Controller — TODO

- [x] Matthew: `git init` this folder (2026-12-12).
- [x] License: MIT, the same as CopyMaster (Matthew, 2026-12-12).
- [x] First write test (2026-12-12): set custom, CPU fan to 80%, back to auto with
      `0x410009`. All three worked; see the worklog.
- [x] Exercise the GPU fan's speed setter (`SetGamingFanSpeed(4 | pct << 8)`): works.
- [x] Map percent → RPM for both fans (sweep, 2026-12-12; table in the worklog, samples in
      `data/`). The bottom rows only hold for a hot day; see the correction.
- [x] How custom's bottom relates to auto: H1 (see the idle test, 2026-12-12).
- [ ] Find out whether NitroSense / `PSSvc` overwrites settings written by another
      program (it didn't within 12 s), and on which events (a timer, resume, AC/battery switch, opening the app).
- [ ] Check whether the EC overrides custom speeds when things get hot (a minimum speed
      exists at 70-77 °C; see the sweep). Check this under sustained load before trusting
      low percentages.
- [x] Stack: C# / net10.0-windows (Matthew, 2026-12-12).
- [x] Step 1: engine + `fanctl` (status / set / auto / max / run / config) + 76 tests.
- [x] First live `fanctl run` under CPU load (2026-12-12): it works end to end; see the worklog.
- [x] Mixed modes through `set`: `fanctl set cpu 50` from auto/auto wrote `0x430009` and worked
      (2026-12-12).
- [x] Does more fan help? Yes, a little: +2.9% sustained all-core throughput with the fans
      at 100% / 80% against auto's ~3,450 / 4,080 RPM (2026-12-12; worklog). The CPU still sits
      at 92 °C.
- [x] What fanctl is for (Matthew, 2026-12-12): both long CPU jobs and gaming. Above all,
      **quicker on the gas** when load arrives and **quicker to back off** when the temperature
      drops at idle.
      Measured so far, from the start of a load: Acer's auto starts revving at about +5 s, reaches
      ~3,450 RPM by +12 s and goes no higher. fanctl decides at about +4-5 s, its fans start rising
      at +7 s and reach ~5,260 by +10 s. When a load ends, fanctl hands back to auto within 3 s,
      but auto then creeps from ~3,450 down to idle (~2,650) over about 30 s.
- **Design rule (Matthew, 2026-12-12): the hardware's life comes before quiet.** He dislikes the noise
      but would rather have it than have the laptop die early. When in doubt, more fan, sooner.
      Acer's auto revving is "pathetic, even with CoolBoost on": under full load it stopped at
      ~3,450 RPM.
- [ ] Find what CoolBoost changes at the firmware level. Toggle it in NitroSense and diff
      `GetGamingMiscSetting` / `GetGamingProfileSetting` / `GetGamingFanBehavior` before and after.
      fanctl could switch it on, or replace it.
- [x] **Thermal guard (Matthew, 2026-12-12): at 95 °C, cap turbo hard.** Built: `TurboGuard`
      (95 °C smoothed for 3 s; release below 85 °C for 30 s), `TurboCap` (the power plan's boost
      mode set to 0 through powrprof, originals saved to a state file first, leftovers restored
      at the next start, NitroSense switching the plan caught), both fans at 100% while capped,
      `fanctl turbo [off|restore]`. Checked: 109 tests, five planted bugs, a dry run at a
      60 °C test trigger, and a read of the real setting (Balanced, boost 2/2).
- [x] Live test of the turbo cap's real write (2026-12-13): boost 0/0 took effect at once, and
      the clock sat on base (100% `% Processor Performance`) under a full load, against 141% with
      turbo; it restored to 2/2. See the worklog.
- [x] Measure how much cooler a sustained all-core load runs with turbo off (2026-12-13): 70 °C
      against 92 °C, CPU fan ~4,100 against ~5,700 rpm, work −32%. See the worklog.
- [ ] For longevity: under heavy load the CPU sits at 92 °C whatever the fans do, because it
      turns cooling headroom into clock speed. More fan cools the board, the GPU and the battery,
      but not the die. Lowering the die temperature means capping turbo or power (for example the
      power plan's maximum processor state at 99%, or a lower PL1/PL2), which costs speed.
      Measure that trade if Matthew wants it.
- [x] Custom floor settled (2026-12-12): custom % counts from auto's current speed (0%) up to max
      (100%). Custom can never be quieter than auto, or cool less than it. The bottom of the
      back-off is auto's. See the worklog.
- [x] Quicker on the gas (2026-12-12): Matthew's own `fan.config` (500 ms, his curve from 40 °C)
      did it in real use; it's the default now, with a 3 s startup ignore. Not yet measured
      against auto under a scripted load, if a number is ever wanted.
- [ ] NitroSense's `PSSvc` logs WMI event 5858 errors (its `SELECT * FROM AcerGamingFunction`
      fails) about every 5 s. Check whether that also happens without fanctl running. If fanctl
      causes it, NitroSense's readouts may be stale while fanctl runs. Then check at idle that the CPU's one-second spikes don't
      make the fans blip; if they do, consider CPU utilisation as a second signal.
- [ ] Repeat the comparison with a GPU-heavy load (a game or a GPU benchmark). The GPU rules
      haven't been exercised under real GPU heat yet.
- [ ] Hold time: keep a fan's speed for N seconds after the curve asks for less. The live run
      went 100% → auto in 3 s after the load stopped, so bursty loads would make the fans swing.
- [ ] NitroSense: does it ever re-apply its profile by itself (on resume, AC/battery, opening
      its window)? Nothing interfered during the 100 s live run. The Custom 50/40 seen
      afterwards was Matthew switching it back by hand, not NitroSense acting on its own.
- [ ] Tune the default curves on real loads (the chess engine, games). The GPU fan's CPU rule
      is a guess that the two share heat pipes.
- [x] Step 2, first cut (2026-12-13): `fantray`. A WinForms NotifyIcon whose icon is the CPU
      temperature, coloured by heat, with a bar while turbo is off. A tooltip, and a menu for
      curves / firmware auto / max, turbo, config, log and exit. The loop runs on its own
      thread, every way out hands the fans back, there are notifications for the guard and
      for failures, a dry-run mode, and a control lock shared with `fanctl run`.
  - [ ] Try it for real (Matthew): stop fanctl, republish, run `publish\fantray.exe`.
  - [ ] Left-click to open the menu (only right-click does now).
  - [ ] Remember the fan mode across restarts (it always starts on curves).
  - [ ] Re-assert a manual turbo hold on a power scheme switched since (the guard does; a
        manual hold covers only the scheme that was active when it was taken, as in the CLI).
  - [ ] Icon at non-100% DPI: it uses `SystemInformation.SmallIconSize` at start-up; check
        it's crisp, and redraw on a DPI change.
  - [x] **Manual turbo switch (Matthew, 2026-12-13):** done in the first cut, as a menu tick.
        A manual off lasts across restarts, like `fanctl turbo off`. Original note: a menu toggle "Turbo boost: on/off",
        because turning it off "makes a huge difference to the heat generated". The app runs the
        loop, so it should be the one owner of turbo: capped = manual OR the 95 °C guard. The
        guard releasing mustn't switch a manual "off" back on. Show the state in the tooltip,
        decide whether a manual "off" survives a restart, and put turbo back on when the app quits.
- [x] **Bug: `fanctl turbo off` while `fanctl run` is running shared one state file** (fixed
      2026-12-13). The guard could overwrite the true original with a manual 0/0, and leave turbo
      off with no record. Now each scheme's entry keeps its original once and a list of holders
      (manual, or a run's pid and start time), the guard adopts an existing entry, the original
      goes back only when the last holder lets go, a dead run's holds are pruned at the next
      start, and file changes happen under a named mutex. A manual off now survives
      `fanctl run` starting.
- [x] GitHub build (Matthew, 2026-12-13: "people cannot compile stuff for themselves"):
      `.github/workflows/build.yml` tests every push and publishes self-contained single-file
      `fantray.exe` (~49 MB) and `fanctl.exe` (~36 MB), plus SHA256SUMS. A `v*` tag makes a
      Release with them, and the notes come from `.github/release-notes.md`.
  - [x] First release: `v0.1.0` (Matthew approved, 2026-12-13); downloads checked anonymously.
  - [x] `v0.2.0` (Matthew, 2026-12-17): start with Windows. Downloads checked anonymously.
  - [x] The built-in GPU curves were older than Matthew's `publish/fan.config`, which he changed
        on 2026-12-13 01:35. Made his the defaults (Matthew: "Yes, publish v0.2.1"): the GPU fan
        leaves auto at 50 °C and reaches 100% at 75 °C, and its CPU rule starts at 65 °C.
  - [x] `v0.2.1` (Matthew, 2026-12-17): those curves. Downloads checked anonymously.
  - [x] `v0.2.2` (Matthew, 2026-12-20): the microphone fix and the charger warning. Downloads
        checked anonymously.
  - [x] `v0.3.0` (Matthew, 2026-12-24): the graph, and Matthew's newest curves as the defaults.
        Downloads checked anonymously. The notes now open with "What's new": rewrite it each time.
  - [x] `v0.4.0` (Matthew, 2026-12-24): the 65% minimum and the Exit fix. Downloads checked
        anonymously.
  - [ ] Code signing, so SmartScreen stops warning (costs money: a certificate or Azure
        Trusted Signing). Until then the notes explain "More info → Run anyway".
- [x] Step 3, start at logon (Matthew, 2026-12-17: "start with windows please"): the logon
      task `\FanController\fantray` (highest privileges, interactive, no time limit, on
      battery too, priority 4). There's a "Start with Windows" tick in fantray and
      `fanctl startup [on|off]`. fantray also raises itself to above-normal priority.
      Registered and started through the task on the real laptop.
  - [x] Checked at a real start (2026-12-20): Windows started at 02:31:26 and the task had
        fantray running at 02:31:47, in Matthew's session.
  - [x] Sleep/resume: seen for real on 2026-12-23 (asleep 19:35:56, awake 19:42:03). The
        firmware had reset both fans' speeds; the loop had them back on the curves 5 s after
        waking, and the GPU temperature was still read.
  - [ ] The first CPU reading after waking was 0 °C, so fantray went to its fail-safe for those 5 s
        and will have shown "Fans handed back to the firmware". Right to do, but a needless
        warning: allow a few seconds after waking before saying anything.
- [x] **USB microphone skips while fantray runs (Matthew, 2026-12-19).** `GetGamingFanBehavior`
      stops every core for ~5.8 ms, and the loop called it every tick. Now it's called only when
      there's a reason to (`modeCheckSeconds`, 300 by default).
  - [x] Installed in `publish` and measured: the steady 1.8 stops a second are gone.
  - [x] Matthew tried the microphone with the fixed fantray running: "mic seem great now"
        (2026-12-20).
  - [ ] Every mains/battery change asks for a mode check, so a flapping charger asks for several
        in a row. Wait until the power has been steady for a few seconds, then check once.
  - [x] Released in `v0.2.2` (Matthew, 2026-12-20).
  - [ ] `SetGamingFanBehavior` stops every core too, twice. It runs when a fan goes between auto
        and custom (seen 13 times in 960 one-minute samples). If that's still audible, hold
        custom 0% instead of going back to auto; it should be the same speed (H1). The 65% minimum
        never goes to auto either, so it avoids these too.
- [x] Charger warning (Matthew, 2026-12-19): a notification when mains and battery cycle 6 or
      more times in a minute (`ChargerWatch`). Installed in `publish` (29b7fb6) the same day.
  - [ ] See a real one: flick the charger's wall switch off and on 3 times in a
        minute (not the plug in the laptop's port, which is the part he's worried about).
- [x] Graph (Matthew, 2026-12-22: "a graph over time and temperature and fan speed", "lightweight
      if possible"): "Show graph" in fantray's menu, or double-click the icon. Temperatures and
      fan rpm over 5 min / 15 min / 1 hour, from the readings the loop takes anyway. About 3 ms
      of CPU a redraw, once a second while open; nothing while closed.
  - [x] Installed in `publish` (2d04411) and seen on screen by Matthew, with all three spans
        (2026-12-23).
  - [x] Installed the fix for the clipped "Temperature (°C)" title (c1b8e76, 2026-12-24).
  - [ ] Not confirmed yet: closing and opening it again, and a double-click on the icon.
  - [x] Matthew's curves of 2026-12-23, tuned with the graph, are the built-in defaults
        (2026-12-24: "we might adobt the new defaults").
  - [x] Released in `v0.3.0` (Matthew, 2026-12-24).
  - [ ] If wanted: a readout under the mouse, the fans' percent beside the rpm, or keeping the
        history across restarts (it starts empty each time now).
- [x] Minimum fan speed (Matthew, 2026-12-24: "65% minimum fan speed on the right click menu"):
      "Fans: curves, minimum 65%", beside the other fan choices.
  - [x] Installed in `publish` (4a9bf28, 2026-12-24).
  - [x] Seen on the real fans (2026-12-24 20:44): 4,225 and 5,263 rpm, with the CPU at 46 °C.
  - [ ] See a clean Exit in Windows' event log at the next one.
  - [x] Released in `v0.4.0`, with the fix below (Matthew, 2026-12-24).
- [x] **Bug: fantray crashed at every Exit** (found 2026-12-24 in Windows' event log, there since at
      least 2026-12-19). The clean-up ran twice. The fans and turbo were already handed back by then.
- [ ] Step 4: curve editor in the tray app.
- [ ] GPU temperature: find out whether NVML polling wakes the dGPU from Optimus sleep
      (battery). If it does, find a way to check that it's asleep without waking it, and skip
      the GPU rules while it sleeps.
- [ ] A hard kill (`taskkill /F`) leaves the fans on custom. Consider a watchdog: a scheduled
      task, or a second process, that sets auto if the controller dies.
