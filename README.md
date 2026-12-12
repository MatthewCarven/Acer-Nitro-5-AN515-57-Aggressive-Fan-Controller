# Fan Controller

Fan curves for the Acer Nitro AN515-57. It talks to the same firmware interface NitroSense
uses (`root\WMI`, class `AcerGamingFunction`), so it doesn't need NitroSense, a driver,
or writes to the embedded controller (EC).
How that interface was decoded is in [WORKLOG.md](WORKLOG.md).

## fanctl

```
fanctl status [--watch]             temperatures, fan modes and speeds
fanctl set cpu|gpu|both <0-100>     fixed speed (custom mode), until 'fanctl auto'
fanctl auto                         hand both fans back to the firmware
fanctl max                          both fans to maximum
fanctl run [--config <file>] [--dry-run] [--seconds <n>]
                                    follow the fan curves until Ctrl+C, then auto
fanctl turbo [off|restore]          show whether turbo is on; switch it off by hand; put it back
fanctl config                       print the default config, with comments
```

It needs administrator rights, and the exe's manifest asks for them.

Build and test:

```
dotnet build FanController.slnx
dotnet test FanController.slnx
```

The exe ends up in `src/FanController.Cli/bin/Debug/net10.0-windows/fanctl.exe`.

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
  30 s below 85 °C, and always when fanctl stops. The original setting is saved to
  `%ProgramData%\FanController\turbo-cap.json` before anything changes, so if fanctl dies
  while capped, the next `fanctl run`, or `fanctl turbo restore`, puts it back. The CPU
  normally holds itself at 92 °C, so this is a safety net. It's configured in `turboCap`.
- **Interference.** If something else changes the fans (NitroSense's service, say), the next
  tick notices, says so, and sets them again.

`fanctl config > my.json`, edit, then `fanctl run --config my.json`.

## License

MIT; see [LICENSE](LICENSE).
