<p align="center">
  <img src="docs/logo.svg" width="96" height="96" alt="Benson logo" />
</p>

<h1 align="center">Benson</h1>

<p align="center">
  <strong>The fastest open-source Skydive alternative for macOS, Windows and Linux.</strong><br/>
  Tell it what you want, and it looks at your screen, then clicks and types to get it done.<br/>
  Local-first voice, streaming actions that start before you finish speaking, free with your own API key.
</p>

<p align="center">
  <a href="https://usebenson.com"><strong>usebenson.com</strong></a>
  &nbsp;·&nbsp; <a href="https://github.com/kenveroworks/benson/releases/latest"><strong>Download for Mac, Windows and Linux</strong></a>
  &nbsp;·&nbsp; <a href="#what-it-can-do">What it can do</a>
  &nbsp;·&nbsp; <a href="#install">Install</a>
  &nbsp;·&nbsp; <a href="docs/building.md">Build from source</a>
</p>

<p align="center">
  <a href="https://github.com/kenveroworks/benson/releases"><img src="https://img.shields.io/endpoint?url=https%3A%2F%2Fraw.githubusercontent.com%2Fkenveroworks%2Fbenson%2Fbadges%2Fdownloads.json" alt="App downloads" /></a>
</p>

<p align="center">Sponsored by</p>

<p align="center">
  <a href="https://openrouter.ai"><picture><source media="(prefers-color-scheme: dark)" srcset="docs/sponsors/openrouter-dark.svg" /><img src="docs/sponsors/openrouter-light.svg" width="31" height="22" align="absmiddle" alt="OpenRouter logo" /></picture></a>&nbsp;&nbsp;<a href="https://openrouter.ai"><strong>OpenRouter</strong></a>
  &nbsp;&nbsp;&nbsp;&nbsp;&nbsp;
  <a href="https://instabox.sh"><img src="docs/sponsors/instabox.svg" width="28" height="28" align="absmiddle" alt="InstaBox logo" /></a>&nbsp;&nbsp;<a href="https://instabox.sh"><strong>InstaBox</strong></a> (YC)
  &nbsp;&nbsp;&nbsp;&nbsp;&nbsp;
  <a href="https://revyl.com"><picture><source media="(prefers-color-scheme: dark)" srcset="docs/sponsors/revyl-dark.svg" /><img src="docs/sponsors/revyl-light.svg" width="36" height="36" align="absmiddle" alt="Revyl logo" /></picture></a>&nbsp;&nbsp;<a href="https://revyl.com"><strong>Revyl</strong></a>
</p>

<p align="center">
  <img src="docs/hud-states.png" width="560" alt="Benson's bar: Listening, Thinking, Opening Mail, Waiting for you" />
</p>

<p align="center">
  <strong>"By far the best open source skydive I have used!"</strong><br/>
  <sub><a href="https://github.com/kenveroworks/benson/issues/1">@ribeck18</a> on GitHub</sub>
</p>

https://github.com/user-attachments/assets/7bc2758d-f914-447b-a8b3-ad5c188aceae

<p align="center">
  <strong>"I've been experimenting with a lot of the Skydive alternatives today, this is the best I've tried so far"</strong><br/>
  <sub><a href="https://x.com/AarohMankad/status/2136672365576913294">@AarohMankad</a> on X</sub>
</p>

<p align="center">
  <strong>"i've pretty much stopped using SkyDive"</strong><br/>
  <sub><a href="https://x.com/freddxcode">@freddxcode</a></sub>
</p>

## What it can do

- **Starts before you finish:** say "open Calendar and..." and it can open while you're still talking
- **Live (Beta):** a real-time conversation while it sees your screen
- **Works in your apps:** clicks, types and scrolls in your browser, email, documents and settings
- **Answers about your screen:** point at something and ask "what is this?"
- **Shows you how:** draws on your screen, explains with small moving pictures and guides you step by step
- **Makes images:** say "make an image of a red boat at sea", then what should be different
- **Watches a window for you:** "tell me when the download is done", or "when it's done, close the window" (on Linux, X11 only)
- **Runs from your phone:** scan a code, and tell your computer what to do from the sofa
- **Learns by watching:** say "watch me do this", do the task once, and it becomes a skill. After that, just say its name
- **Takes call notes:** a summary and your tasks when the call ends, if you turn it on
- **Listens while you ramble:** think out loud and it sums up. Your to-do list sits right under the bar
- **Works in the background:** "find the cheapest flight in the background" runs in a small second browser in the corner while you carry on
- **Does things later:** "every weekday at 9, morning setup"
- **Makes mini apps:** say "make me a tip calculator" and it opens in its own window, sealed off from your files and the internet (Mac)
- **Runs your shortcuts:** say "when I say good morning, open Mail then open Calendar" once, then just say "good morning"
- **Does the basics for free:** opening apps, scrolling, dictation and undo use no AI credits
- **Asks first:** you confirm before it deletes files, pays or sends a message to someone, and you can say what to change
- **Knows your voice:** Voice ID runs on your computer (experimental), and there are 88 languages to choose from
- **Watches the cost:** it asks before paid models go over your daily limit
- **Uses the AI you choose:** Claude, GPT or a model from OpenRouter, with your own key
- **Or needs no key at all:** [Benson Pro](https://usebenson.com/account/) is the same Benson with the AI included, $20 a month
- **Runs on your ChatGPT plan:** sign in with ChatGPT Plus or Pro instead of using an API key (beta)
- **DeepSeek with zero data retention:** the DeepSeek quick pick (through OpenRouter) runs only at American companies that OpenRouter lists as zero data retention, never at DeepSeek itself
- **Works with coding agents:** Claude Code, Codex and Grok Build (formerly Cursor) can use it to control your computer (MCP)

## Five things to try

1. **"Benson, open my calendar and show me what's on tomorrow"**
2. **"What is this?"** while pointing at something
3. **"Reply to the last email and say thanks"**
4. **"Tell me when this build finishes"**
5. **"When I say good morning, open Mail then open Calendar"**

Say "Benson" once, then keep talking: it listens until you have not used it for five minutes (1 minute to 1 hour, your choice in Settings), or until you say "sleep".

To talk without saying "Benson", press **Option + Space** (Mac), **Alt + Space** (Windows) or **Ctrl + Shift + Space** (Linux), and again to stop. Prefer typing? Press it twice.

## How it differs from OpenAI's Skydive

| | Benson | Skydive |
|---|---|---|
| **Cost** | Free with your own API key, most tasks cost under a cent. Or $20 a month with the AI included | ChatGPT Pro or Business Premium, with a weekly limit |
| **Runs on** | macOS 14+, Windows 10 and 11, Linux | macOS 26+, Windows |
| **Where** | Anywhere your AI provider works | Not on Pro in the EU, the UK or Switzerland |
| **Your voice** | Recognized on your computer by default | Sent to the cloud |
| **Your screen** | Screenshots, only when needed | Live video stream |
| **Best at** | Everyday tasks: browsing, email, documents | Fast, visual work: games, 3D tools |

## Privacy in one line

Speech is recognized on your computer unless you choose Hybrid transcription, which sends only what was unclear, or turn on Live. Screenshots go only to the AI providers whose keys you add, or through Benson Pro if you use it, with passwords, keys and card numbers masked first. The [guide](docs/guide.md#privacy) has the details and the exceptions.

## How to stop it

- **Stop:** press **Esc twice** or say **"stop"**
- **Pause:** move your mouse
- **Undo:** say **"undo that"**
- **End the conversation:** say **"sleep"**

On Linux with Wayland, use the Stop button or `benson --stop`.

## Install

[Download the latest release](https://github.com/kenveroworks/benson/releases/latest), then:

| | Needs | Do this |
|---|---|---|
| **Mac** | Apple Silicon, macOS 14+ | Unzip, drag Benson into Applications and open it |
| **Windows** | Windows 10 (2004+) or 11 | Unzip and run `Benson.exe`. If SmartScreen appears, click **More info**, then **Run anyway** |
| **Linux** | Ubuntu 22.04+, Debian 12, Fedora 40+ or similar | Unpack and run `./install.sh`. X11 works fully, Wayland is experimental |

Benson walks you through the rest. Sign in to [Benson Pro](https://usebenson.com/account/), which has the AI included, or use Benson for free with an API key from [OpenRouter](https://openrouter.ai/settings/keys) (recommended: **DeepSeek V4.1 Flash** is the best model for Benson overall), [Anthropic](https://console.anthropic.com/settings/keys) (Claude Haiku 5.5, the second best), OpenAI or [Google](https://aistudio.google.com/apikey) (Gemini). A ChatGPT Plus or Pro plan works too (beta).

Setup has a switch for automatic updates. It is on, and you can turn it off there or later in Settings. New versions then install when you quit or when Benson is idle. Every update has to be signed by us.

## Learn more

- [Guide](docs/guide.md): setup, costs, shortcuts, updates and troubleshooting
- [How it works](docs/how-it-works.md): models, voice, privacy and the MCP server
- [Use Benson from T3 Code or another MCP client](docs/mcp-setup.md) (Mac)
- [Build from source](docs/building.md), and the [Windows](windows/README.md) and [Linux](linux/README.md) apps

[Report a bug](https://github.com/kenveroworks/benson/issues/new?template=bug.yml) or [send feedback](https://github.com/kenveroworks/benson/issues/new?template=feedback.yml). Pull requests are welcome too.

## Sponsors

Thanks to [OpenRouter](https://openrouter.ai) for API credits, [InstaBox](https://instabox.sh) (YC) for cloud machines to test Benson on every platform, and [Revyl](https://revyl.com) for cloud Macs with audio to test Benson's voice.

## No token

Benson has no token or coin, and won't have one. Any coin using Benson's name isn't ours, and we never claim fees from one. Anything that says otherwise, or claims to fund Benson, isn't us.

## License

[MIT](LICENSE). Licenses of the models and libraries Benson uses are [listed here](docs/how-it-works.md#licenses).
