<div align="center">
  <img src="./logo.png" alt="LyricFlow icon" width="112" />
  <h1>LyricFlow</h1>
  <p><strong>Live lyrics that move with your music.</strong></p>
  <p>
    <a href="https://learn.microsoft.com/windows/"><img src="https://img.shields.io/badge/Platform-Windows%2010%2B-0078D4?logo=windows&logoColor=white" alt="Windows 10 or later" /></a>
    <a href="https://dotnet.microsoft.com/"><img src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white" alt=".NET 10" /></a>
    <a href="https://learn.microsoft.com/dotnet/desktop/wpf/"><img src="https://img.shields.io/badge/UI-WPF-512BD4" alt="WPF" /></a>
  </p>
</div>

LyricFlow is a Windows desktop companion for Spotify. It detects the track playing on your computer, fetches lyrics from multiple free online providers, and follows playback with smooth, real-time synchronized line and word animations.

## Features

- **Cinema Glass Interface:** album-art-adaptive drifting ambient background, frosted top-center nested capsule toolbar (`Follow on`, `Center`, `Aa`, `Mini UI`), and a unified frosted control deck with crisp vector icons.
- **Word & Syllable-Synced Animations:** alpha-blended left-to-right sweep with cohesive word/syllable lift and swell (`sustainBoost` for held notes), automatic CJK span subdivision for smoother clause timing, and clean whole-line highlighting when a track is line-synced only.
- **Depth-of-Field Hierarchy:** crisp active line with subtle glow; dimmed and softly blurred adjacent lines above and below.
- **Duet & Backing Vocal Support:** aligns multi-vocalist tracks (`v1`/`v2`) left/right (and simultaneous lines centered), merges duplicate simultaneous duet lines, and renders backing vocals inline with smooth GPU fade/slide transitions and sibling slide-up.
- **Instrumental Gap Indicator:** automatically inserts bold inline `•••` lines during intros, interludes, and full-instrumental tracks (collapsed when inactive with smooth fade-in/out and dot-by-dot sweep aligned with the lyrics).
- **Multi-Language Romanization:** provider-supplied `x-roman` / `romalrc` plus **100% offline** transliteration for **Japanese** (`Kawazu` + Hepburn), **Chinese Pinyin** (`CingZeoi.ChinesePinyinConverter`), **Korean Hangul**, **Cyrillic**, and **Greek**, using `lyric-romanizer`-style script detection with Kana pinning (pure Latin lines left untouched).
- **Lyric Translation:** optional `Translate` toggle displaying non-synced Indonesian translations beneath each line using Google Translate (`gtx`, chunked with `429` cooldown) and automatic **MyMemory** fallback, with bounded in-memory caching.
- **Lightweight Runtime:** zero-allocation per-frame sweep loops, frozen shared GPU blur/glow effects, and bounded (`1,000`-entry) translation/romanization caches.
- **8 Free Lyric Sources (Auto Priority):**
  `lrc.red` → `AMLL TTML DB` → `Better Lyrics` → `LiriQo` → `NetEase YRC` → `LyricsPlus` → `lyrics.ovh` → `LRCLIB`.
  Automatically resets back to `Auto` whenever the track changes; includes a dynamic scrollable source picker.
- **Timing Offset & Font Controls:** fine-tune sync in real time (`-0.5`, `-0.1`, `0.0s` reset, `+0.1`, `+0.5`, range ±30s) and cycle lyric sizes (`30 → 36 → 42`).
- **Mini UI:** compact floating lyrics mode with an `On top` toggle scoped strictly to Mini UI.

## Get started

### Requirements

- Windows 10 version 2004 (build 19041) or later.
- .NET 10 SDK.
- Spotify desktop app for automatic track detection.
- Internet access for lyric lookup (and optional translation).

### Run from source

```powershell
dotnet run --project .\LyricFlow.csproj
```

### Build

```powershell
dotnet build .\LyricFlow.csproj -c Release
```

To publish a self-contained Windows x64 build:

```powershell
dotnet publish .\LyricFlow.csproj -c Release -r win-x64 --self-contained true -o .\publish
```

Build output is excluded from Git. `LyricFlow.csproj` automatically copies the `IpaDic` dictionary used by `Kawazu` into the output directory on build and publish.

## Credits and data sources

LyricFlow uses these independent services and open-source libraries:

| Service / Library | How LyricFlow uses it |
| --- | --- |
| [lrc.red](https://lrc.red/) | Primary TTML word-synced lyrics lookup (supports backing vocals and duet agents). |
| [AMLL TTML DB](https://github.com/amll-dev/amll-ttml-db) | Community-curated raw TTML lyrics database (cached index). |
| [Better Lyrics API](https://docs.betterlyrics.org/) | Word-synced TTML lyrics via [`lyrics-api.boidu.dev`](https://lyrics-api.boidu.dev/). |
| [LiriQo](https://api.liriqo-alfarrizi.my.id/) | Multi-provider JSON lyrics aggregator with word timings, backing vocals, and duet agents. |
| NetEase Cloud Music (`music.163.com`) | Direct `YRC` word-synced lyrics, `LRC` fallback, and `romalrc` romanization. |
| [LyricsPlus / YouLy+](https://github.com/ibratabian17/LyricsPlus) | Synchronized lyrics and word timings via [`prjktla.my.id`](https://lyricsplus.prjktla.my.id/) and [`binimum.org`](https://lyricsplus.binimum.org/). |
| [lyrics.ovh](https://lyrics.ovh/) | Plain lyrics fallback. |
| [LRCLIB](https://lrclib.net/) | Open synced/plain lyrics fallback. See the [API documentation](https://lrclib.net/docs). |
| [Kawazu](https://www.nuget.org/packages/Kawazu) (`LibNMeCab.IpaDicBin`) | Offline Japanese Kanji/Kana morphological reading for Romaji. |
| [`CingZeoi.ChinesePinyinConverter`](https://www.nuget.org/packages/CingZeoi.ChinesePinyinConverter) | Offline Chinese Hanzi-to-Pinyin conversion. |
| [lyric-romanizer](https://github.com/thedavidweng/lyric-romanizer) | Design reference for C# script detection with Kana pinning and mixed-script routing. |
| [MyMemory](https://mymemory.translated.net/doc/spec.php) | Automatic fallback translation API when Google Translate hits rate limits. |

Track detection uses the Windows [Global System Media Transport Controls](https://learn.microsoft.com/en-us/uwp/api/windows.media.control.globalsystemmediatransportcontrolssessionmanager) API. Built with [.NET 10](https://dotnet.microsoft.com/) and [Windows Presentation Foundation (WPF)](https://learn.microsoft.com/dotnet/desktop/wpf/).

LyricFlow does not bundle lyrics. Provider names and trademarks belong to their respective owners; availability, content rights, and terms are determined by each service. LyricFlow is an independent project and is not affiliated with or endorsed by Spotify or the lyric providers.

## Privacy

Spotify track information is read from the Windows media session; LyricFlow does not use Spotify API credentials. For lyric searches, the app sends track title and artist—and, for some providers, album or duration—to the online lyric services it queries. Japanese, Chinese, Korean, Cyrillic, and Greek romanization run locally offline. No `.env` file or API key is required.
