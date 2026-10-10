using System.Diagnostics;
using System.Globalization;
using TrailBirder;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

var opts = Options.Parse(args);
if (opts.Command is null or "help" || opts.Has("help"))
{
    Options.PrintHelp();
    return 0;
}

try
{
    return opts.Command switch
    {
        "analyze" => await Commands.Analyze(opts),
        "listen" => await Commands.Listen(opts),
        "journal" => await Commands.Journal(opts),
        "species" => Commands.ExpectedSpecies(opts),
        "places" => Commands.Places(),
        _ => Fail($"Unknown command '{opts.Command}'. Run 'trailbirder help'."),
    };
}
catch (Exception ex) when (ex is FileNotFoundException or InvalidOperationException or InvalidDataException or ArgumentException)
{
    return Fail(ex.Message);
}

static int Fail(string msg)
{
    Console.ForegroundColor = ConsoleColor.Red;
    Console.Error.WriteLine(msg);
    Console.ResetColor();
    return 1;
}

namespace TrailBirder
{
    internal static class Commands
    {
        public static async Task<int> Analyze(Options o)
        {
            if (o.Positional.Count == 0) throw new ArgumentException("Usage: trailbirder analyze <file-or-folder> [...]");
            var files = o.Positional.SelectMany(ExpandInput).ToList();
            if (files.Count == 0) throw new ArgumentException("No audio files found.");

            var (lat, lon, place) = o.Location();
            var date = o.Date ?? DateFromFiles(files);
            using var bn = new BirdNet(o.ModelDir, o.Threads);
            var loc = o.NoFilter ? null : bn.LocationScores(lat, lon, date);
            var session = new Session(o.DataDir, date, place, lat, lon, o.Get("notes"));

            Banner($"Analysing {files.Count} file(s) · {place} · {date:MMM d, yyyy} (BirdNET week {BirdNet.BirdNetWeek(date)})");
            var sw = Stopwatch.StartNew();
            foreach (var f in files)
            {
                var samples = Audio.Load(f);
                var chunks = Audio.Chunk(samples);
                session.AddAudioSeconds(samples.Length / (double)BirdNet.SampleRate);
                var found = bn.Detect(chunks, 0, o.MinConfidence, loc);
                foreach (var d in found)
                    session.Add(d, Path.GetFileName(f), chunks[(int)(d.StartSec / 3)]);
                Console.WriteLine($"  {Path.GetFileName(f)}: {samples.Length / 48000.0:F0}s, {found.Count} detections");
            }
            Console.WriteLine($"  ({sw.Elapsed.TotalSeconds:F1}s on this device, fully offline)");

            return await Finish(o, session);
        }

        public static async Task<int> Listen(Options o)
        {
            var (lat, lon, place) = o.Location();
            var date = o.Date ?? DateTime.Now;
            using var bn = new BirdNet(o.ModelDir, o.Threads);
            var loc = o.NoFilter ? null : bn.LocationScores(lat, lon, date);
            var session = new Session(o.DataDir, date, place, lat, lon, o.Get("notes"));

            using var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
            if (o.Get("minutes") is { } m) cts.CancelAfter(TimeSpan.FromMinutes(double.Parse(m)));

            using var mic = Microphone.Create(o.Get("recorder"));
            mic.Start();
            Banner($"Listening · {place} · {date:MMM d} — press Ctrl+C to stop");
            Console.WriteLine($"  mic: {mic.Description}");
            Console.WriteLine("  Tip: put the screen away. Detections are logged; you'll get the journal at the end.\n");

            var seen = new HashSet<string>();
            double t = 0;
            while (mic.NextChunk(cts.Token) is { } chunk)
            {
                var found = bn.Detect(new[] { chunk }, t, o.MinConfidence, loc);
                session.AddAudioSeconds(3);
                foreach (var d in found.OrderByDescending(d => d.Confidence))
                {
                    session.Add(d, "live", chunk);
                    bool isNew = seen.Add(d.Species.Common);
                    Console.ForegroundColor = isNew ? ConsoleColor.Green : ConsoleColor.Gray;
                    Console.WriteLine($"  {DateTime.Now:HH:mm:ss}  {d.Species.Common,-28} {d.Confidence:F2} {d.Certainty}{(isNew ? "  ★ new today" : "")}");
                    Console.ResetColor();
                }
                t += 3;
            }
            Console.WriteLine($"\n  Stopped after {t / 60:F1} min.");
            return await Finish(o, session);
        }

        public static async Task<int> Journal(Options o)
        {
            var dir = o.Positional.FirstOrDefault() ?? LatestSession(o.DataDir)
                      ?? throw new ArgumentException("No sessions yet. Run 'analyze' or 'listen' first.");
            var summary = Session.Load(dir);
            await WriteJournal(o, summary, dir);
            return 0;
        }

        public static int ExpectedSpecies(Options o)
        {
            var (lat, lon, place) = o.Location();
            var date = o.Date ?? DateTime.Now;
            using var bn = new BirdNet(o.ModelDir, o.Threads);
            var list = bn.ExpectedSpecies(lat, lon, date);
            int top = int.TryParse(o.Get("top"), out var n) ? n : 30;
            Banner($"Likely around {place} the week of {date:MMM d} ({list.Count} species above the range threshold)");
            foreach (var (sp, score) in list.Take(top))
                Console.WriteLine($"  {score,5:P0}  {sp.Common}  ({sp.Scientific})");
            if (list.Count > top) Console.WriteLine($"  … {list.Count - top} more (use --top {list.Count})");
            return 0;
        }

        public static int Places()
        {
            Banner("Built-in Alberta places (use --where <key>; coordinates are approximate)");
            foreach (var (k, p) in Options.AlbertaPlaces)
                Console.WriteLine($"  {k,-14} {p.Name,-34} {p.Lat:F3}, {p.Lon:F3}");
            return 0;
        }

        // ── shared ──────────────────────────────────────────────────────────

        private static async Task<int> Finish(Options o, Session session)
        {
            var summary = session.Save();
            Banner($"{summary.Species.Count} species");
            foreach (var t in summary.Species)
                Console.WriteLine($"  {t.Common,-28} clips {t.Clips,3}   best {t.MaxConfidence:F2}  {t.Certainty}");
            if (summary.Species.Count == 0)
                Console.WriteLine("  Nothing above the threshold. Try --min-conf 0.25, or record closer to the birds / away from wind.");

            await WriteJournal(o, summary, session.Dir);
            Console.WriteLine($"\n  Saved: {session.Dir}");
            return 0;
        }

        private static async Task WriteJournal(Options o, SessionSummary s, string dir)
        {
            string? text = null;
            if (!o.Has("no-journal") && s.Species.Count > 0)
            {
                var journal = new FieldJournal(o.LlmModel, o.Get("ollama") ?? "http://localhost:11434");
                var problem = await journal.CheckAsync();
                if (problem != null)
                {
                    Console.ForegroundColor = ConsoleColor.Yellow;
                    Console.WriteLine($"\n  Journal skipped: {problem}");
                    Console.ResetColor();
                }
                else
                {
                    Banner($"Field journal ({o.LlmModel}, local)");
                    using var bn = new BirdNet(o.ModelDir, o.Threads);
                    var expected = bn.ExpectedSpecies(s.Lat, s.Lon, s.Date);
                    try
                    {
                        text = await journal.WriteAsync(s, expected, tok => Console.Write(tok));
                        Console.WriteLine();
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
                    {
                        Console.ForegroundColor = ConsoleColor.Yellow;
                        Console.WriteLine($"\n  Journal failed ({ex.Message}). Detections are saved; retry later with 'trailbirder journal'.");
                        Console.ResetColor();
                    }
                }
            }
            Session.WriteJournal(dir, s, text, text != null ? o.LlmModel : null);
        }

        private static IEnumerable<string> ExpandInput(string p)
        {
            if (Directory.Exists(p))
                return Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories)
                    .Where(f => Audio.Extensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                    .OrderBy(f => f);
            if (File.Exists(p)) return new[] { p };
            throw new FileNotFoundException($"Not found: {p}");
        }

        private static DateTime DateFromFiles(List<string> files) =>
            files.Select(File.GetLastWriteTime).Min();

        private static string? LatestSession(string dataDir)
        {
            var root = Path.Combine(dataDir, "sessions");
            return Directory.Exists(root)
                ? Directory.GetDirectories(root).Where(d => File.Exists(Path.Combine(d, "session.json"))).Max()
                : null;
        }

        private static void Banner(string s)
        {
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine($"\n▸ {s}");
            Console.ResetColor();
        }
    }

    internal sealed class Options
    {
        public static readonly Dictionary<string, (string Name, double Lat, double Lon)> AlbertaPlaces = new()
        {
            ["calgary"] = ("Calgary", 51.045, -114.060),
            ["fish-creek"] = ("Fish Creek Provincial Park", 50.920, -114.040),
            ["inglewood"] = ("Inglewood Bird Sanctuary", 51.040, -114.010),
            ["glenmore"] = ("Glenmore Reservoir", 50.975, -114.130),
            ["frank-lake"] = ("Frank Lake (High River)", 50.560, -113.710),
            ["kananaskis"] = ("Kananaskis – Barrier Lake", 51.030, -115.040),
            ["banff"] = ("Banff", 51.178, -115.570),
            ["waterton"] = ("Waterton Lakes NP", 49.050, -113.910),
            ["lethbridge"] = ("Lethbridge river bottom", 49.695, -112.860),
            ["red-deer"] = ("Red Deer – Gaetz Lakes", 52.280, -113.790),
            ["edmonton"] = ("Edmonton river valley", 53.535, -113.500),
            ["elk-island"] = ("Elk Island National Park", 53.610, -112.870),
            ["jasper"] = ("Jasper", 52.873, -118.080),
        };

        public string? Command { get; private set; }
        public List<string> Positional { get; } = new();
        private readonly Dictionary<string, string?> _named = new(StringComparer.OrdinalIgnoreCase);

        public static Options Parse(string[] args)
        {
            var o = new Options();
            for (int i = 0; i < args.Length; i++)
            {
                var a = args[i];
                if (a.StartsWith("--"))
                {
                    var key = a[2..];
                    string? val = null;
                    if (key.Contains('=')) { val = key[(key.IndexOf('=') + 1)..]; key = key[..key.IndexOf('=')]; }
                    else if (i + 1 < args.Length && !args[i + 1].StartsWith("--") && !Flags.Contains(key)) val = args[++i];
                    o._named[key] = val;
                }
                else if (o.Command == null) o.Command = a.ToLowerInvariant();
                else o.Positional.Add(a);
            }
            return o;
        }

        private static readonly HashSet<string> Flags = new(StringComparer.OrdinalIgnoreCase) { "no-journal", "no-filter", "help" };

        public bool Has(string k) => _named.ContainsKey(k);
        public string? Get(string k) => _named.TryGetValue(k, out var v) ? v : null;
        private string? GetOrEnv(string k, string env) => Get(k) ?? Environment.GetEnvironmentVariable(env);

        public float MinConfidence => float.TryParse(Get("min-conf"), out var f) ? f : 0.35f;
        public int Threads => int.TryParse(Get("threads"), out var t) ? t : 0;
        public bool NoFilter => Has("no-filter");
        public string LlmModel => GetOrEnv("model", "TRAILBIRDER_LLM") ?? "gemma3:4b";
        public DateTime? Date => Get("date") is { } d ? DateTime.ParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture) : null;

        public string DataDir => GetOrEnv("data", "TRAILBIRDER_DATA")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "TrailBirder");

        public string ModelDir
        {
            get
            {
                if (GetOrEnv("models", "TRAILBIRDER_MODELS") is { } m) return m;
                foreach (var c in new[] { Path.Combine(AppContext.BaseDirectory, "models"), "models", "../../models" })
                    if (File.Exists(Path.Combine(c, "birdnet.onnx"))) return Path.GetFullPath(c);
                return Path.Combine(AppContext.BaseDirectory, "models");
            }
        }

        public (double Lat, double Lon, string Place) Location()
        {
            if (Get("where") is { } w)
            {
                if (!AlbertaPlaces.TryGetValue(w.ToLowerInvariant(), out var p))
                    throw new ArgumentException($"Unknown place '{w}'. Run 'trailbirder places', or use --lat/--lon.");
                return (p.Lat, p.Lon, Get("place") ?? p.Name);
            }
            double lat = double.TryParse(GetOrEnv("lat", "TRAILBIRDER_LAT"), out var a) ? a : 51.045;
            double lon = double.TryParse(GetOrEnv("lon", "TRAILBIRDER_LON"), out var b) ? b : -114.060;
            return (lat, lon, Get("place") ?? (Has("lat") ? $"{lat:F3}, {lon:F3}" : "Calgary"));
        }

        public static void PrintHelp() => Console.WriteLine("""
            TrailBirder — offline bird-sound ID + field journal (BirdNET + a local LLM)

            Commands
              analyze <file|folder>...   Identify birds in recordings (wav, m4a, mp3, flac… — non-wav needs ffmpeg)
              listen                     Live: listen through the microphone until Ctrl+C (or --minutes N)
              species                    What you could hear here this week (range model, no audio needed)
              journal [session-folder]   (Re)write the journal for the latest or a given session
              places                     List built-in Alberta locations

            Where & when
              --where <key>              Alberta preset, e.g. fish-creek, kananaskis, frank-lake, elk-island
              --lat <deg> --lon <deg>    Exact location (default: Calgary)
              --place "<name>"           Name to show in the journal
              --date yyyy-mm-dd          Date for the seasonal filter (default: today / file date)
              --notes "<text>"           Your own notes (weather, what you saw) — passed to the journal

            Tuning
              --min-conf 0.35            Detection threshold (0.25 = more birds, more mistakes; 0.7 = strict)
              --no-filter                Don't filter by location/season (not recommended)
              --minutes N                Stop listening after N minutes
              --recorder "<cmd>"         Custom capture command that outputs raw s16le 48 kHz mono to stdout
              --threads N                CPU threads for inference (Raspberry Pi: 4)

            Journal (optional, local)
              --model gemma3:4b          Any Ollama model (env TRAILBIRDER_LLM). e.g. llama3.2:3b, qwen3:4b
              --no-journal               Skip the LLM step

            Paths
              --models <dir>             Folder with birdnet.onnx, meta.onnx, labels.txt (env TRAILBIRDER_MODELS)
              --data <dir>               Where sessions are saved (default ~/TrailBirder; env TRAILBIRDER_DATA)

            Bird ID by BirdNET v2.4 (Cornell Lab of Ornithology & TU Chemnitz), CC BY-NC-SA 4.0.
            """);
    }
}
