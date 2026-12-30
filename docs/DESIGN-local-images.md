# DESIGN — Local image models, native Swift ("On this Mac" image generation)

Status: **draft spec v2 — no code changes made yet** (v2 supersedes the v1 server/mflux approach)
Date: 2026-12-29
Scope: Benson image creation (`Sources/Jarvis/Images/` and its seams), macOS only.
Goal: Benson makes images with models that run **entirely on this Mac** — native Swift in-process first, a local
server as a complement — offline, at zero cost, with nothing leaving the machine.

**Constraints (settled with the maintainer):**

1. **Native Swift only.** No Python, no mflux CLI, no external runtime subprocesses for the primary path.
2. **Follow the voice-pack methodology** — the download → cache → run-in-process → Settings-row pattern of
   Parakeet (voice pack), Voice ID (`SpeakerVerifierController`) and echo cancellation (`SpeechEnhancerController`).
3. **Local image servers: detect + Start button**, as the complement for models with no native Swift path that fits
   (e.g. MiniMax H3-Image via mlx-serve).
4. **Fork first (`pjain/benson`), propose upstream once it works end to end.**
5. **Spike both FLUX.2 Swift packages on this Mac, decide after** — Flux2Kit vs Flux2Core compared on quality, speed,
   memory, and bundle delta before committing the dependency (§6).
6. **int8 is the default quantization** for FLUX.2 Klein 4B; bf16 stays an advanced option on 24 GB+ Macs.
7. **MiniMax H3's server path is deferred to a later PR** — the native Klein 4B ships first; the detect + Start
   server complement (P2) follows once the native path is proven.

Changes from v1: the mflux CLI adapter and the "discover user caches, never download" principle are gone. Benson now
**downloads and manages image models itself** (voice-pack style) and runs them **in-process** via a SwiftMLX package.
Server support shrinks to a complement with a Start button.

---

## 1. Why

Since v2.0.0, "make an image of …" works end to end, but only through the cloud: an OpenRouter or OpenAI key, ~6¢ an
image, and the prompt (plus the image being edited) leaves the Mac. Benson already proves users want local, private,
zero-cost models: the voice pack (Parakeet v2/Ultra, ~630 MB), Voice ID (~8 MB), echo cancellation (~19 MB) are all
downloaded once, run on-device, and listed on the "On this Mac" settings page — *"They run offline and cost nothing to
use."*

As of December 2026 the native Swift MLX ecosystem is ready for the same treatment on images: Apple's `mlx-swift`
plus several SwiftPM packages run FLUX.2-class diffusion models **with no Python at runtime** — one of them
(`Flux2Kit`) on Apache-2.0 code *and* Apache-2.0 model weights. This Mac (64 GB, Apple Silicon) is comfortably above
every requirement.

---

## 2. How image creation works today (code review)

Flow: voice "make an image of X" → orchestrator `image` step → `ImageDesk.make` → `Means.send` →
`ImageRequest.send()` (HTTPS) → `keep()` writes the file → card under the bar → change / save / wallpaper.

| Piece | File | What it does |
| --- | --- | --- |
| Model list & provider | `Images/ImageRequest.swift:4-43` | `ImageModel` (`Provider: openRouter/openAI`, `hasQualities`), `ImageModels.all` = 4 cloud models, `there(hasKey:)`, `inUse(picked:prefersOpenAI:…)` |
| Request/response | `Images/ImageRequest.swift:85-173` | POST to OpenRouter/OpenAI; parses **`data[0].b64_json`** into `Picture(data, kind by magic bytes)`; per-model edit "memory" (`encrypted_edit_state`); quality → resolution/rendering; 240 s/300 s timeouts |
| Errors | `Images/ImageRequest.swift:76, 176-196` | `Problem.noKey/dailyLimit/noPicture/notKept/noWallpaper` + plain-words `explain()` |
| Orchestration | `Images/ImageDesk.swift` | `Means` closure injection (model, send, log, folders, wallpaper); serial order queue; `keep()` writes `~/Library/Application Support/Benson/Images` 0600; retention (`jarvis.imagesKeptMinutes`, default 240); wallpaper; `note()`/`wallpaperNote()` feed the LLM context |
| Send closure | `Images/ImageDesk.swift:65-77` | Keychain key per provider → `SpendingGuard` → `PrivacyRedactor` → `ImageRequest.send()` → `recordUsage` + `appendLog` |
| Edit chain | `Images/ImageDesk.swift:180-183` | Previous picture sent back as `before`; its `memory` only if the **same model** made it |
| Tool surface | `Brain/JarvisOrchestrator.swift:12239-12277` | `image` step kinds (new/change/large/full/small/show/back/save/wallpaper/close); guard `desk.model != nil` |
| Settings UI | `App/Settings/ModelKeysSettingsPage.swift:445-470` | Images section: model picker, quality picker, keep-images picker (`jarvis.imageModel`, `jarvis.imageQuality`, `jarvis.imagesKeptMinutes`) |
| Menu bar | `App/Settings/MenuBarPanelContent.swift` | Image model + quality pickers |
| Local-models page | `App/Settings/LocalModelsSettingsPage.swift` | "On this Mac" rows: size, download/delete, badges (`LocalModelKind` + `LocalModelDisk`) |

**Seams for local models** (all injectable or enum-driven today):

1. `ImageModel.Provider` — add `.local`.
2. `ImageModels.there/inUse` — gating is "key present" today; local gating is "weights present + RAM/OS fit".
3. `ImageDesk.Means.send` — one closure; branch on provider **before** keychain/spending/redaction.
4. `ImageRequest.reply(from:model:)` — parses `data[0].b64_json`; the server complement reuses it verbatim.
5. `Shown.memory` — cloud-only edit state; local makers pass `nil` (the previous image itself is the edit input).

---

## 3. The native Swift image ecosystem (December 2026)

All candidates are SwiftPM packages on Apple's **`mlx-swift`** (MLX for Swift; the Swift API over the MLX array
framework, Metal-backed). The Python stack (mflux, DiffusionKit — archived 2026-03-21) is out of scope by decision.

### 3.1 Package comparison

| | **Flux2Kit** (`icakinser/mlx-flux2-swift`) | **Flux2Core** (`VincentGourbin/flux-2-swift-mlx`) | **Flux2** (`mzbac/flux2.swift`) | **StableDiffusion** (`ml-explore/mlx-swift-examples`) |
| --- | --- | --- | --- | --- |
| Models | FLUX.2 [klein] 4B | FLUX.2 dev 32B, Klein 4B/9B | FLUX.2 dev, Klein 4B/9B | SDXL-Turbo, SD2.1 |
| Modes | t2i, i2i, inpaint, outpaint, recolor, multi-reference, mask edits | t2i, i2i, on-the-fly quantization (qint8/int4/mxfp8/mxfp4), embeddings, VLM prompt enrichment | t2i, i2i, `quantize` | t2i (img2img via example) |
| **Min macOS** | **14** ✅ matches Benson's floor | **15** ⚠️ conflicts with Benson's floor | **14** ✅ | 13/14 |
| Code license | Apache-2.0 | verify (repo ships CLI/app; App Store product) | Apache-2.0 | MIT |
| **Weights license** | **klein-4B = Apache-2.0** ✅ | dev/9B non-commercial; 4B Apache-2.0 | dev/9B non-commercial; 4B Apache-2.0 | Stability AI community terms |
| Maturity | Tests + image-quality goldens, seed-42 parity vs the Python MLX reference, SwiftUI sample (progress, cancellation, reference import), ComfyUI nodes, pinned `mlx-swift`/`swift-transformers` | **App Store–proven** (powers FluxForge Studio), 670-case Metal test suite, v3.2.0 (2026-11-21), most complete feature set | Young: 5 commits (Jan 2026), precompiled CLI releases | Official Apple examples; library inside the examples package |
| API surface | `Flux2Pipeline`, `GenerationOptions`, `GenerationProgress`, `GenerationCancellation`, `downloadFluxSnapshot` | `Flux2Pipeline(model:)`, `loadModels()`, `generateTextToImage(...)` | Library + `flux2-cli` | `StableDiffusionConfiguration`, generator pattern |
| Memory | bf16/fp16/int8/int4 quantization, staged residency, VAE tiling, low-memory mode, memory reporting | On-the-fly quantization presets; Klein 4B: 16 GB (int4/qint8) – 24 GB (bf16) | Via mlx-swift | — |

**Decision (settled): spike both `Flux2Kit` and `Flux2Core` on this Mac, choose after comparing** (quality, speed,
memory, bundle delta — §6). Leading candidate: `Flux2Kit` — the only modern FLUX.2 package that (a) matches Benson's
macOS 14 floor, a hard requirement, since SwiftPM fails the build when a dependency's minimum platform is higher
than the consumer's (see §4), (b) ships **Apache-2.0 weights** (FLUX.2-klein-4B — the only frontier-class open model
with a commercially safe license), (c) exposes exactly the APIs Benson's voice-pack pattern needs —
`downloadFluxSnapshot`, `GenerationProgress`, `GenerationCancellation` — and (d) has tests and a SwiftUI sample with
progress + cancellation, the same UX Benson's local models already have.

Strong challenger: `Flux2Core` — the most battle-tested engine (App Store product, pinned mlx-swift 0.33.0, verified
against a full Metal suite), more models (dev/9B), on-the-fly quantization presets — but its **macOS 15 floor would
force Benson's floor up and block the upstream PR**. If it wins on the merits, the floor question goes back to the
maintainer; otherwise it stays the watch-list alternative. `mzbac/flux2.swift` is the fallback if both stall. The
official StableDiffusion library (SDXL-Turbo) is a possible *lightweight second model* later — official and MIT, but
2023-era quality and it drags in the examples package; not in v1.

**Spike verdict (2026-12-30, M5 Max): Flux2Kit confirmed** — §6.1 has the results table.

### 3.2 FLUX.2 [klein] 4B — the model

- 4B distilled DiT + Qwen3-4B text encoder + VAE; **4 steps, guidance 1.0**; ~26 s per 1024² image (bf16, reference
  numbers; this Mac will differ). t2i **and** single/multi-reference editing — covers Benson's whole image flow
  (make, change, "make the sky pink").
- Sizes: bf16 snapshot ≈ 16–17 GB download (transformer ~7.4 GB active, text encoder ~8 GB, VAE); RAM 16 GB (int4/qint8)
  to 24 GB (bf16). Quantized int8 ≈ half. **Fits every Benson-supported Mac from 16 GB up** (gate per §5.4).
- License: **Apache-2.0 weights** — Benson can ship download instructions and a license row without asterisks.
  (Klein 9B/dev and FLUX.1-dev are non-commercial — not offered.)

### 3.3 MiniMax H3-Image — no native path that fits; server complement only

Open-weight 33.1B DiT (Nov 2026): 4K (4096²) in ~10 s class, 6-step no-CFG sampler, up to 16 reference images,
t2i + editing in one checkpoint.

- **Native Swift**: only `sawfwair/mere-run` (`MiniMaxH3ImageGenerator` actor) — ~135 GB download, **96–128 GB RAM
  recommendation: exceeds this 64 GB Mac** (its Q8 export, ~52 GB, is unproven at that size). `gwenn-ha-dev/Siliconed`
  (Apache-2.0) targets macOS 27+/Core AI and is research-grade, not a library. **No native MiniMax path in v1.**
- **Server complement**: community MLX packs served by **mlx-serve** over **exactly the OpenAI images shape Benson
  already parses** (`POST /v1/images/generations` → `data[0].b64_json`; edit via base64 + `<Picture 1>`):
  8-bit pack = 65.8 GB download, **27.4 GB peak RAM — fits this 64 GB Mac**; 4-bit = 36.9 GB / 15.9 GB.
- So MiniMax H3 rides the detect + Start server path (§5.5), and Benson's existing response parser is reused as-is.

---

## 4. Constraints Benson must respect (verified in the repo)

| Constraint | Where | Consequence |
| --- | --- | --- |
| **macOS 14 floor** | `Package.swift` `platforms: [.macOS(.v14)]` | Dependency must declare macOS 14 → **rules out Flux2Core (15+)**; rules in Flux2Kit |
| `swift-tools-version: 6.2`, Swift 6 mode | `Package.swift:1` | Dependency manifest + sources must build under Swift 6.4.4 (this Mac: Xcode 27.3) — toolchain fine; **CI runners must carry Xcode 26+ (Swift 6.3) for the MLX Metal library — verify in the spike (§6)** |
| **Canonical build is `swift build`** | `scripts/build_app.sh:57` (manual bundling + codesign after) | MLX needs its `metallib` beside the executable; `swift build` does **not** stage it automatically (documented for command-line SwiftPM consumers). **build_app.sh must copy the metallib bundle into `Contents/Resources` (or Frameworks) — P0 spike item** |
| Hardened runtime + `Resources/Jarvis.entitlements`, no sandbox | build_app.sh signing | MLX is a linked static lib + a metallib resource: no new entitlements expected; verify `codesign --verify --deep --strict` after staging |
| Fork-local Xcode project | `Benson.xcodeproj` (workspace → SwiftPM `group:.`) | Transitive deps resolve automatically; the fork-local "Bundle Resources & Helpers" script phase must mirror the metallib staging |
| Zero-Python distribution | upstream philosophy (Darian TTS helper) | Native in-process runtime = no helpers, no Python; the server complement never *ships* anything — it only starts a server the user already installed |
| Dependency discipline | FluidAudio pinned `0.18.7` | Pin Flux2Kit and let it pin `mlx-swift`/`swift-transformers`; record the resolved graph in `Package.resolved` (same convention as the FluidAudio alignment) |

Bundle-size impact (measure in the spike): MLX's C++/Metal static library + metallib resource will add on the order of
tens of MB to the app binary and release zip. Model weights are **never** bundled (downloaded, like the voice pack).

---

## 5. Design

### 5.1 Principles

1. **Voice-pack methodology, literally.** User-initiated download with progress, Benson-managed cache, one
   delete button, a row on the "On this Mac" page, state in `AppState`, never a silent download, plain-words status
   notes and log lines.
2. **Native Swift in-process is the primary runtime.** One package (`Flux2Kit`), one model to start (FLUX.2-klein-4B),
   generation inside the Benson process on the GPU — no subprocess, no server, no Python.
3. **Servers are the complement.** Detect what's running on loopback; offer Start/Stop for a server the user already
   installed (mlx-serve). The server path reuses the existing HTTP parser; it never bundles or installs anything.
4. **Reuse the existing image pipeline.** Everything downstream of `Means.send` — queue, card, retention, save,
   wallpaper, LLM notes, tool surface — is unchanged.
5. **Honest cost reporting.** Local images cost $0: no key, no `SpendingGuard`, usage recorded as provider "local",
   log line says "on this Mac".
6. **Graceful absence.** Missing weights, low RAM, unsupported OS, server down → plain-words explanation and a
   working cloud fallback. Cloud image models keep working exactly as today.

### 5.2 Architecture

```
                ┌──────────────────────────────────────────────────────────┐
                │ LocalImageModels  (new: Sources/Jarvis/Images/           │
                │   LocalImageModels.swift)                                │
                │  registry of native image models (LocalModelKind-style):  │
                │  • FLUX.2 [klein] 4B  — repo, size, RAM gate, license     │
                │  • (later: more families as Swift packages land)          │
                └───────────────┬──────────────────────────────────────────┘
                                │
        ┌───────────────────────┴───────────────────────────┐
        │                                                   │
┌───────▼────────────────────────┐            ┌─────────────▼─────────────┐
│ LocalImageEngine (new actor)   │            │ LocalImageServerController│
│ voice-pack lifecycle for       │            │ (new) detect + Start/Stop │
│ Flux2Kit:                      │            │ • probe loopback ports    │
│ • downloadFluxSnapshot →       │            │ • start mlx-serve (user-  │
│   Benson cache, progress,      │            │   installed only)         │
│   copy-from-HF-cache fast path │            │ • models under            │
│ • load / resident / unload     │            │   ~/.mlx-serve/models     │
│ • generate + i2i edit,         │            │ • OpenAI-shaped POST →    │
│   progress + cancellation      │            │   existing reply parser   │
└───────┬────────────────────────┘            └─────────────┬─────────────┘
        └───────────────────────┬───────────────────────────┘
                          ┌─────▼──────┐
                          │ LocalImage │  Picture(data, kind) + usage $0
                          │ Send       │  (skips keychain/guard/redactor)
                          └─────┬──────┘
                          ┌─────▼──────┐
                          │ ImageDesk  │  unchanged downstream
                          │ .Means.send│  (branch: provider == .local)
                          └────────────┘
```

### 5.3 Voice-pack methodology mapping (the pattern, side by side)

| Voice-pack precedent (today's code) | Local image equivalent |
| --- | --- |
| `LocalModelKind` enum: `name`, `purpose`, `approximateDownload`, `symbol`, `location`, `searchEntry` (`LocalModelCatalog.swift`) | `LocalImageModel` registry: same fields + `repo` (HF id), `minimumRAMGB`, `licenseNote`, `pipeline` builder |
| `ParakeetLocalSTT.cacheDirectory(for:)` / `SpeakerVerifierController.cachedModelURL()` | `~/Library/Application Support/Benson/ImageModels/flux2-klein-4b/` — Benson's own downloads only (diffusers snapshot layout under HubApi's repo folder: `model_index.json`, `tokenizer/`, `scheduler/`, `transformer/`, `text_encoder/`, `vae/`) |
| `isModelDownloaded` / `isModelCachedOnDisk` (Voice ID validates `coremldata.bin`, rejects `.partial` files) | `isModelDownloaded` (Benson's copy) and `isModelAvailable` (Benson's copy or the user's HF cache, used in place): `model_index.json` + safetensors index present, no `.partial`/`.incomplete` files; Benson's copy corrupt → remove and re-fetch (Voice ID's exact pattern; the user's HF cache is never removed) |
| `downloadModel()` — user-initiated, "never downloads ~600 MB silently on launch" | Download button per row; "about 17 GB" estimate shown before; never auto-download |
| `DownloadProgressThrottle` + `fraction` + `statusNote` + `appendLog` | Same: at-most-a-few-updates-per-second, `LocalImageDownloadFraction`, status note, log lines |
| Single-flight `activeDownloadTask` (Voice ID) | Same |
| HF **host allowlist** enforcement (Voice ID: "enforcing the HTTPS HuggingFace host allowlist") | Same allowlist for downloads (`huggingface.co`, `cdn-lfs.huggingface.co`); note: downloads need a redirect-allowing session — **separate from** `makeHardenedSession`'s strict no-redirect (download session only, allowlist-scoped) |
| `removeCachedModel()` — keeps preferences/enrollment, logs "model removed from disk" | Delete button — keeps the model *selection* preference, logs the freed size (`LocalModelDisk.formatted`) |
| OS gating: `#available(macOS 15.0, *)` + "Speaker verification requires macOS 15 or later." | **RAM/OS gating**: Apple Silicon required; rows disabled with "Needs a 16 GB Mac" notes. Klein 4B's ladder (measured, §6.1): under 16 GB no image generation at all; 16–24 GB Macs run int4; 24 GB+ run int8 (default) and bf16 |
| Warm load on wake, full unload on sleep (`~45 MB` idle), `isParakeetLoadedInRAM`, `refreshMemoryUsage()` | Load on first generation; **resident while in use** (Klein 4B ≈ 4–8 GB); auto-unload after an idle window + on system sleep; manual **Unload** button; `isLocalImageLoadedInRAM` + memory-usage line |
| `downloadModelIfNeeded(progress:) async -> Bool` | Same signature on `LocalImageEngine` |
| Row chrome in `LocalModelsSettingsPage` (size, badges, delete confirmation) | New **Images** section on the same "On this Mac" page |

**Already-downloaded models** (the original ask), as amended 2026-12-30: the Download action checks Benson's folder
first, then the standard HF cache (`models--black-forest-labs--FLUX.2-klein-4B`, honoring `HF_HOME`/`HF_HUB_CACHE`).
A complete snapshot there is **used in place** — zero copies, zero internal disk, offline. Only when the model is
absent from both does Benson download, and then **straight into its own folder** via HubApi's explicit `downloadBase`
(Flux2Kit's `downloadFluxSnapshot` wrapper cannot target that place — its default is `~/Documents/huggingface` and it
ignores HF_HOME). Delete removes only Benson's copy; the user's Hugging Face cache is never touched. A load failure
pointing at damaged weights removes Benson's copy so the next Download re-fetches (Voice ID's pattern); a snapshot
from the user's cache is never removed.

**Second amendment (2026-12-30) — a chosen cache folder**: a GUI-launched app never inherits the shell's `HF_HOME`
(only `launchctl setenv` or a login agent reaches it), so a cache on another drive is invisible to the app and the
row falls back to "Not downloaded". Settings → On this Mac therefore grows a **Hugging Face cache** row: *Choose
folder…* persists the path (`jarvis.huggingFaceCacheFolder`), and the resolution order becomes **chosen folder →
`HF_HUB_CACHE` → `HF_HOME`/hub → `~/.cache/huggingface/hub`** (`LocalImageDisk.huggingFaceCacheRoot`, injectable for
tests). The row shows the root in use and whether the model was found there; choosing or clearing it re-mirrors
`isLocalImageInstalled` at once. An unmounted volume simply finds nothing — generation degrades to the
`modelNotDownloaded` message, never a crash.

**License** (verified against the on-disk `LICENSE.md`): FLUX.2 [klein] **4B** is full Apache-2.0 — commercial use
allowed. The 9B sibling is non-commercial and must never be added to the registry. FLUX.1 [schnell] is not an option
here either: Flux2Kit is FLUX.2-only (Qwen3 text encoder); schnell is a 2024-era T5/CLIP architecture.

### 5.4 `LocalImageEngine` — in-process native runtime

- **Shape**: `@MainActor` controller + detached worker (the `ParakeetLocalSTT`/`SpeakerVerifierController` split):
  state/progress on the main actor, `Flux2Pipeline` work off-main, serialized by an internal queue (one generation at
  a time — ImageDesk already serializes, the engine serializes again for direct callers).
- **Lifecycle**: `ensureLoaded()` (lazy, after download check) → resident → idle-unload timer + sleep unload →
  `unload()` releases GPU memory (the voice pack's "unloads completely on sleep" behavior, scaled to a 4–8 GB model).
- **Generate**: `generate(prompt:resolution:steps:seed:)` → `Picture`; `edit(prompt:beforeImage:…)` passes the prior
  picture as the edit reference (Klein supports single/multi-reference). `GenerationProgress` → AppState fraction +
  status note; `GenerationCancellation` wired to `Task` cancellation (card "stop"/supersede — better than cloud,
  which cannot cancel mid-request).
- **Quantization**: **settled — a measured RAM ladder** (amended 2026-12-30, §6.1): under 16 GB image generation
  does not run at all; 16–24 GB Macs run **int4** (MLX peak 7.9 GB at 1024²); 24 GB+ Macs default to **int8**
  (10.5 GB) with **bf16** as the advanced option (15.9 GB). Flux2Kit quantizes on the fly from the single bf16
  snapshot (`quantize: "int4" | "int8" | nil`), so one download serves every tier — the pre-quantized GGUF,
  bitsandbytes and fp8/nvfp4 repos on the Hub target other runtimes and cannot load here.
- **Quality presets** (map `jarvis.imageQuality`, same keys as today):

  | Quality | Steps | Resolution |
  | --- | --- | --- |
  | fast | 4 | 1024² |
  | automatic | 4 | 1024² |
  | best | 8 | 2048² on 24 GB+ Macs; 1024² below (2048² at int4 peaked 16.1 GB) |

  (Klein is step-distilled: 4 steps is its designed operating point; `hasQualities` already supports "no qualities"
  if a future model rejects the mapping.)
- **Timeouts**: the existing 240 s request budget fits Klein 4B (≈26 s at 1024²; ≈60–90 s at 2048²); keep it, add a
  per-generation wall-clock guard with the plain-words timeout message (§5.8).
- **RAM gate**: the measured MLX peaks (§6.1) drive the ladder — int4 needs 16 GB, int8 and bf16 24 GB; below the
  floor the row is disabled with the reason and an `explain()`-style message if selected. Edits downscale the
  reference to ≤512 first: the edit's transient scales with the reference's resolution (17.9 GB at a 1024²
  reference vs 10.0 GB at 512², int4), and 512² kept identity.
- **Free-memory sanity check** (2026-12-30, dogfood): the ladder asks what the Mac *has*; `ensureLoaded` also asks
  what it can hand out *now* — free + inactive pages (`host_statistics64`), because the brain, the voice models and
  the browser share the Mac. When free memory is short the tier steps down (bf16 → int8 → int4, working sets 18 /
  12 / 10 GB — the measured spike peaks, 15.9 / 10.5 / 10.0, plus a small margin where the edit path went
  unmeasured); when not even int4 fits, `needsMemory` throws — a failover trigger, a clear failure beating a crawl.
  The check runs only where the tier is chosen, the cold load: a resident pipeline already holds its working set
  (first calibration refused an edit at "11 GB free" against a resident pipeline whose own weights were inside
  that 11), so warm generations reuse the tier chosen at load. The picker keeps the physical-RAM rule (free memory
  is transient; it must not hide the row). Load and per-step seconds go to the log, so a slow generation is
  diagnosable after the fact.
- **Disk gate** (2026-12-30): a download must leave **20 GB free after it finishes** —
  `freeBytes ≥ downloadBytes (17 GB) + 20 GB`, measured on the volume holding Benson's folder with APFS purgeable
  space counted (`volumeAvailableCapacityForImportantUsage`, walking up to an existing path since the download
  directory does not exist on a first run). Benson's own copy, when present but not a valid snapshot, is replaced by
  the download and counts as reclaimable credit. The check runs at download start — the settings button, a voice
  "download it", and the self-heal path all pass through `downloadModelIfNeeded` — and the row warns at rest with the
  same words. The HF-cache in-place path needs no disk and skips the gate.
- **Download contents** (2026-12-30, dogfood): only the diffusers layout the pipeline loads is fetched —
  `model_index.json` and the five component folders (`downloadGlobs`, fnmatch over the repo's file list). The repo
  also carries a single-file checkpoint duplicate (~7 GB) the pipeline never reads; fetching it made the download
  23 GB when the copy says "about 17 GB" (the layout measures 16.0) and the disk gate reserves for 17.

### 5.5 Server complement — `LocalImageServerController` (detect + Start)

- **Detect**: probe known loopback ports (mlx-serve default 8080 first; user-editable list later) with
  `GET /v1/models`, 3 s timeout (the `detectEndpointModels` pattern from `CustomOpenAIClient`). 200 + OpenAI-style
  list → serving; refused → down; 401/404 → up but unknown (fall back to disk scan).
- **Start button**: launches **`mlx-serve` only if the user already has it on PATH** (checked in common tool dirs:
  PATH, `~/.local/bin`, pipx/uv shims). Not installed → the row shows the install hint and Start stays disabled.
  Benson never installs, bundles, or downloads a server — this is the complement, not a dependency. Start runs
  `mlx-serve --model <discovered model dir> --serve --port <p>` as a supervised `Process`; Stop terminates it.
- **Models**: discovered under `~/.mlx-serve/models/<org>/<repo>/`; the MiniMax H3-Image MLX packs (8-bit: 65.8 GB
  download, 27.4 GB peak — fits 64 GB Macs; 4-bit: 36.9 GB / 15.9 GB) are the headline case, including 4K output and
  reference editing via `<Picture 1>` prompts.
- **Requests**: `POST /v1/images/generations` on loopback through `makeHardenedSession` (ephemeral, strict
  no-redirect; plain HTTP to loopback is the established `CustomOpenAIClient` pattern) → response parsed by the
  **existing** `ImageRequest.reply` logic (`data[0].b64_json`). Edit: `{"mode": "edit", "image": "<base64>"}`.
  Optional Bearer key following `CustomOpenAIClient.shouldAttachBearerKey` rules.
- **Loopback-only**: the local provider rejects non-loopback hosts in v1 (LAN servers are a later, explicit decision).

### 5.6 Benson integration

- **`ImageModel.Provider.local`** — display name **"On this Mac"** (matches the LocalModels page header).
  `ImageModel` gains `localID: LocalImageModel.ID?`; cloud models unchanged.
- **`ImageModels`**: local entries appear when the model is downloaded (native) or a server is serving it (complement);
  selection persists in the existing `jarvis.imageModel` key (a local id is just another id). `inUse` fallback:
  picked → preferred provider → first available (local included).
- **`ImageDesk.Means.send`**: `guard model.provider == .local` → `LocalImageSend.send(...)`: resolve runtime
  (in-process engine or detected server), run, return `Picture`. **Skips** `KeychainStore`, `SpendingGuard` and
  `PrivacyRedactor` (nothing leaves the Mac; redaction would only degrade the prompt — documented decision).
  Usage: `recordUsage(..., estimatedUSD: 0, provider: "local")`; log: `"Image: N KB from FLUX.2 Klein on this Mac in Ns"`.
- **Edits**: `before` picture → engine edit reference (native) or base64 + `<Picture 1>` (server). `Shown.memory`
  stays `nil` for local makers — `ImageDesk.request(for:to:)` already only round-trips memory for the same model.
- **Orchestrator**: no change — `desk.model != nil` passes for local; `note()`/`wallpaperNote()` are model-agnostic.
- **`ImageRequest.explain`**: gains local cases (§5.8); the no-key message only fires when no local model is ready.
- **Retention/save/wallpaper/menu bar/cards**: unchanged — they work off `Picture`/`Shown`.

### 5.7 Settings & UX

- **LocalModelsSettingsPage ("On this Mac")** — new **Images** section:
  - Row "FLUX.2 [klein] 4B" — purpose: *"Fast, accurate image generation and editing that runs on this Mac."*
    Download button ("about 17 GB", or "Found on this Mac — copy ~N GB" from HF cache), size on disk, Delete,
    Unload (when resident), status note ("Downloading… 42 %", "Ready", "Needs a 24 GB Mac for full quality").
  - Subsection **Local image servers** — detected servers (port, "Serving N model(s)"), Start/Stop, install hint
    when mlx-serve is missing, optional API-key field (oMLX wording precedent).
- **ModelKeysSettingsPage → Images**: picker gains an "On this Mac" group (ready models; unavailable ones listed
  disabled with the reason, like the custom-endpoint notes). Detail line: *"Local models run on this Mac — nothing
  leaves it, no key, no cost."*
- **Menu bar panel**: local models in the image-model picker (same gating).
- **SettingsCatalog**: new `localImageModel` entry ("Local image model"; keywords: "local image", "flux",
  "on my mac", "offline image", "mlx image"); existing `imageModel` entry keeps working.
- **Licenses**: show next to each row (repo convention `Resources/LICENSES/`): FLUX.2-klein-4B = Apache-2.0;
  note mlx-serve-served models' own terms (MiniMax H3 weights license) where shown.

### 5.8 Errors & fallbacks (plain words, `explain()` style)

| Situation | Message |
| --- | --- |
| Weights not downloaded | "FLUX.2 Klein isn't on this Mac yet. Download it (~17 GB) in Settings > On this Mac, or use a cloud model." |
| RAM gate | "This model needs about N GB of memory; this Mac has M GB. Try the smaller quality setting, or a cloud model." |
| Disk gate (§5.4) | "The download needs about 37 GB free; this Mac has 24 GB." — the row warns at rest and the Download refuses at click time |
| Generation failed/OOM | "It ran out of memory on this Mac. Try a smaller size, or close other memory-heavy apps." |
| Timeout | "The image took too long on this Mac. Try a smaller size, or fewer steps." |
| Server selected, server down | "The local image server isn't running. Start it from Settings > On this Mac, or pick a cloud model." |
| Server selected, mlx-serve missing | "Benson can start the local image server once mlx-serve is installed (`pipx install mlx-serve`), or use a cloud model." |
| Unknown server model family | "Benson doesn't know how to edit this server model's references yet. Generation works; editing may not." |

### 5.9 Security & privacy

- **In-process runtime**: weights are **data, never code** — read safetensors, never execute anything from a model
  directory. The only executables Benson runs are: its own binary (in-process MLX) and a user-installed server CLI
  the user explicitly started via the button.
- **Downloads**: HTTPS, HuggingFace host allowlist (Voice ID precedent), redirect-allowing session scoped to the
  download path only; `.partial` markers + post-download validation (Voice ID's corrupt-cache pattern).
- **Server traffic**: loopback-only enforcement; hardened session (ephemeral, strict no-redirect); no keys unless
  the user saves one (oMLX pattern).
- **Privacy Shield**: prompts are **not** redacted for local models (nothing leaves; redaction only hurts quality) —
  documented decision; UI says "nothing leaves this Mac".
- **Hardened runtime / TCC**: unaffected (no new entitlements; loopback sockets and Metal need none — verify in spike).
- **Path allowlist**: Benson writes only inside its own Application Support folders + the server's model dir when the
  user starts a server; scans are read-only.

### 5.10 First run, the choice, and failover (added 2026-12-30)

**First run** — when the user asks for an image and nothing can make one, Benson offers options suited to *their*
machine, not a generic complaint:

- *Incapable Mac (< 16 GB)*: the current message stands unchanged — "Images need an OpenRouter or OpenAI key. Add one
  in Settings > Model & Keys." (Decision 2026-12-30: a key is the only way there; the picker row already says
  "Needs a 16 GB Mac".)
- *Capable Mac*: `ImageSetup.guidance` (pure, fully tested) names the local option — a one-time ~17 GB download,
  free and private, nothing leaves the Mac — and the cloud option (an OpenRouter or OpenAI key in Settings), says
  both can be set up, and instructs the LLM on the voice paths below. When the disk gate (§5.4) says there is no
  room, the guidance says the need and the free space instead of offering the download.

**Voice and action paths** — four `image` action kinds (`JarvisOrchestrator.imageSetup`, answers with the machine's
truth, never a guess):

| Kind | Does |
| --- | --- |
| `setup` | the guidance on demand — what this Mac can do, and the way to set it up |
| `model` (`text`: local / OpenRouter / OpenAI / automatic) | validates the one named can run (local: `isModelReady`; cloud: key there), then sets `jarvis.imageModel`; says why not and what to do next when it cannot |
| `download` | RAM gate → already-on-this-Mac → disk gate (the same words the button uses) → starts `downloadModelIfNeeded` |
| `settings` | opens Model & Keys — or On this Mac for cache/download/disk/folder/space words |

**Menu bar** — the Images row no longer vanishes when nothing can run: it reads "Images: not set up" and its menu
opens Settings, the way in.

**Failover** (`ImageFailover`, pure and exhaustively tested) — when two or more makers are set up and one cannot
finish:

- *Local → cloud* (toggle "Cloud failover", default on): every error that stopped this Mac except a user stop —
  out of memory (the too-large case), the wall-clock guard, weights that went missing mid-session (an unmounted
  volume), damaged weights — retries once on the first cloud model by provider preference. The card announces it
  ("This Mac ran out of memory — making it with Nano Banana 3 instead.") and the log keeps both attempts. The cloud
  path's key check, spending guard, redaction and usage recording all still apply: failover never bypasses the daily
  limit, and the words go out redacted when Privacy Shield is on.
- *Cloud → local* (no toggle — it is free and private): infrastructure failures (spending limit, no credit, a
  missing model, a rejected key, the network) retry once on the local model when the weights are here. A moderation
  refusal is respected, not routed around; `notKept` is the same disk, so it stops both.
- One retry per order, never chained; a second failure surfaces as it is. A cancellation is never retried around.

### 5.11 Asking about a download (added 2026-12-30, dogfood)

The first dogfood round exposed the gap: the engine completed the download and logged "is on this
Mac" one second after the last byte landed, yet the user asked five more times over the next
fifteen minutes and Benson kept answering "still downloading" from its own stale plan — because no
voice kind existed to ask about a download's state. The brain improvised: `watch_screen` for a
condition the screen never shows, Settings opened and misread, a shell `du` that errored. The fix
makes the live truth a first-class answer, and completion announce itself:

- **The `download` kind answers status** (alias `status`): while a download runs it reports the
  fraction ("62% done, about 10.5 GB of about 17 GB"); when the weights are on disk it answers
  "already on this Mac … ready to use"; only when neither holds do the RAM/disk gates run and the
  fetch start (`ImageSetup.downloadNote`, pure and tested).
- **Completion is announced, not waited for**: when a fresh download finishes, Benson plays the
  completion cue and — when nothing else is going on — says it ("FLUX.2 [klein] 4B is downloaded
  and ready for images"), the way a background task's news is told. The settings row and the log
  carry the same news. The user never has to ask, and nothing watches the screen.
- **The brain is told not to improvise**: the prompt's `download` sentence carries the status
  behavior and an explicit "never watch the screen or run shell for that".

The download always lands in Benson's own `~/Library/Application Support/Benson/ImageModels`
folder — the app's own, which no TCC permission can gate — and an existing Hugging Face cache is
used in place, so "no download needed" answers instantly with no completion checking at all.

---

## 6. Spike plan (P0 — on this Mac, before committing to the dependency)

No Benson code changes; a scratch package + a scratch app bundle. Go/no-go gates for everything above.

1. **Build & bundle (the P0 risk).** Scratch SwiftPM executable depending on `Flux2Kit`; build with `swift build`
   (mirroring `build_app.sh:57`); locate the MLX metallib in `.build/`; stage it into a minimal `.app`
   (`Contents/Resources`); ad-hoc sign; `codesign --verify --deep --strict`; run under hardened runtime.
   *Gate: GPU generation works from the staged bundle.* Also confirm: Swift 6.4.4 toolchain, macOS 14 deployment
   target, `swift-tools-version` compatibility, Swift 6 language-mode cleanliness of the dependency graph.
2. **Download.** `downloadFluxSnapshot` for klein-4B into a scratch dir: measure download size/time (expect ~16–17 GB
   bf16), resume behavior, cancellation. Verify the HF-cache copy fast path (point `HF_HOME` at a test cache).
3. **Generate.** t2i 1024²/2048² at 4 steps, bf16 vs int8: wall time, peak/resident RAM, quality spot-check;
   i2i edit from a test PNG. *Gate: < 240 s at 2048², resident ≤ 8 GB at int8.*
4. **Measure the cost.** App binary + bundle size delta vs a Benson-shaped build; release-zip impact; decide whether
   the delta is acceptable for upstream (and whether the metallib can be trimmed).
5. **CI toolchain.** Check the Xcode/Swift version on GitHub `macos-latest` runners (ci.yml/release.yml): MLX needs
   Xcode 26+ (Swift 6.3). *If runners are older: upstream PR is blocked until the runner image moves — decision point.*
6. **Record** the resolved pin graph (Flux2Kit → mlx-swift → swift-transformers) for `Package.resolved`, same
   convention as the FluidAudio 0.18.7 alignment.

### 6.1 Spike log (in progress, 2026-12-30)

Environment: **Apple M5 Max, 64 GB**, 245 GB free. `black-forest-labs/FLUX.2-klein-4B` (public, Apache-2.0,
diffusers layout) downloaded with the `hf` CLI into the HF cache (single-file `flux-2-klein-4b.safetensors` duplicate
excluded; ~15–17 GB on the Samsung NVMe cache volume). Resolved graphs: Flux2Kit → mlx-swift **0.31.6+2**
(`de3342ce`, 2026-07-07); Flux2Core 3.2.0 → mlx-swift **exactly 0.33.0**.

**Blocker found — Xcode 27's Metal Toolchain is a separate component.** Every MLX Metal kernel failed to compile in
*both* build paths (`swift build` and `xcodebuild` — identical `CompileMetalFile` errors, no diagnostics): Xcode 26+
ships `metal` as a downloadable component, and it was not installed. `xcodebuild -downloadComponent MetalToolchain`
(839 MB) fixed the toolchain, but Xcode's shim binary still cannot see the cryptex-mounted toolchain (a registration
bug on 27.3 — `xcrun metal` resolves it fine). Workaround for the spike: a synthetic `DEVELOPER_DIR`
(`SpikeXcode.app/Contents/Developer` shape) whose `Toolchains/XcodeDefault.xctoolchain/usr/bin/metal` is a wrapper
forwarding to the cryptex-mounted binary; both builds relaunched with it.

**For Benson regardless of package choice:**

- Build machines (and CI) need the **Metal Toolchain component** on Xcode 26+ — document in `docs/building.md`; a
  release build that hits this fails with a confusing no-diagnostic error.
- Confirms the §4 staging requirement: `swift build` does **not** compile Metal shaders into the product — only
  Xcode's build system does — and the resulting `default.metallib` must be staged beside the executable / into the
  bundle (`mlx.metallib`, per Flux2Kit's staging scripts; `mlx-swift_Cmlx.bundle`, per Flux2Core's releases).
  `build_app.sh` and the fork-local Xcode script phase both need the step.

**CI toolchain (open question #6 answered):** `macos-latest` = macOS 26 arm64 with **Xcode 26.6 default** (26.5,
26.4.1 also installed) — meets mlx-swift 0.33's "Xcode 26+/Swift 6.3" requirement. Whether CI runners carry the Metal
Toolchain component is verified on the first PR run.

**Build results:** both packages build and run (Flux2Kit via `swift build`, Flux2Core via `xcodebuild`, both with the
wrapper DEVELOPER_DIR); Metal kernels compile once the toolchain component is present.

**Generation matrix (same prompt/seed, 4 steps, klein-4B, M5 Max 64 GB):**

| Run | Load | Generate | Notes |
| --- | --- | --- | --- |
| Flux2Kit int8 1024² (cold) | 0.4 s | 15.0 s | MLX peak 10.5 GB; lazy load |
| Flux2Kit int8 1024² (warm, inside signed .app) | — | 13.4 s | P0 bundle gate passed |
| Flux2Kit bf16 1024² | — | 9.9 s | MLX peak 15.9 GB |
| Flux2Kit int8 2048² | — | 30.0 s | MLX peak 19.2 GB |
| Flux2Kit i2i edit ("sunglasses on the cat") | — | 27.6 s | identity preserved — Benson's change-flow |
| Flux2Kit int4 1024² (cold / warm) | 0.4 s | 15.3 s / 5.8 s | MLX peak 7.9 GB; the cold number is the one-time int4 kernel JIT |
| Flux2Kit int4 2048², 8 steps ("best") | 0.4 s | 53.0 s | MLX peak 16.1 GB — too much for the 16 GB Macs the int4 tier exists for |
| Flux2Kit int4 i2i, 1024² reference | 0.5 s | 21.9 s | MLX peak 17.9 GB — the edit's transient scales with the reference's resolution |
| Flux2Kit int4 i2i, 512² reference | 0.4 s | 8.8 s | MLX peak 10.0 GB, identity preserved — Benson downscales the reference to ≤512 |
| Flux2Core balanced (qint8) 1024² (cold) | 21.7 s | 45.2 s | first run downloads Qwen3-4B-MLX-8bit (4 GB) to `~/Library/Caches/models` |
| Flux2Core balanced 1024² (warm, inside signed .app) | — | 12.7 s | the 45 s was first-run cost, not steady state |
| Flux2Core bf16 1024² | 24.1 s | 9.1 s | |

Quality at int8/qint8 and at bf16 is good from both (the studio-photo prompt is followed exactly; the edit keeps the
cat's identity). **int4 is visually indistinguishable from int8 and bf16 at 1024²** (same prompt/seed:
`results/kit-int4-1024.png` vs `kit-int8-1024.png` vs `kit-bf16-1024.png`), and the 512²-reference edit keeps
identity (`kit-int4-i2i-ref512.png`) — quantization quality is not the gate; memory is. Steady-state speed is a
wash; **cold start is not**: Flux2Kit loads lazily in 0.4 s and generates in
15 s from an on-disk HF-cache snapshot, while Flux2Core eagerly loads (21–24 s), keeps its own weight cache
(`~/Library/Caches/models`, ~15 GB), and its first balanced run took 67 s end to end.

**Bundle gate (both packages):** a minimal hardened-runtime `.app` (ad-hoc signed) generates from inside the bundle
once (a) `default.metallib` is staged as `mlx.metallib` beside the executable — MLX's search order in
`mlx-swift device.cpp` is: colocated `mlx.metallib`, `Resources/mlx`, SwiftPM-bundle `default.metallib`,
`Resources/default`, override path — and (b) **the staged metallib is itself signed inside-out**, because
`codesign --deep --strict` treats a bare `mlx.metallib` in `Contents/MacOS` as an unsigned code object. App sizes:
38 MB (Flux2Kit linked), 30 MB (Flux2Core linked) — the static-library + metallib delta is modest and acceptable.

**Cache-convention finding:** this Mac's `HF_HOME` points at an external NVMe volume — Benson's scanner and download
path must honor `HF_HOME`/`HF_HUB_CACHE` (the December survey that reported "no image weights" checked the default
`~/.cache` and missed a February-2026 FLUX.2-klein-4B snapshot entirely; that stale snapshot is also a ~15 GB
duplicate worth cleaning). Flux2Core additionally uses `~/Library/Caches/models` — a second convention Benson would
have to manage if it ever shipped that engine.

**Verdict: Flux2Kit.** It wins on every Benson-relevant axis: macOS 14 floor (Flux2Core's 15 is an upstream blocker),
Apache-2.0 weights in the standard HF cache, lazy 0.4 s load vs 21–24 s eager, equal steady-state speed, equal
quality, a working i2i edit, and an API (`downloadFluxSnapshot`, `GenerationProgress`, `GenerationCancellation`,
`.keepResident`) that maps 1:1 onto the voice-pack pattern. Flux2Core's advantages (dev/9B models, LoRA training,
inpaint/outpaint chains, App Store pedigree) are all outside Benson P1's scope; it stays the watch-list alternative.

## 7. Rollout

| Phase | What | Covers |
| --- | --- | --- |
| **P0** | Spike (§6) | Go/no-go on Flux2Kit + bundling |
| **P1** | `LocalImageModels` registry + `LocalImageEngine` + Klein 4B download/copy/delete/unload + `Provider.local` + `Means.send` branch + "On this Mac" Images section + picker/menu-bar/voice-catalog wiring + errors + tests | Native FLUX.2 Klein 4B, end to end |
| **P2** | *(deferred to a later PR — settled)* `LocalImageServerController`: detect + Start/Stop + server send path + MiniMax H3 rows | MiniMax H3 (8/4-bit) via mlx-serve; any OpenAI-shaped local image server |
| **P3** | Polish + upstream PR: quantization option (int8/bf16), idle-unload tuning, multi-reference editing, license display, smaller-Mac gating, user-added server ports | Upstream-ready |

**The first upstream PR is native-only (P1 + P3 polish)**: Klein 4B end to end, no server path. P2 follows once the
native path is proven upstream.

## 8. Testing plan

- **Registry/gating**: tmp-dir fixtures (snapshot layouts, `.partial` files, corrupt indexes) → `isModelDownloaded`,
  RAM gate math, status derivation (mirrors existing file-based test style; `LocalModelDisk` is already test-shaped).
- **Engine (no GPU)**: inject a fake pipeline behind a protocol → download state machine, progress throttling,
  cancellation, unload lifecycle, corrupt-cache re-fetch. Real-generation smoke gated behind `BENSON_LOCAL_IMAGE_SMOKE=1`.
- **Server controller**: local stub HTTP server in the test process → probe states, Start/Stop process lifecycle
  (fake `mlx-serve` script on a temp PATH), loopback rejection, Bearer rule, reply parsing (reuse `ImageRequest`
  fixtures: `data[0].b64_json`).
- **ImageDesk**: `Means` already injectable — stub local send → queue, retention, edit chain (`memory == nil`),
  wallpaper, `note()` unchanged; usage recorded as $0/"local".
- **UI**: row states (not-downloaded/downloading/ready/too-big/server-down) as view-model tests.
- **Bundling**: a script-level check that the staged bundle contains the metallib and passes `codesign --verify`
  (runs in the spike; can become a release-workflow step).

## 9. Decisions & open questions

**Settled (2026-12-29):**

1. **Package**: **spike both Flux2Kit and Flux2Core on this Mac, decide after comparing** — not committed until the
   P0 spike reports (build/bundle, download, generate, quality, bundle delta).
2. **Quantization**: **int8 default** for FLUX.2 Klein 4B; bf16 as an advanced option on 24 GB+ Macs.
3. **MiniMax H3**: **deferred to a later PR** — the first upstream PR is native-only (P1); the server complement
   (P2, detect + Start mlx-serve) follows.

**Answered by the spike (2026-12-30):**

4. **Package**: **Flux2Kit** — see the §6.1 verdict. (Flux2Core stays the watch-list alternative; its macOS 15 floor
   remains an upstream blocker regardless of merits.)
5. **Bundle-size tolerance**: measured delta is modest — 38 MB app with Flux2Kit linked, +3.7 MB metallib — so no
   opt-in-download detour is needed; model weights stay downloads, never bundled.
6. **CI toolchain**: `macos-latest` = Xcode 26.6 — the Swift 6.3 requirement is met; Metal-component availability on
   CI is verified on the first PR run.

**Remaining before P1 code:** confirm the maintainer is comfortable with the mlx-swift dependency footprint (static
C++/Metal library, staged metallib, Metal Toolchain component requirement on build machines). A `docs/building.md`
note plus the `build_app.sh` staging step cover it.

---

## Appendix A — key file map

| File | Role |
| --- | --- |
| `Sources/Jarvis/Images/ImageRequest.swift` | Provider enum + reply parsing to reuse; `explain()` to extend |
| `Sources/Jarvis/Images/ImageDesk.swift` | `Means.send` branch point; retention/wallpaper untouched |
| `Sources/Jarvis/Images/LocalImageModels.swift` | **new** — registry (LocalModelKind-style) |
| `Sources/Jarvis/Images/LocalImageEngine.swift` | **new** — Flux2Kit lifecycle (download/load/generate/unload) |
| `Sources/Jarvis/Images/LocalImageServerController.swift` | **new** — detect + Start/Stop + server send |
| `Sources/Jarvis/App/Settings/LocalModelCatalog.swift` | Pattern source (`LocalModelKind`, `LocalModelDisk`) |
| `Sources/Jarvis/App/Settings/LocalModelsSettingsPage.swift` | Images section (rows, badges, sizes) |
| `Sources/Jarvis/App/Settings/ModelKeysSettingsPage.swift` | Image picker gains local group |
| `Sources/Jarvis/App/Settings/MenuBarPanelContent.swift` | Menu-bar picker gains local group |
| `Sources/Jarvis/App/Settings/SettingsCatalog.swift` | `localImageModel` voice entry |
| `Sources/Jarvis/Audio/ParakeetLocalSTT.swift` | Pattern source (download/progress/cache/lifecycle) |
| `Sources/Jarvis/Audio/SpeakerVerifierController.swift` | Pattern source (`downloadModelIfNeeded`, validation, allowlist) |
| `Sources/Jarvis/Brain/CustomOpenAIClient.swift` | Loopback/Bearer/detect patterns to mirror |
| `Sources/Jarvis/Brain/LLMTypes.swift` | `makeHardenedSession` (download session is the one exception, allowlist-scoped) |
| `Package.swift` | Add Flux2Kit dependency (pin per spike); macOS 14 floor stays |
| `scripts/build_app.sh` | Add metallib staging step (mirrored in the fork-local Xcode script phase) |

## Appendix B — caches, sizes, licenses

| Store | Default | Notes |
| --- | --- | --- |
| Benson image-model cache | `~/Library/Application Support/Benson/ImageModels/<model>/` | **new**, Benson-managed, deletable |
| HF cache (copy fast path) | `~/.cache/huggingface/hub/models--<org>--<repo>/` | Chosen folder (Settings) → `HF_HUB_CACHE` → `HF_HOME` → default (§5.3) |
| mlx-serve models | `~/.mlx-serve/models/<org>/<repo>/` | Server complement only |
| Benson images | `~/Library/Application Support/Benson/Images` | Unchanged (0600, retention) |

| Model | Download | RAM | License (weights) |
| --- | --- | --- | --- |
| FLUX.2 [klein] 4B (bf16) | ~16–17 GB | 16 GB (int8) – 24 GB (bf16) | **Apache-2.0** |
| FLUX.2 [klein] 4B (int8) | ~8–9 GB | ~16 GB | Apache-2.0 |
| MiniMax H3-Image MLX 8-bit (server) | 65.8 GB | 27.4 GB peak | MiniMax H3 terms (verify) |
| MiniMax H3-Image MLX 4-bit (server) | 36.9 GB | 15.9 GB peak | MiniMax H3 terms (verify) |
| SDXL-Turbo (later option) | ~3–4 GB | ~8–12 GB | Stability AI community terms (verify) |