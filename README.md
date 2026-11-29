# DeskDock

A Mac-style dock, menu bar, search and Start panel for Windows 11. Written from scratch in C#, with no third-party code and nothing to install: it builds with the compiler that ships with Windows.

![The menu bar on top, the dock at the bottom with the pointer on Notepad, and the search bar showing apps, settings and files for "pa"](docs/overview.png)

While DeskDock runs, the Windows taskbar is hidden. When DeskDock exits, the taskbar comes back exactly as it was.

**[Download the latest version](https://github.com/fferi16/DeskDock/releases/latest)** (64-bit Windows 11, nothing else to install)

## What you get

### Dock

- File Explorer, the app grid, search, your pinned apps, the apps that are running, and the Recycle Bin, on a frosted-glass plate at the bottom of every display.
- Icons grow under the pointer, a label shows the name, a dot marks each open window (three at most), and a starting app bounces.
- **Click** starts the app or brings it to the front; clicking the app that is in front minimises it.
- **Several windows of one app** (say, three Excel workbooks): rest the pointer on the icon, or click it, and the windows appear above it with live previews. Click a preview to switch to it; its `x` or a middle-click closes it.
- **Middle-click** or **Shift+click** opens a new window. **Right-click** lists the windows and offers *Keep in Dock*, *Show in Folder* and *Close*.
- **Drag** an icon sideways to reorder it. Drop a program or shortcut on the plate to pin it, a file on an app to open it with that app, anything on the Recycle Bin to recycle it.
- Right-click the plate for the settings. **Size and Magnification…** opens two sliders, as on a Mac: drag them and every dock follows live (dragging the magnification slider shows the magnification on the dock); the space the dock keeps free on the screen follows when you let go. The arrow keys and the mouse wheel move them too. The same menu turns magnification, the menu bar, the Windows key and starting with Windows on or off.
- Maximised windows stop above the dock, and it slides away while a full-screen app is in front.

### Menu bar

- One on every display, each with its own frosted glass; windows on that display stop below it.
- The top-left button opens the Start panel on that display (right-click it for a short system menu).
- The name of the app in front; click it to minimise or close that window.
- Clock (click for notifications and the calendar), quick settings, search, battery, network, and sound (scroll over it to change the volume).
- `^` lets the real Windows taskbar slide in for a moment, for the tray icons.

### Search

Opens from the dock's blue icon, the menu bar's magnifier, or **Win+S**, in the middle of the screen and ready for typing.

- Finds **apps**, **Settings pages** and **files and folders** (through the Windows index, so answers arrive while you type), and works out sums such as `12*7,5`.
- Arrows move, **Enter** opens, **Shift+Enter** shows a file in its folder, **Esc** clears or closes, **Ctrl+V** pastes.
- The last two rows hand your words to a web search (Google, in your browser) or to the original Windows Search.

### Start panel

![The Start panel under the menu bar's top-left button: search, most used apps, recent files, folders, account and power](docs/start.png)

Opens from the menu bar's top-left button or a tap of the **Windows key**.

- Type and it searches exactly as the search bar does.
- The ten apps you start most, your five most recent files, and shortcuts to Documents, Downloads, Pictures and Desktop.
- Bottom row: your account, Settings, power (lock, sleep, restart, shut down, log out), and `...` for Task Manager, the dock's settings, the original Start menu and quitting DeskDock.

### App grid

![Every installed app in a grid over the blurred wallpaper, with a search field on top](docs/apps.png)

Opens from the dock's Apps icon or *All Apps* in the Start panel. Every installed app over the blurred wallpaper; type to filter, arrows to move, Enter to start, Esc to close. Right-click an app for *Keep in Dock*.

## Download and run

1. Download `DeskDock-x.y.z.zip` from the [latest release](https://github.com/fferi16/DeskDock/releases/latest).
2. Unzip it into a folder that will stay where it is, for example `Documents\DeskDock`. DeskDock keeps its settings next to the program and starts from there at every sign-in.
3. Start `DeskDock.exe`. The program is not code-signed, so Windows SmartScreen may say it protected your PC: choose **More info → Run anyway**. You can compare the download with `SHA256SUMS.txt` from the same release.

It needs 64-bit Windows 11; the .NET Framework it runs on is part of Windows. Built and used on Windows 11 (25H2).

To remove it: right-click the dock's plate, untick *Start with Windows*, choose *Quit DeskDock* (the taskbar comes back), then delete the folder.

### Build it yourself

No SDK is needed: `build.ps1` uses the .NET Framework compiler built into Windows.

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
.\DeskDock.exe
```

### Starting and stopping

DeskDock starts with Windows from then on: at every start it makes sure your sign-in programs contain it (and point to where the program is now). To stop that, right-click the dock's plate and untick *Start with Windows*.

```
DeskDock.exe              run
DeskDock.exe --settings   open the size and magnification sliders of the running copy
DeskDock.exe --search     open or close the search bar of the running copy
DeskDock.exe --start      open or close the Start panel of the running copy
DeskDock.exe --apps       open or close the app grid of the running copy
DeskDock.exe --quit       ask the running copy to exit (the taskbar comes back)
DeskDock.exe --restore    put the Windows taskbar back after a crash or a kill
```

Settings live in `config.json` beside the program. The only registry entry DeskDock writes is its sign-in entry (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, value `DeskDock`).

> The interface is available in **English and Hungarian** and follows the Windows display language.

## If something goes wrong

DeskDock switches the taskbar to auto-hide and hides its window (and hides it again the moment Explorer shows it); the original state is written to `taskbar.state` first, so it survives a crash. When Windows shuts down or you sign out, DeskDock gives the taskbar back straight away, so the next sign-in starts with the normal taskbar until DeskDock is up again. If DeskDock is ever killed and the taskbar stays away, run `Restore taskbar.cmd` (or `DeskDock.exe --restore`), or simply start DeskDock again and quit it normally.

## Good to know

- **Several displays:** every display gets its own dock and menu bar, each with its own frosted glass. The docks share the pinned apps: pin, unpin or reorder on one and the others follow. *Dock on Every Display* in the dock's settings keeps the dock on the primary display only. The Start panel (from the Windows key), the search bar and the app grid open on the display the pointer is on. Plugging a display in or out adds or removes its dock and bar.
- The glass shows the softened **wallpaper** behind the dock and the menu bar, not the windows: Windows' own blur switches do not work for a rounded window that never takes focus, so DeskDock makes the frosted picture itself.
- A tap of the **Windows key** and **Win+S** are redirected to DeskDock by a low-level keyboard hook that looks at those keys only; every other key and shortcut passes straight through. Turn it off in the dock's settings to get the original behaviour back.
- **File search** finds what Windows has indexed (by default your user folders).
- The original Start menu and Windows Search are never removed, only left unused: both stay one click away.
- Desktop icon helpers that assume a fixed icon grid may need to re-read it, because the reserved space changes the grid's row spacing.

## How it works

- The dock and the menu bar are per-pixel-alpha windows (`UpdateLayeredWindow`) that never take focus. Both register as application desktop toolbars, so Windows keeps maximised windows off them and reports full-screen apps.
- Windows are grouped into apps by their AppUserModelID (store apps) or program path; previews are live DWM thumbnails.
- The app list is the shell's own `shell:AppsFolder`; "most used" comes from the launch counts Windows keeps; files come from the Windows Search index over OLE DB.
- The source stays C# 5, because that is what the built-in compiler understands: no `$""`, `?.`, `nameof` or `out var`.

## Diagnostics

Each of these draws into a picture or a text file and changes nothing on screen:

```
DeskDock.exe --snapshot out.png [n]             the dock, item n hovered
DeskDock.exe --search-snapshot out.png words    the search bar's answer, plus timings
DeskDock.exe --start-snapshot out.png           the Start panel, plus its most-used list
DeskDock.exe --settings-snapshot out.png        the size and magnification sliders
DeskDock.exe --apps-snapshot out.png            the app grid, plus the list of apps it found
DeskDock.exe --dump out.txt                     the dock items and what they were matched to
DeskDock.exe --bench out.txt                    how long the recurring jobs take
DeskDock.exe --readme-shots docs                the pictures on this page, drawn from sample data
```

An empty `stats.req` beside the program makes the running copy write `stats.txt` (animation state and redraw counts) within a few seconds. Errors go to `error.log`.

## License

[MIT](LICENSE)
