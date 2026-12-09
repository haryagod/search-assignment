using SearchApi.Chunking;

namespace SearchApi.Tests;

public class ChunkerTests
{
    private static readonly ChunkerOptions Options = new() { MaxWords = 50, OverlapWords = 10 };

    [Fact]
    public void A_short_document_is_one_chunk_with_its_formatting_kept()
    {
        var text = "First paragraph.\n\nSecond paragraph.";

        Assert.Equal([text], Chunker.SplitText(text, Options));
    }

    [Fact]
    public void No_chunk_is_longer_than_MaxWords()
    {
        var chunks = Chunker.SplitText(Paragraphs(8, wordsEach: 23), Options);

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, chunk => Assert.InRange(Chunker.CountWords(chunk), 1, Options.MaxWords));
    }

    [Fact]
    public void Each_chunk_starts_with_the_last_OverlapWords_words_of_the_previous_one()
    {
        var chunks = Chunker.SplitText(Paragraphs(8, wordsEach: 23), Options);

        for (var i = 1; i < chunks.Count; i++)
        {
            var previousTail = Words(chunks[i - 1])[^Options.OverlapWords..];
            Assert.Equal(previousTail, Words(chunks[i])[..Options.OverlapWords]);
        }
    }

    [Fact]
    public void A_paragraph_longer_than_a_chunk_is_cut_and_no_word_is_lost()
    {
        var text = Paragraphs(1, wordsEach: 180);

        var chunks = Chunker.SplitText(text, Options);

        Assert.All(chunks, chunk => Assert.InRange(Chunker.CountWords(chunk), 1, Options.MaxWords));
        // strip the overlap from each chunk -> should give the original text back
        var rebuilt = Words(chunks[0]).Concat(chunks.Skip(1).SelectMany(c => Words(c).Skip(Options.OverlapWords)));
        Assert.Equal(Words(text), rebuilt);
    }

    [Fact]
    public void Every_chunk_carries_the_parent_metadata_and_the_title_for_embedding()
    {
        var doc = Doc(body: Paragraphs(4, wordsEach: 30));

        var chunks = Chunker.Split(doc, Options);

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, chunk =>
        {
            Assert.Equal(doc.Id, chunk.DocId);
            Assert.Equal(chunks.Count, chunk.ChunkCount);
            Assert.Equal(doc.AllowedGroups, chunk.AllowedGroups);
            Assert.StartsWith(doc.Title, chunk.EmbeddingText);
        });
        Assert.Equal(["doc-1#0", "doc-1#1"], chunks.Take(2).Select(c => c.ChunkId));
    }

    [Theory]
    [InlineData(50, 50)]
    [InlineData(50, 60)]
    [InlineData(50, -1)]
    public void Overlap_must_be_smaller_than_the_chunk(int maxWords, int overlapWords)
    {
        Assert.Throws<ArgumentException>(() =>
            Chunker.SplitText("some text", new ChunkerOptions { MaxWords = maxWords, OverlapWords = overlapWords }));
    }

    // numbered words (p0w0 p0w1 ...) so lost or duplicated words show up
    private static string Paragraphs(int count, int wordsEach) =>
        string.Join("\n\n", Enumerable.Range(0, count)
            .Select(p => string.Join(' ', Enumerable.Range(0, wordsEach).Select(w => $"p{p}w{w}"))));

    private static string[] Words(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static ContentDoc Doc(string body) => new(
        Id: "doc-1", Title: "Playbook: testing", Summary: "A test document.", Body: body,
        ContentType: "playbook", Products: ["silkhome-interior"], Industries: ["residential"],
        Personas: ["painting-contractor"], SalesStage: ["discovery"], Region: "global", Language: "en",
        Status: "approved", UpdatedAt: new DateOnly(2026, 12, 9), ViewCount: 0, ShareCount: 0,
        AllowedGroups: ["all-sales", "distributors"], Tags: ["test"]);
}
