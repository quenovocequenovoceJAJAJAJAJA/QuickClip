# QuickClip

Records your screen in the background and saves the last moments when you press a key.
Works on Windows 10 (version 1809 or newer) and Windows 11, 64-bit, with NVIDIA, AMD or Intel graphics, or none at all.

## Install

1. Download `QuickClip-win-Setup.exe` from the [latest release](../../releases/latest) and open it.
2. Windows may say "Windows protected your PC", because the app isn't signed with a paid certificate. Click **More info**, then **Run anyway**.
3. Pick your clip length and save key, then click **Save**.

Press **F8** to save a clip. Clips go to `Videos\QuickClip\<game>`. Double-click the red dot in the tray to watch and trim them.
Updates install by themselves when you aren't in a fullscreen game.

## Good to know

- It records the whole screen, so messages that pop up will be in your clips.
- Clips stay on your PC unless you press **Copy Discord link**. That uploads the part you kept to [Catbox](https://catbox.moe), a free video host, and copies a link that plays in Discord. Anyone with the link can watch it. The app remembers the link, so you can come back and copy it again any time.
- Links keep working until nobody has watched them for 2 years. With a free Catbox account (Settings > Discord links), links last as long as the clip and are taken down when you delete it in the app.
- Otherwise it only contacts GitHub, to look for updates.
- If a clip is black, set the game to borderless or windowed mode.
- Something wrong? Right-click the tray icon and choose **View log**. The log can contain your Windows user name.

## Send an update to everyone

```powershell
powershell -ExecutionPolicy Bypass -File scripts/release.ps1 1.0.1 "What changed"
```

GitHub builds the new version and publishes it. Installed copies look for updates shortly after they start and every 3 hours.

## Build it yourself

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
powershell -ExecutionPolicy Bypass -File scripts/get-ffmpeg.ps1
dotnet run --project src/QuickClip
```

`tests/EngineTest` tries every way of recording on your PC (`plans <ffmpeg.exe>`), measures how well sound and picture line up (`sync <ffmpeg.exe> <folder>`), and checks the logic (`unit`).

## Before the first release

Keep your real email out of the public history. Your no-reply address is on GitHub under Settings > Emails.

```powershell
git config user.name "quenovocequenovoceJAJAJAJAJA"
git config user.email "364608331+quenovocequenovoceJAJAJAJAJA@users.noreply.github.com"
```

## Licences

Includes [FFmpeg](https://github.com/FFmpeg/FFmpeg) (GPL v3, build from [gyan.dev](https://www.gyan.dev/ffmpeg/builds/)), run as a separate program, and [Velopack](https://github.com/velopack/velopack) (MIT). FFmpeg's licence is in the app's `ffmpeg` folder.
