namespace SummaryGenerator.Models
{
    /// <summary>
    /// A stored, ordered slice of a <see cref="Document"/>'s extracted text. Persisted for record-keeping;
    /// summary regeneration uses the document's full <see cref="Document.ExtractedText"/> directly, the same
    /// way the existing upload pipeline summarizes freshly extracted PDF text.
    /// </summary>
    public class DocumentChunk
    {
        public Guid Id { get; init; } = Guid.NewGuid();

        public Guid DocumentId { get; init; }

        public int ChunkIndex { get; init; }

        public required string Text { get; init; }

        public int TokenCount { get; init; }
    }
}
