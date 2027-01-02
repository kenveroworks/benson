<p align="center">
  <img src="../docs/logo.svg" width="96" height="96" alt="Benson logo" />
</p>

<h1 align="center">Benson for Windows</h1>

<p align="center">
  <strong>The fastest open-source Skydive alternative for Windows.</strong><br/>
  Native C# / .NET 9, local voice, streaming actions that start before you finish speaking, BYOK.
</p>

<p align="center">
  <img src="docs/hud-states.png" width="560" alt="Benson's bar while listening, thinking, opening YouTube and waiting for you" />
</p>

> The Windows app. It lives in the `windows/` folder of [kenveroworks/benson](https://github.com/kenveroworks/benson), next to the Mac app, and ships in the same releases. Bug reports and PRs are welcome there.

## Features

- **Fast & low cost (BYOK) with 5 main providers:**
  - **OpenRouter (Recommended):** **DeepSeek V4.1 Flash** works best with Benson overall. Sign in with your browser or paste a key, and new setups start with it. In Settings it is under "Quick pick". It runs only at American companies that OpenRouter lists as zero data retention. There is also a live, searchable picker of every model with vision and tool calling, native routing of `anthropic/*` models through OpenRouter's Anthropic Messages API, and secure key storage in Windows Credential Manager.
  - **Anthropic:** **Claude Haiku 5.5** is the second best choice, with prompt caching, three effort levels (Fast, Balanced, Thorough), and opt-in Anthropic web search.
  - **OpenAI:** Supports the OpenAI Responses API (`gpt-6-luna`). **ChatGPT Plus or Pro (beta):** sign in with ChatGPT and Benson runs on that plan instead of a key ([how it works](../docs/guide.md#using-your-chatgpt-plan-instead-of-a-key-beta)).
  - **Gemini:** Gemini 3.5 Flash-Lite or Gemini Helium with a key from Google AI Studio. With a free key, Google may use what you send to improve its products. With billing turned on there, it does not.
  - **DeepSeek:** V4.1 Flash or V4 Pro with a key from DeepSeek. What you send then goes straight to DeepSeek, which is not so with the quick pick on OpenRouter.
  - **Custom / Local (Advanced):** OpenAI-compatible endpoints (**Ollama**, **LM Studio**, **Vercel DeepSeek 1k/s**, and custom URLs) live under Advanced, with live API key validation on save and during onboarding.
- **Hands-free local voice ($0) & microphone intelligence:**
  - **Earlybird-29M** bundled directly (`resources/Earlybird/`, ~17 MB, MIT) with a native C# SIMD Group-128 Q4/Q8 streaming decoder (zero Python required).
  - **Parakeet TDT voice pack & Silero VAD** powered by **sherpa-onnx** (downloaded in the background after non-blocking onboarding or via Settings to `%LOCALAPPDATA%\Benson\Models`). Speech recognition picks itself: Earlybird hears the wake phrase and Parakeet transcribes commands, **English (v2)** (`~460 MB`) when the first Windows display language is English and **Multilingual (v3)** (`~640 MB`, 25 languages) otherwise.
  - **Microphone & lock-screen resilience:** Pick any input device in Settings; Benson prefers the built-in mic over Bluetooth headsets, holds open-mic handoff during speaker media playback, pauses on Windows lock/sleep and resumes on unlock/wake, and retries immediately if WASAPI capture drops.
  - **Windows Speech** hears everything when Earlybird assets are absent, and transcribes commands in a language the voice pack does not cover (Japanese, Chinese and others) when a Windows speech recognizer for it is installed.
  - **Local voice replies:** Two natural voices (Heart, American, and Fable, British, by Paradee) are bundled and run on this computer, with automatic fallback to Windows OneCore / SAPI TTS. Talk over a reply to interrupt it: Benson takes its own voice out of what the microphone hears, so no echo cancellation has to be set up.
  - **Headless voice regression harness:** Run `Benson.exe --voice-regression` against the bundled `resources/Shared/` lexicon and corpus.
- **Accurate reading, clicking, and chat-safe typing:**
  - **Window text reader:** Reads visible text via UI Automation (`TextPattern`, `ValuePattern`, reading-order tree walk) and full Privacy Shield filtering.
  - **Richer UI Automation & OCR:** Tracks element focus/enabled/selected/expanded state, refreshes live element bounds before clicking, extracts Windows OCR text targets in logical screen coordinates, and runs tight-ROI checks for small toggles.
  - **Chat-safe newlines:** Remaps `\n` to `Shift+Enter` in Slack, Discord, WhatsApp, Telegram, Microsoft Teams, ChatGPT, and browser chat/messaging tabs while preserving raw `Enter` in Mail and Notepad.
- **Instant local commands ($0):** Open and close apps or websites (reusing exact-host browser tabs via UI Automation), live voice scrolling, live dictation, push-to-talk smart dictation, YouTube seeking, in-page find, switching to a window by a word of its title ("switch to the budget window", "switch back"), putting windows on a half, in a corner or side by side, dark mode toggle, media/volume/brightness keys, reminders and commands for later that can repeat and are kept when Benson closes ("every weekday at 9, open Slack", listed under **Schedule** in Settings), screen recording (`.mp4` via `ffmpeg` if available, `.avi` MJPEG fallback), personal memory (`memory.md`), and multi-step undo.
- **Native Windows UI & controls:**
  - Floating status bar that never takes focus, **Pause / Resume** controls when you move the mouse during a task, concise dismissible error pill, draining open-mic countdown bar, Guide Mode controls, 4s Undo chip, Background CDP Mini-PiP preview, confirmation popover, and temporary click-dodge.
  - Per-monitor click-through transparent HUD overlay with hand-drawn, OCR-snapped annotations, interactive step-by-step Guide Mode, Pre-Flight amber spotlight, custom lockstep cursor, and adaptive light/dark streaming reply cards.
  - Pure-black Dynamic Island Command Bar (`Alt + Space` twice, always hidden from screen shares via `WDA_EXCLUDEFROMCAPTURE`) with rotating example placeholders, mid-task steering mode, and 30-entry `↑`/`↓` history.
  - System tray icon + docked dark Settings popover with provider readiness diagnostics, one-click **Copy Diagnostics**, a **Show advanced** section for rarely needed switches, **Launch at Login**, and signed automatic updates, if you say yes to them (**Update automatically**).
- **Private & secure by default:**
  - **Local Privacy Shield** (always on) hides Benson overlays (`WDA_EXCLUDEFROMCAPTURE`) and masks password managers (`1Password`, `Bitwarden`, `KeePass`, `KeePassXC`, `Dashlane`, `LastPass`, `Proton Pass`, `Signal`, `Windows Security`) and the apps and sites in your **Hidden apps and sites** list, plus password fields and OCR-detected API keys, JWTs, PEM keys, SSNs, and Luhn credit cards locally before upload. A browser tab on a bank, payment or password manager site (or a site you hide) is treated like a hidden app.
  - API keys are stored only in **Windows Credential Manager** (`CRED_TYPE_GENERIC` under `com.kenveroworks.benson.byok/*`).
  - OS-layer **SafetyGate** hard-blocks credential/DPAPI/SAM/SSH/AWS/self-tampering commands and UAC dialogs, confirms destructive actions (voice or button; the question waits until you answer), and includes instant controls (move mouse to pause, `"STOP"`, `Alt + Esc`, or `Esc × 2` when active).
- **OS-layer controls & roadmap:** Move your mouse to pause with a **Resume** button, say **"sleep"** to end the open-mic window early, or stop immediately via **"stop"**, `Alt + Esc`, or `Esc × 2`. Dedicated local GUI models and real-time modes are on the roadmap.
- **Built-in MCP server (`Benson.exe --mcp`):** Drive Windows safely over JSON-RPC 2.0 stdio (`2024-11-05`, `benson-windows`) from Claude Code, Codex or Grok Build (formerly Cursor) using `benson_*` tools (legacy `jarvis_*` aliases remain accepted).
- **One-shot runs (`Benson.exe --run "<task>" [--max-turns N] [--json] [--trace]`):** Carry out one instruction with the normal agent loop and no UI, with the key and model from `BENSON_API_KEY`, `BENSON_PROVIDER` and `BENSON_MODEL`. Steps that need a confirmation are left out, and a JSON summary (status, turns, actions, time, cost) is printed. Shared with the Linux app; see the [Linux README](../linux/README.md#one-shot-runs---run) for the details.

## Keyboard Shortcuts (Windows)

| Action | Default | Configurable in Settings |
|---|---|---|
| Talk to Benson (again to stop, twice to type) | `Alt + Space` | Any keys: click the shortcut and press them |
| Emergency Stop / Abort | `Alt + Esc` or `Esc × 2` | Any keys, or none; `Esc × 2` always works |
| Turn Benson on or off | `Ctrl + Alt + B` | Any keys, or none |
| Mute the microphone while Benson is on | `Ctrl + Alt + M` | Any keys, or none |
| Take notes of this call, and again for the summary | `Alt + Shift + N` | Any keys, or none |
| Push-to-Talk | `Off` | `Right Ctrl + Alt`, `Right Alt`, `F13 / Copilot Key` |

## Build & Run (Windows 10/11)

Requires [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) on Windows 10 (19041+) or Windows 11 to build from source. Prebuilt self-contained `win-x64` and `win-arm64` release zips (with `SHA256SUMS.txt`) are also attached on [GitHub Releases](https://github.com/kenveroworks/benson/releases/latest).

Run these from the `windows/` folder:

```powershell
# Run core unit tests (also runs on macOS/Linux)
dotnet test src/Benson.Tests/Benson.Tests.csproj

# Optional: run headless voice regression harness
dotnet run --project src/Benson.Windows/Benson.Windows.csproj -- --voice-regression

# Optional: compile native Darian TTS helpers at a pinned 40-char commit SHA (requires C++17 toolchain or CMake)
./scripts/build_darian.ps1 -CommitSha <40-char-commit-sha>

# Build single-file self-contained Benson.exe (win-x64 or win-arm64)
./scripts/build.ps1 -Runtime win-x64

# Run
.\dist\Benson-win-x64\Benson.exe
```

## Architecture

- `src/Benson.Core` (`net9.0`): Cross-platform core shared with the Linux app in [`../linux`](../linux/): Earlybird-29M SIMD streaming decoder, Wake/STT controller, shared voice lexicon & regression harness, Privacy Shield, SafetyGate, Anthropic/OpenAI/OpenRouter/Custom/Jev clients, API key validator, SSE streaming action scanner, SSRF-hardened web search, 30-turn orchestrator, Tier-0 local commands, local scheduler, ActionJournal, memory store, watching a window, Guide Mode, and MCP server.
- `src/Benson.Windows` (`net9.0-windows10.0.19041.0`): Native Windows backend & programmatic WPF UI: Win32 P/Invoke, Credential Manager, UI Automation, UIA + CDP window text reader, `SendInput` + `WH_KEYBOARD_LL`/`WH_MOUSE_LL` hooks, dynamic-FPS screen capture + `Windows.Media.Ocr` + WASAPI loopback audio ear, screen recorder, PowerShell/CDP/UIA browser tools, WASAPI capture & input device management, `sherpa-onnx` Parakeet + Silero VAD, Darian/OneCore/SAPI TTS, and all floating overlays.
- `src/Benson.Tests` (`net9.0`): NUnit test suite covering security, privacy redaction, LLM clients, OpenRouter catalog, API key validation, streaming scanners, Earlybird-29M real-weight smoke test, STT accuracy helpers, voice regression & golden vectors, wake word & voice parsers, vision math, browser helpers, orchestrator logic, and MCP protocol.

## License

- **Benson:** [MIT License](LICENSE)
- **Earlybird-29M / Moonshine:** MIT License (`resources/LICENSES/EARLYBIRD-LICENSE.txt`)
- **Darian Voice / CMU Dict:** MIT + BSD-2-Clause (`resources/LICENSES/DARIAN-LICENSE.txt`)
- **Paradee-8M** reply voices, by Sahil Mahendrakar: Apache License 2.0 (`resources/LICENSES/PARADEE-LICENSE.txt`)
- **ONNX Runtime:** MIT License (`resources/LICENSES/ONNXRUNTIME-LICENSE.txt`)
- **TinyASR** (`../third_party/tinyasr`) and its language files: Apache License 2.0 (`resources/LICENSES/TINYASR-LICENSE.txt`)
- **sherpa-onnx:** Apache License 2.0 (`resources/LICENSES/SHERPA-ONNX-LICENSE.txt`)
- **NAudio:** MIT License (`resources/LICENSES/NAUDIO-LICENSE.txt`)
- **Bouncy Castle** (update signatures): MIT License (`resources/LICENSES/BOUNCYCASTLE-LICENSE.txt`)
- **PdfPig** (text of PDF files): Apache License 2.0 (`resources/LICENSES/PDFPIG-LICENSE.txt`)
