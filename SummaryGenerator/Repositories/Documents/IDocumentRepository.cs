using SummaryGenerator.Models;

namespace SummaryGenerator.Repositories.Documents
{
    public interface IDocumentRepository
    {
        Task<Document> SaveDocumentAsync(
            string fileName,
            byte[] pdfBytes,
            string extractedText,
            IReadOnlyList<string> chunkTexts,
            CancellationToken cancellationToken = default);

        Task<IReadOnlyList<DocumentListItem>> GetAllDocumentsAsync(CancellationToken cancellationToken = default);

        Task<Document?> GetDocumentAsync(Guid documentId, CancellationToken cancellationToken = default);

        Task<Summary> SaveSummaryAsync(
            Guid documentId,
            string modelName,
            string? promptProfileId,
            string? promptProfileName,
            string markdownContent,
            string? outputMarkdownPath,
            CancellationToken cancellationToken = default);

        Task<IReadOnlyList<Summary>> GetSummariesForDocumentAsync(Guid documentId, CancellationToken cancellationToken = default);
    }
}
