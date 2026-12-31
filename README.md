<div align="center">
  <img src="./logo.png" alt="LyricFlow icon" width="112" />
  <h1>LyricFlow</h1>
  <p><strong>Live lyrics that move with your music.</strong></p>
  <p>
    <a href="https://github.com/validtempest/LyricFlow/releases/latest"><img src="https://img.shields.io/github/v/release/validtempest/LyricFlow?label=Release&color=1ED760" alt="Latest Release" /></a>
    <a href="https://learn.microsoft.com/windows/"><img src="https://img.shields.io/badge/Platform-Windows%2010%2B-0078D4?logo=windows&logoColor=white" alt="Windows 10 or later" /></a>
    <a href="https://dotnet.microsoft.com/"><img src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white" alt=".NET 10" /></a>
    <a href="https://learn.microsoft.com/dotnet/desktop/wpf/"><img src="https://img.shields.io/badge/UI-WPF-512BD4" alt="WPF" /></a>
  </p>
</div>

LyricFlow is a lightweight Windows desktop companion for Spotify. It automatically detects the track playing on your PC, fetches synchronized lyrics from free providers, and follows your music in real time.

## Download

Grab the latest standalone `.exe` (no .NET installation required) from the [**Releases**](https://github.com/validtempest/LyricFlow/releases/latest) page:

- [**LyricFlow v1.0 (Windows x64)**](https://github.com/validtempest/LyricFlow/releases/tag/v1.0) — single-file executable, ready to run anywhere.

## Features

- **Real-time synced lyrics:** smooth line and word-level highlighting that follows Spotify playback automatically.
- **Duet, backing vocals & interludes:** supports multi-vocalist alignment, inline backing vocals, and instrumental gap indicators.
- **Romanization & translation:** offline romanization for non-Latin lyrics (Japanese, Chinese, Korean, Cyrillic, Greek) plus optional line-by-line translation.
- **Multiple free lyric sources:** automatic fallback across 8 free providers with manual source selection and real-time timing offset.
- **Modern glass interface:** album-art-adaptive ambient backdrop, font size controls, and a compact always-on-top **Mini UI** mode.

## Build from source

### Requirements

- Windows 10 (build 19041) or later
- .NET 10 SDK
- Spotify desktop app

### Run & publish

```powershell
# Run from source
dotnet run --project .\LyricFlow.csproj

# Publish standalone single-file exe (Windows x64)
dotnet publish .\LyricFlow.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o .\publish
```

## Credits

LyricFlow relies on free community lyric services and open-source libraries:

- **Lyric sources:** [lrc.red](https://lrc.red/), [AMLL TTML DB](https://github.com/amll-dev/amll-ttml-db), [Better Lyrics](https://docs.betterlyrics.org/), [LiriQo](https://api.liriqo-alfarrizi.my.id/), NetEase Cloud Music, [LyricsPlus](https://github.com/ibratabian17/LyricsPlus), [lyrics.ovh](https://lyrics.ovh/), and [LRCLIB](https://lrclib.net/).
- **Romanization & translation:** [Kawazu](https://www.nuget.org/packages/Kawazu), [`CingZeoi.ChinesePinyinConverter`](https://www.nuget.org/packages/CingZeoi.ChinesePinyinConverter), [lyric-romanizer](https://github.com/thedavidweng/lyric-romanizer), and [MyMemory](https://mymemory.translated.net/doc/spec.php).

Built with [.NET 10](https://dotnet.microsoft.com/), [WPF](https://learn.microsoft.com/dotnet/desktop/wpf/), and Windows [Global System Media Transport Controls](https://learn.microsoft.com/en-us/uwp/api/windows.media.control.globalsystemmediatransportcontrolssessionmanager). LyricFlow is an independent project and is not affiliated with Spotify or any lyric provider.

## Privacy

Track metadata is read locally from the Windows media session—no Spotify login, API key, or `.env` file is required. Only track metadata is sent to lyric providers during lookup.
