using Microsoft.EntityFrameworkCore;
using SummaryGenerator.Models;

namespace SummaryGenerator.Data
{
    public class SummaryGeneratorDbContext(DbContextOptions<SummaryGeneratorDbContext> options) : DbContext(options)
    {
        public DbSet<Document> Documents => Set<Document>();

        public DbSet<DocumentChunk> DocumentChunks => Set<DocumentChunk>();

        public DbSet<Summary> Summaries => Set<Summary>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Document>(entity =>
            {
                entity.HasKey(document => document.Id);
                entity.Property(document => document.FileName).IsRequired();
                entity.Property(document => document.ExtractedText).IsRequired();
                entity.Property(document => document.PdfBytes).IsRequired();

                entity.HasMany(document => document.Chunks)
                    .WithOne()
                    .HasForeignKey(chunk => chunk.DocumentId)
                    .OnDelete(DeleteBehavior.Cascade);

                entity.HasMany(document => document.Summaries)
                    .WithOne()
                    .HasForeignKey(summary => summary.DocumentId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<DocumentChunk>(entity =>
            {
                entity.HasKey(chunk => chunk.Id);
                entity.Property(chunk => chunk.Text).IsRequired();
                entity.HasIndex(chunk => new { chunk.DocumentId, chunk.ChunkIndex });
            });

            modelBuilder.Entity<Summary>(entity =>
            {
                entity.HasKey(summary => summary.Id);
                entity.Property(summary => summary.ModelName).IsRequired();
                entity.Property(summary => summary.MarkdownContent).IsRequired();
                entity.HasIndex(summary => summary.DocumentId);
            });
        }
    }
}
