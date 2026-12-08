using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SummaryGenerator.Models;
using SummaryGenerator.Repositories.Documents;
using SummaryGenerator.Repositories.HuggingFace;
using SummaryGenerator.Services;
using SummaryGenerator.Tests.Support;

namespace SummaryGenerator.Tests.Integration
{
    public class QueueProcessorRegenerateFromDocumentTests
    {
        [Fact]
        public async Task EnqueueFromDocument_SkipsPdfExtractionAndPersistsSummary()
        {
            var tempRoot = CreateTempDirectory();
            try
            {
                var model = new ModelDetails { Name = "Test Model", Repository = "repo", FileName = "model.gguf" };
                var promptProfile = new PromptProfile { Id = "profile-1", Name = "Profile One", Prompt = "Summarize:" };

                var modelsRoot = Path.Combine(tempRoot, "Downloads");
                Directory.CreateDirectory(modelsRoot);
                File.WriteAllText(Path.Combine(modelsRoot, model.FileName), "fake-model-bytes");

                var documentRepository = new RecordingDocumentRepository();
                var existingDocument = new Document
                {
                    FileName = "saved-lesson.pdf",
                    PdfBytes = [1, 2, 3],
                    ExtractedText = "Previously stored extracted text."
                };
                documentRepository.Seed(existingDocument);

                var pdfTextExtractor = new ThrowingPdfTextExtractor();
                var summarizer = new RecordingSummarizer();

                var processor = new QueueProcessor(
                    pdfTextExtractor,
                    summarizer,
                    new PassthroughMarkdownWriter(),
                    new NoopHuggingFaceRepository(),
                    documentRepository,
                    new DocumentChangeNotifier(),
                    new TestWebHostEnvironment { ContentRootPath = tempRoot },
                    new NoopAudioGenerator(),
                    Options.Create(new StorageOptions { ModelsPath = "Downloads", OutputPath = "Output" }),
                    Options.Create(new QueueOptions { MaxQueuedTasks = 25, WorkerCount = 1 }),
                    NullLogger<QueueProcessor>.Instance);

                using var cts = new CancellationTokenSource();
                await processor.StartAsync(cts.Token);
                try
                {
                    var task = processor.EnqueueFromDocument(existingDocument.Id, model, promptProfile);

                    var completed = await WaitForCompletionAsync(processor, task.Id, TimeSpan.FromSeconds(5));

                    Assert.True(completed);
                    Assert.False(pdfTextExtractor.WasCalled);
                    Assert.Equal("Previously stored extracted text.", summarizer.ReceivedDocumentText);
                    Assert.Single(documentRepository.SavedSummaries);
                    Assert.Equal(existingDocument.Id, documentRepository.SavedSummaries[0].DocumentId);
                    Assert.Equal("Test Model", documentRepository.SavedSummaries[0].ModelName);
                }
                finally
                {
                    await processor.StopAsync(CancellationToken.None);
                }
            }
            finally
            {
                Directory.Delete(tempRoot, true);
            }
        }

        [Fact]
        public async Task EnqueueFreshUpload_NotifiesDocumentChangeImmediatelyAfterStorage_BeforeSummarizationFinishes()
        {
            var tempRoot = CreateTempDirectory();
            try
            {
                var model = new ModelDetails { Name = "Test Model", Repository = "repo", FileName = "model.gguf" };
                var promptProfile = new PromptProfile { Id = "profile-1", Name = "Profile One", Prompt = "Summarize:" };

                var modelsRoot = Path.Combine(tempRoot, "Downloads");
                Directory.CreateDirectory(modelsRoot);
                File.WriteAllText(Path.Combine(modelsRoot, model.FileName), "fake-model-bytes");

                var sourcePdfPath = Path.Combine(tempRoot, "upload.pdf");
                File.WriteAllBytes(sourcePdfPath, [1, 2, 3, 4]);

                var documentRepository = new RecordingDocumentRepository();
                var pdfTextExtractor = new FakePdfTextExtractor("Freshly extracted text.");

                // Blocks until the test explicitly completes it, so the notification can be observed
                // while summarization is still in flight -- proving the push happens right after
                // extraction/database storage, not only once the whole task finishes.
                var summarizer = new BlockingSummarizer();
                var notifier = new DocumentChangeNotifier();
                var notifierReader = notifier.Subscribe();

                var processor = new QueueProcessor(
                    pdfTextExtractor,
                    summarizer,
                    new PassthroughMarkdownWriter(),
                    new NoopHuggingFaceRepository(),
                    documentRepository,
                    notifier,
                    new TestWebHostEnvironment { ContentRootPath = tempRoot },
                    new NoopAudioGenerator(),
                    Options.Create(new StorageOptions { ModelsPath = "Downloads", OutputPath = "Output" }),
                    Options.Create(new QueueOptions { MaxQueuedTasks = 25, WorkerCount = 1 }),
                    NullLogger<QueueProcessor>.Instance);

                using var cts = new CancellationTokenSource();
                await processor.StartAsync(cts.Token);
                try
                {
                    var task = processor.Enqueue(sourcePdfPath, model, promptProfile);

                    using var notifyTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    var notifiedDocument = await notifierReader.ReadAsync(notifyTimeout.Token);

                    Assert.Equal("upload.pdf", notifiedDocument.FileName);
                    Assert.NotEqual(ProcessingTaskStatus.Completed, task.Status);
                    Assert.Null(task.Result);

                    summarizer.Complete("# summary");

                    var completed = await WaitForCompletionAsync(processor, task.Id, TimeSpan.FromSeconds(5));
                    Assert.True(completed);
                }
                finally
                {
                    await processor.StopAsync(CancellationToken.None);
                }
            }
            finally
            {
                Directory.Delete(tempRoot, true);
            }
        }

        [Fact]
        public async Task EnqueueFreshUpload_WithGuidPrefixedTempFileName_StripsPrefixBeforeSavingDocument()
        {
            var tempRoot = CreateTempDirectory();
            try
            {
                var model = new ModelDetails { Name = "Test Model", Repository = "repo", FileName = "model.gguf" };
                var promptProfile = new PromptProfile { Id = "profile-1", Name = "Profile One", Prompt = "Summarize:" };

                var modelsRoot = Path.Combine(tempRoot, "Downloads");
                Directory.CreateDirectory(modelsRoot);
                File.WriteAllText(Path.Combine(modelsRoot, model.FileName), "fake-model-bytes");

                // Mirrors the collision-avoidance naming the upload handler applies before
                // temp-storage: "{32 hex chars}-{original file name}".
                var sourcePdfPath = Path.Combine(tempRoot, "3f2b9c7a1d4e4f6a8b9c0d1e2f3a4b5c-upload.pdf");
                File.WriteAllBytes(sourcePdfPath, [1, 2, 3, 4]);

                var documentRepository = new RecordingDocumentRepository();
                var pdfTextExtractor = new FakePdfTextExtractor("Freshly extracted text.");
                var summarizer = new RecordingSummarizer();
                var notifier = new DocumentChangeNotifier();
                var notifierReader = notifier.Subscribe();

                var processor = new QueueProcessor(
                    pdfTextExtractor,
                    summarizer,
                    new PassthroughMarkdownWriter(),
                    new NoopHuggingFaceRepository(),
                    documentRepository,
                    notifier,
                    new TestWebHostEnvironment { ContentRootPath = tempRoot },
                    new NoopAudioGenerator(),
                    Options.Create(new StorageOptions { ModelsPath = "Downloads", OutputPath = "Output" }),
                    Options.Create(new QueueOptions { MaxQueuedTasks = 25, WorkerCount = 1 }),
                    NullLogger<QueueProcessor>.Instance);

                using var cts = new CancellationTokenSource();
                await processor.StartAsync(cts.Token);
                try
                {
                    var task = processor.Enqueue(sourcePdfPath, model, promptProfile);

                    using var notifyTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    var notifiedDocument = await notifierReader.ReadAsync(notifyTimeout.Token);

                    Assert.Equal("upload.pdf", notifiedDocument.FileName);

                    var completed = await WaitForCompletionAsync(processor, task.Id, TimeSpan.FromSeconds(5));
                    Assert.True(completed);
                    Assert.Single(documentRepository.SavedDocuments);
                    Assert.Equal("upload.pdf", documentRepository.SavedDocuments[0].FileName);
                }
                finally
                {
                    await processor.StopAsync(CancellationToken.None);
                }
            }
            finally
            {
                Directory.Delete(tempRoot, true);
            }
        }

        private static async Task<bool> WaitForCompletionAsync(QueueProcessor processor, Guid taskId, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                if (processor.TryGetTask(taskId, out var task) &&
                    task!.Status is ProcessingTaskStatus.Completed or ProcessingTaskStatus.Failed)
                {
                    return task.Status == ProcessingTaskStatus.Completed;
                }

                await Task.Delay(25);
            }

            return false;
        }

        private static string CreateTempDirectory()
        {
            var path = Path.Combine(Path.GetTempPath(), $"queue-processor-tests-{Guid.NewGuid():N}");
            Directory.CreateDirectory(path);
            return path;
        }

        private sealed class ThrowingPdfTextExtractor : IPdfTextExtractor
        {
            public bool WasCalled { get; private set; }

            public Task<string> ExtractTextAsync(string pdfPath, CancellationToken cancellationToken = default)
            {
                WasCalled = true;
                throw new InvalidOperationException("PDF extraction should not run when regenerating from a saved document.");
            }
        }

        private sealed class FakePdfTextExtractor(string text) : IPdfTextExtractor
        {
            public Task<string> ExtractTextAsync(string pdfPath, CancellationToken cancellationToken = default) =>
                Task.FromResult(text);
        }

        private sealed class RecordingSummarizer : ILlamaSharpSummarizer
        {
            public string? ReceivedDocumentText { get; private set; }

            public Task<string> SummarizeAsync(
                string documentText,
                string modelPath,
                ModelDetails modelDetails,
                string systemPrompt,
                CancellationToken cancellationToken = default)
            {
                ReceivedDocumentText = documentText;
                return Task.FromResult("# Regenerated summary");
            }
        }

        private sealed class BlockingSummarizer : ILlamaSharpSummarizer
        {
            private readonly TaskCompletionSource<string> _completionSource =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            public void Complete(string markdown) => _completionSource.TrySetResult(markdown);

            public Task<string> SummarizeAsync(
                string documentText,
                string modelPath,
                ModelDetails modelDetails,
                string systemPrompt,
                CancellationToken cancellationToken = default) =>
                _completionSource.Task;
        }

        private sealed class PassthroughMarkdownWriter : IMarkdownOutputWriter
        {
            public Task<string> WriteAsync(
                string sourcePdfPath,
                string modelName,
                string markdownContent,
                CancellationToken cancellationToken = default)
            {
                return Task.FromResult(Path.Combine(Path.GetTempPath(), "regenerated-summary.md"));
            }
        }

        private sealed class NoopHuggingFaceRepository : IHuggingFaceRepository
        {
            public Task<ModelDownloadResult> DownloadModelAsync(string repository, string fileName, string destinationPath, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
            {
                return Task.FromResult(ModelDownloadResult.Success(destinationPath, 0));
            }
        }

        private sealed class NoopAudioGenerator : IAudioGenerator
        {
            public IReadOnlyList<string> GetAvailableVoices() => [];

            public Task<string> GenerateAudioAsync(string markdownContent, string outputPath, string? selectedVoice = null, CancellationToken cancellationToken = default)
            {
                return Task.FromResult(outputPath);
            }
        }

        private sealed class RecordingDocumentRepository : IDocumentRepository
        {
            private readonly Dictionary<Guid, Document> _documents = [];
            public List<Summary> SavedSummaries { get; } = [];
            public List<Document> SavedDocuments { get; } = [];

            public void Seed(Document document) => _documents[document.Id] = document;

            public Task<Document> SaveDocumentAsync(
                string fileName,
                byte[] pdfBytes,
                string extractedText,
                IReadOnlyList<string> chunkTexts,
                CancellationToken cancellationToken = default)
            {
                var document = new Document { FileName = fileName, PdfBytes = pdfBytes, ExtractedText = extractedText };
                _documents[document.Id] = document;
                SavedDocuments.Add(document);
                return Task.FromResult(document);
            }

            public Task<IReadOnlyList<DocumentListItem>> GetAllDocumentsAsync(CancellationToken cancellationToken = default)
            {
                IReadOnlyList<DocumentListItem> items = _documents.Values
                    .Select(d => new DocumentListItem { Id = d.Id, FileName = d.FileName, UploadedAtUtc = d.UploadedAtUtc })
                    .ToList();
                return Task.FromResult(items);
            }

            public Task<Document?> GetDocumentAsync(Guid documentId, CancellationToken cancellationToken = default)
            {
                _documents.TryGetValue(documentId, out var document);
                return Task.FromResult(document);
            }

            public Task<Summary> SaveSummaryAsync(
                Guid documentId,
                string modelName,
                string? promptProfileId,
                string? promptProfileName,
                string markdownContent,
                string? outputMarkdownPath,
                CancellationToken cancellationToken = default)
            {
                var summary = new Summary
                {
                    DocumentId = documentId,
                    ModelName = modelName,
                    PromptProfileId = promptProfileId,
                    PromptProfileName = promptProfileName,
                    MarkdownContent = markdownContent,
                    OutputMarkdownPath = outputMarkdownPath
                };
                SavedSummaries.Add(summary);
                return Task.FromResult(summary);
            }

            public Task<IReadOnlyList<Summary>> GetSummariesForDocumentAsync(Guid documentId, CancellationToken cancellationToken = default)
            {
                IReadOnlyList<Summary> items = SavedSummaries.Where(s => s.DocumentId == documentId).ToList();
                return Task.FromResult(items);
            }
        }
    }
}
