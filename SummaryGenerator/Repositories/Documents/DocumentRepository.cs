using Microsoft.EntityFrameworkCore;
using SummaryGenerator.Data;
using SummaryGenerator.Models;

namespace SummaryGenerator.Repositories.Documents
{
    /// <summary>
    /// EF Core-backed document/chunk/summary persistence. Uses <see cref="IDbContextFactory{TContext}"/>
    /// so it can be safely consumed from both scoped page handlers and the singleton background queue.
    /// </summary>
    public class DocumentRepository(IDbContextFactory<SummaryGeneratorDbContext> contextFactory) : IDocumentRepository
    {
        public async Task<Document> SaveDocumentAsync(
            string fileName,
            byte[] pdfBytes,
            string extractedText,
            IReadOnlyList<string> chunkTexts,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(fileName))
            {
                throw new ArgumentException("File name is required.", nameof(fileName));
            }
            if (pdfBytes is null || pdfBytes.Length == 0)
            {
                throw new ArgumentException("PDF bytes are required.", nameof(pdfBytes));
            }
            if (string.IsNullOrWhiteSpace(extractedText))
            {
                throw new ArgumentException("Extracted text is required.", nameof(extractedText));
            }

            var document = new Document
            {
                FileName = fileName,
                PdfBytes = pdfBytes,
                ExtractedText = extractedText
            };

            for (var i = 0; i < chunkTexts.Count; i++)
            {
                document.Chunks.Add(new DocumentChunk
                {
                    DocumentId = document.Id,
                    ChunkIndex = i,
                    Text = chunkTexts[i],
                    TokenCount = chunkTexts[i].Length
                });
            }

            await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken);
            dbContext.Documents.Add(document);
            await dbContext.SaveChangesAsync(cancellationToken);

            return document;
        }

        public async Task<IReadOnlyList<DocumentListItem>> GetAllDocumentsAsync(CancellationToken cancellationToken = default)
        {
            await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken);

            // SQLite cannot translate ORDER BY over DateTimeOffset server-side, so sort client-side after materializing.
            var documents = await dbContext.Documents
                .Select(document => new DocumentListItem
                {
                    Id = document.Id,
                    FileName = document.FileName,
                    UploadedAtUtc = document.UploadedAtUtc
                })
                .ToListAsync(cancellationToken);

            return documents
                .OrderByDescending(document => document.UploadedAtUtc)
                .ToList();
        }

        public async Task<Document?> GetDocumentAsync(Guid documentId, CancellationToken cancellationToken = default)
        {
            await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken);
            return await dbContext.Documents
                .AsNoTracking()
                .FirstOrDefaultAsync(document => document.Id == documentId, cancellationToken);
        }

        public async Task<Summary> SaveSummaryAsync(
            Guid documentId,
            string modelName,
            string? promptProfileId,
            string? promptProfileName,
            string markdownContent,
            string? outputMarkdownPath,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(modelName))
            {
                throw new ArgumentException("Model name is required.", nameof(modelName));
            }
            if (string.IsNullOrWhiteSpace(markdownContent))
            {
                throw new ArgumentException("Markdown content is required.", nameof(markdownContent));
            }

            var summary = new Summary
            {
                DocumentId = documentId,
                ModelName = modelName,
                PromptProfileId = promptProfileId,
                PromptProfileName = promptProfileName,
                MarkdownContent = markdownContent,
                OutputMarkdownPath = outputMarkdownPath
            };

            await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken);
            dbContext.Summaries.Add(summary);
            await dbContext.SaveChangesAsync(cancellationToken);

            return summary;
        }

        public async Task<IReadOnlyList<Summary>> GetSummariesForDocumentAsync(Guid documentId, CancellationToken cancellationToken = default)
        {
            await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken);

            // SQLite cannot translate ORDER BY over DateTimeOffset server-side, so sort client-side after materializing.
            var summaries = await dbContext.Summaries
                .AsNoTracking()
                .Where(summary => summary.DocumentId == documentId)
                .ToListAsync(cancellationToken);

            return summaries
                .OrderByDescending(summary => summary.CreatedAtUtc)
                .ToList();
        }
    }
}
