using System.Text;
using System.Text.Json;

namespace TrailBirder;

/// <summary>
/// Writes a short field-journal entry with a local open-weight LLM served by Ollama
/// (http://localhost:11434). The model only sees the detection table and the
/// expected-species list, both computed on this machine.
/// </summary>
public sealed class FieldJournal
{
    private readonly HttpClient _http;
    private readonly string _model;

    public FieldJournal(string model, string baseUrl = "http://localhost:11434")
    {
        _model = model;
        _http = new HttpClient { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromMinutes(15) };
    }

    /// <summary>Returns null if Ollama is reachable and the model is installed, else a human-readable problem.</summary>
    public async Task<string?> CheckAsync()
    {
        try
        {
            using var doc = JsonDocument.Parse(await _http.GetStringAsync("/api/tags"));
            var names = doc.RootElement.GetProperty("models").EnumerateArray()
                .Select(m => m.GetProperty("name").GetString() ?? "").ToList();
            bool has = names.Any(n => n == _model || n == _model + ":latest" ||
                                      (!_model.Contains(':') && n.StartsWith(_model + ":")));
            if (!has)
                return $"Ollama is running but model '{_model}' isn't installed. Run: ollama pull {_model}" +
                       (names.Count > 0 ? $"  (installed: {string.Join(", ", names)})" : "");
            return null;
        }
        catch (Exception)
        {
            return "Ollama isn't running (http://localhost:11434). Install it from ollama.com and run 'ollama serve', " +
                   "or skip the journal with --no-journal. Detections were still saved.";
        }
    }

    public async Task<string> WriteAsync(SessionSummary s, IReadOnlyList<(Species Species, float Score)> expected,
                                         Action<string>? onToken = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Date: {s.Date:dddd, MMMM d, yyyy}");
        sb.AppendLine($"Place: {s.PlaceName} (lat {s.Lat:F3}, lon {s.Lon:F3}), Alberta, Canada");
        sb.AppendLine($"Audio analysed: {s.MinutesAnalysed:F1} minutes");
        if (!string.IsNullOrWhiteSpace(s.Notes)) sb.AppendLine($"Observer's notes: {s.Notes}");
        sb.AppendLine();
        sb.AppendLine("Species detected by BirdNET (species | 3-second clips with a detection | best confidence | certainty):");
        if (s.Species.Count == 0) sb.AppendLine("(none above the confidence threshold)");
        foreach (var sp in s.Species)
            sb.AppendLine($"- {sp.Common} ({sp.Scientific}) | {sp.Clips} | {sp.MaxConfidence:F2} | {sp.Certainty}");
        sb.AppendLine();
        sb.AppendLine("Species the BirdNET range model expects here this week but which were NOT detected (most likely first):");
        foreach (var e in expected.Where(e => s.Species.All(d => d.Common != e.Species.Common)).Take(15))
            sb.AppendLine($"- {e.Species.Common}");

        const string system =
            "You are a careful naturalist helping an Alberta hiker keep a birding field journal. " +
            "Write in plain, warm, factual language. Rules: " +
            "1) Only mention species that appear in the lists you are given; never invent species, counts, or behaviours. " +
            "2) Species marked 'possible' are uncertain: say so, and suggest confirming by sight or by listening to the saved clip. " +
            "3) BirdNET counts 3-second clips, not individual birds; never present clip counts as bird counts. " +
            "4) Keep it under 220 words. " +
            "Format: a short '## Field notes' paragraph, then '## Worth checking' (uncertain IDs, if any), " +
            "then '## Listen for next time' with 3 species from the not-detected list and one practical tip each " +
            "(when or where to listen, using general knowledge of the species).";

        var request = new
        {
            model = _model,
            stream = true,
            options = new { temperature = 0.3 },
            messages = new object[]
            {
                new { role = "system", content = system },
                new { role = "user", content = sb.ToString() },
            },
        };

        // Buffered body (with Content-Length) rather than chunked: works with every Ollama/proxy setup.
        var body = new StringContent(JsonSerializer.Serialize(request), Encoding.UTF8, "application/json");
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/chat") { Content = body };
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        resp.EnsureSuccessStatusCode();

        var text = new StringBuilder();
        using var reader = new StreamReader(await resp.Content.ReadAsStreamAsync());
        string? line;
        while ((line = await reader.ReadLineAsync()) != null)
        {
            if (line.Length == 0) continue;
            using var doc = JsonDocument.Parse(line);
            if (doc.RootElement.TryGetProperty("message", out var msg) &&
                msg.TryGetProperty("content", out var c))
            {
                var token = c.GetString() ?? "";
                text.Append(token);
                onToken?.Invoke(token);
            }
            if (doc.RootElement.TryGetProperty("done", out var done) && done.GetBoolean()) break;
        }
        return StripThinking(text.ToString()).Trim();
    }

    /// <summary>Some reasoning models emit &lt;think&gt;…&lt;/think&gt; blocks; keep only the answer.</summary>
    private static string StripThinking(string s)
    {
        int end = s.IndexOf("</think>", StringComparison.Ordinal);
        return end >= 0 ? s[(end + 8)..] : s;
    }
}
