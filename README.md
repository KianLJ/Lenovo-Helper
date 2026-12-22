# Lenovo Helper

A small Windows tray app for controlling a Lenovo LOQ laptop. Built for the LOQ 17IRX10 (83JH); other models are untested.

It switches power modes, refresh rate, GPU mode, keyboard light and colour, the Windows key lock and the battery charge limit, and shows battery, CPU, GPU and memory details. It can also switch settings when you plug in or unplug, and while a game runs. It finds games installed with Steam, Epic, Xbox, GOG, Ubisoft, EA, Riot, Rockstar and Battle.net.

Custom mode runs on your own CPU and GPU power and temperature limits, and your own fan curve. Limits never go past what Lenovo uses in its own modes, and from 85 °C the fans are never slower than Lenovo's. New settings get a 60-second trial, and the app returns to Balanced when you unplug, quit or run too hot. It takes one reading a minute while Custom mode is on.

It can also show its own taskbar in place of the Windows one. It shows open windows with live previews, temperatures, battery and the power mode. Resting the mouse on a reading shows its details. That is a separate program without admin rights, off by default, and a watchdog brings the Windows taskbar back if it stops.

While its windows are closed it reads nothing and waits for Windows to wake it. History graphs and heat alerts are also exceptions: they are off by default and take one reading a minute.

## Run

Needs Windows 11, the .NET 10 SDK or newer, and admin rights (Lenovo's controls require them).

- Try it: `dotnet build src/App -c Release`, then start `src/App/bin/Release/net10.0-windows/LenovoHelper.exe`
- Install, add to the Start menu, and start at sign-in: `./install.ps1`
- Remove: `./install.ps1 -Uninstall`

## Updates

The installed app checks this repo's releases shortly after it starts and then once a day. It installs a newer version by itself when none of its windows are open, and puts the old one back if the new one can't start. Turn this off under Advanced.

To publish an update, raise `Version` in `src/App/App.csproj` and push to `main`. GitHub runs the tests, then builds and publishes the release.

## Test

`dotnet run --project tests` runs the logic tests against a fake laptop. No test changes a hardware setting.

- `-- --live` prints real readings
- `-- --shots <folder>` draws every window
- `-- --taskbar` swaps the real taskbar for half a minute, and crashes the bar on purpose
- `-- --windows <picture>` clicks through real test windows on the bar, `-- --drag` moves and unpins buttons, and `-- --bar` measures its CPU use
- `-- --measure closed` measures CPU use. Also takes `open`, `background` and `games`

## Layout

- `src/Hardware`: everything that talks to the laptop, with no interface code
- `src/App`: tray icon, panel, dashboard and keybinds
- `src/Taskbar`: the optional taskbar and its watchdog
- `tests`: checks and measuring tools
