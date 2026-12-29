# SoundPicker

A small tray app for switching the default audio device on Windows 10 and 11.

**Download:** get `SoundPicker-<version>-win.zip` from the [latest release](https://github.com/eclectique/SoundPicker/releases/latest),
unpack it into a folder of your own (not Program Files, so that updates can be installed), and start `SoundPicker.exe`. There is
nothing else to install. The program isn't signed, so Windows may ask before it runs it the first time.

<p align="center">
  <img src="https://raw.githubusercontent.com/eclectique/SoundPicker/main/docs/popup-dark.png" width="320" alt="The device list in dark mode: playback and recording devices with volume sliders, and the programs playing through them">
  &nbsp;&nbsp;
  <img src="https://raw.githubusercontent.com/eclectique/SoundPicker/main/docs/popup-light.png" width="320" alt="The same list in light mode">
</p>

- **Click the tray icon** to open the device list; click a device to make it the default.
  The tray icon shows the current playback device (headphones, speakers, …) and is crossed out in red when muted;
  a small blue Bluetooth sign in its upper left corner means the current device is a Bluetooth one.
  Its tooltip shows the volume. Settings > Behaviour can show a speaker with the volume level instead (like Windows' own
  icon), the volume as a number, or the SoundPicker icon.
- **Each device has a volume slider, a mute button and an activity meter.** The mouse wheel over a device changes its volume.
  **Programs playing through a device** (browser, music player, games, system sounds) are listed under it with their own mute
  button and slider, so one program can be silenced while the rest keeps playing. Under a microphone, the button mutes what
  that program records.
  Right-click a program to **play it through another device** (e.g. the browser on headphones, a game on speakers); Windows
  remembers that per program. A name that doesn't fit moves slowly from right to left.
- **A program's volume and mute are remembered**: what you set in the list comes back whenever the program starts again.
- **Mute everything else**: right-click a program to hear only that one, also when others start meanwhile; choose it again to
  bring the rest back.
- **During a call** (Teams, Zoom, Discord, a browser, … using the microphone), other programs can be lowered, e.g. to 20 %, and
  come back afterwards. Turn it on in Settings > Programs.
- **The same sound on two devices** (beta): right-click a second device, or choose it in Settings > Devices.
- **Scroll over the tray icon** to change the volume; **middle-click** it to mute or unmute.
- **Drag a device** in the list to change its place. **Right-click a device** to rename it, mute it, hide it, play a test sound
  (left, then right), set the left/right balance, change its format (sample rate and bits, as on its Advanced tab), turn it
  off (as Disable in the Sound control panel), or make it only the default *communication* device.
- **Badges on a device's icon:** a green check marks the default device, a blue phone the default *communication*
  device (the one call apps such as Teams, Zoom or Discord use), and a Bluetooth sign at the right end of the name a
  Bluetooth device (grey while it isn't connected).
- **Bluetooth headsets** that are paired but not connected are listed faded; click one to connect it and make it the default.
  Right-click a connected one to disconnect it (e.g. to use it with your phone).
- **A list taller than the screen scrolls**: rest the pointer on the arrow at its top or bottom, turn the wheel over the arrow or a
  heading, or use Up/Down.
- **Drag the popup's left or right edge** to make it wider or narrower; the width is kept.
- **Profiles** set devices, volumes and the microphone in one go, e.g. "Calls" = headset at 70 % with the microphone on.
  Use them from the tray menu, a shortcut, the command line, automatically while an app (Zoom, Teams, a game) is running
  (when the app closes, the devices from before come back), or every day at a set time (e.g. a quieter "Night" at 22:00).
- **Microphone**: an optional tray icon shows whether it is muted (click to toggle), and push-to-talk keeps it muted except
  while you hold a key, also a microphone you connect later. Microphone mute covers both the default and the default communication recording device.
- **Volume limit** per device, e.g. headphones never above 60 %, also when the volume keys or other programs raise it,
  and a **volume to start at** whenever a device connects, e.g. headphones at 30 %.
- **Locking the PC** can mute the sound and/or the microphone; unlocking unmutes them.
- **Backup** in the tray menu exports the settings to a file and imports them, also on another PC (devices are matched by name).
- **Keyboard shortcuts** (Alt+Space by default) open the list, step to the next playback device, mute the microphone, or switch
  straight to one device. A short notice above the taskbar says what changed.
- **Automatic switching**: switch to a device as soon as it is connected (e.g. headphones), and/or fall back to the first
  device in your list when the current one is disconnected.
- In the list: Up/Down select, Enter chooses, Left/Right change the volume, M mutes, F2 renames, Esc closes.

<p align="center">
  <img src="https://raw.githubusercontent.com/eclectique/SoundPicker/main/docs/program-menu.png" width="468" alt="Right-click menu of a program: mute it, set it to 100 %, mute everything else, or play it through another device">
  <br><em>Right-click a program to mute everything else or play it through another device.</em>
</p>

## Updates

Once a day SoundPicker asks GitHub whether there is a new version (it sends nothing but its own name and version), and says so
once if there is; you can also check from the tray menu or Settings > Behaviour, or turn the daily check off. Nothing is installed
without your click. An update is only used when it comes from SoundPicker's own release page, has the size and SHA-256 checksum that
GitHub gives for it, and contains the version it says. If the new version can't be put in place, the old one stays.

## Settings

<p align="center">
  <img src="https://raw.githubusercontent.com/eclectique/SoundPicker/main/docs/settings-devices.png" width="800" alt="The Devices page of the settings, with a live preview of the list beside it">
</p>

A **green dot** marks what is new in this version, on the option and on its page's name. The next version clears it;
to clear the dots yourself, choose Clear at the bottom of the settings, or Clear dots in Settings > Behaviour.

**Apply** saves the changes and puts them into effect at once while the window stays open; **OK** does the same and
closes it, **Cancel** drops what wasn't applied yet. The window can be resized or maximised (the device list, the app rules
and the preview get the extra room); it opens at the size it had last time. On a small or highly scaled screen the pages
scroll, so the buttons stay in reach. It is light or dark like Windows apps
(Settings > Personalization > Colors) and uses the high-contrast colours when a contrast theme is on.

| Page | What it does |
| --- | --- |
| General | Popup position: above the tray icon, next to the mouse pointer, a screen corner with an offset, or fixed X/Y coordinates (dragging the popup by its title bar switches to Fixed). Opacity 20–100 %, text size, a fixed popup width (otherwise as wide as the names need), the title bar on or off (without it, open the settings from the tray menu), compact rows, Windows accent colour, and whether to show volume sliders, meters and the sample rate/format. |
| Preview | Beside the pages, the popup as it will look with the settings in the dialog — opacity, text size, rows, colours, sliders, plus the names, order, hidden devices and volume limits from the Devices page — redrawn on every change. Volume levels are samples; with no device connected it shows sample devices. |
| Devices | Untick a device to hide it (only the box ticks; clicking the name just selects it). Select one to rename it, move it up or down, turn it off or on (at once, not on OK), give it its own shortcut, a volume limit, a volume to start at when it connects, or switch to it automatically when connected. Also: list devices that aren't connected or are turned off (off by default), show recording devices, show paired Bluetooth headsets in the popup to connect them, fall back to the first device when the default one is disconnected, and play everything on a second device too (beta, see below). |
| Profiles | Profiles: playback and recording device, their volumes, microphone on/muted, shortcut. |
| Automation | The apps that switch to a profile while they run, and profiles that run every day at a set time. After sleep, the last missed one runs. |
| Programs | Whether each program's volume and mute are remembered, whether long names move, and how far other programs are lowered during a call. A call is when a program from the list there uses a microphone; edit the list to add or remove programs (names as in Task Manager's Details, with or without .exe). |
| Shortcuts | Open or close the list, next playback device, microphone mute, the on-screen notice, the microphone tray icon and push-to-talk. Shortcuts are caught globally with a keyboard hook before other programs see them, so Alt+Space opens SoundPicker instead of a window's system menu, even when another program (PowerToys Run, a chat app) uses the same combination. While a window running as administrator is in front, only combinations no other program owns still work. Shortcuts keep working while the settings window is open (Alt+Space opens the list on top of it); they pause only while a shortcut box is recording a combination. |
| Behaviour | What the tray icon shows (the current device's icon by default; a speaker with the level, the volume as a number, or the SoundPicker icon, with a preview), whether a click also sets the communication device, whether the list closes after a choice, tray-icon wheel and middle-click, the volume step, muting while the PC is locked, Start with Windows, the daily update check, and clearing the green dots. |

<p align="center">
  <img src="https://raw.githubusercontent.com/eclectique/SoundPicker/main/docs/settings-programs.png" width="800" alt="The Programs page of the settings: remembered volumes and lowering other programs during a call">
</p>

Activity meters move while a program plays through a device or records from it. SoundPicker does not open microphones itself,
so it never turns on the Windows "microphone in use" indicator.

**Second device (beta).** Windows can't play to two devices at once, so SoundPicker reads back what the default device plays and plays
it on the second one, a little later (about 0.05 to 0.1 s; how much depends on the devices). In the same room that can sound like an echo; "later by" delays the
second device further, but it can't be made earlier than the first. Each device keeps its own volume. Protected video may stay
silent on the second device. If the default device changes, the second one follows it.

**Lowered or muted for a while.** What a call or "Mute everything else" changed is put back when it is over and when SoundPicker is closed. If
SoundPicker is ended by force, it puts it back at its next start. A volume you change yourself in the meantime stays as you set it.

Settings are stored in `%APPDATA%\SoundPicker\settings.ini`. Start with Windows adds a value to
`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, so put the exe in its permanent folder before you turn it on.

## Command line

For scripts, Stream Deck buttons and the like. A name can be the name you gave a device, its Windows name, or part of it.

```
SoundPicker.exe --list                          connected devices (* default, c communication), their volume and the programs using them
SoundPicker.exe --set "Headphones"              make a device the default
SoundPicker.exe --set-communication "Headset"   make a device the default communication device
SoundPicker.exe --next                          next playback device in your list order (--next-recording for microphones)
SoundPicker.exe --volume 40                     set the volume; +5 / -5 change it; add a name for another device
SoundPicker.exe --mute [on|off|toggle] [name]   mute playback
SoundPicker.exe --mic-mute [on|off|toggle]      mute the microphone
SoundPicker.exe --profile "Calls"               apply a profile
SoundPicker.exe --test-sound [name]             a short tone left, then right
SoundPicker.exe --export settings.ini           save the settings to a file
SoundPicker.exe --import settings.ini           replace the settings (close SoundPicker first, or use Backup in its tray menu)
SoundPicker.exe --version                       print the version
```

The version is also shown at the bottom of the settings dialog and near the bottom of the tray menu.

Exit code 0 = done, 1 = failed (the reason is printed), 2 = wrong arguments.

## Build

The source is in `src`. Building needs only the .NET Framework 4.8 compiler that ships with Windows:

```
powershell -ExecutionPolicy Bypass -File build.ps1            # bin\SoundPicker.exe
powershell -ExecutionPolicy Bypass -File build.ps1 -Package   # also dist\SoundPicker-<version>-win.zip
```

Diagnostics: `SoundPicker.exe --dump devices.txt` lists the devices; `--render popup.png [light|dark]`,
`--render-settings settings.png [page] [light|dark]` and `--render-osd notice.png` draw the windows to images.
