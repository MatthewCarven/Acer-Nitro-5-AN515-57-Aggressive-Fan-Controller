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
- [ ] Settle the custom floor at idle (H1/H2/H3): can custom 0% go as low as auto's idle,
      ~2,650 RPM? If it can, fanctl can own the whole range and back off fast itself. If not, the
      last part of the back-off is always Acer's.
- [ ] Quicker on the gas: poll every 500 ms, take the median of 3, use lighter smoothing (aim to
      decide in ~1-1.5 s, not ~4-5 s). Then check at idle that the CPU's one-second spikes don't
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
