<p align="center">
  <img src="../docs/logo.svg" width="96" height="96" alt="Benson logo" />
</p>

<h1 align="center">Benson for Linux</h1>

<p align="center">
  <strong>The fastest open-source Skydive alternative, now on Linux.</strong><br/>
  C# / .NET 9 with Avalonia, local voice, streaming actions that start before you finish speaking, BYOK.
</p>

> The Linux app. It lives in the `linux/` folder of [kenveroworks/benson](https://github.com/kenveroworks/benson), next to the Mac and Windows apps, shares the Windows app's core (`windows/src/Benson.Core`) and ships in the same releases. Bug reports and PRs are welcome there.

## Where it runs

| Session | Status | What works |
|---|---|---|
| **X11** (GNOME on Xorg, KDE Plasma X11, Xfce, Cinnamon, MATE, LXQt, i3 and other window managers) | **Supported.** Checked in CI under Xvfb with a GTK 3 app. | Everything below. |
| **Wayland** (GNOME 46 and later, KDE Plasma 6) | **Experimental.** Built on xdg-desktop-portal; CI cannot run a real Wayland desktop, so it is not verified yet. | Seeing the screen and clicking and typing after you allow it once. No Esc twice and no pause when you move the mouse (Wayland does not let apps watch other input). The command-bar shortcut needs the GlobalShortcuts portal (GNOME 48 and later, KDE) or a desktop shortcut. Element positions from the accessibility tree may be missing, so Benson relies more on the screenshot. While a hidden app has a window open, or a browser shows a bank page, Benson takes no screenshots at all, because Wayland does not say where windows are. |
| **Wayland on wlroots** (Sway, Hyprland) | Not supported. | Their portal has no RemoteDesktop interface. Run an X11 session instead. |

Needs a 64-bit x86 or ARM PC with a glibc distribution such as Ubuntu 22.04 or later, Debian 12, or Fedora 40 or later. Run `benson --self-test` to see what works in your session. Logs, including `crash.log`, are in `~/.local/share/Benson/Logs`.

## Install

Benson asks during setup whether it may update itself after this. On Wayland it tells you when an update is ready and installs it when you quit or press **Restart to update**, because a restart could make your desktop ask for screen access again.

1. Download `Benson-…-linux-x64.tar.gz` from [Releases](https://github.com/kenveroworks/benson/releases/latest) (`linux-arm64` on an ARM PC).
2. Unpack it and install for your user (no root needed):
   ```bash
   tar -xzf Benson-*-linux-x64.tar.gz
   cd Benson-*-linux-x64
   ./install.sh
   ```
   This puts Benson in `~/.local/lib/benson`, adds the `benson` command to `~/.local/bin` and an entry to your app menu. You can also run `./Benson` straight from the folder. `./install.sh --uninstall` removes it again.
3. Start Benson from the app menu. It appears in the tray and at the top of the screen, and opens Settings so you can add your API key.

**What you need to allow**
- **X11:** nothing. Benson uses the standard X11 input and capture interfaces.
- **Wayland:** on the first start Benson says what comes next, and then your desktop shows its screen-sharing dialog with "Allow remote interaction". Allow it and choose to remember the choice; Benson keeps the grant for later starts.
- **API key:** stored in your desktop keyring (GNOME Keyring or KWallet). If your desktop has no keyring, install `gnome-keyring`, or start Benson with `BENSON_API_KEY` set (it is read, never written).
- **Tray icon on GNOME:** needs the AppIndicator extension, which Ubuntu enables by default.

**Optional packages**

| Package (Ubuntu and Debian names) | Adds |
|---|---|
| `tesseract-ocr` | Finding text on screen, OCR click targets, and masking keys and card numbers shown as text before a screenshot leaves the computer |
| `speech-dispatcher` or `espeak-ng` | The desktop's own voice for spoken replies. Benson's two voices are bundled and need neither. You can talk over replies when PulseAudio or PipeWire offers a monitor of the output, which it does by default; otherwise the microphone waits until the reply is over |
| `ffmpeg` | "Record my screen" (X11) |
| `gstreamer1.0-pipewire` | Fast screen capture on Wayland (installed by default on Ubuntu) |
| `xclip` or `wl-clipboard` | Clipboard access in `--mcp` and `--run` modes |

## Features

- **Voice, typing and push to talk:** Earlybird-29M speech recognition is bundled and runs on this computer. The Parakeet voice pack (sherpa-onnx, downloaded on request) is more accurate; it picks English or Multilingual from your language. Microphone capture works with PulseAudio and PipeWire.
- **The agent loop:** the same brain as the Mac and Windows apps (Anthropic, OpenAI with a key or a ChatGPT Plus or Pro plan (beta), OpenRouter, Gemini, DeepSeek or a custom endpoint), the same SafetyGate confirmations and hard blocks, the same Privacy Shield (always on; a browser tab on a bank, payment or password manager site, or a site you hide, is treated like a hidden app).
- **Reading and pressing app controls:** through AT-SPI, the accessibility interface GTK, Qt, LibreOffice, Firefox, Chromium and Electron apps publish. Benson turns on the desktop's accessibility flag and asks each window for its details, which makes browsers and Electron apps publish their pages without starting a screen reader. In a spreadsheet it reads the visible cells, and a cell can be pressed by its address.
- **Clicking and typing:** XTest on X11, with every character typed through your keyboard layout (and characters it lacks typed anyway). In chat apps newlines become Shift + Enter. Typing is blocked in password fields.
- **The floating top bar:** "Ask Benson", inline typing and steering, the working status with Stop, Pause and Resume, the Undo chip, guide steps and the confirmation card, with reply cards below it. On-screen drawings and the agent cursor need a compositor (every major desktop has one).
- **Instant local commands:** opening and closing apps (from your installed `.desktop` files, including Flatpak and Snap), websites, tabs, switching and arranging windows (X11), dark mode (GNOME, KDE), media keys, reminders and commands for later that can repeat (listed under **Schedule** in Settings), screen recording and undo.
- **Private by default:** password managers and keyring apps are left out of the accessibility tree and, on X11, of screenshots. Password fields are masked, and so are keys and card numbers once `tesseract-ocr` is installed. Apps or commands Benson starts never inherit its keys, and shell commands run in a clean environment. **On Wayland**, Benson cannot tell where windows are, so it takes no pictures of the screen while a password manager or a hidden app has a window open or a browser shows a bank page, and password fields can be missed.
- **Listening pauses** while the screen is locked or the computer sleeps.
- **MCP server:** `benson --mcp` gives Claude Code, Codex or Grok Build (formerly Cursor) Benson's privacy-shielded eyes and hands over stdio (`benson-linux`, `benson_*` tools).

## Shortcuts

| Action | Default | Configurable in Settings |
|---|---|---|
| Talk to Benson (again to stop, twice to type) | `Ctrl + Shift + Space` | Any keys: click the shortcut and press them |
| Stop | `Esc` twice or `Ctrl + Esc` (X11) | Any keys, or none |
| Turn Benson on or off | `Ctrl + Alt + B` | Any keys, or none |
| Mute the microphone while Benson is on | `Ctrl + Alt + M` | Any keys, or none |
| Take notes of this call, and again for the summary | `Alt + Shift + N` | Any keys, or none |
| Push to talk | Off | `Right Alt`, `Right Ctrl + Alt`, `F13` |

`Alt + Space` opens the window menu in GNOME, Xfce and Cinnamon, which is why Linux uses `Ctrl + Shift + Space`. If another app already owns a shortcut, Settings says so. On Wayland the desktop holds the shortcuts: it asks you once for each, and may keep the keys it has until you change them in its keyboard settings.

The running app also takes commands, which you can bind to keys in your desktop's keyboard settings (Settings can add them to GNOME for you):

```bash
benson --on-off             # turn Benson on or off
benson --mute               # mute the microphone, and again to listen
benson --notes              # take notes of this call, and again for the summary
benson --voice-id           # turn Voice ID on or off
benson --talk               # talk; again to stop, twice quickly to type
benson --command-bar        # open the command bar
benson --stop               # stop the current task
benson --toggle-listening   # wake word on or off
benson --settings
benson --quit
```

## One-shot runs (`--run`)

For scripts and benchmarks, `benson --run` carries out one instruction with the normal agent loop on the current X11 or Wayland session, with no UI, no wake word and no onboarding, then prints a summary and exits.

```bash
export BENSON_API_KEY=sk-or-...           # required (except for a local custom endpoint)
export BENSON_PROVIDER=openrouter         # openrouter, anthropic, openai, gemini, deepseek or custom
export BENSON_MODEL=deepseek/deepseek-v4.1-flash-1214   # DeepSeek V4.1 Flash, the best choice overall
benson --run "Open the Downloads folder and rename report.pdf to q4.pdf" --max-turns 80 --json
```

- `--max-turns N` sets a fixed turn budget (1 to 500), above the usual 30-turn budget that can grow to 200.
- Every step that needs a confirmation is declined and logged. Benson goes on without it, once: a second one ends the run. Either way the status is `declined`, and `reply` says what was not done.
- `--json` prints one line: `status` (`completed`, `turn_limit`, `declined`, `blocked`, `stalled`, `stopped`, `cancelled`, `error`, `timeout`), `turns`, `actions`, `elapsed_seconds`, `cost_usd`, tokens, the final `reply` and the path of the run's log.
- `--trace` also writes `trace.log` into the run's folder: what the model was asked, every step with how long it took, and what Benson waited for. It holds what was on screen, so look through it before you share it.
- Exit code 0 means the task completed; 1 means it did not; 2 means a usage or configuration problem.
- The run uses fresh settings in a temporary folder, so it never reads or changes your own settings, and the key is never written or logged. `--timeout SECONDS` caps the run (default 1800).

The Windows app takes the same flags (`Benson.exe --run ...`).

## Build from source

Requires the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0). From `linux/`:

```bash
dotnet test src/Benson.Linux.Tests/Benson.Linux.Tests.csproj   # also runs on macOS and Windows
./scripts/build.sh linux-x64                                     # or linux-arm64
./dist/Benson-linux-x64/Benson
```

`./scripts/ci/run_smoke.sh dist/Benson-linux-x64/Benson` runs the CI smoke test (needs `xvfb`, `openbox`, `xdotool`, `python3-gi`, `at-spi2-core` and `gnome-keyring`).

## Architecture

- `src/Benson.Linux` (`net9.0`, `linux-x64` and `linux-arm64`): the Linux app.
  - `Platform/X11`: Xlib, XTest, XInput2, XRandR and XShape bindings; capture, input and window management over EWMH.
  - `Platform/Portal`: xdg-desktop-portal RemoteDesktop, ScreenCast (PipeWire frames through GStreamer), Screenshot and GlobalShortcuts.
  - `Platform/AtSpi`: an AT-SPI client over D-Bus (Tmds.DBus.Protocol), the accessibility engine and the window text reader.
  - `Platform/Vision`: the screen engine (live frame buffer, Privacy Shield masking, JPEG encoding with SkiaSharp, tesseract OCR, screen history).
  - `Platform/Input`: the input injector shared by both backends and the keysym map.
  - `Platform/Security`: API keys in the Secret Service keyring.
  - `Platform/Audio`, `Platform/Tools`: microphone, chimes and the bundled reply voices through libpulse-simple, the desktop's own voice through speech-dispatcher or eSpeak NG; apps, URLs, shell, clipboard, dark mode, screen recording.
  - `UI`: Avalonia windows for the top bar, reply card, overlays, settings and the tray.
  - `App`: the composition root, single-instance commands, `--self-test`.
- `windows/src/Benson.Core` (`net9.0`): the shared core (orchestrator, LLM clients, SafetyGate, Privacy Shield, Earlybird decoder, wake and speech control, scheduler, MCP server, headless runner).
- `src/Benson.Linux.Tests` (`net9.0`): NUnit tests for the Linux layer (keysyms, desktop entries, AT-SPI roles, input behaviour, vision masking, sessions, audio and OCR parsing, portal and shortcut helpers) and headless UI tests that build and drive every window on Avalonia's headless platform.

## License

- **Benson:** [MIT License](../LICENSE)
- **Earlybird-29M / Moonshine:** MIT License (`windows/resources/LICENSES/EARLYBIRD-LICENSE.txt`)
- **Paradee-8M** reply voices, by Sahil Mahendrakar: Apache License 2.0 (`windows/resources/LICENSES/PARADEE-LICENSE.txt`)
- **ONNX Runtime:** MIT License (`windows/resources/LICENSES/ONNXRUNTIME-LICENSE.txt`)
- **TinyASR** (`../third_party/tinyasr`) and its language files: Apache License 2.0 (`windows/resources/LICENSES/TINYASR-LICENSE.txt`)
- **sherpa-onnx:** Apache License 2.0 (`windows/resources/LICENSES/SHERPA-ONNX-LICENSE.txt`)
- **Avalonia:** MIT License (`resources/LICENSES/AVALONIA-LICENSE.txt`)
- **SkiaSharp:** MIT License (`resources/LICENSES/SKIASHARP-LICENSE.txt`); **HarfBuzz:** Old MIT License (`resources/LICENSES/HARFBUZZ-LICENSE.txt`)
- **Tmds.DBus:** MIT License (`resources/LICENSES/TMDS-DBUS-LICENSE.txt`)
- **Bouncy Castle** (update signatures): MIT License (`windows/resources/LICENSES/BOUNCYCASTLE-LICENSE.txt`)
- **PdfPig** (text of PDF files): Apache License 2.0 (`windows/resources/LICENSES/PDFPIG-LICENSE.txt`)
