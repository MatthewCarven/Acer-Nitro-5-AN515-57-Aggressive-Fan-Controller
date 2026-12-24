## What's new in v0.3.0

- **A graph.** **Show graph** in fantray's menu, or a double-click on its icon, shows the CPU and
  GPU temperatures and both fans' speeds over the last 5 minutes, 15 minutes or hour. It asks the
  firmware for nothing extra. With it open, all of fantray took about 0.04% of the processor on
  the laptop it was made on.
- **Louder default curves.** Both fans now speed up sooner. The GPU fan reaches 100% when the GPU
  is at 60 °C (it was 75 °C), so expect to hear it in games. For less noise, choose
  **Open config** in the menu, raise the temperatures in the first `gpuFan` rule, save, then
  choose **Reload config**.

**Updating:** choose **Exit** in fantray's menu, replace the exe, and start it again. If there's
a `fan.config` beside it, that's kept, so your curves stay as they are; to get the new ones,
rename it first. If you never opened the config, you'll have the new curves straight away.

## Download

- **fantray.exe**: the tray app. Put it in a folder of its own (it keeps its `fan.config` there)
  and run it. Its icon shows the CPU temperature; right-click it for the menu.
- **fanctl.exe**: the command-line version (`fanctl status`, `fanctl run`, `fanctl turbo off`, …).

Each is a single file with .NET built in, so there's nothing else to install. Both ask for
administrator rights, because the firmware's interface refuses anything else.

**Windows SmartScreen** will probably say "Windows protected your PC", because the exes aren't
code-signed. Click **More info**, then **Run anyway**. `SHA256SUMS.txt` has their checksums.

**Made for the Acer Nitro 5 AN515-57.** Other Acer Nitro and Predator laptops may expose the same
`AcerGamingFunction` interface, but none are tested. On another model, try `fanctl status`
first, then `fantray --dry-run` (which reads everything and writes nothing), before letting it
drive your fans. To start it with Windows, tick **Start with Windows** in its menu.

MIT licence, no warranty. How it works, and how it was worked out:
[README](https://github.com/MatthewCarven/Acer-Nitro-5-AN515-57-Aggressive-Fan-Controller#readme).
