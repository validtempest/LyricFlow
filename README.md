<div align="center">
  <img src="./icon.png" alt="LyricFlow icon" width="112" />
  <h1>LyricFlow</h1>
  <p><strong>Live lyrics that move with your music.</strong></p>
  <p>
    <a href="https://learn.microsoft.com/windows/"><img src="https://img.shields.io/badge/Platform-Windows%2010%2B-0078D4?logo=windows&logoColor=white" alt="Windows 10 or later" /></a>
    <a href="https://dotnet.microsoft.com/"><img src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white" alt=".NET 10" /></a>
    <a href="https://learn.microsoft.com/dotnet/desktop/wpf/"><img src="https://img.shields.io/badge/UI-WPF-512BD4" alt="WPF" /></a>
  </p>
</div>

LyricFlow is a Windows desktop companion for Spotify. It detects the track playing on your computer, finds lyrics from online providers, and follows playback with synchronized line and word highlighting.

## Features

- **Now Playing:** track title, artist, album artwork, and playback position.
- **Lyrics in sync:** line-by-line playback tracking with word-level highlighting; estimated timing fills in when a provider does not supply word timings.
- **Backing vocals:** detects and displays supported backing vocal lyrics inline, with synchronized highlighting when word timings are available.
- **Choose a lyric source:** use Auto or select LiriQo, Better Lyrics, LyricsPlus, lrc.red, LRCLIB, or lyrics.ovh.
- **Timing offset:** adjust lyric synchronization in real time, from -30 to +30 seconds.
- **Manual search:** look up lyrics by song title and artist.
- **Listening history:** revisit recently detected tracks during the current session.
- **Fluent interface:** album-art-adaptive ambient colors, smooth lyric animations, and quick controls for centering and animation.
- **Mini UI:** switch to a compact player with an always-on-top option.

## Get started

### Requirements

- Windows 10 version 2004 (build 19041) or later.
- .NET 10 SDK.
- Spotify desktop app for automatic track detection.
- Internet access for lyric lookup.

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

Build output is excluded from Git. Create a GitHub Release separately if you want to distribute the published application.

## Credits and data sources

LyricFlow uses these independent services to find lyrics:

| Service | How LyricFlow uses it |
| --- | --- |
| [LiriQo](https://api.liriqo-alfarrizi.my.id/) | Looks up synchronized lyrics, word timings, and backing vocal data. |
| [Better Lyrics API](https://docs.betterlyrics.org/) | Looks up lyrics with timing data. This app queries [`lyrics-api.boidu.dev`](https://lyrics-api.boidu.dev/). |
| [LyricsPlus / YouLy+](https://github.com/ibratabian17/LyricsPlus) | Looks up synchronized lyrics and word timing through [`prjktla.my.id`](https://lyricsplus.prjktla.my.id/). LyricFlow also queries [`binimum.org`](https://lyricsplus.binimum.org/), a heavily modified LyricsPlus implementation by binimum. |
| [LRCLIB](https://lrclib.net/) | Searches its open lyrics database for synced or plain lyrics. See the [API documentation](https://lrclib.net/docs). |
| [lrc.red](https://lrc.red/) | Searches for synchronized lyrics and timed TTML data. |
| [lyrics.ovh](https://lyrics.ovh/) | Fallback lookup for plain lyrics. |

Track detection uses the Windows [Global System Media Transport Controls](https://learn.microsoft.com/en-us/uwp/api/windows.media.control.globalsystemmediatransportcontrolssessionmanager) API. The app is built with [.NET 10](https://dotnet.microsoft.com/) and [Windows Presentation Foundation (WPF)](https://learn.microsoft.com/dotnet/desktop/wpf/).

LyricFlow does not bundle lyrics. Provider names and trademarks belong to their respective owners; availability, content rights, and terms are determined by each service. LyricFlow is an independent project and is not affiliated with or endorsed by Spotify or the lyric providers.

## Privacy

Spotify track information is read from the Windows media session; LyricFlow does not use Spotify API credentials. For lyric searches, the app sends the track title and artist—and, for some providers, album or duration—to the online lyric services it queries. No `.env` file or API key is required.
