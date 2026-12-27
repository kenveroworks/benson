# Benson guide

The details behind the [README](../README.md).

- [Install](#install)
- [The API key and what it costs](#the-api-key-and-what-it-costs)
- [Talking to Benson](#talking-to-benson)
- [How to stop it](#how-to-stop-it)
- [Privacy](#privacy)
- [Updates](#updates)
- [Troubleshooting](#troubleshooting)

## Install

Every [release](https://github.com/kenveroworks/benson/releases/latest) has all three apps: one zip for the Mac, one zip for each kind of Windows PC, and one archive for each kind of Linux PC.

### Mac

Needs an Apple Silicon Mac on macOS 14 or later.

1. **Download** the latest `Benson-…-macos-arm64.zip` from [Releases](https://github.com/kenveroworks/benson/releases/latest) and unzip it.
2. **Drag `Benson.app` into Applications** and open it. Benson is signed with an Apple Developer ID and notarized by Apple, so it opens like any other app.
3. Benson appears in the menu bar and walks you through setup: an API key, three permissions (Microphone, Accessibility, Screen Recording), and your voice.

On macOS 27.3 and later, Accessibility is called **System & App Protection Override**, and macOS shows five strong warnings before you can turn it on. Every app that clicks and types in other apps gets the same ones. To let Benson work in all your apps, choose **Override System Protections**.

Setup finishes right away. A more accurate voice pack (about 632 MB) downloads in the background while you start using Benson, and you can skip it.

### Windows

Needs Windows 10 (version 2004 or later) or Windows 11.

1. **Download** `Benson-…-win-x64.zip` from [Releases](https://github.com/kenveroworks/benson/releases/latest). On an ARM PC (Snapdragon), take `Benson-…-win-arm64.zip` instead.
2. **Unzip it** and run `Benson.exe`. If Windows SmartScreen says it protected your PC, click **More info**, then **Run anyway**.
3. Benson appears in the system tray and walks you through setup.

The Windows app is a native .NET port in [`windows/`](../windows/). Its [README](../windows/README.md) covers its features and shortcuts in detail.

### Linux

Needs a 64-bit x86 or ARM PC with Ubuntu 22.04 or later, Debian 12, Fedora 40 or later, or a similar distribution. An **X11 session** (KDE Plasma X11, Xfce, Cinnamon, MATE and others, or GNOME on Xorg where your system still has it) gets everything. **Wayland** (GNOME, KDE Plasma) is experimental: Benson sees the screen and clicks and types through the desktop's screen-sharing portal, but cannot stop when you press Esc twice or move the mouse.

1. **Download** `Benson-…-linux-x64.tar.gz` from [Releases](https://github.com/kenveroworks/benson/releases/latest) (`linux-arm64` on an ARM PC).
2. **Unpack and install** for your user, no root needed:
   ```bash
   tar -xzf Benson-*-linux-x64.tar.gz
   cd Benson-*-linux-x64
   ./install.sh
   ```
3. **Start Benson** from your app menu (or run `benson`). It appears in the tray and at the top of the screen and walks you through setup.

On X11 there is nothing to grant. On Wayland your desktop asks once to share the screen and allow remote interaction; allow it and let it remember the choice. API keys go into your desktop keyring (GNOME Keyring or KWallet). Optional extras: `tesseract-ocr` for finding text on screen and masking secrets shown as text, `speech-dispatcher` for spoken replies, `ffmpeg` for screen recording. The Linux app lives in [`linux/`](../linux/); its [README](../linux/README.md) covers supported desktops, shortcuts and limitations in detail, and `benson --self-test` shows what works on your machine.

## The API key and what it costs

Benson uses your own key, so you pay the model provider directly for what you use and nothing to Benson.

- **Recommended: DeepSeek V4.1 Flash through OpenRouter.** It is the fastest. Get a key at [openrouter.ai/settings/keys](https://openrouter.ai/settings/keys), then choose DeepSeek V4.1 Flash next to "Quick pick" in Settings.
- With it, what you send has zero data retention: Benson lets OpenRouter pass it only to American companies that store nothing and do not train on it (Fireworks, Baseten, Inference.net, Modal, Morph and Together), never to DeepSeek itself. OpenRouter does not store it either, unless you switch on logging in your OpenRouter account. This goes for the quick pick, not for another DeepSeek model you search for.
- Rough cost: about half a cent per command, measured over a night of normal use. Benson shows the real running cost.
- Opening apps and sites, scrolling, tab and window commands, dictation and your own shortcuts run on your computer and cost nothing.
- Benson asks before paid models cost more than your daily limit ($5 unless you change it in Settings). It also asks when a single command has cost 25 cents, and again each time that cost doubles.
- **Anthropic** (`Claude Haiku 5.5`, key at [console.anthropic.com/settings/keys](https://console.anthropic.com/settings/keys)) is the second best choice, and **OpenAI** (`GPT-6 Luna`) works too. OpenRouter has a live model picker too, which lists models with image input and tool calling and shows their prices. Local and custom models are experimental.

## Talking to Benson

Say the wake word once, then keep talking naturally. You can choose "Benson" or "Hey Benson" in Settings.

To talk without the wake word, press **Option + Space** on a Mac, **Alt + Space** on Windows or **Ctrl + Shift + Space** on Linux. Press it again to stop.

Prefer typing? Press it twice quickly for a silent command bar at the top of the screen. Without a microphone, one press opens it.

Once you have said it, Benson keeps listening, so you do not have to repeat the wake word. The microphone on the bar shows when that is on. It ends when:

- you have not used Benson for five minutes. Choose anything from 1 minute to 1 hour under **Keep listening for** in Settings;
- you are clearly talking with someone else: after three things in a row that were not for Benson, and a minute without using it. Talking to other people never keeps it on;
- you say "sleep" or click the microphone.

Then say its name again.

## How Benson talks

Benson is short and plain unless you ask for something else. In setup or in Settings you can tell it what to call you, and pick a personality: butler, cheerful or blunt. Choose **My own** to write one yourself in a text file, `persona.md`.

This changes only how replies are worded. It never changes what Benson does, or when it asks first. The name and the personality go to your AI model with each request.

### Messages

Before Benson sends a message it wrote, it shows it to you and asks "How does that look?". Say "Benson, yes" to send it, "Benson, no" to leave it, or say what to change, for example "make it friendlier".

### Skills (Mac)

A skill is a few steps under one name. Say "Benson, morning setup" and Benson does them all. There are three ways to make one:

- **Describe it:** say "make a skill called morning setup". Benson asks what it should do, and you tell it the steps.
- **Show it once:** do the task by voice, then say "save that as a skill called morning setup".
- **Write it:** in Settings, under Skills, click New Skill. The same page shows every step of the skills you have, and Edit changes, adds, moves or removes them.

Benson saves a skill only when you ask, and it still asks before anything risky.

### Movies and shows (Mac)

Apple TV, HBO Max, Prime Video and similar go black while anything captures the screen, so Benson stops its captures and navigates from buttons and keyboard while video plays.

## How to stop it

| To do this | Do this |
|---|---|
| Stop Benson right now | Press **Esc twice**, press **Option + Esc** (Mac), **Alt + Esc** (Windows) or **Ctrl + Esc** (Linux), or say **"stop"**. On Linux under Wayland, use the Stop button or `benson --stop` |
| Interrupt a spoken reply | Just talk: say **"stop"**, a correction or your next command while Benson is speaking |
| Pause and take over yourself | Move your mouse while Benson is clicking (on Linux, X11 only). It pauses with a Resume button; click it or say "continue" to carry on. After five minutes the paused task ends |
| Approve or refuse a risky action | Click the card or say "allow" or "deny". A no leaves out only that step, and "stop" ends the whole task. On a Mac you can also press **Control + Option + Return** or **Control + Option + Esc** |
| Undo what it just did | Say **"undo that"** or click the Undo chip |
| End open mic early | Say **"sleep"** or click the microphone on the bar |
| Stop listening | Turn off **Listening** in the Benson menu (Mac) or the tray menu (Linux), or the wake word in Settings (Windows) |

Benson asks before destructive actions such as deleting files and before it sends a message it wrote, and it refuses to tamper with credentials and system security settings.

## Privacy

Your speech is recognized on your computer, and the recording stays there. There are three exceptions:

- **Cloud transcription**, if you choose it in Settings (Mac).
- **A Google helper key**, if you add one yourself. Google then gets a recording of what you say while Benson is listening, to judge whether it was meant for Benson.
- **Some languages on the Mac.** When the voice pack does not cover yours, Apple recognizes your speech: on your Mac where Apple offers that, otherwise on Apple's servers.

Asleep, Benson only waits for its name, and nothing you say leaves your computer until it hears it. While the microphone on the bar is on, what it hears can go to your AI model as text, so that the model can tell whether it was meant for Benson.

Screenshots go only to the model provider whose key you entered, only when a task needs them, with passwords, keys and card numbers masked first. On Linux, keys and card numbers are masked only when `tesseract-ocr` is installed.

When you use OpenRouter and say Benson's name, Benson checks whether you were talking to it or only about it. That sentence, up to 12 words you said just before the name, and the name of the app in front go to a small model on OpenRouter that is not allowed to keep them. On the Mac, the start of your previous request goes along (up to 300 characters), and while Benson works it also checks a sentence without its name when it is not clear whom you meant. With your own Jev key, the check goes to TypeSafe instead. Without either, nothing is checked and nothing extra is sent.

On the Mac, your last 200 requests and Benson's answers are kept in a file on your computer, so that a restart does not lose them. Screenshots are never in it, and keys and card numbers are masked first. **New Session** in the menu deletes it, and **Settings > Privacy & Safety** turns it off.

API keys are stored only in the macOS Keychain, Windows Credential Manager or the Linux desktop keyring (Secret Service: GNOME Keyring or KWallet).

Password managers, apps you block, and browser tabs on bank, payment and password manager sites are left out of what Benson sees. Two gaps remain until the next version:

- **Linux with Wayland:** Benson cannot tell where windows are, so one of these can be in a screenshot while it is visible on the screen, and password fields can be missed. Close or minimize them first, or use an X11 session.
- **Another AI using Benson on a Mac** (Claude Code, Codex and others, through the MCP server): password managers and blocked apps are left out, but tabs on bank, payment and password manager sites are not. Close them first.

## Updates

Benson asks once whether it may keep itself up to date. If you say yes, it looks for a new release on GitHub every hour, downloads it in the background and installs it when you quit, or when you're not using Benson. Settings shows when it is downloading and when it is ready, and **Restart to update** installs it right away. It installs only what carries Benson's signature. Change your answer with **Update automatically** in Settings.

If you say no, Benson still looks every hour, but it only tells you when a new version is out. Download the new archive and replace the app (on Linux, run `./install.sh` from the new folder). v0.5.12 and earlier always work that way.

On a Mac, releases from v0.5.12 on are signed with Benson's Apple Developer ID every time, so macOS keeps Benson's permissions across updates. Updating from v0.5.11 or earlier asks you to grant them once more, because the app's signature changed. If Benson stops responding to commands after an update, open its Settings: it explains what happened and has a **Reset Benson's Entry** button that clears the stale entry so you can grant it again.

## Troubleshooting

- **Nothing happens when I talk.** Check that listening is on. Then hover the Benson menu-bar or tray icon: its tooltip says what is wrong (microphone in use, key rejected, offline).
- **The shortcut does nothing.** Another app may own it (ChatGPT also uses Option + Space on a Mac). Pick a different one in Settings.
- **It wakes when people only mention its name.** With OpenRouter, Benson checks for this by itself. With another key, switch the wake phrase to "Hey Benson" in Settings.
- **Linux: clicks or the screen do not work.** Run `benson --self-test` in a terminal: it checks capture, input, the accessibility bus and the keyring in your session and says what is missing.
- **Reporting a problem.** **Copy Diagnostics** in Settings (under Advanced on a Mac) puts a summary on the clipboard. It contains no keys, and what you said is reduced to word counts. Then [open an issue](https://github.com/kenveroworks/benson/issues).
