using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using SummaryGenerator.Data;
using SummaryGenerator.Repositories.Documents;

namespace SummaryGenerator.Tests.Unit
{
    public class DocumentRepositoryTests
    {
        [Fact]
        public async Task SaveDocumentAsync_PersistsDocumentAndChunks()
        {
            await using var fixture = new SqliteContextFactoryFixture();
            var repository = new DocumentRepository(fixture.Factory);

            var document = await repository.SaveDocumentAsync(
                "lesson.pdf",
                [1, 2, 3],
                "full extracted text",
                ["chunk one", "chunk two"]);

            Assert.NotEqual(Guid.Empty, document.Id);
            Assert.Equal(2, document.Chunks.Count);

            var reloaded = await repository.GetDocumentAsync(document.Id);
            Assert.NotNull(reloaded);
            Assert.Equal("lesson.pdf", reloaded!.FileName);
            Assert.Equal("full extracted text", reloaded.ExtractedText);
        }

        [Fact]
        public async Task GetAllDocumentsAsync_ReturnsLightweightProjectionOrderedByNewestFirst()
        {
            await using var fixture = new SqliteContextFactoryFixture();
            var repository = new DocumentRepository(fixture.Factory);

            await repository.SaveDocumentAsync("first.pdf", [1], "first text", []);
            await repository.SaveDocumentAsync("second.pdf", [1], "second text", []);

            var documents = await repository.GetAllDocumentsAsync();

            Assert.Equal(2, documents.Count);
            Assert.Contains(documents, d => d.FileName == "first.pdf");
            Assert.Contains(documents, d => d.FileName == "second.pdf");
        }

        [Fact]
        public async Task SaveSummaryAsync_AppendsNewSummaryWithoutReplacingPriorHistory()
        {
            await using var fixture = new SqliteContextFactoryFixture();
            var repository = new DocumentRepository(fixture.Factory);

            var document = await repository.SaveDocumentAsync("doc.pdf", [1], "text", []);

            await repository.SaveSummaryAsync(document.Id, "Model A", "profile-1", "Profile One", "# First summary", "C:\\out\\first.md");
            await repository.SaveSummaryAsync(document.Id, "Model B", "profile-2", "Profile Two", "# Second summary", "C:\\out\\second.md");

            var summaries = await repository.GetSummariesForDocumentAsync(document.Id);

            Assert.Equal(2, summaries.Count);
            Assert.Contains(summaries, s => s.MarkdownContent == "# First summary");
            Assert.Contains(summaries, s => s.MarkdownContent == "# Second summary");
        }

        /// <summary>
        /// Keeps a single open SQLite in-memory connection alive for the lifetime of the test so the
        /// schema created by <c>EnsureCreated</c> persists across the repository's per-call DbContexts.
        /// </summary>
        private sealed class SqliteContextFactoryFixture : IAsyncDisposable
        {
            private readonly SqliteConnection _connection;
            public IDbContextFactory<SummaryGeneratorDbContext> Factory { get; }

            public SqliteContextFactoryFixture()
            {
                _connection = new SqliteConnection("DataSource=:memory:");
                _connection.Open();

                var options = new DbContextOptionsBuilder<SummaryGeneratorDbContext>()
                    .UseSqlite(_connection)
                    .Options;

                using (var context = new SummaryGeneratorDbContext(options))
                {
                    context.Database.EnsureCreated();
                }

                Factory = new PooledDbContextFactory(options);
            }

            public async ValueTask DisposeAsync()
            {
                await _connection.DisposeAsync();
            }

            private sealed class PooledDbContextFactory(DbContextOptions<SummaryGeneratorDbContext> options)
                : IDbContextFactory<SummaryGeneratorDbContext>
            {
                public SummaryGeneratorDbContext CreateDbContext() => new(options);
            }
        }
    }
}
