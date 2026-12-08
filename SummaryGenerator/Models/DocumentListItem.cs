namespace SummaryGenerator.Models
{
    /// <summary>
    /// Lightweight projection of a saved <see cref="Document"/> used to populate the document
    /// selection dropdown without loading PDF bytes or extracted text.
    /// </summary>
    public class DocumentListItem
    {
        public required Guid Id { get; init; }

        public required string FileName { get; init; }

        public required DateTimeOffset UploadedAtUtc { get; init; }
    }
}
