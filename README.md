# Windowly

One light app for window sizes, widgets, icons and the taskbar on Windows 11.

- **Agent** (`Windowly.exe`): always running, native, lives in the system tray.
- **Studio** (`Studio\Windowly.Studio.exe`): settings, open only when you need it. Needs the .NET 10 Desktop Runtime.
- **Core**: settings, theme and sign-in startup, shared by both.

## Build and run

    powershell -ExecutionPolicy Bypass -File scripts\build.ps1
    dist\Windowly.exe

`Windowly.exe --quit` closes the agent. Tests: `dotnet test`. Building needs the .NET 10 SDK and Visual Studio's C++ tools.

Window rules: in Studio, open Windows, tick apps and choose a preset. `Ctrl+Alt+Shift+B` returns the
current window to its rule. Rules match an app by its program file name, such as `firefox.exe`.

Icons: Studio can give apps in Start icons that match the widgets. Exact copies of the original
shortcuts are kept, and turning the switch off puts them back. **Turn it off before you delete Windowly.**
Shortcuts shared by all users need an administrator's permission once; their originals are in
`%ProgramFiles%\Windowly`. Microsoft Store apps can't be changed in Start.

Dock: turn it on in Studio under Dock; it starts with the apps pinned to the taskbar. It slides away when a
window needs the space and comes back when the mouse goes to the bottom of the screen. Drag icons to reorder
them, right-click for more, middle-click for a new window. With the Windows taskbar hidden, a bottom
corner of the screen still brings it up, unless the status bar is on.

Status bar: language, Wi-Fi, sound, battery, time and new notifications beside the dock, while the Windows
taskbar is hidden. The arrow lists the apps in the background, other clicks open Windows'
own panels; scroll over the sound symbol to change the volume.
The dot for new notifications uses a number that Windows doesn't document, so an update could end it.

With the status bar on, the Windows taskbar is never seen. It keeps running, invisible, and an unseen window
with its name hears which apps are in the background and passes everything on to it. Quitting Windowly
brings it back; after a crash, starting Windowly again and quitting it does the same.

Settings are in `%AppData%\Windowly\settings.json`; edits apply as soon as you save.
Set `WINDOWLY_DATA_DIR` to try things with a separate settings folder, without touching sign-in startup.

## Measurements

Agent idle, 15 seconds, Release build.

- Stage 1, Foundation: 4.3 MB private memory, 16.3 MB working set, 0 to 16 ms CPU
- Stage 2, Window rules: 4.1 MB private memory, 14.5 MB working set, 0 to 16 ms CPU
- Stage 3, four clock widgets: 15 to 18 MB private memory, 33 to 36 MB working set, 0 ms CPU
- Stage 3, three music widgets and a large photo: 27 to 31 MB private memory, 55 to 59 MB working set, 0 to 16 ms CPU
  while playing, no growth over 45 songs
- Stage 3, four calendars and seven notes: 25 MB private memory, 63 MB working set, 0 ms CPU
- Stage 3, four weather widgets: 22 MB private memory, 48 MB working set, 0 ms CPU
- Stage 5, icons in Start with one clock: 14 MB private memory, 39 MB working set, 0 to 16 ms CPU in 8 seconds.
  Icons are made by a separate run that closes when done: about 115 took 15 to 20 seconds and up to 68 MB
- Stage 6, dock with 13 icons and four widgets: 19 MB private memory, 60 MB working set, 0 ms CPU in 8 seconds.
  Memory only needed for drawing is given back after 3 quiet seconds; before that it was 36 and 68 MB
- Status bar, with the dock and four widgets: 20 MB private memory, 63 MB working set, 0 to 16 ms CPU in 8 seconds

Moving clock hands are drawn by Windows' compositor (dwm.exe), not by the agent. Three visible analog
clocks added about 11% of one CPU core and 2.5% GPU there. Clocks fully behind other windows pause and
add nothing measurable.

## Credits

Weather data by [Open-Meteo.com](https://open-meteo.com/), under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).
