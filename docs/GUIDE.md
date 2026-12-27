# LyricSky: full guide

## Install in 3 steps

1. On the [Releases page](https://github.com/svalbard211-source/lyricsky/releases/latest), under **Assets**, download **`LyricSky-Setup-x.y.z.exe`** (the "Setup" file).
2. Open it and click **Install**. No administrator rights are needed. If your PC is missing the Microsoft Visual C++ runtime or WebView2, the installer adds them (Windows may ask for permission for the C++ runtime). Tick **Start LyricSky when Windows starts** if you want it there all the time; it's off unless you tick it. The installer also downloads the voice models, about 830 MB (67 MB on a PC without AVX2, see [Voice models](#voice-models)); without Internet, the installation still finishes and LyricSky gets them later by itself.
3. Play a song in your music app. The lyrics show up.

LyricSky is not signed with a paid certificate yet, so Windows SmartScreen may say "Windows protected your PC" the first time. Click **More info**, then **Run anyway**. To check that the file is the one published, run `certutil -hashfile LyricSky-Setup-x.y.z.exe SHA256` in a command prompt and compare the result with the line in `SHA256SUMS.txt` on the release page.

Requirements: Windows 10 (version 1809 or later) or Windows 11, 64-bit.

A portable zip is also attached to each release: unzip it anywhere and run `LyricSky.exe`. It needs the [Visual C++ runtime](https://aka.ms/vs/17/release/vc_redist.x64.exe) and, on some Windows 10 PCs, the [WebView2 runtime](https://developer.microsoft.com/microsoft-edge/webview2/) (without it, full screen falls back to a simpler display). The portable version downloads the voice models by itself in the background the first time it runs.

## Quit, start with Windows, uninstall

- **Quit:** hover the window and click the **×** at the top right (in full screen too), or right-click LyricSky in the taskbar and choose **Close window**. There is no icon near the clock.
- **Open it again:** from the Start menu. Opening it while it is already running brings the existing window back.
- **Start with Windows:** chosen in the installer, off by default. When on, LyricSky starts tucked into the taskbar and only shows up with the first lyrics. To turn it off: **Settings > Apps > Startup** (or Task Manager > **Startup apps**) and switch LyricSky off.
- **Uninstall:** **Settings > Apps > Installed apps > LyricSky > Uninstall**. This also deletes `%LOCALAPPDATA%\LyricSky` (settings, lyrics cache, downloaded models).

## What it does

- **Small window, always on top.** Cover, title, artist and the current lyrics, with each word lighting up as it's sung. Hover it to get previous / play-pause / next, a seek bar, full screen and a few toggles. Drag it anywhere; resize it from the corner.
- **Stays out of the way.** When a song has no lyrics, it says so, then tucks itself into the taskbar and comes back on its own for the next song that has some.
- **Full-screen karaoke.** Two big lines in 3D, the sung line filling with color in real time, three dots counting you back in after a pause. Behind them, a 3D scene that moves with the music: northern lights, a neon tunnel, a galaxy, an ocean of light, hyperspace, a city, and a world of blocks with 13 biomes. A real animated dragon flies through from time to time. The gear button picks the scene, the colors, the energy, and whether the dragon shows up. While full screen is open, LyricSky runs at a slightly higher priority than other programs so the animation stays smooth.
- **Lyrics lined up with the voice.** Online lyrics are often a little early or late. LyricSky listens to what your PC is playing, spots when someone is singing, and shifts the lyrics to match. The fix is remembered for each song. The speaker button turns this listening off.
- **Lyrics for songs that have none online.** With its voice models, LyricSky writes the lyrics of a song by listening to it, and lines up the others word by word. Writing lyrics takes a lot of processor, so it only happens in full screen; once written, they also show in the small window.
- **Out of the way of your games.** The small window only does a short, light check of each new song's timing. While a game is running (or any app fills the screen), LyricSky stops listening altogether and just shows the lyrics.
- **Extras.** An animated mini window (the full-screen scene, small) and glowing screen edges that pulse with the beat.
- **English or French**, following your Windows language.

## Privacy

Everything runs on your PC. LyricSky has no account, no analytics and no server of its own. It talks to these services, and only for this:

| Service | When | What is sent |
|---|---|---|
| [LRCLIB](https://lrclib.net) | every new title that plays and isn't in the local cache yet | the artist and title of **whatever is playing** in any app or browser tab that shows up in the media overlay, music or not (a video, a podcast…): up to 5 requests per new title |
| iTunes Search (Apple) | in full screen only, when the cover from your player is small | artist and title, to find a bigger cover |
| GitHub | at most once a day | nothing about you: it asks which LyricSky version is the latest, and offers to open the download page if there's a newer one |
| GitHub and Hugging Face | during installation, then only if a voice model is still missing | a download of the model files (nothing about you) |

To line lyrics up with the singing, LyricSky listens to your PC's sound output (all of it, not only the music app). That audio is analyzed in memory and thrown away: it is never recorded or sent anywhere. With Whisper, though, the **words Whisper hears** in a song that has no lyrics online are written down as lyrics and kept in the local lyrics cache; if a video or a call plays at the same time, its words can end up there too. The speaker button at the top right of the window turns listening off completely (lyrics then just follow the player's clock). A video or a call playing at the same time can also confuse the timing.

LyricSky keeps its settings, a cache of lyrics it already found or heard (the 3,000 most recent songs), the list of songs whose timing is already checked, and the voice models in `%LOCALAPPDATA%\LyricSky`. Uninstalling removes that folder.

No log is written by default. If you need one to report a bug, start `LyricSky.exe --log`; the log (it includes song titles) goes to `%LOCALAPPDATA%\LyricSky\logs`.

## Voice models

Besides the small voice model it ships with, LyricSky uses three bigger models (about 830 MB in all). They are too big for the installer file, so the installer downloads them while installing, with a progress bar and no question to answer:

- **Whisper** (OpenAI, small and large-v3-turbo) to hear the words and line lyrics up word by word, and to write the lyrics of songs that have none online. Whisper needs a processor with **AVX2** (most PCs of the last ten years; some Pentium and Celeron chips lack it); without it, Whisper is simply not downloaded.
- **Kim Vocal 2** (Kimberley Jensen, from the Ultimate Vocal Remover project, 67 MB), a more precise voice detector. It has no published license, so LyricSky never ships it: it is always fetched from its authors' public release.

If a model is still missing (portable version, no Internet during installation), LyricSky downloads it by itself in the background, with a small progress line in the window that never gets in the way, and tries again later if that fails. Until then it works with its built-in model. Every file comes from a fixed version (never a moving branch) and is checked against its size and a SHA-256 checksum written in LyricSky's code before use. The models run on the processor, so expect some fan noise on a laptop while a song is being transcribed in full screen. They are only loaded while a song needs them and are then removed from memory; a song whose timing has been confirmed is not listened to again.

## Troubleshooting

- **The window says "Play a song in your music app" while music is playing.** Your player doesn't publish to the Windows media overlay. Most do; some websites and older desktop players (for example the classic VLC for Windows) don't.
- **Several apps or tabs are playing.** LyricSky follows the one that started or resumed playing last.
- **No progress bar for a song.** Some websites don't tell Windows how long the song is. Lyrics still follow along from the start of the song.
- **Lyrics a bit off.** Give it 20 to 30 seconds of singing; it corrects itself (unless listening is turned off). It can't fix a song whose lyrics online are for a different version.

## Build from source

You need Windows and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```
git clone https://github.com/svalbard211-source/lyricsky
cd lyricsky
dotnet publish src/LyricSky.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o publish
```

`publish\LyricSky.exe` runs as is (keep the files next to it). `LyricSky.sln` at the root opens the project in Visual Studio or Rider. Code comments are in French; the interface and the diagnostic log are in English (and French for the interface). To try the full-screen page in a browser without the app, serve `src/web` over HTTP (for example `python -m http.server` from that folder) and open `http://localhost:8000/karaoke.html#demo`.

### For maintainers

If you publish your own fork, put your account in the `Repo` constant of `src/AppInfo.cs` (it is sent to LRCLIB and used for the new-version check), and in `src/LyricSky.csproj`, `installer/LyricSky.iss` and both READMEs.

To publish a release, push a tag such as `v1.0.0`. The GitHub Actions workflow in `.github/workflows/release.yml` builds the app, the installer (Inno Setup) and a portable zip, and attaches them to a new release with their checksums.

`tools/` holds the scripts that converted Spleeter's model to `src/vocals.onnx`; you don't need them to build.

## Credits

- Dragon: "[Dragon Flying Test](https://sketchfab.com/3d-models/dragon-flying-test-bc982b8da22a4a2ba8097b1e424ae38b)" by [joshpurple](https://sketchfab.com/joshpurple), [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/), converted for LyricSky.
- Block textures: "[Pixel Perfection](https://github.com/minetest-texture-packs/pixel-perfection)" by XSSheep and contributors, [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/), adapted (the adapted textures stay under CC BY-SA 4.0).
- Voice detection: [Spleeter](https://github.com/deezer/spleeter) 2stems model by Deezer Research (MIT), converted to ONNX.
- Voice models, downloaded from their original sources: [Whisper](https://github.com/openai/whisper) by OpenAI via [whisper.cpp](https://github.com/ggml-org/whisper.cpp) and [Whisper.net](https://github.com/sandrohanea/whisper.net); Kim Vocal 2 by Kimberley Jensen.
- Lyrics: [LRCLIB](https://lrclib.net), a free and open lyrics database. Lyrics belong to their authors and publishers.
- Built with [ONNX Runtime](https://github.com/microsoft/onnxruntime), [NAudio](https://github.com/naudio/NAudio) and [WebView2](https://developer.microsoft.com/microsoft-edge/webview2/).

Details and license texts: [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md).

LyricSky is not affiliated with any music service. Product names belong to their owners.

## License

The code is under the [MIT license](../LICENSE). The block textures (`src/web/textures/`) are under CC BY-SA 4.0 and the dragon model under CC BY 4.0.
