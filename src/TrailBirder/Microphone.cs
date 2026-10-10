using System.Collections.Concurrent;
using System.Diagnostics;

namespace TrailBirder;

/// <summary>Live 48 kHz mono audio, delivered in 3-second chunks.</summary>
public abstract class Microphone : IDisposable
{
    private readonly BlockingCollection<float[]> _chunks = new(boundedCapacity: 40);
    private readonly float[] _pending = new float[BirdNet.ChunkSamples];
    private int _filled;

    public abstract string Description { get; }
    public abstract void Start();
    public abstract void Dispose();

    /// <summary>Blocks until the next 3 s chunk is ready; returns null when the source ends.</summary>
    public float[]? NextChunk(CancellationToken ct)
    {
        try { return _chunks.Take(ct); }
        catch (InvalidOperationException) { return null; } // completed
        catch (OperationCanceledException) { return null; }
    }

    protected void Push(ReadOnlySpan<short> pcm)
    {
        foreach (var s in pcm)
        {
            _pending[_filled++] = s / 32768f;
            if (_filled == _pending.Length)
            {
                // If analysis falls behind (slow device), drop the oldest chunk instead of growing memory.
                if (!_chunks.TryAdd((float[])_pending.Clone()))
                {
                    _chunks.TryTake(out _);
                    _chunks.TryAdd((float[])_pending.Clone());
                }
                _filled = 0;
            }
        }
    }

    protected void Complete() => _chunks.CompleteAdding();

    /// <summary>Pick the best capture method for this OS, or use a custom recorder command.</summary>
    public static Microphone Create(string? recorderCommand)
    {
        if (!string.IsNullOrWhiteSpace(recorderCommand))
            return new ProcessMicrophone(recorderCommand);
#if HAS_NAUDIO
        if (Audio.IsWindows) return new WindowsMicrophone();
#endif
        if (Audio.IsMac)
            return new ProcessMicrophone("ffmpeg -loglevel quiet -f avfoundation -i :0 -ac 1 -ar 48000 -f s16le -");
        if (Audio.CanRun("arecord", "--version"))
            return new ProcessMicrophone("arecord -q -f S16_LE -r 48000 -c 1 -t raw");
        return new ProcessMicrophone("ffmpeg -loglevel quiet -f pulse -i default -ac 1 -ar 48000 -f s16le -");
    }
}

/// <summary>Reads raw signed 16-bit little-endian 48 kHz mono PCM from a recorder process's stdout.</summary>
public sealed class ProcessMicrophone : Microphone
{
    private readonly string _command;
    private Process? _proc;
    private Thread? _reader;

    public ProcessMicrophone(string command) => _command = command;
    public override string Description => _command;

    public override void Start()
    {
        var parts = SplitArgs(_command);
        var psi = new ProcessStartInfo(parts[0])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in parts.Skip(1)) psi.ArgumentList.Add(a);

        _proc = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start: {_command}");
        _proc.ErrorDataReceived += (_, _) => { };
        _proc.BeginErrorReadLine();

        _reader = new Thread(() =>
        {
            var stream = _proc.StandardOutput.BaseStream;
            var buf = new byte[9600];
            int carry = 0;
            int read;
            while ((read = stream.Read(buf, carry, buf.Length - carry)) > 0)
            {
                int total = carry + read;
                int usable = total & ~1;
                Push(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(buf.AsSpan(0, usable)));
                carry = total - usable;
                if (carry == 1) buf[0] = buf[usable];
            }
            Complete();
        }) { IsBackground = true, Name = "mic-reader" };
        _reader.Start();
    }

    public override void Dispose()
    {
        try { if (_proc is { HasExited: false }) _proc.Kill(entireProcessTree: true); } catch { }
        _proc?.Dispose();
    }

    private static List<string> SplitArgs(string cmd)
    {
        var args = new List<string>();
        var cur = new System.Text.StringBuilder();
        char? quote = null;
        foreach (var ch in cmd)
        {
            if (quote != null) { if (ch == quote) quote = null; else cur.Append(ch); }
            else if (ch is '"' or '\'') quote = ch;
            else if (char.IsWhiteSpace(ch)) { if (cur.Length > 0) { args.Add(cur.ToString()); cur.Clear(); } }
            else cur.Append(ch);
        }
        if (cur.Length > 0) args.Add(cur.ToString());
        return args;
    }
}

#if HAS_NAUDIO
/// <summary>Windows capture via NAudio (default recording device).</summary>
public sealed class WindowsMicrophone : Microphone
{
    private NAudio.Wave.WaveInEvent? _wave;
    public override string Description => "Windows default microphone (NAudio)";

    public override void Start()
    {
        _wave = new NAudio.Wave.WaveInEvent
        {
            WaveFormat = new NAudio.Wave.WaveFormat(BirdNet.SampleRate, 16, 1),
            BufferMilliseconds = 100,
        };
        _wave.DataAvailable += (_, e) =>
            Push(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(e.Buffer.AsSpan(0, e.BytesRecorded & ~1)));
        _wave.RecordingStopped += (_, _) => Complete();
        _wave.StartRecording();
    }

    public override void Dispose()
    {
        _wave?.StopRecording();
        _wave?.Dispose();
    }
}
#endif
