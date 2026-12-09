using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PhotoArchive.Infrastructure.AiExperiments;

internal sealed class ClipTokenizer
{
    private readonly Dictionary<string, int> vocabulary;
    private readonly Dictionary<(string, string), int> ranks;
    private readonly string[] encodedBytes;
    private static readonly Regex Tokens = new(@"<\|startoftext\|>|<\|endoftext\|>|'s|'t|'re|'ve|'m|'ll|'d|[\p{L}]+|[\p{N}]|[^\s\p{L}\p{N}]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public ClipTokenizer(string folder)
    {
        vocabulary = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(Path.Combine(folder, "vocab.json")))!;
        ranks = File.ReadLines(Path.Combine(folder, "merges.txt")).Where(line => !line.StartsWith('#') && !string.IsNullOrWhiteSpace(line))
            .Select((line, rank) => (Pair: line.Split(' '), Rank: rank))
            .ToDictionary(item => (item.Pair[0], item.Pair[1]), item => item.Rank);
        var bytes = Enumerable.Range(33, 94).Concat(Enumerable.Range(161, 12)).Concat(Enumerable.Range(174, 82)).ToList();
        var characters = bytes.ToList();
        var extra = 0;
        for (var value = 0; value < 256; value++)
            if (!bytes.Contains(value)) { bytes.Add(value); characters.Add(256 + extra++); }
        encodedBytes = new string[256];
        for (var i = 0; i < bytes.Count; i++) encodedBytes[bytes[i]] = char.ConvertFromUtf32(characters[i]);
    }

    public long[] Encode(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 4096)
            throw new ArgumentException("Enter a query containing 1–4096 characters.", nameof(text));
        var clean = WebUtility.HtmlDecode(WebUtility.HtmlDecode(text)).Trim().ToLowerInvariant();
        var ids = new List<long> { vocabulary["<|startoftext|>"] };
        foreach (Match match in Tokens.Matches(clean))
        {
            var token = string.Concat(Encoding.UTF8.GetBytes(match.Value).Select(value => encodedBytes[value]));
            var symbols = token.Select(value => value.ToString()).ToList();
            symbols[^1] += "</w>";
            while (symbols.Count > 1)
            {
                var best = -1;
                var rank = int.MaxValue;
                for (var i = 0; i < symbols.Count - 1; i++)
                    if (ranks.TryGetValue((symbols[i], symbols[i + 1]), out var candidate) && candidate < rank)
                    { rank = candidate; best = i; }
                if (best < 0) break;
                symbols[best] += symbols[best + 1];
                symbols.RemoveAt(best + 1);
            }
            ids.AddRange(symbols.Select(symbol => (long)vocabulary[symbol]));
        }
        if (ids.Count > 76) throw new ArgumentException("Query exceeds the CLIP 77-token limit.", nameof(text));
        ids.Add(vocabulary["<|endoftext|>"]);
        return ids.ToArray();
    }
}
