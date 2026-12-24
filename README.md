# Fan Controller

[![build](https://github.com/MatthewCarven/Acer-Nitro-5-AN515-57-Aggressive-Fan-Controller/actions/workflows/build.yml/badge.svg)](https://github.com/MatthewCarven/Acer-Nitro-5-AN515-57-Aggressive-Fan-Controller/actions/workflows/build.yml)

Fan curves for the Acer Nitro AN515-57. It talks to the same firmware interface NitroSense
uses (`root\WMI`, class `AcerGamingFunction`), so it doesn't need NitroSense, a driver,
or writes to the embedded controller (EC).
How that interface was decoded is in [WORKLOG.md](WORKLOG.md).

## Download

Get `fantray.exe` (the tray app) and/or `fanctl.exe` (the command line) from the
[latest release](https://github.com/MatthewCarven/Acer-Nitro-5-AN515-57-Aggressive-Fan-Controller/releases/latest). Each is one file with .NET built in, so there's
nothing to install. Put `fantray.exe` in a folder of its own and run it. Windows SmartScreen
will probably warn about an unrecognised app, because the exes aren't code-signed: click
**More info**, then **Run anyway**.

It's made for the Acer Nitro 5 AN515-57. Other Acer Nitro and Predator models may have the
same firmware interface, but none are tested. On one, run `fanctl status` and then
`fantray --dry-run` (which writes nothing) first.

Every push to `main` is built and tested by GitHub Actions. A version tag (`v0.1.0`)
publishes a release.

## fanctl

```
fanctl status [--watch]             temperatures, fan modes and speeds
fanctl set cpu|gpu|both <0-100>     fixed speed (custom mode), until 'fanctl auto'
fanctl auto                         hand both fans back to the firmware
fanctl max                          both fans to maximum
fanctl run [--config <file>] [--dry-run] [--seconds <n>]
                                    follow the fan curves until Ctrl+C, then auto
fanctl turbo [off|restore]          show whether turbo is on and what holds it off; switch it
                                    off by hand (it stays off until restore); put it back
fanctl startup [on|off]             whether fantray (beside fanctl.exe) starts with Windows
fanctl config                       print the default config, with comments
```

It needs administrator rights, and the exe's manifest asks for them.

Build and test:

```
dotnet build FanController.slnx
dotnet test FanController.slnx
```

The exes end up in `src/FanController.Cli/bin/Debug/net10.0-windows/fanctl.exe` and
`src/FanController.Tray/bin/Debug/net10.0-windows/fantray.exe`.

## fantray (the tray app)

`fanctl run` behind a notification-area icon. The icon shows the CPU temperature: green
under 70 °C, orange under 85 °C, red above. A blue bar along the bottom means turbo is off.
Grey means it's starting up, and a black "!" means the last tick failed and the fans went
back to the firmware.

![fantray's icons at 16-32 px](docs/tray-icons.png)

Hover for the mode, temperatures, fans and turbo. Right-click for:

- **Show graph** (or double-click the icon). CPU and GPU temperatures over the last 5 minutes,
  15 minutes or hour, with both fans' speeds underneath. The 95 °C heat guard is the dashed red line,
  and red shading marks when it had turbo off. A break in a line means there were no readings
  then (asleep, say). It draws the readings fantray takes anyway, so it asks the firmware for
  nothing more. It redraws once a second while it's open, for about 3 ms of CPU each time, and
  nothing runs once it's closed.
- **Fans: curves / curves, minimum 65% / firmware auto / max (100%).** With the minimum, each fan
  follows its curve but never drops under 65%, and never goes back to auto: about 4,500 rpm for the
  CPU fan and 5,200-5,600 for the GPU fan on this laptop. In every mode the sensors keep being
  read, and the 95 °C guard still applies. fantray always starts on the plain curves.
- **Turbo boost.** Untick it to switch turbo off by hand (the same hold as
  `fanctl turbo off`, so it lasts across restarts until you tick it again).
- **Start with Windows.** Tick it and fantray starts at every sign-in, with administrator rights
  and no UAC prompt. That's a Task Scheduler logon task, `\FanController\fantray`, with no time
  limit, run on battery too, at normal priority. Untick it to remove the task. If you move
  `fantray.exe`, tick it again from the new place. `fanctl startup on|off` does the same from
  a terminal.
- **Open config, Reload config, Open log.** The config is `fan.config` beside `fantray.exe`
  (or `--config <file>`); the log is `%ProgramData%\FanController\fantray.log`.
- **Exit.** The fans go back to auto, and the guard lets go of turbo; logging off and
  shutting down do the same.

It warns with a notification when the guard fires, when it lets go, and when a tick fails. It
also warns if the power switches between mains and battery 6 or more times in a minute, at most
once every 10 minutes: unless you're moving the charger around, that's a loose plug or port, and
at this laptop's current that can get hot.
`fantray --dry-run` reads and shows everything but writes nothing, so it can sit beside a
running `fanctl run`. Only one program drives the fans at a time: a real `fantray` and
`fanctl run` refuse to start while the other is running.

## How `run` decides

- **Temperatures.** Each reading is replaced by the median of the last 5, which throws away
  short spikes, and then smoothed. The fans are left alone until the first 5 readings are
  in, because fanctl's own start spikes the CPU sensor.
- **Speeds.** Each fan runs at the highest percent its rules ask for. A rule is a sensor (`cpu`,
  `gpu`, `system`) and a curve of `[°C, %]` points. Below every rule's first point, the fan goes
  back to the firmware's own auto curve, so idle is left to Acer.
- **What a percent means.** The firmware counts a custom percent from auto's current speed (0%)
  up to the fan's maximum (100%). No setting can run a fan slower than Acer's own auto would.
- **Slowing down.** A fan slows down only once the temperature is `hysteresisC` below the point
  that set its speed.
- **Failures.** A failed or implausible reading, a failed write, Ctrl+C, closing the window,
  logoff or shutdown all hand both fans back to auto. A hard kill (`taskkill /F`) can't be
  caught; if one happens, the fans stay at their last custom speed until `fanctl auto`.
- **Heat guard (turbo cap).** If the smoothed CPU temperature stays at or above 95 °C for 3 s,
  both fans go to 100% and turbo boost goes off through the power plan's (hidden) processor
  performance boost mode, so the CPU runs at its 2.5 GHz base clock. Turbo comes back after
  30 s below 85 °C, and always when fanctl stops. The CPU normally holds itself at 92 °C, so
  this is a safety net. It's configured in `turboCap`.
- **Turbo off by hand.** `fanctl turbo off` switches turbo off until `fanctl turbo restore`,
  across `fanctl run`s and their guard. Measured on this laptop under a sustained all-core
  load: the CPU runs at **70 °C instead of 92 °C**, with the CPU fan at about 4,100 rpm
  instead of 5,700, for about 30% less work done.
- **Turbo state file.** `%ProgramData%\FanController\turbo-cap.json` records, per power
  scheme, the original boost mode (written before anything changes) and who holds turbo off:
  by hand, and/or a running fanctl's guard. The original goes back only when the last holder
  lets go. If a fanctl dies while capping, the next `fanctl run` or `fanctl turbo restore`
  puts it back.
- **Interference.** If something else changes the fans (NitroSense's service, say), it says so
  and sets them again. A changed speed is noticed on the next tick. The fan *modes* are
  checked only every 5 minutes (`modeCheckSeconds`), on waking up, and when the power source
  changes, because asking the firmware for them stops every CPU core for about 6 ms, which is
  long enough to upset a live USB microphone. While the heat guard is active they're checked
  every tick.

`fanctl config > my.json`, edit, then `fanctl run --config my.json`.

## License

MIT; see [LICENSE](LICENSE).
