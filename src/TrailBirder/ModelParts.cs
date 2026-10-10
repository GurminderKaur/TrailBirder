using System.Security.Cryptography;

namespace TrailBirder;

/// <summary>
/// Large model files may be shipped as numbered pieces (birdnet.onnx.part1, .part2, …).
/// On first run they are joined into the real file and checked against models/SHA256SUMS.
/// </summary>
public static class ModelParts
{
    public static void TryJoin(string dir, string file)
    {
        var parts = Directory.Exists(dir)
            ? Directory.GetFiles(dir, file + ".part*")
                .Select(p => (Path: p, N: int.TryParse(p[(p.LastIndexOf(".part", StringComparison.Ordinal) + 5)..], out var n) ? n : -1))
                .Where(x => x.N > 0).OrderBy(x => x.N).ToList()
            : new();
        if (parts.Count == 0) return;
        if (parts.Select(x => x.N).Where((n, i) => n != i + 1).Any())
            throw new InvalidDataException($"Pieces of {file} are missing (found {string.Join(", ", parts.Select(x => x.N))}).");

        var target = Path.Combine(dir, file);
        var tmp = target + ".joining";
        Console.WriteLine($"  First run: assembling {file} from {parts.Count} pieces…");
        using (var output = File.Create(tmp))
            foreach (var (p, _) in parts)
                using (var input = File.OpenRead(p)) input.CopyTo(output);

        var expected = ExpectedHash(dir, file);
        if (expected != null)
        {
            using var s = File.OpenRead(tmp);
            var actual = Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
            if (actual != expected)
            {
                File.Delete(tmp);
                throw new InvalidDataException($"{file} failed its checksum after joining. Re-download the pieces.");
            }
        }
        File.Move(tmp, target);
        foreach (var (p, _) in parts) File.Delete(p);
    }

    private static string? ExpectedHash(string dir, string file)
    {
        var sums = Path.Combine(dir, "SHA256SUMS");
        if (!File.Exists(sums)) return null;
        return File.ReadLines(sums)
            .Select(l => l.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries))
            .Where(p => p.Length == 2 && p[1].Trim().TrimStart('*') == file)
            .Select(p => p[0].ToLowerInvariant())
            .FirstOrDefault();
    }
}
