using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace TrailBirder;

public sealed record Species(int Index, string Scientific, string Common)
{
    /// BirdNET also has classes for non-bird sounds (Engine, Dog, Human vocal, crickets...).
    /// In the label file these have identical scientific and common names.
    public bool IsBird => Scientific != Common;
}

public sealed record Detection(double StartSec, double EndSec, Species Species, float Confidence)
{
    public string Certainty => Confidence switch
    {
        >= 0.7f => "likely",
        >= 0.5f => "probable",
        _ => "possible",
    };
}

/// <summary>
/// Runs BirdNET v2.4 (Cornell Lab of Ornithology / TU Chemnitz) locally with ONNX Runtime.
/// Two models:
///   birdnet.onnx  – audio classifier: 3 s of 48 kHz mono audio -> 6,522 class scores
///   meta.onnx     – range filter: (lat, lon, week) -> how likely each species is to be there
/// Nothing leaves the machine.
/// </summary>
public sealed class BirdNet : IDisposable
{
    public const int SampleRate = 48_000;
    public const int ChunkSamples = SampleRate * 3;

    private readonly InferenceSession _audio;
    private readonly InferenceSession _meta;
    private readonly string _audioInput;
    private readonly string _metaInput;

    public IReadOnlyList<Species> Labels { get; }

    public BirdNet(string modelDir, int threads = 0)
    {
        string Need(string file)
        {
            var p = Path.Combine(modelDir, file);
            if (!File.Exists(p)) ModelParts.TryJoin(modelDir, file);
            if (!File.Exists(p))
                throw new FileNotFoundException(
                    $"Missing model file '{file}' in {modelDir}. See README → 'Get the models'.", p);
            return p;
        }

        var opts = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        if (threads > 0) opts.IntraOpNumThreads = threads;

        _audio = new InferenceSession(Need("birdnet.onnx"), opts);
        _meta = new InferenceSession(Need("meta.onnx"), opts);
        _audioInput = _audio.InputMetadata.Keys.First();
        _metaInput = _meta.InputMetadata.Keys.First();

        Labels = File.ReadAllLines(Need("labels.txt"))
            .Where(l => l.Length > 0)
            .Select((line, i) =>
            {
                var parts = line.Split('_', 2);
                return new Species(i, parts[0], parts.Length > 1 ? parts[1] : parts[0]);
            })
            .ToList();
    }

    /// <summary>BirdNET's week numbering: 4 "weeks" per month, 1..48.</summary>
    public static int BirdNetWeek(DateTime d) => (d.Month - 1) * 4 + Math.Min(4, (d.Day - 1) / 7 + 1);

    /// <summary>Probability (0..1) that each species occurs at this place in this week.</summary>
    public float[] LocationScores(double lat, double lon, DateTime date)
    {
        var input = new DenseTensor<float>(new[] { (float)lat, (float)lon, BirdNetWeek(date) }, new[] { 1, 3 });
        using var results = _meta.Run(new[] { NamedOnnxValue.CreateFromTensor(_metaInput, input) });
        return results.First().AsEnumerable<float>().ToArray();
    }

    /// <summary>Species expected at a location/week, most likely first.</summary>
    public List<(Species Species, float Score)> ExpectedSpecies(double lat, double lon, DateTime date, float threshold = 0.03f)
    {
        var scores = LocationScores(lat, lon, date);
        return Labels.Where(s => s.IsBird && scores[s.Index] >= threshold)
            .Select(s => (s, scores[s.Index]))
            .OrderByDescending(x => x.Item2)
            .ToList();
    }

    /// <summary>
    /// Classify consecutive 3-second chunks. Returns sigmoid probabilities per chunk, per class.
    /// </summary>
    public List<float[]> Classify(IReadOnlyList<float[]> chunks, int batchSize = 8)
    {
        var output = new List<float[]>(chunks.Count);
        for (int start = 0; start < chunks.Count; start += batchSize)
        {
            int n = Math.Min(batchSize, chunks.Count - start);
            var data = new float[n * ChunkSamples];
            for (int i = 0; i < n; i++)
                Array.Copy(chunks[start + i], 0, data, i * ChunkSamples, ChunkSamples);

            var tensor = new DenseTensor<float>(data, new[] { n, ChunkSamples });
            using var results = _audio.Run(new[] { NamedOnnxValue.CreateFromTensor(_audioInput, tensor) });
            var logits = results.First().AsEnumerable<float>().ToArray();
            int classes = logits.Length / n;
            for (int i = 0; i < n; i++)
            {
                var probs = new float[classes];
                for (int c = 0; c < classes; c++)
                    probs[c] = Sigmoid(logits[i * classes + c]);
                output.Add(probs);
            }
        }
        return output;
    }

    /// <summary>
    /// Turn raw chunk scores into detections, keeping only birds plausible for the place and week.
    /// </summary>
    public List<Detection> Detect(IReadOnlyList<float[]> chunks, double offsetSec, float minConfidence,
                                  float[]? locationScores, float locationThreshold = 0.03f)
    {
        var probs = Classify(chunks);
        var found = new List<Detection>();
        for (int i = 0; i < probs.Count; i++)
        {
            var p = probs[i];
            for (int c = 0; c < p.Length; c++)
            {
                if (p[c] < minConfidence) continue;
                var sp = Labels[c];
                if (!sp.IsBird) continue;
                if (locationScores != null && locationScores[c] < locationThreshold) continue;
                double s = offsetSec + i * 3.0;
                found.Add(new Detection(s, s + 3.0, sp, p[c]));
            }
        }
        return found;
    }

    private static float Sigmoid(float x) => 1f / (1f + MathF.Exp(-Math.Clamp(x, -15f, 15f)));

    public void Dispose()
    {
        _audio.Dispose();
        _meta.Dispose();
    }
}
