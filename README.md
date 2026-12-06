# Quiver

A taskbar app launcher for Windows 10 and 11. Pin one icon, then click it (or press **Ctrl+Alt+Space**) to open a popup of all your apps just above the taskbar. You can organize the apps into sections, search them by typing, and see at a glance which ones are already open.

<p align="center"><img src="docs/quiver-popup.png" alt="Quiver's popup opening above the taskbar" width="480"></p>

### What is it?

If your taskbar is crowded with pinned apps, or your desktop is covered in shortcuts, Quiver tidies them into one place. You pin a single icon to your taskbar, and clicking it opens a panel with all your apps, grouped however you like: Work, Office, Games, Utilities…

- **One click (or Ctrl+Alt+Space) from anywhere.** The panel opens right above the taskbar, ready to go.
- **Type to find.** Start typing a name and press Enter. No scrolling or hunting.
- **Your own sections.** Group apps into folders. Collapse the ones you rarely use, and drag apps to put them in the order you want.
- **Knows what's already open.** Apps that are running show a small bar, and clicking one switches to its window instead of opening a second copy.
- **Light and simple.** There's no installer, account or internet connection, and it follows your Windows light/dark theme.

## Install

**[Download the latest version from the Releases page](../../releases/latest)**: pick **Quiver-…-win-x64.zip** under *Assets*. The release page walks through installing and pinning it. Nothing else needs installing.

Windows may say **"Windows protected your PC"** the first time, because Quiver isn't code-signed. Click **More info → Run anyway**.

## Building it yourself

1. Open `Quiver.sln` in Visual Studio 2022/2026 and build (.NET 10, WinForms, no NuGet packages).
2. To make the same self-contained download the Releases page has:
   `dotnet publish Quiver -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish`
3. Releases are built automatically by GitHub (`.github/workflows/release.yml`) whenever a `v*` tag is pushed.

## Setting up

1. Put Quiver.exe in a permanent folder and run it.
2. Pin it: right-click **Quiver.exe** in File Explorer → **Pin to taskbar** (on Windows 11, under **Show more options**).
3. Click ⚙ → **Import desktop shortcuts…** and tick the apps you want.
4. Optional: ⚙ → **Start with Windows**. Quiver then starts hidden at sign-in, so the first click is instant too.

## Using it

| Do this | Get this |
|---|---|
| Click the pinned icon | Popup opens near the icon. Click again, press Esc or click away to close it |
| **Ctrl+Alt+Space** (anywhere) | Popup opens centred above the taskbar, ready to type. Change or turn off the hotkey under ⚙ → Global hotkey |
| Start typing | Filters as you type. **Enter** opens the top match |
| Arrow keys / PgUp / PgDn | Move the selection |
| Click an app with a dot under it | That app is already open, so Quiver switches to its window (restoring it if minimised) |
| **Shift+click**, middle-click or **Shift+Enter** | Starts a new copy even if one is already open |
| **Ctrl+Shift+click** or **Ctrl+Shift+Enter** | Run as administrator |
| Drag an app within the popup | Reorders it. Drop it in another section to move it there (onto a collapsed header to add it to that section). Esc cancels |
| Right-click a section header | **Sort A–Z** (undoes custom ordering) or **Open this folder** |
| Right-click an app | Switch to / Open new window, Run as administrator, Open file location, Remove from Quiver |
| Drag an .exe, shortcut, file or folder from Explorer onto the popup | Adds it (into whichever section you drop it on) |
| Click a section header | Collapse or expand it. This is remembered, and search still finds apps in collapsed sections |
| Right-click the pinned icon | Jump list with the same apps |

## How the list is organised

Everything comes from one folder (default `%APPDATA%\Quiver\Shortcuts`; ⚙, then **Open shortcuts folder**):

```
Shortcuts\
  Outlook.lnk                ← root items: top of the popup / "Tasks" in the jump list
  1 - BSLW Tools\            ← subfolder = a named section
      Tally.lnk
      Quire.lnk
  2 - Utilities\
      WizTree.lnk
```

* A leading `1 - `, `02.` or similar sets the order and is hidden from the name.
* ` - Shortcut` suffixes are stripped from names too.
* Changes to the folder show up within a second; you never need to restart.
* ⚙, then **Change shortcuts folder…**, lets you point Quiver at a OneDrive folder if you want the same launcher on several PCs.

## Notes

* **Remove from Quiver** sends only Quiver's copy of the shortcut to the Recycle Bin. The app itself isn't touched.
* Jump lists show a limited number of entries in custom categories (Windows decides how many). The popup has no limit.
* Settings live in `%APPDATA%\Quiver\settings.json`: view, columns, jump list, hotkey, collapsed sections, and your drag order.
* Drag order is saved in settings, not by renaming files. New shortcuts go to the end of a section that has a custom order.
* The running dot works for anything that launches a normal .exe, including Velopack/Squirrel-installed apps. Web links, Store apps and documents don't get a dot. Apps on another virtual desktop count as not running.
* The light/dark theme and accent colour follow Windows and refresh every time the popup opens.

## How the toggle works

Quiver stays resident after its first launch and has no visible window while hidden. Clicking the pinned icon starts a second `Quiver.exe`. That instance hands its foreground rights to the resident one, signals it through a named event, and exits. The resident instance then shows the popup. Clicking the taskbar button while the popup is open "minimizes" it, which Quiver treats as hide. A 400 ms debounce stops the click that closed the popup from immediately reopening it.

| File | What's in it |
|---|---|
| `Program.cs` | Single-instance handling, `--background`, `--launch` |
| `LauncherForm.cs` | The popup: positioning, show/hide, menus, keyboard, folder watcher |
| `LauncherView.cs` | Owner-drawn grid/list, filtering, hit-testing, drag and drop |
| `JumpListBuilder.cs` | Taskbar jump list via `ICustomDestinationList` |
| `IconCache.cs` | 48 px shell icons from the system image list |
| `ShellActions.cs` | Launch, import, recycle, Start with Windows |
| `RunningApps.cs` | Which apps have windows open, and switching to them |
| `Native.cs` | P/Invoke and COM declarations |
