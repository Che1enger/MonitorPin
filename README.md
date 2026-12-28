# MonitorPin

Choose which monitor each Windows app opens on.

Windows has no setting for this: an app opens wherever it last remembered being, if it remembers at all. MonitorPin runs in the tray, notices when an app from your list starts, and moves its window to the monitor you picked. It works however the app was launched: Start menu, taskbar, shortcut or startup.

![MonitorPin main window](docs/screenshot.png)

## Features

- A map of your monitors showing which apps go where. Click a monitor to see its number on the real screen.
- Six window positions: as is, maximized, or the left, right, top or bottom half.
- Pick apps from the ones open now, from everything installed, or by choosing a file. Microsoft Store apps and browser web apps (PWAs) are supported.
- One button to rearrange the windows that are already open.
- Optional lock screen wallpaper, or a picture of your choice, on the other monitors. Windows shows the lock screen only on the main one and leaves the rest black.
- Optional start with Windows.
- Light and dark theme, following the system.

## Requirements

64-bit Windows 11, or Windows 10 version 1903 or later. The app needs .NET Framework 4.8, which those versions already include. So far it has been tested on Windows 11 only.

## Download

Get [MonitorPin.exe](https://github.com/Che1enger/MonitorPin/releases/latest/download/MonitorPin.exe) from the latest release and run it. There is no installer. Releases are built from this repository by [GitHub Actions](.github/workflows/release.yml).

## Build it yourself

There is nothing to install. The build script uses the C# compiler that ships with Windows:

```powershell
git clone https://github.com/Che1enger/MonitorPin.git
cd MonitorPin
powershell -ExecutionPolicy Bypass -File build.ps1
```

This creates `MonitorPin.exe`, a single file you can put anywhere.

## Usage

The interface is currently in Russian only. These are the main controls:

| Label | Meaning |
| --- | --- |
| Добавить приложение | Add an app |
| Расставить открытые окна | Move windows that are already open |
| Открыть | Launch the app, or move its open window |
| Запускать вместе с Windows | Start with Windows |
| Обои на втором мониторе при блокировке | Show the lock screen wallpaper on the other monitors |
| Своя картинка / Другая картинка | Choose your own picture for them |
| Вернуть обои блокировки | Go back to the lock screen wallpaper |
| Как обычно | Keep the window's own size |
| На весь экран | Maximized |
| Левая / Правая / Верхняя / Нижняя половина | Left / right / top / bottom half |

1. Run `MonitorPin.exe` and click **Добавить приложение**.
2. Select one or more apps, choose a monitor, and confirm.
3. Turn on **Запускать вместе с Windows** if you want the rules to apply after every restart.

Closing the window keeps MonitorPin running in the tray. To quit, right-click the tray icon and choose **Выход**.

## Good to know

- **Only app launches are handled.** Once an app has been open for more than 30 seconds, its new windows are left where they appear.
- **A window may flash briefly in its old place** before it is moved, because some apps restore their own position after opening.
- **Apps running as administrator** can only be moved if MonitorPin also runs as administrator.
- **The lock screen wallpaper needs administrator rights once.** Turning it on installs a small helper, `LockPicture.exe`, in `C:\Program Files\MonitorPin`, and a certificate for it; [details below](#lock-screen-wallpaper). Turning it off removes both, so do that before you delete MonitorPin.
- **The other monitors go black again while the password prompt is open**, and stay black on the sign-in screen after a restart.
- **The exe is not code-signed**, so SmartScreen or antivirus software may warn about it on other computers.
- Monitors with different scaling factors are handled in the code but have not been tested yet.

Rules and settings are stored in `%APPDATA%\MonitorPin\rules.xml`. A short log of the lock screen wallpaper is kept next to them in `log.txt`. MonitorPin makes no network connections.

## How it works

MonitorPin listens for window events with `SetWinEventHook`. It does not inject code into other processes. When a window appears, it finds the app that owns it, looks up the rule and moves the window with `SetWindowPos`. For about three seconds it checks again, in case the app moves the window back.

Two details make the rules reliable:

- **Monitors** are identified by their device path, not by names like `\\.\DISPLAY1`, which Windows can reassign.
- **Apps** are matched without the version number in their path, so rules survive updates of apps such as Discord.

| File | Purpose |
| --- | --- |
| `src/Watcher.cs` | Detects new windows and decides whether to move them |
| `src/Placement.cs` | Moves and resizes windows |
| `src/Apps.cs` | Identifies apps, lists installed ones, loads icons |
| `src/Monitors.cs` | Lists monitors and finds saved ones |
| `src/Rules.cs` | Rules and their storage |
| `src/LockPicture.cs` | Installs, starts and removes the lock screen helper |
| `src/CustomPicture.cs` | Converts and stores your own picture |
| `src/lock/` | The helper that shows the wallpaper |
| `src/MainUi.cs`, `src/Picker.cs`, `src/ui/` | Interface (WPF) |

The code targets C# 5, because that is what the compiler bundled with Windows supports.

### Lock screen wallpaper

Windows covers the other monitors with black while the computer is locked, and ordinary windows stay below that layer. Only programs with [UIAccess](https://learn.microsoft.com/en-us/windows/security/threat-protection/security-policy-settings/user-account-control-only-elevate-uiaccess-applications-that-are-installed-in-secure-locations), meant for accessibility tools, can appear above it. Windows grants it only to signed programs in protected folders such as Program Files.

So the wallpaper is shown by a separate small program that is built into `MonitorPin.exe`. When you turn the option on, MonitorPin:

1. copies the helper to `C:\Program Files\MonitorPin`;
2. creates a certificate on your computer, signs the helper with it and adds the certificate to the trusted root certificates;
3. deletes the certificate's private key, so nothing else can ever be signed with it.

The helper takes the current lock screen picture from Windows, or the one you chose, and crops it to fill each monitor. MonitorPin keeps its own copy of a chosen picture in `%APPDATA%\MonitorPin\picture.png`. It never covers the main monitor, takes no keyboard input and closes together with MonitorPin.

## Contributing

Issues and pull requests are welcome. An English interface would be a great first contribution.

## License

[MIT](LICENSE)
