# Audio Converter

A Windows x64 audio converter built with C#, .NET 10, WPF, and FFmpeg. Files are processed locally.

## Download

**[Download Audio Converter v0.1.1-beta for Windows x64](https://github.com/gkalemis/audio-converter/releases/download/v0.1.1-beta/AudioConverter-v0.1.1-beta.exe)**

The portable executable includes .NET and FFmpeg. [View the beta release and notes](https://github.com/gkalemis/audio-converter/releases/tag/v0.1.1-beta).

## Run the Windows app

1. Extract the Windows ZIP to a folder you can write to.
2. Install the [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) if Windows prompts for it.
3. In a PowerShell window opened in the extracted folder, run this command once to fetch FFmpeg and FFprobe:

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\Setup-FFmpeg.ps1
   ```

   If FFmpeg and FFprobe are already on your PATH, skip this step. You can also use `-Archive C:\path\to\ffmpeg-essentials.zip` or put both executables in a `tools` folder beside the app.

4. Open `AudioConverter.exe`, drop in some files, choose the output format and channel option, then click **Convert queue**.

## Conversion options

- MP3, AAC in M4A or ADTS, Ogg Vorbis, Opus, FLAC, and WAV convert in both directions where the encoder supports the selected speaker layout. MKV and MP4 can supply selectable audio tracks.
- Dolby Digital, Dolby Digital Plus, TrueHD, DTS, and DTS-HD inputs can be decoded to stereo or exported with the original speaker layout if the target format supports it. Dolby and DTS output encoding is outside this release.
- **Original codec (Matroska .mka)** copies the encoded track without re-encoding when Matroska supports it. Atmos and DTS:X are not rendered or authored by the app. This release does not independently verify their object metadata after copying.
- Lossy outputs have bitrate presets starting at 32 kbps, custom bitrate, and a variable-bitrate option. WAV offers 16-, 24-, and 32-bit PCM. FLAC offers bit depth and compression controls. Some older players may reject 32-bit FLAC.
- Output goes to the source folder or a chosen folder. Set an optional per-file name without the extension. Existing files are protected and naming collisions get suffixes such as ` (1)`. Cancel stops the current encode and leaves completed outputs in place.

## Build from source

With the .NET 10 SDK on Windows, run `dotnet build AudioConverter.csproj`. Put FFmpeg and FFprobe on PATH before running from source, or point the setup script's output at a `tools` folder beside the compiled executable.


## Publish one portable Windows executable

Set `PortableToolsDir` to a directory containing `ffmpeg.exe`, `ffprobe.exe`, and the matching FFmpeg license and source/build notices named `FFmpeg-*.txt`, then run:

```powershell
dotnet publish AudioConverter.csproj -c Release -p:PortableToolsDir=C:\path\to\tools
```

The portable build carries the .NET runtime and audio tools. Windows extracts bundled runtime files and tools into a per-user cache on first launch. For the Gyan FFmpeg build used here, the build notes identify the [FFmpeg source revision](https://github.com/FFmpeg/FFmpeg/commit/74e4393595) and the [build provider](https://www.gyan.dev/ffmpeg/builds/).

