namespace SummaryGenerator.Models
{
    /// <summary>
    /// A saved source document: the original PDF bytes plus its extracted text, stored so a new
    /// summary can be generated later without re-uploading or re-extracting the PDF.
    /// </summary>
    public class Document
    {
        public Guid Id { get; init; } = Guid.NewGuid();

        public required string FileName { get; init; }

        public DateTimeOffset UploadedAtUtc { get; init; } = DateTimeOffset.UtcNow;

        public required byte[] PdfBytes { get; init; }

        public required string ExtractedText { get; init; }

        public List<DocumentChunk> Chunks { get; init; } = [];

        public List<Summary> Summaries { get; init; } = [];
    }
}
