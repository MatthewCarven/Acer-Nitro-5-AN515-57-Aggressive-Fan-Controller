# Fan Controller — TODO

- [x] Matthew: `git init` this folder (2026-12-12).
- [x] First write test (2026-12-12): set custom, CPU fan to 80%, back to auto with
      `0x410009`. All three worked; see the worklog.
- [x] Exercise the GPU fan's speed setter (`SetGamingFanSpeed(4 | pct << 8)`): works.
- [x] Map percent → RPM for both fans (sweep, 2026-12-12; table in the worklog, samples in
      `data/`). The bottom rows only hold for a hot day; see the correction.
- [ ] Find how custom mode's bottom relates to auto (H1/H2/H3 in the worklog's correction):
      repeat 0 / 10 / 20% under CPU load and from a cold start, comparing each against auto.
      Matthew has heard it quieter than today's 10% on cooler days.
- [ ] Find out whether NitroSense / `PSSvc` overwrites settings written by another
      program (it didn't within 12 s), and on which events (a timer, resume, AC/battery switch, opening the app).
- [ ] Check whether the EC overrides custom speeds when things get hot (a minimum speed
      exists at 70-77 °C; see the sweep). Check this under sustained load before trusting
      low percentages.
- [x] Stack: C# / net10.0-windows (Matthew, 2026-12-12).
- [x] Step 1: engine + `fanctl` (status / set / auto / max / run / config) + 76 tests.
- [x] First live `fanctl run` under CPU load (2026-12-12): it works end to end; see the worklog.
- [ ] Try `fanctl set cpu 60` once: the first use of mixed modes (CPU custom, GPU auto,
      `0x430009`). The live run did drive mixed modes (`CPU Custom, GPU Auto`) through the
      loop, which worked, but `set` hasn't been run.
- [ ] Does more fan help? Run the same load on auto and then under fanctl, and compare
      `% Processor Performance` / clock. Temperature can't tell, because it sits at 92 °C
      either way.
- [ ] Hold time: keep a fan's speed for N seconds after the curve asks for less. The live run
      went 100% → auto in 3 s after the load stopped, so bursty loads would make the fans swing.
- [ ] NitroSense: does it ever re-apply its profile by itself (on resume, AC/battery, opening
      its window)? Nothing interfered during the 100 s live run. The Custom 50/40 seen
      afterwards was Matthew switching it back by hand, not NitroSense acting on its own.
- [ ] Tune the default curves on real loads (the chess engine, games). The GPU fan's CPU rule
      is a guess that the two share heat pipes.
- [ ] Step 2: tray app (WinForms NotifyIcon), showing temperatures and RPM in a tooltip, with
      a menu for auto / max / curves.
- [ ] Step 3: start at logon with highest privileges (a scheduled task), then reapply after
      sleep/resume and AC/battery switches.
- [ ] Step 4: curve editor in the tray app.
- [ ] GPU temperature: find out whether NVML polling wakes the dGPU from Optimus sleep
      (battery). If it does, find a way to check that it's asleep without waking it, and skip
      the GPU rules while it sleeps.
- [ ] A hard kill (`taskkill /F`) leaves the fans on custom. Consider a watchdog: a scheduled
      task, or a second process, that sets auto if the controller dies.
