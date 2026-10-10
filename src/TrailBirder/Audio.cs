using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TrailBirder;

public static class Audio
{
    public static readonly string[] Extensions =
        { ".wav", ".mp3", ".m4a", ".aac", ".flac", ".ogg", ".opus", ".wma", ".aiff", ".aif" };

    public static bool HasFfmpeg => Lazy.Value;
    private static readonly Lazy<bool> Lazy = new(() => CanRun("ffmpeg", "-version"));

    /// <summary>Load any audio file as 48 kHz mono float samples.</summary>
    public static float[] Load(string path)
    {
        if (HasFfmpeg) return LoadWithFfmpeg(path);
        if (Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase))
            return LoadWav(path);
        throw new InvalidOperationException(
            $"'{Path.GetFileName(path)}' needs ffmpeg to decode. Install ffmpeg, or convert it to .wav first.");
    }

    /// <summary>Split into 3 s chunks. A final partial chunk of at least 1.5 s is zero-padded.</summary>
    public static List<float[]> Chunk(float[] samples)
    {
        var chunks = new List<float[]>();
        for (int start = 0; start < samples.Length; start += BirdNet.ChunkSamples)
        {
            int n = Math.Min(BirdNet.ChunkSamples, samples.Length - start);
            if (n < BirdNet.ChunkSamples / 2) break;
            var c = new float[BirdNet.ChunkSamples];
            Array.Copy(samples, start, c, 0, n);
            chunks.Add(c);
        }
        return chunks;
    }

    private static float[] LoadWithFfmpeg(string path)
    {
        var psi = new ProcessStartInfo("ffmpeg")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in new[] { "-v", "error", "-i", path, "-ac", "1", "-ar", "48000", "-f", "f32le", "-" })
            psi.ArgumentList.Add(a);

        using var p = Process.Start(psi)!;
        var errTask = p.StandardError.ReadToEndAsync();
        using var ms = new MemoryStream();
        p.StandardOutput.BaseStream.CopyTo(ms);
        p.WaitForExit();
        if (p.ExitCode != 0)
            throw new InvalidOperationException($"ffmpeg could not read '{path}': {errTask.Result.Trim()}");

        var bytes = ms.GetBuffer();
        var samples = new float[ms.Length / 4];
        Buffer.BlockCopy(bytes, 0, samples, 0, samples.Length * 4);
        return samples;
    }

    /// <summary>Minimal WAV reader (PCM 8/16/24/32-bit or 32-bit float) used when ffmpeg is absent.</summary>
    public static float[] LoadWav(string path)
    {
        using var br = new BinaryReader(File.OpenRead(path));
        if (new string(br.ReadChars(4)) != "RIFF") throw new InvalidDataException("Not a WAV file.");
        br.ReadInt32();
        if (new string(br.ReadChars(4)) != "WAVE") throw new InvalidDataException("Not a WAV file.");

        int format = 0, channels = 0, rate = 0, bits = 0;
        byte[]? data = null;
        while (br.BaseStream.Position + 8 <= br.BaseStream.Length)
        {
            var id = new string(br.ReadChars(4));
            int size = br.ReadInt32();
            if (id == "fmt ")
            {
                format = br.ReadInt16(); channels = br.ReadInt16(); rate = br.ReadInt32();
                br.ReadInt32(); br.ReadInt16(); bits = br.ReadInt16();
                if (size > 16) br.ReadBytes(size - 16);
                if (format == 0xFFFE) format = bits == 32 ? 3 : 1; // WAVE_FORMAT_EXTENSIBLE (common cases)
            }
            else if (id == "data")
            {
                data = br.ReadBytes(size);
                break;
            }
            else br.ReadBytes(size + (size & 1));
        }
        if (data == null || channels == 0) throw new InvalidDataException("WAV has no audio data.");

        int bytesPer = bits / 8;
        int frames = data.Length / (bytesPer * channels);
        var mono = new float[frames];
        for (int f = 0; f < frames; f++)
        {
            float sum = 0;
            for (int ch = 0; ch < channels; ch++)
            {
                int o = (f * channels + ch) * bytesPer;
                sum += (format, bits) switch
                {
                    (3, 32) => BitConverter.ToSingle(data, o),
                    (_, 16) => BitConverter.ToInt16(data, o) / 32768f,
                    (_, 24) => ((data[o] | data[o + 1] << 8 | (sbyte)data[o + 2] << 16)) / 8388608f,
                    (_, 32) => BitConverter.ToInt32(data, o) / 2147483648f,
                    (_, 8) => (data[o] - 128) / 128f,
                    _ => throw new InvalidDataException($"Unsupported WAV format {format}/{bits}-bit."),
                };
            }
            mono[f] = sum / channels;
        }
        return rate == BirdNet.SampleRate ? mono : Resample(mono, rate, BirdNet.SampleRate);
    }

    /// <summary>Windowed-sinc resampler (adequate for bird song; ffmpeg is used when available).</summary>
    public static float[] Resample(float[] input, int fromRate, int toRate)
    {
        double ratio = (double)toRate / fromRate;
        int outLen = (int)(input.Length * ratio);
        var output = new float[outLen];
        double cutoff = Math.Min(1.0, ratio);   // low-pass when downsampling
        const int half = 16;
        for (int i = 0; i < outLen; i++)
        {
            double t = i / ratio;
            int center = (int)t;
            double acc = 0, wsum = 0;
            for (int k = center - half + 1; k <= center + half; k++)
            {
                if (k < 0 || k >= input.Length) continue;
                double x = (t - k) * cutoff;
                double sinc = x == 0 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x);
                double w = 0.5 + 0.5 * Math.Cos(Math.PI * (t - k) / half); // Hann window
                double weight = sinc * w;
                acc += input[k] * weight;
                wsum += weight;
            }
            output[i] = (float)(wsum == 0 ? 0 : acc / wsum);
        }
        return output;
    }

    public static void WriteWav16(string path, ReadOnlySpan<float> samples, int rate = BirdNet.SampleRate)
    {
        using var bw = new BinaryWriter(File.Create(path));
        int dataLen = samples.Length * 2;
        bw.Write("RIFF"u8); bw.Write(36 + dataLen); bw.Write("WAVE"u8);
        bw.Write("fmt "u8); bw.Write(16); bw.Write((short)1); bw.Write((short)1);
        bw.Write(rate); bw.Write(rate * 2); bw.Write((short)2); bw.Write((short)16);
        bw.Write("data"u8); bw.Write(dataLen);
        foreach (var s in samples) bw.Write((short)Math.Clamp(s * 32767f, -32768f, 32767f));
    }

    internal static bool CanRun(string exe, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, args)
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            });
            if (p == null) return false;
            p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            return true;
        }
        catch { return false; }
    }

    internal static bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
    internal static bool IsMac => RuntimeInformation.IsOSPlatform(OSPlatform.OSX);
}
