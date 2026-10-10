using System.Globalization;
using System.Text;
using System.Text.Json;

namespace TrailBirder;

public sealed record SpeciesTally(string Common, string Scientific, int Clips, float MaxConfidence, double FirstHeardSec)
{
    public string Certainty => MaxConfidence >= 0.7f ? "likely" : MaxConfidence >= 0.5f ? "probable" : "possible";
}

public sealed record SessionSummary(
    DateTime Date, string PlaceName, double Lat, double Lon, double MinutesAnalysed, string? Notes,
    List<SpeciesTally> Species);

/// <summary>
/// One outing = one folder under the data directory:
///   detections.csv   every detection (also appended to all-detections.csv)
///   clips/           the best 3 s clip per species, so you can check IDs by ear
///   session.json     summary used to (re)write the journal later
///   journal.md       the field-journal entry
/// </summary>
public sealed class Session
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private readonly List<(Detection D, string Source)> _detections = new();
    private readonly Dictionary<string, (float Conf, float[] Audio)> _bestClip = new();
    private double _seconds;

    public string Dir { get; }
    public DateTime Date { get; }
    public string PlaceName { get; }
    public double Lat { get; }
    public double Lon { get; }
    public string? Notes { get; }

    public Session(string dataDir, DateTime date, string place, double lat, double lon, string? notes)
    {
        Date = date; PlaceName = place; Lat = lat; Lon = lon; Notes = notes;
        var slug = new string(place.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        Dir = Path.Combine(dataDir, "sessions", $"{DateTime.Now:yyyy-MM-dd_HHmmss}_{slug}");
        Directory.CreateDirectory(Path.Combine(Dir, "clips"));
    }

    public void AddAudioSeconds(double s) => _seconds += s;

    public void Add(Detection d, string source, float[] chunkAudio)
    {
        _detections.Add((d, source));
        var key = d.Species.Common;
        if (!_bestClip.TryGetValue(key, out var best) || d.Confidence > best.Conf)
            _bestClip[key] = (d.Confidence, chunkAudio);
    }

    public SessionSummary Summarize() => new(
        Date, PlaceName, Lat, Lon, _seconds / 60.0, Notes,
        _detections.GroupBy(x => x.D.Species.Common)
            .Select(g => new SpeciesTally(g.Key, g.First().D.Species.Scientific, g.Count(),
                                          g.Max(x => x.D.Confidence), g.Min(x => x.D.StartSec)))
            .OrderByDescending(t => t.MaxConfidence).ThenByDescending(t => t.Clips)
            .ToList());

    public SessionSummary Save()
    {
        const string header = "date,place,lat,lon,source,start_sec,end_sec,common_name,scientific_name,confidence,certainty";
        var rows = _detections.Select(x => string.Join(',',
            Date.ToString("yyyy-MM-dd", Inv), Csv(PlaceName), Lat.ToString("F4", Inv), Lon.ToString("F4", Inv),
            Csv(x.Source), x.D.StartSec.ToString("F1", Inv), x.D.EndSec.ToString("F1", Inv),
            Csv(x.D.Species.Common), Csv(x.D.Species.Scientific), x.D.Confidence.ToString("F3", Inv), x.D.Certainty)).ToList();

        File.WriteAllLines(Path.Combine(Dir, "detections.csv"), rows.Prepend(header));
        var all = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Dir))!, "all-detections.csv");
        if (!File.Exists(all)) File.WriteAllText(all, header + Environment.NewLine);
        File.AppendAllLines(all, rows);

        foreach (var (name, clip) in _bestClip)
        {
            var file = new string(name.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
            Audio.WriteWav16(Path.Combine(Dir, "clips", $"{file}_{clip.Conf:F2}.wav"), clip.Audio);
        }

        var summary = Summarize();
        File.WriteAllText(Path.Combine(Dir, "session.json"),
            JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }));
        return summary;
    }

    public static SessionSummary Load(string dir) =>
        JsonSerializer.Deserialize<SessionSummary>(File.ReadAllText(Path.Combine(dir, "session.json")))
        ?? throw new InvalidDataException("Bad session.json");

    public static void WriteJournal(string dir, SessionSummary s, string? llmText, string? llmModel)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {s.PlaceName} — {s.Date:MMMM d, yyyy}");
        sb.AppendLine();
        sb.AppendLine($"{s.MinutesAnalysed:F1} min of audio · {s.Species.Count} species · lat {s.Lat:F3}, lon {s.Lon:F3}");
        if (!string.IsNullOrWhiteSpace(s.Notes)) sb.AppendLine().AppendLine($"> {s.Notes}");
        sb.AppendLine();
        sb.AppendLine("| Species | Clips | Best conf. | Certainty |");
        sb.AppendLine("|---|---:|---:|---|");
        foreach (var t in s.Species)
            sb.AppendLine($"| {t.Common} (*{t.Scientific}*) | {t.Clips} | {t.MaxConfidence:F2} | {t.Certainty} |");
        if (!string.IsNullOrWhiteSpace(llmText))
        {
            sb.AppendLine().AppendLine(llmText).AppendLine();
            sb.AppendLine($"<sub>Journal written locally by {llmModel} via Ollama. IDs by BirdNET v2.4 — verify uncertain ones with the clips.</sub>");
        }
        File.WriteAllText(Path.Combine(dir, "journal.md"), sb.ToString());
    }

    private static string Csv(string s) => s.Contains(',') || s.Contains('"') ? $"\"{s.Replace("\"", "\"\"")}\"" : s;
}
