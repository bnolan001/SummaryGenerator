namespace SummaryGenerator.Models
{
    /// <summary>
    /// A generated summary for a saved <see cref="Document"/>. Summaries are append-only: every
    /// regeneration creates a new row so a document can retain a full history of past summaries.
    /// </summary>
    public class Summary
    {
        public Guid Id { get; init; } = Guid.NewGuid();

        public Guid DocumentId { get; init; }

        public required string ModelName { get; init; }

        public string? PromptProfileId { get; init; }

        public string? PromptProfileName { get; init; }

        public required string MarkdownContent { get; init; }

        public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;

        public string? OutputMarkdownPath { get; init; }
    }
}
