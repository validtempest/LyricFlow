# LyricFlow

LyricFlow is a Windows desktop lyrics companion for Spotify. It detects the currently playing Spotify track, finds lyrics from online providers, and synchronizes the display with playback.

## Features

- Detects Spotify playback and displays track details, album artwork, and playback position.
- Shows synchronized lyrics with word highlighting when timing data is available.
- Searches for lyrics by song title and artist.
- Keeps a recent-track history for the current session.
- Offers settings for lyric centering and animations.

## Requirements

- Windows 10 (build 19041) or later.
- .NET 10 SDK.
- Spotify desktop app for automatic track detection.
- Internet access to retrieve lyrics from Better Lyrics, LyricsPlus, lrc.red, LRCLIB, or lyrics.ovh.

## Run from source

```powershell
dotnet run --project .\LyricFlow.csproj
```

## Build

```powershell
dotnet build .\LyricFlow.csproj -c Release
```

To publish a self-contained Windows x64 build:

```powershell
dotnet publish .\LyricFlow.csproj -c Release -r win-x64 --self-contained true -o .\publish
```

Build and publish output folders are excluded from Git. Create a release artifact separately when you want to distribute a built application.

## Privacy and network use

LyricFlow reads Spotify track information from the Windows media session and sends the track title, artist, and, where available, album and duration to online lyric providers to find matching lyrics. It does not require Spotify API credentials or a `.env` file.
