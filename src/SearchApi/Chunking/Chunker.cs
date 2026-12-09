using System.ComponentModel.DataAnnotations;

namespace SearchApi.Chunking;

public sealed class ChunkerOptions
{
    // MiniLM only reads 256 tokens (~190 words) and the title is prepended, so keep it under that
    [Range(20, 190)]
    public int MaxWords { get; init; } = 150;

    [Range(0, 100)]
    public int OverlapWords { get; init; } = 30;
}

public static class Chunker
{
    public static IReadOnlyList<Chunk> Split(ContentDoc doc, ChunkerOptions options)
    {
        var texts = SplitText(doc.Body, options);

        return texts
            .Select((text, i) => new Chunk
            {
                DocId = doc.Id,
                ChunkNo = i,
                ChunkCount = texts.Count,
                ChunkText = text,
                EmbeddingText = $"{doc.Title}\n\n{text}",
                Title = doc.Title,
                Summary = doc.Summary,
                ContentType = doc.ContentType,
                Products = doc.Products,
                Industries = doc.Industries,
                Personas = doc.Personas,
                SalesStage = doc.SalesStage,
                Region = doc.Region,
                Language = doc.Language,
                Status = doc.Status,
                UpdatedAt = doc.UpdatedAt,
                ViewCount = doc.ViewCount,
                ShareCount = doc.ShareCount,
                AllowedGroups = doc.AllowedGroups,
                Tags = doc.Tags,
            })
            .ToList();
    }

    // Packs whole paragraphs into chunks of up to MaxWords. Paragraphs that are too long get cut into windows.
    // Every chunk after the first starts with the last OverlapWords words of the previous one.
    public static List<string> SplitText(string text, ChunkerOptions options)
    {
        if (options.OverlapWords < 0 || options.OverlapWords >= options.MaxWords)
            throw new ArgumentException("OverlapWords must be at least 0 and smaller than MaxWords.", nameof(options));

        text = text.Replace("\r\n", "\n").Trim();

        if (CountWords(text) <= options.MaxWords)
            return [text];

        // a piece has to fit next to the overlap
        var pieceMax = options.MaxWords - options.OverlapWords;
        var pieces = SplitIntoPieces(text, pieceMax);

        var chunks = new List<string>();
        var current = new List<string>();
        var currentWords = 0;

        foreach (var (pieceText, pieceWords) in pieces)
        {
            if (current.Count > 0 && currentWords + pieceWords > options.MaxWords)
            {
                chunks.Add(string.Join("\n\n", current));

                var overlap = LastWords(chunks[^1], options.OverlapWords);
                current = overlap.Length > 0 ? [string.Join(' ', overlap)] : [];
                currentWords = overlap.Length;
            }

            current.Add(pieceText);
            currentWords += pieceWords;
        }

        if (current.Count > 0)
            chunks.Add(string.Join("\n\n", current));

        return chunks;
    }

    private static List<(string Text, int Words)> SplitIntoPieces(string text, int maxWords)
    {
        var pieces = new List<(string, int)>();
        var paragraphs = text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var paragraph in paragraphs)
        {
            var words = Words(paragraph);
            if (words.Length <= maxWords)
            {
                pieces.Add((paragraph, words.Length));
                continue;
            }

            for (var start = 0; start < words.Length; start += maxWords)
            {
                var window = words[start..Math.Min(start + maxWords, words.Length)];
                pieces.Add((string.Join(' ', window), window.Length));
            }
        }

        return pieces;
    }

    private static string[] LastWords(string text, int count)
    {
        var words = Words(text);
        return words[Math.Max(0, words.Length - count)..];
    }

    public static int CountWords(string text) => Words(text).Length;

    private static string[] Words(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
}
