using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace AudioConverter;

internal sealed record Format(string Label, string Extension, string Encoder);
internal sealed record Choice(string Label, int Value);
internal enum Mix { Keep, Stereo, Copy }
internal sealed record Track(int Index, string Codec, string Profile, string Layout, int Channels,
    int Rate, int Depth, int Bitrate, double Duration, string Language)
{
    public string Speakers => Layout.Length == 0 && Channels == 1 ? "mono"
        : Layout.Length == 0 && Channels == 2 ? "stereo" : Layout;
    public string Label => $"Track {Index + 1} · {Codec.ToUpperInvariant()}"
        + (Profile.Length > 0 ? $" ({Profile})" : "") + $" · {LayoutLabel}"
        + (Rate > 0 ? $" · {Rate / 1000.0:g} kHz" : "")
        + (Bitrate > 0 ? $" · {Bitrate / 1000} kbps" : "") + (Language.Length > 0 ? $" · {Language}" : "");
    public string LayoutLabel => Speakers.Length == 0 ? $"{Channels} ch, layout unknown" : Speakers;
}
internal sealed record Profile(Format Format, Mix Mix, int Quality, int Rate, int Depth, int Compression);

internal static class Engine
{
    public static readonly Format[] Formats =
    [
        new("MP3 (.mp3)", ".mp3", "libmp3lame"),
        new("AAC (.m4a)", ".m4a", "aac"),
        new("AAC (.aac)", ".aac", "aac"),
        new("Ogg Vorbis (.ogg)", ".ogg", "libvorbis"),
        new("Opus (.opus)", ".opus", "libopus"),
        new("FLAC (.flac)", ".flac", "flac"),
        new("WAV PCM (.wav)", ".wav", "pcm"),
        new("Original codec (Matroska .mka)", ".mka", "copy")
    ];

    private static string Binary(string name)
    {
        string? assemblyFolder = Path.GetDirectoryName(typeof(Engine).Assembly.Location);
        foreach (string folder in new[] { AppContext.BaseDirectory, assemblyFolder }.OfType<string>().Distinct())
        {
            string bundled = Path.Combine(folder, "tools", name + ".exe");
            if (File.Exists(bundled)) return bundled;
            string adjacent = Path.Combine(folder, name + ".exe");
            if (File.Exists(adjacent)) return adjacent;
        }
        return name + ".exe";
    }

    private static async Task<string> Run(string name, IEnumerable<string> args, CancellationToken token,
        Action<string>? onLine = null)
    {
        token.ThrowIfCancellationRequested();
        using var process = new Process
        {
            StartInfo = new(Binary(name))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };
        foreach (string arg in args) process.StartInfo.ArgumentList.Add(arg);
        try { process.Start(); }
        catch (System.ComponentModel.Win32Exception error) when (error.NativeErrorCode == 2)
        {
            throw new IOException($"{name}.exe is missing. Run Setup-FFmpeg.ps1 or add FFmpeg to PATH.");
        }

        using var stop = token.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        });
        var diagnostics = process.StandardError.ReadToEndAsync();
        string output = "";
        if (onLine is null) output = await process.StandardOutput.ReadToEndAsync().ConfigureAwait(false);
        else
        {
            while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
                onLine(line);
        }
        await process.WaitForExitAsync().ConfigureAwait(false);
        var errorText = (await diagnostics.ConfigureAwait(false)).Trim();
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
            throw new IOException(errorText.Length > 0 ? errorText[^Math.Min(650, errorText.Length)..]
                : $"{name} exited with code {process.ExitCode}.");
        return output;
    }

    public static async Task<Track[]> Probe(string path, CancellationToken token)
    {
        string raw = await Run("ffprobe", ["-v", "error", "-select_streams", "a", "-show_streams",
            "-show_format", "-of", "json", "-protocol_whitelist", "file,pipe", "-i", path], token).ConfigureAwait(false);
        using var info = JsonDocument.Parse(raw);
        var root = info.RootElement;
        double duration = root.TryGetProperty("format", out var format) ? Number(format, "duration") : 0;
        return root.GetProperty("streams").EnumerateArray().Select(stream =>
        {
            double trackDuration = Number(stream, "duration");
            return new Track(Int(stream, "index"), Str(stream, "codec_name"), Str(stream, "profile"),
                Str(stream, "channel_layout"), Int(stream, "channels"), Int(stream, "sample_rate"),
                Math.Max(Int(stream, "bits_per_raw_sample"), Int(stream, "bits_per_sample")),
                Int(stream, "bit_rate"), trackDuration > 0 ? trackDuration : duration,
                stream.TryGetProperty("tags", out var tags) ? Str(tags, "language") : "");
        }).ToArray();
    }

    private static string Str(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) ? value.ToString() : "";
    private static int Int(JsonElement item, string name) =>
        int.TryParse(Str(item, name), out int value) ? value : 0;
    private static double Number(JsonElement item, string name) =>
        double.TryParse(Str(item, name), CultureInfo.InvariantCulture, out double value) && double.IsFinite(value)
            ? value : 0;

    public static string? Validate(Track track, Profile profile)
    {
        if (profile.Mix == Mix.Copy)
            return track.Codec.StartsWith("pcm_", StringComparison.Ordinal) && track.Channels > 2
                ? "Matroska copy does not reliably carry this PCM speaker layout. Choose WAV with Keep source layout."
                : null;
        if (track.Speakers.Length == 0) return "Unknown speaker layout. Copy the original track to retain it.";
        int channels = profile.Mix == Mix.Stereo ? 2 : track.Channels;
        string codec = profile.Format.Encoder;
        if (codec == "libmp3lame" && channels > 2)
            return "MP3 supports mono/stereo. Choose Stereo or select a surround format.";
        if (codec == "libopus" && channels > 2 && track.Speakers is not
            ("3.0" or "quad" or "5.0" or "5.1" or "6.1" or "7.1"))
            return "This layout cannot use standard Opus surround mapping. Try WAV or FLAC.";
        if ((codec == "flac" || codec == "libvorbis" || codec == "libopus") && channels > 8)
            return "This format supports up to eight channels in this app. Try WAV or copy.";
        if (codec == "libmp3lame" && profile.Quality > 0
            && !new[] { 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160, 192, 224, 256, 320 }.Contains(profile.Quality))
            return "Choose a supported MP3 bitrate preset.";
        if ((codec is "aac" or "libopus" or "libvorbis" or "libmp3lame")
            && (profile.Quality is 0 or > 1024 or > 0 and < 8))
            return "Enter a bitrate from 8 to 1024 kbps, within the codec's limits.";
        if (codec == "libvorbis" && channels == 2 && profile.Quality == 32 && profile.Rate > 24000)
            return "For 32 kbps stereo Vorbis, choose Automatic or a sample rate of 24 kHz or lower.";
        if (codec == "libopus" && profile.Quality > 256 * channels)
            return "Opus bitrate exceeds 256 kbps per output channel.";
        if (codec == "libopus" && profile.Rate != 0 && profile.Rate != 48000)
            return "Opus output uses 48 kHz. Choose 48 kHz or Automatic.";
        if (codec == "libmp3lame" && profile.Rate > 48000)
            return "MP3 supports sample rates up to 48 kHz.";
        return null;
    }

    public static string OutputPath(string folder, string name, string extension, ISet<string>? queued = null)
    {
        name = name.Trim();
        if (name.Length == 0 || name.EndsWith('.') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || System.Text.RegularExpressions.Regex.IsMatch(name.Split('.')[0].TrimEnd(),
                "^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new IOException("Enter a valid Windows file name.");
        for (int index = 0; ; index++)
        {
            string suffix = index == 0 ? "" : $" ({index})";
            string path = Path.GetFullPath(Path.Combine(folder, name + suffix + extension));
            if (!File.Exists(path) && !Directory.Exists(path) && (queued is null || queued.Add(path)))
                return path;
        }
    }

    public static int OutputDepth(Track track, Profile profile) => profile.Depth != 0 ? profile.Depth
        : track.Depth switch { > 24 => 32, > 0 and <= 16 => 16, _ => 24 };

    public static async Task<string> Convert(string source, Track track, Profile profile, string target,
        IProgress<double> progress, CancellationToken token)
    {
        string folder = Path.GetDirectoryName(target)!;
        string temp = Path.Combine(folder, $".audio-{Guid.NewGuid():N}{profile.Format.Extension}");
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-n",
            "-progress", "pipe:1", "-nostats", "-protocol_whitelist", "file,pipe", "-i", source,
            "-map", $"0:{track.Index}" };
        string encoder = profile.Format.Encoder;
        int depth = OutputDepth(track, profile);
        if (encoder == "pcm") encoder = depth == 16 ? "pcm_s16le" : depth == 24 ? "pcm_s24le" : "pcm_s32le";
        args.AddRange(["-c:a", encoder]);
        if (profile.Mix != Mix.Copy)
        {
            if (profile.Mix == Mix.Stereo)
            {
                if (track.Channels > 2) args.AddRange(["-af", "aresample=ochl=stereo:rematrix_maxval=0.95"]);
                else args.AddRange(["-ac", "2"]);
            }
            int channels = profile.Mix == Mix.Stereo ? 2 : track.Channels;
            int rate = profile.Rate;
            if (encoder == "libvorbis" && channels == 2 && profile.Quality == 32 && rate == 0
                && (track.Rate == 0 || track.Rate > 24000))
                rate = 24000;
            if (encoder == "libopus")
            {
                rate = 48000;
                if (channels > 2) args.AddRange(["-mapping_family", "1"]);
                if (profile.Quality == -3) args.AddRange(["-vbr", "on", "-b:a", channels > 2 ? "384k" : "192k"]);
                else args.AddRange(["-vbr", "constrained"]);
            }
            if (rate > 0) args.AddRange(["-ar", rate.ToString()]);
            if (profile.Quality > 0) args.AddRange(["-b:a", $"{profile.Quality}k"]);
            if (profile.Quality == -3 && encoder != "libopus")
                args.AddRange(["-q:a", encoder == "libmp3lame" ? "2" : encoder == "libvorbis" ? "5" : "2"]);
            if (encoder == "flac" && depth == 32) args.AddRange(["-strict", "-2"]);
            if (encoder == "flac")
                args.AddRange(["-sample_fmt", depth == 16 ? "s16" : "s32", "-bits_per_raw_sample",
                    depth.ToString(), "-compression_level", profile.Compression.ToString()]);
        }
        args.Add(temp);
        try
        {
            await Run("ffmpeg", args, token, line =>
            {
                if (track.Duration > 0 && line.StartsWith("out_time_us=", StringComparison.Ordinal)
                    && long.TryParse(line.AsSpan(12), out long time))
                    progress.Report(Math.Clamp(time / (track.Duration * 10000), 0, 99));
            }).ConfigureAwait(false);
            var result = (await Probe(temp, token).ConfigureAwait(false)).Single();
            var expected = profile.Mix == Mix.Stereo ? "stereo" : track.Speakers;
            if (profile.Mix != Mix.Copy && result.Speakers != expected)
                throw new IOException($"The encoder produced {result.LayoutLabel} instead of {expected}. Try WAV or copy.");
            if ((profile.Format.Encoder is "pcm" or "flac") && result.Depth != depth)
                throw new IOException($"The encoder produced {result.Depth}-bit audio instead of {depth}-bit.");
            if (profile.Mix != Mix.Copy && profile.Rate > 0 && result.Rate != profile.Rate)
                throw new IOException($"The encoder produced {result.Rate} Hz instead of {profile.Rate} Hz.");
            if (profile.Mix == Mix.Copy && (result.Codec != track.Codec || result.Channels != track.Channels
                || (track.Speakers.Length != 0 && result.Speakers != track.Speakers)))
                throw new IOException("The copied track does not match the source codec or channel layout.");
            token.ThrowIfCancellationRequested();
            File.Move(temp, target);
            return target;
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}




