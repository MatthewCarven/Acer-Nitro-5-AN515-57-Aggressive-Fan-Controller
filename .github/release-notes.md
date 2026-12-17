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
