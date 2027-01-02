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

Needs a 64-bit x86 or ARM PC with Ubuntu 22.04 or later, Debian 12, Fedora 40 or later, or a similar distribution. An **X11 session** (Xfce, Cinnamon, MATE and others, or KDE Plasma and GNOME where your system still has it) gets everything. **Wayland** (GNOME, KDE Plasma) is experimental: Benson sees the screen and clicks and types through the desktop's screen-sharing portal, but cannot stop when you press Esc twice or move the mouse. It takes no pictures of the screen while a hidden app has a window open.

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

Benson is free with your own key: you pay the model provider directly for what you use, and nothing to Benson. If you don't want to deal with a key, [Benson Pro](#benson-pro-instead-of-a-key) has the AI included.

- **Recommended: DeepSeek V4.1 Flash through OpenRouter.** It is the fastest. Sign in from Benson with your browser, or get a key at [openrouter.ai/settings/keys](https://openrouter.ai/settings/keys). New setups start with this model. If yours is older, choose it next to "Quick pick" in Settings.
- With it, Benson lets OpenRouter pass what you send only to American companies that OpenRouter lists as zero data retention: they do not store it once they have answered, and do not train on it (Fireworks, Baseten, Inference.net, Modal and Morph). It never goes to DeepSeek itself. To answer faster, such a company may cache what it has worked out from your request. At [Fireworks](https://fireworks.ai/blog/what-zero-data-retention-means-at-fireworks) that cache holds no raw text and is deleted within 24 hours. OpenRouter does not store what you send either, unless you switch on logging in your OpenRouter account. This goes for the quick pick, not for another DeepSeek model you search for.
- Rough cost: about half a cent per command, measured over a night of normal use. Benson shows the real running cost.
- Opening apps and sites, scrolling, tab and window commands, dictation and your own shortcuts run on your computer and cost nothing.
- Benson asks before paid models cost more than your daily limit ($5 unless you change it in Settings). It also asks when a single command has cost 25 cents, and again each time that cost doubles.
- **Anthropic** (`Claude Haiku 5.5`, key at [console.anthropic.com/settings/keys](https://console.anthropic.com/settings/keys)) is the second best choice, and **OpenAI** (`GPT-6 Luna`) works too. OpenRouter has a live model picker too, which lists models with image input and tool calling and shows their prices. Local and custom models are experimental.
- **Gemini** (key at [aistudio.google.com/apikey](https://aistudio.google.com/apikey)) is under Provider in Settings. Your requests and screenshots go straight to Google. A key is free there, but then Google [may use what you send](https://aistudio.google.com/docs/terms) to improve its products, people may read it, and only so many requests a day are answered. With billing turned on at Google it is not used for that.
- **DeepSeek with its own key** (key at [platform.deepseek.com/api_keys](https://platform.deepseek.com/api_keys)) is under Provider in Settings. This is not the recommended DeepSeek above: your requests and screenshots go straight to DeepSeek. Its [privacy policy](https://cdn.deepseek.com/policies/en-US/deepseek-privacy-policy.html) says that data is stored in China and may be used to train its models. The fastest mode only comes through OpenRouter, and with a key from DeepSeek the model answers without thinking first, so Effort changes little. Benson never goes to DeepSeek unless you choose this.

### Benson Pro instead of a key

[Benson Pro](https://usebenson.com/account/) is the same Benson with the AI included: no API key, nothing to set up. It costs $20 a month, plus tax where it applies, and you can cancel any time. Every feature is in the free version too.

- **Sign in** in setup, or under **Settings > Model**. Your browser opens, and Benson is ready when you come back.
- **Each month:** 1,500 AI commands, 25 images and 1 hour of Live. What needs no AI, like opening an app, does not count. **Settings > Usage** shows what is left, and you can buy extra commands on your account page. They stay until you've used them.
- **What you say and show** goes through our server to the AI company and back. We don't store it, and it only goes to American companies that OpenRouter lists as zero data retention. Live is the exception: it is off until you turn it on, and goes through Google, which keeps it for up to 55 days and does not train on it.

### Using your ChatGPT plan instead of a key (beta)

With ChatGPT Plus or Pro, Benson can run on your plan. In Settings, choose **OpenAI** under Provider, then **ChatGPT plan**, and press **Continue with ChatGPT**. In setup the button is on the OpenAI tab. Then approve Benson in your browser.

- It works, but quite slowly, because answers stream slowly on a plan. For speed, use the recommended DeepSeek V4.1 Flash through OpenRouter.
- You can pick any model your plan offers to apps. Where the model has a Fast mode, its switch is under **Show advanced** on the Mac and below the model on Windows and Linux.
- What Benson uses counts toward your plan. On Plus, the five-hour limit is shared by all apps that use your plan. **Manage Usage** opens your ChatGPT settings, where you see what Benson has used and can give it a weekly limit. OpenAI does not let apps show what is left.
- When a limit is reached, Benson stops and says so. It never switches to an API key you have saved, so nothing is charged.
- The sign-in stays in your Mac's Keychain, Windows Credential Manager or your Linux keyring, and Benson sees nothing of your ChatGPT conversations. After your computer has been asleep for some hours, OpenAI may ask you to sign in again.
- It is for one account and workspace at a time. After signing out, **Use Another Account** switches. If ChatGPT refuses the sign-in with `3p_login_workspace_scope_denied`, Benson is probably still registered with another account or workspace: go back to Benson and choose **Use Another Account**.
- Hybrid transcription is not part of the plan and still needs a key.

This is a preview by OpenAI and may change. On Windows and Linux it is new: if it does not work for you, please [tell us](https://github.com/kenveroworks/benson/issues).

## Talking to Benson

Say the wake word once, then keep talking naturally. You can choose "Benson" or "Hey Benson" in Settings.

To talk without the wake word, press **Option + Space** on a Mac, **Alt + Space** on Windows or **Ctrl + Shift + Space** on Linux. Press it again to stop.

**Option + B** on a Mac, **Ctrl + Alt + B** on Windows and Linux, turns Benson on, so it listens at once and until you turn it off. Press it again and everything stops: the task, the bar and the microphone, also for the wake word. **Option + M** (**Ctrl + Alt + M**) mutes only the microphone while Benson works on, and you can still type. Choose other keys in Settings.

Prefer typing? Press it twice quickly for a silent command bar at the top of the screen. Without a microphone, one press opens it.

Once you have said it, Benson keeps listening, so you do not have to repeat the wake word. The face in the bar shows when that is on, and on a Mac a green phone beside it. It ends when:

- you have not used Benson for five minutes. Choose anything from 1 minute to 1 hour under **Keep listening for** in Settings;
- you are clearly talking with someone else: after three things in a row that were not for Benson, and a minute without using it. Talking to other people never keeps it on;
- you say "sleep", or click the face or the green phone.

Then say its name again. You also need its name while you are in a call or a meeting: when another app uses your microphone and plays sound, Benson reacts to nothing else.

### Live (Beta)

Turn on **Live** in **Settings > Features**, then say "live mode". You talk back and forth without saying its name, while it sees your screen. Benson does what you ask for, answers what you ask, and still checks with you before anything risky. Say "live mode off" to end it. It also ends by itself when nobody has talked for a while, and it does not start in a call.

Live needs Benson Pro or an OpenRouter key. With a key you can choose the voice, and Settings shows what each one costs and what becomes of your voice and the pictures of your screen. The recommended one goes through Google, which keeps it for up to 55 days and does not train on it. With the others, nothing is kept.

### From your phone

Open **Phone** in **Settings > Features** and scan the code with your phone's camera. Benson opens in your phone's browser, and you can tell it what to do on your computer. The computer has to be on and unlocked, and both have to be on the same wifi, one you trust. From anywhere else it works through [Tailscale](https://tailscale.com). Sending, paying and deleting are allowed at the computer.

### Other languages

If Benson does not understand your language well, pick it next to **Language you speak** in **Settings > Voice**. There are 88. Each is a download of about 35 MB, and your voice stays on your computer.

### Voice ID (experimental)

With **Voice ID** in **Settings > Features**, Benson reacts only to your voice. You read a few sentences aloud to set it up, and everything stays on your computer. It can miss you, or let someone else through, most of all in a noisy room. Don't rely on it to keep others out.

### Files and pictures (Mac and Windows)

Drag a file, a picture or some marked text onto the bar. It shows below the bar as a small attachment, up to five at a time, and you ask about it: "what's this?", "make this shorter". The ✕ on it takes it away again. Nothing of it goes to your AI model until you ask, and it stays there until the answer comes. A file with a name like "Passwords" or "API keys" is only read after you say yes.

### Names it gets wrong

When Benson mishears a name, type the command again with the right one, or spell it: "it's K E N V E R O". From then on it writes the name your way. You can also add names yourself, and delete them, under **Your names** in **Settings > Voice**. The list is kept on your computer.

## What the bar shows

The small face in the bar shows what Benson is doing: it listens, thinks, works, and sleeps while it is muted. While it listens, a small wave beside it moves with your voice. On a Mac there is a phone at the other end, as in a call: green while Benson hears you, and a click hangs up. White means that it waits for its name, and a click starts talking. A crossed-out microphone means that it is muted, and the key that ends it stands beside the word. While Benson works, the button that stops it is there instead. Turn off **Show the mascot** in Settings to see the pointer instead. The whole bar turns amber when Benson needs an answer from you, and red when something went wrong.

## How Benson talks

Benson is short and plain unless you ask for something else. In setup or in Settings you can tell it what to call you, and pick a personality: butler, cheerful or blunt. Choose **My own** to write one yourself in a text file, `persona.md`.

This changes only how replies are worded. It never changes what Benson does, or when it asks first. The name and the personality go to your AI model with each request.

### Messages

Before Benson sends a message to a person, in an app or on a page, it shows it to you with Send and Deny, also when the words are your own. Say "Benson, yes" to send it, "Benson, no" to leave it, or say what to change, for example "make it friendlier". What you have Benson tell an AI goes out at once, as long as the words are yours.

### Memory

Say "remember that I use Notion" and Benson keeps it in `memory.md`, a text file on your computer that goes to your AI model with your requests. "Forget that I use Notion" takes it out again.

Turn on **Remember things by itself** in Settings, below **Personal memory**, and Benson also keeps lasting facts you mention, like where you work. It learns only from what you say, never from your screen. The bar shows each one, with a way to undo it. With **Personal memory** off, nothing is kept and nothing kept is sent.

### To-do list and ramble mode

Say "add invoices to my list", and a small list shows under the bar. Tick things off there, or tell Benson to do one of them. The list is kept on your computer and goes to your AI model with each request.

Say "ramble mode" and think out loud. Benson only listens and takes notes. Say "ramble mode off" and it shows you a summary, which you can copy or save as a PDF.

### Call notes

Turn on **Call notes** in **Settings > Features**. During a call Benson writes down what you and the others say, then shows a summary and puts your tasks on your list. It listens on your computer and keeps no sound. Only the text goes to your AI model. Tell the others about it: in many places they have to agree.

### Drawings

Ask "where do I change the paper size?" and Benson points at it with a box and an arrow, or say "draw how a heat pump works" or "animate how a four-stroke engine works". It draws on top of your screen, in black or white, whichever can be seen better there. Drag a drawing to move it out of the way. Dragging or clicking it shows a small X that removes it. It stays there while you use other apps, until you take it away or say "clear the drawings". What only points at something goes by itself, and it moves along when you scroll the page (on Linux with X11).

### Step by step

Say "guide me through changing my wallpaper" and Benson marks one place after the other. Say "next", "back" or "done", or press Next and Done in the bar.

### Images

Say "make an image of a red boat at sea" and it comes out under the bar. Click it to make it larger, and once more to fill the screen. Then say or type what should be different: "make the sky pink". The arrow at the top right saves it to Downloads. On a Mac or Windows you can also drag it into another app. "Make that my wallpaper" puts it on your desktop, and "make my wallpaper the same, but at night" starts from the one you have.

- It needs an OpenRouter or OpenAI key. A ChatGPT plan does not cover it. With OpenRouter one image costs about 6 cents, and each one counts toward your daily limit.
- What you ask for and the image you want changed go to the image model, never your screen. Through OpenRouter, Benson allows only companies that are listed there as zero data retention.
- Images you have not saved are deleted after 4 hours. Under **Images** in Settings you can choose another time.
- The image model and the quality are on Automatic. You can change both under **Images** in Settings, and on a Mac in the menu bar too.
- On Linux it can set the wallpaper on GNOME, KDE Plasma, Cinnamon, MATE and Xfce.

### Skills

A skill is a few steps under one name. Say "Benson, morning setup" and Benson does them all. There are three ways to make one:

- **Describe it:** say "make a skill called morning setup". Benson asks what it should do, and you tell it the steps.
- **Let it watch:** say "watch me do this" and do the task yourself. Tell Benson what matters, and say "done" at the end. You see its notes before they go to your AI model, which makes the skill.
- **Show it once:** do the task by voice, then say "save that as a skill called morning setup".
- **Let Benson ask:** turn on **Suggest skills** in **Settings > Features > Skills**. Once you have done the same thing three times, Benson asks if it should be a skill.
- **Write it:** in **Settings > Features > Skills**, click New Skill. The same page shows every step of the skills you have, and Edit changes, adds, moves or removes them.

Benson saves a skill only when you ask, and it still asks before anything risky.

### Later, or every day

Say when: "in 20 minutes, remind me to call Sam", "at 5 pm, open X on the left", or "every weekday at 9, morning setup". Settings has a **Schedule** page with everything that is planned, where you can change, pause or delete it.

A timed command waits until you are not using Benson, runs while your computer is on and Benson is open, and asks before anything risky, as always. One that was missed is shown to you with a **Run Now** button.

### Watching a window

Say "tell me when the download is done", or say what should happen then: "when it's done, close the window". Benson looks at that window on your computer and asks your AI only when something in it has changed.

- The bar shows what Benson is waiting for. Say "stop" or click the **x** there to end it.
- Only your words count as an order, never something that appears on the screen. Sending, paying and deleting are still asked about first.
- It can watch up to three windows at once, for at most eight hours each. Bank pages and hidden apps are left out.
- On Linux it needs an X11 session.

### Mini apps (Mac)

Say "make me a tip calculator". Your AI writes it in the background, and it opens in a small window of its own. Ask for a change in the same way: "make the tip calculator show the total per person". Click **Keep** to have it next time, then "open my tip calculator" brings it back. The ones you kept are in Settings, under **Mini Apps**, where you can also rename or delete them.

Each mini app is sealed off: it has no internet, and it can't reach your files or your Mac.

### In the background

Say "in the background, find the cheapest flight to Lisbon on Friday". Benson does it in a browser of its own while you carry on, and never touches your mouse, keyboard or tabs. You see the page live in a small window in the bottom right corner, with the answer when it is done. Up to three can run at once.

- **Put it where you like:** drag the small window anywhere, and pull at an edge or at the marked corner to make it larger or smaller. Its buttons turn it into a thin line, or let it fill the screen until you press Esc. It comes back where you left it.
- **Click the small page** to open it in full size. Benson waits while you sign in or do something yourself, and goes on when you close it.
- **Yes and No** come up on the card before it buys, books, sends, posts or signs up for anything. Only the button counts, not something that was said.
- **Its own cookies:** it is signed in only where you signed in there, and it never types passwords. **Clear** in **Settings > Features > In the background** signs it out everywhere.
- **On Windows and Linux** it is new. Windows 11 has all it needs, and Windows 10 may need Microsoft's WebView2. Linux needs WebKitGTK 4.1 (`libwebkit2gtk-4.1-0`). Settings says so when it is missing.

It suits anything that takes a few web pages. For something in an app or in your own browser, just ask Benson as usual.

### Movies and shows (Mac)

Apple TV, HBO Max, Prime Video and similar go black while anything captures the screen. So Benson takes no pictures of the screen while such a video plays, and works from the buttons and the keyboard instead.

## How to stop it

| To do this | Do this |
|---|---|
| Stop Benson right now | Press **Esc twice**, press **Option + Esc** (Mac), **Alt + Esc** (Windows) or **Ctrl + Esc** (Linux), or say **"stop"**. On Linux under Wayland, use the Stop button or `benson --stop` |
| Interrupt a spoken reply | Just talk: say **"stop"**, a correction or your next command while Benson is speaking |
| Pause and take over yourself | Move your mouse while Benson is clicking (on Linux, X11 only). It pauses with a Resume button; click it or say "continue" to carry on. After five minutes the paused task ends |
| Approve or refuse a risky action | Click the card or say "allow" or "deny". A no leaves out only that step, and "stop" ends the whole task. On a Mac you can also press **Control + Option + Return** or **Control + Option + Esc** |
| Undo what it just did | Say **"undo that"** or click the Undo chip |
| End open mic early | Say **"sleep"** or click the face in the bar (on a Mac also the green phone) |
| Turn off only the microphone | Say **"mute yourself"** or press **Option + M** (Mac) or **Ctrl + Alt + M** (Windows and Linux). What you had asked for is still done. Click the face or the crossed-out microphone in the bar to turn it on again. It stays muted after a restart or an update. Turned off while muted, Benson comes back muted |
| Stop something in the background | Click the **x** on its card in the corner, or say "stop" and its name |
| Stop listening | Turn off **Listening** in the Benson menu (Mac) or the tray menu (Linux), or the wake word in Settings (Windows). **Option + B** (Mac) or **Ctrl + Alt + B** (Windows and Linux) turns Benson off and on |

Benson asks before destructive actions such as deleting files and before it sends a message to a person, and it refuses to tamper with credentials and system security settings.

## Privacy

Your speech is recognized on your computer, and the recording stays there. There are three exceptions:

- **Hybrid transcription**, if you choose it in Settings (Mac). It sends only what was unclear.
- **Live**, if you turn it on and start it. While it is on, your voice and pictures of your screen go to the company whose voice you chose. Hidden apps and password fields are left out.
- **Some languages on the Mac.** When the voice pack does not cover yours, Apple recognizes your speech: on your Mac where Apple offers that, otherwise on Apple's servers.

Asleep, Benson only waits for its name, and nothing you say leaves your computer until it hears it. While the microphone on the bar is on, what it hears can go to your AI model as text, so that the model can tell whether it was meant for Benson.

Screenshots go only to the model provider whose key you entered, or through Benson Pro if you use it, only when a task needs them, with passwords, keys and card numbers masked first. On Linux, keys and card numbers are masked only when `tesseract-ocr` is installed.

When you use OpenRouter and say Benson's name, Benson checks whether you were talking to it or only about it. That sentence, up to 12 words you said just before the name, and the name of the app in front go to a small model on OpenRouter that is not allowed to keep them. On the Mac, the start of your previous request goes along (up to 300 characters), and while Benson works it also checks a sentence without its name when it is not clear whom you meant. With your own Jev key, the check goes to TypeSafe instead. Without either, nothing is checked and nothing extra is sent.

When you use OpenRouter, Benson also checks before it says "Done" whether it left out a part of what you asked for. Your request and the steps it took, with the text it typed and the names of the buttons it used, go to the same small model, with keys and card numbers masked. With the recommended model they go to that model once more as well. Neither is allowed to keep them, and no picture of your screen is sent for this.

Your last 200 requests and Benson's answers are kept in a file on your computer, so that a restart does not lose them. Screenshots are never in it, and keys and card numbers are masked first. **New Session** in the menu deletes it, and **Settings > Privacy** turns it off.

A task in the background sends your AI the text of the pages it opens, and no picture of your screen. What it reads on a site where you signed in is not carried to another site. It asks you before it sends, posts, pays, books, deletes or signs up for anything, also when your request already said so. Sending is any press that would send text on a page, whatever the button says, and the card names the site it goes to. Where you are signed in, and where it has sent something already, it also asks before a button hands in a form with nothing typed, once for the same button. It never asks about searching, opening a page or filling something in: what may be private is left out, unless you give it when it asks. What you answer then is typed only on the site that the card names.

API keys are stored only in the macOS Keychain, Windows Credential Manager or the Linux desktop keyring (Secret Service: GNOME Keyring or KWallet).

Password managers and apps you block are left out of what Benson sees, and so is a browser window while its tab is on a bank, payment or password manager site. The same goes for another AI that uses Benson through the MCP server.

**Linux with Wayland** tells Benson less: it cannot tell where windows are. While a password manager or an app you block has a window open, or a browser shows a bank page, it takes no picture of the screen at all. Password fields can still be missed there, so close them first or use an X11 session.

## Updates

Setup has a switch for automatic updates. It is on, and you can turn it off there. While it is on, Benson looks for a new release on GitHub every hour, downloads it in the background and installs it when you quit, or when you're not using Benson. Settings shows when it is downloading and when it is ready, and **Restart to update** installs it right away. It installs only what carries Benson's signature. Change it later with **Update automatically** in Settings.

With it off, Benson still looks every hour, but it only tells you when a new version is out. Download the new archive and replace the app (on Linux, run `./install.sh` from the new folder). v0.5.12 and earlier always work that way.

On a Mac, releases from v0.5.12 on are signed with Benson's Apple Developer ID every time, so macOS keeps Benson's permissions across updates. Updating from v0.5.11 or earlier asks you to grant them once more, because the app's signature changed. If Benson stops responding to commands after an update, open its Settings: it explains what happened and has a **Reset Benson's Entry** button that clears the stale entry so you can grant it again.

## Troubleshooting

- **Nothing happens when I talk.** Check that listening is on. Then hover the Benson menu-bar or tray icon: its tooltip says what is wrong (microphone in use, key rejected, offline).
- **The shortcut does nothing.** Another app may own it (ChatGPT also uses Option + Space on a Mac). Pick a different one in Settings.
- **It wakes when people only mention its name.** With OpenRouter, Benson checks for this by itself. With another key, switch the wake phrase to "Hey Benson" in Settings.
- **Linux: clicks or the screen do not work.** Run `benson --self-test` in a terminal: it checks capture, input, the accessibility bus and the keyring in your session and says what is missing.
- **Reporting a problem.** **Copy Diagnostics** in **Settings > Usage** puts a summary on the clipboard. It contains no keys, and what you said is reduced to word counts. Then choose **Report a Bug** in the Benson menu or the tray menu, which opens a form on GitHub.
