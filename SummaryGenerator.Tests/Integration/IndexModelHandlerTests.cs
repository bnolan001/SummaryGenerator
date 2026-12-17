using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SummaryGenerator.Models;
using SummaryGenerator.Pages;
using SummaryGenerator.Repositories.Documents;
using SummaryGenerator.Repositories.HuggingFace;
using SummaryGenerator.Services;
using SummaryGenerator.Tests.Support;

namespace SummaryGenerator.Tests.Integration
{
    public class IndexModelHandlerTests
    {
        [Fact]
        public async Task OnPostEnqueueAsync_ValidPdf_QueuesTaskAndRedirects()
        {
            var tempRoot = CreateTempDirectory();
            try
            {
                var queue = new InMemoryQueue();
                var promptStore = new InMemoryPromptStore();
                var pageModel = CreatePageModel(tempRoot, queue, promptStore);

                pageModel.SelectedModelName = "Llama 3.3 (8B)";
                pageModel.SelectedPromptProfileId = "pme-mid-senior";
                pageModel.UploadedPdf = CreatePdfUpload("lesson.pdf");

                var result = await pageModel.OnPostEnqueueAsync(CancellationToken.None);

                Assert.IsType<RedirectToPageResult>(result);
                Assert.Single(queue.Tasks);
                var task = queue.Tasks.Values.Single();
                Assert.Equal("Llama 3.3 (8B)", task.Model.Name);
                Assert.Equal("PME Student (Mid-Senior)", task.PromptProfileName);
                Assert.True(File.Exists(task.SourcePdfPath));
            }
            finally
            {
                Directory.Delete(tempRoot, true);
            }
        }

        [Fact]
        public async Task OnPostRegenerateFromDocumentAsync_ValidSelection_QueuesTaskAndRedirects()
        {
            var tempRoot = CreateTempDirectory();
            try
            {
                var queue = new InMemoryQueue();
                var promptStore = new InMemoryPromptStore();
                var documentRepository = new InMemoryDocumentRepository();
                var savedDocument = await documentRepository.SaveDocumentAsync(
                    "saved-lesson.pdf",
                    [1, 2, 3],
                    "Previously extracted text.",
                    []);
                var pageModel = CreatePageModel(tempRoot, queue, promptStore, documentRepository);

                pageModel.SelectedDocumentId = savedDocument.Id.ToString();
                pageModel.SelectedModelName = "Llama 3.3 (8B)";
                pageModel.SelectedPromptProfileId = "pme-mid-senior";

                var result = await pageModel.OnPostRegenerateFromDocumentAsync(CancellationToken.None);

                Assert.IsType<RedirectToPageResult>(result);
                Assert.Single(queue.Tasks);
                var task = queue.Tasks.Values.Single();
                Assert.Equal(savedDocument.Id, task.SourceDocumentId);
                Assert.Equal("Llama 3.3 (8B)", task.Model.Name);
                Assert.Equal("PME Student (Mid-Senior)", task.PromptProfileName);
            }
            finally
            {
                Directory.Delete(tempRoot, true);
            }
        }

        [Fact]
        public async Task OnPostRegenerateFromDocumentAsync_MissingDocumentSelection_ReturnsPageWithModelStateError()
        {
            var tempRoot = CreateTempDirectory();
            try
            {
                var queue = new InMemoryQueue();
                var promptStore = new InMemoryPromptStore();
                var pageModel = CreatePageModel(tempRoot, queue, promptStore);

                pageModel.SelectedDocumentId = null;
                pageModel.SelectedModelName = "Llama 3.3 (8B)";
                pageModel.SelectedPromptProfileId = "pme-mid-senior";

                var result = await pageModel.OnPostRegenerateFromDocumentAsync(CancellationToken.None);

                Assert.IsType<PageResult>(result);
                Assert.False(pageModel.ModelState.IsValid);
                Assert.True(pageModel.ModelState.ContainsKey(nameof(IndexModel.SelectedDocumentId)));
                Assert.Empty(queue.Tasks);
            }
            finally
            {
                Directory.Delete(tempRoot, true);
            }
        }

        [Fact]
        public async Task OnGetDocumentsAsync_ReturnsAllSavedDocumentsAsJson()
        {
            var tempRoot = CreateTempDirectory();
            try
            {
                var queue = new InMemoryQueue();
                var promptStore = new InMemoryPromptStore();
                var documentRepository = new InMemoryDocumentRepository();
                var savedDocument = await documentRepository.SaveDocumentAsync(
                    "newly-saved.pdf",
                    [1, 2, 3],
                    "Extracted text.",
                    []);
                var pageModel = CreatePageModel(tempRoot, queue, promptStore, documentRepository);

                var result = await pageModel.OnGetDocumentsAsync(CancellationToken.None);

                var json = Assert.IsType<JsonResult>(result);
                var rows = Assert.IsAssignableFrom<IEnumerable<object>>(json.Value).ToList();
                Assert.Single(rows);

                var row = rows[0];
                var id = row.GetType().GetProperty("Id")!.GetValue(row);
                var text = row.GetType().GetProperty("Text")!.GetValue(row);
                Assert.Equal(savedDocument.Id.ToString(), id);
                Assert.Contains("newly-saved.pdf", (string)text!);
            }
            finally
            {
                Directory.Delete(tempRoot, true);
            }
        }

        [Fact]
        public async Task OnGetDocumentsAsync_WithGuidPrefixedFileName_StripsGuidFromDisplayText()
        {
            var tempRoot = CreateTempDirectory();
            try
            {
                var queue = new InMemoryQueue();
                var promptStore = new InMemoryPromptStore();
                var documentRepository = new InMemoryDocumentRepository();
                await documentRepository.SaveDocumentAsync(
                    "3f2b9c7a1d4e4f6a8b9c0d1e2f3a4b5c-newly-saved.pdf",
                    [1, 2, 3],
                    "Extracted text.",
                    []);
                var pageModel = CreatePageModel(tempRoot, queue, promptStore, documentRepository);

                var result = await pageModel.OnGetDocumentsAsync(CancellationToken.None);

                var json = Assert.IsType<JsonResult>(result);
                var rows = Assert.IsAssignableFrom<IEnumerable<object>>(json.Value).ToList();
                var text = (string)rows[0].GetType().GetProperty("Text")!.GetValue(rows[0])!;
                Assert.Equal("newly-saved.pdf", text);
            }
            finally
            {
                Directory.Delete(tempRoot, true);
            }
        }

        [Fact]
        public void OnGetStatus_ReturnsQueuedTaskStatusPayload()
        {
            var tempRoot = CreateTempDirectory();
            try
            {
                var queue = new InMemoryQueue();
                var promptStore = new InMemoryPromptStore();
                var pageModel = CreatePageModel(tempRoot, queue, promptStore);

                var outputPath = Path.Combine(tempRoot, "Output", "doc-model.md");
                Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
                File.WriteAllText(outputPath, "# summary");

                var queuedTask = new ProcessingTask
                {
                    SourcePdfPath = "C:\\docs\\3f2b9c7a1d4e4f6a8b9c0d1e2f3a4b5c-doc.pdf",
                    Model = new ModelDetails { Name = "Llama 3.3 (8B)", Repository = "repo", FileName = "model.gguf" },
                    PromptProfileId = "pme-mid-senior",
                    PromptProfileName = "PME Student (Mid-Senior)",
                    SystemPrompt = "Prompt",
                    StartedAtUtc = DateTimeOffset.UtcNow.AddSeconds(-10),
                    CompletedAtUtc = DateTimeOffset.UtcNow,
                    Status = ProcessingTaskStatus.Completed,
                    Result = new SummaryResult
                    {
                        TaskId = Guid.NewGuid(),
                        SourcePdfPath = "C:\\docs\\doc.pdf",
                        OutputMarkdownPath = outputPath,
                        ModelName = "Llama 3.3 (8B)",
                        CompletedAtUtc = DateTimeOffset.UtcNow
                    }
                };
                queue.AddTask(queuedTask);

                var result = pageModel.OnGetStatus();

                var json = Assert.IsType<JsonResult>(result);
                var rows = Assert.IsAssignableFrom<IEnumerable<object>>(json.Value).ToList();
                Assert.Single(rows);

                var row = rows[0];
                var status = row.GetType().GetProperty("Status")!.GetValue(row);
                var modelName = row.GetType().GetProperty("ModelName")!.GetValue(row);
                var hasOutput = row.GetType().GetProperty("HasOutput")!.GetValue(row);
                var sourceFileName = row.GetType().GetProperty("SourceFileName")!.GetValue(row);
                Assert.Equal("Completed", status);
                Assert.Equal("Llama 3.3 (8B)", modelName);
                Assert.Equal(true, hasOutput);
                Assert.Equal("doc.pdf", sourceFileName);
            }
            finally
            {
                Directory.Delete(tempRoot, true);
            }
        }

        [Fact]
        public void OnGetDownload_ExistingOutput_ReturnsFile()
        {
            var tempRoot = CreateTempDirectory();
            try
            {
                var queue = new InMemoryQueue();
                var promptStore = new InMemoryPromptStore();
                var pageModel = CreatePageModel(tempRoot, queue, promptStore);

                var outputPath = Path.Combine(tempRoot, "Output", "summary.md");
                Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
                File.WriteAllText(outputPath, "# summary");

                var task = new ProcessingTask
                {
                    SourcePdfPath = "C:\\docs\\doc.pdf",
                    Model = new ModelDetails { Name = "Llama 3.3 (8B)", Repository = "repo", FileName = "model.gguf" },
                    PromptProfileId = "pme-mid-senior",
                    PromptProfileName = "PME Student (Mid-Senior)",
                    SystemPrompt = "Prompt",
                    Status = ProcessingTaskStatus.Completed,
                    Result = new SummaryResult
                    {
                        TaskId = Guid.NewGuid(),
                        SourcePdfPath = "C:\\docs\\doc.pdf",
                        OutputMarkdownPath = outputPath,
                        ModelName = "Llama 3.3 (8B)",
                        CompletedAtUtc = DateTimeOffset.UtcNow
                    }
                };
                queue.AddTask(task);

                var result = pageModel.OnGetDownload(task.Id);

                var fileResult = Assert.IsType<FileStreamResult>(result);
                Assert.Equal("text/markdown", fileResult.ContentType);
                Assert.Equal("summary.md", fileResult.FileDownloadName);
                fileResult.FileStream.Dispose();
            }
            finally
            {
                Directory.Delete(tempRoot, true);
            }
        }

        [Fact]
        public async Task ViewMarkdown_ExistingOutput_RendersSafeFormattedHtml()
        {
            var tempRoot = CreateTempDirectory();
            try
            {
                var queue = new InMemoryQueue();
                var index = CreatePageModel(tempRoot, queue, new InMemoryPromptStore());
                var outputPath = Path.Combine(tempRoot, "summary.md");
                await File.WriteAllTextAsync(outputPath, "# Summary\n\n**Important** text\n\n- First\n- Second\n\n| Term | Meaning |\n| --- | --- |\n| A | B |\n\n<script>alert(1)</script>\n\n[unsafe](javascript:alert(1))\n\n![image](https://example.com/image.png)");
                var task = new ProcessingTask
                {
                    Result = new SummaryResult { TaskId = Guid.NewGuid(), CompletedAtUtc = DateTimeOffset.UtcNow, OutputMarkdownPath = outputPath }
                };
                queue.AddTask(task);

                var redirect = Assert.IsType<RedirectToPageResult>(index.OnGetViewMarkdown(task.Id));
                Assert.Equal("/ViewMarkdown", redirect.PageName);
                Assert.Equal(task.Id, redirect.RouteValues!["taskId"]);

                var preview = new ViewMarkdownModel(queue);
                Assert.IsType<PageResult>(await preview.OnGetAsync(task.Id, CancellationToken.None));
                Assert.Equal("summary.md", preview.FileName);
                Assert.Contains("<h1", preview.RenderedHtml);
                Assert.Contains(">Summary</h1>", preview.RenderedHtml);
                Assert.Contains("<strong>Important</strong>", preview.RenderedHtml);
                Assert.Contains("<li>First</li>", preview.RenderedHtml);
                Assert.Contains("<table>", preview.RenderedHtml);
                Assert.Contains("<td>A</td>", preview.RenderedHtml);
                Assert.DoesNotContain("<script", preview.RenderedHtml, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("javascript:", preview.RenderedHtml, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("<img", preview.RenderedHtml, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                Directory.Delete(tempRoot, true);
            }
        }

        [Theory]
        [InlineData("3f2b9c7a1d4e4f6a8b9c0d1e2f3a4b5c-summary-model-20261216-120000.md", "summary-model-20261216-120000.md")]
        [InlineData("summary-model-20261216-120000.md", "summary-model-20261216-120000.md")]
        [InlineData("not-a-guid-summary.md", "not-a-guid-summary.md")]
        public async Task ViewMarkdown_DisplaysFileNameWithoutUploadPrefix(string fileName, string expectedName)
        {
            var tempRoot = CreateTempDirectory();
            try
            {
                var outputPath = Path.Combine(tempRoot, fileName);
                await File.WriteAllTextAsync(outputPath, "# Summary");
                var queue = new InMemoryQueue();
                var task = new ProcessingTask
                {
                    Result = new SummaryResult { TaskId = Guid.NewGuid(), CompletedAtUtc = DateTimeOffset.UtcNow, OutputMarkdownPath = outputPath }
                };
                queue.AddTask(task);

                var preview = new ViewMarkdownModel(queue);
                Assert.IsType<PageResult>(await preview.OnGetAsync(task.Id, CancellationToken.None));
                Assert.Equal(expectedName, preview.FileName);
                Assert.Contains(">Summary</h1>", preview.RenderedHtml);
                Assert.True(File.Exists(outputPath));
            }
            finally
            {
                Directory.Delete(tempRoot, true);
            }
        }

        [Fact]
        public async Task ViewMarkdown_MissingTaskOrOutput_ReturnsNotFound()
        {
            var tempRoot = CreateTempDirectory();
            try
            {
                var queue = new InMemoryQueue();
                var index = CreatePageModel(tempRoot, queue, new InMemoryPromptStore());
                var preview = new ViewMarkdownModel(queue);
                var missingTaskId = Guid.NewGuid();
                Assert.IsType<NotFoundResult>(index.OnGetViewMarkdown(missingTaskId));
                Assert.IsType<NotFoundResult>(await preview.OnGetAsync(missingTaskId, CancellationToken.None));

                var task = new ProcessingTask
                {
                    Result = new SummaryResult { TaskId = Guid.NewGuid(), CompletedAtUtc = DateTimeOffset.UtcNow, OutputMarkdownPath = Path.Combine(tempRoot, "missing.md") }
                };
                queue.AddTask(task);
                Assert.IsType<NotFoundResult>(index.OnGetViewMarkdown(task.Id));
                Assert.IsType<NotFoundResult>(await preview.OnGetAsync(task.Id, CancellationToken.None));
            }
            finally
            {
                Directory.Delete(tempRoot, true);
            }
        }

        [Fact]
        public async Task OnGet_MarksModelFitWithoutChangingSelection()
        {
            var tempRoot = CreateTempDirectory();
            try
            {
                // 8 GB * 40% = 3.2 GB: Phi-4 Mini (2.3 GB) fits, Llama (4.6 GB) is too large.
                var pageModel = CreatePageModel(tempRoot, new InMemoryQueue(), new InMemoryPromptStore());

                await pageModel.OnGetAsync(CancellationToken.None);

                Assert.Equal("Llama 3.3 (8B)", pageModel.SelectedModelName);
                Assert.Equal("Phi-4 Mini (3.8B)", pageModel.ModelChoices.Single(c => c.Value == "Phi-4 Mini (3.8B)").Text);
                Assert.Equal("Llama 3.3 (8B) (too large – CPU only)", pageModel.ModelChoices.Single(c => c.Value == "Llama 3.3 (8B)").Text);
                Assert.True(pageModel.ModelStatuses.Single(s => s.Name == "Phi-4 Mini (3.8B)").FitsThisPc);
                Assert.False(pageModel.ModelStatuses.Single(s => s.Name == "Llama 3.3 (8B)").FitsThisPc);
                Assert.Equal("Too large – CPU only", pageModel.TooLargeLabel);
            }
            finally
            {
                Directory.Delete(tempRoot, true);
            }
        }

        private static IndexModel CreatePageModel(
            string contentRoot,
            InMemoryQueue queue,
            InMemoryPromptStore promptStore,
            InMemoryDocumentRepository? documentRepository = null)
        {
            var modelsOptions = Options.Create(new ModelsOptions
            {
                DefaultModel = "Llama 3.3 (8B)",
                Choices =
                [
                    new ModelDetails
                    {
                        Name = "Phi-4 Mini (3.8B)",
                        Repository = "repo/phi",
                        FileName = "phi.gguf",
                        ApproxSizeGb = 2.3
                    },
                    new ModelDetails
                    {
                        Name = "Llama 3.3 (8B)",
                        Repository = "repo/llama",
                        FileName = "llama.gguf",
                        ApproxSizeGb = 4.6,
                        Default = true
                    }
                ]
            });
            var storageOptions = Options.Create(new StorageOptions
            {
                ModelsPath = "Downloads",
                OutputPath = "Output"
            });
            var uploadOptions = Options.Create(new UploadOptions
            {
                TempPath = "Uploads",
                MaxFileSizeBytes = 5 * 1024 * 1024,
                AllowedExtensions = [".pdf"]
            });
            var environment = new TestWebHostEnvironment
            {
                ContentRootPath = contentRoot
            };

            return new IndexModel(
                modelsOptions,
                storageOptions,
                uploadOptions,
                environment,
                queue,
                promptStore,
                new NoopHuggingFaceRepository(),
                documentRepository ?? new InMemoryDocumentRepository(),
                new DocumentChangeNotifier(),
                new NoopAudioGenerator(),
                new FixedHardwareProfileService(totalMemoryBytes: 8L * 1024 * 1024 * 1024),
                Options.Create(new SummarizationOptions { IntegratedGpuMaxModelPercentOfRam = 40 }),
                NullLogger<IndexModel>.Instance);
        }

        private sealed class FixedHardwareProfileService(long totalMemoryBytes) : IHardwareProfileService
        {
            public HardwarePlan GetPlan() => HardwareProfileService.ComputePlan(8, totalMemoryBytes, GpuTier.ModernIntegrated);
        }

        private static IFormFile CreatePdfUpload(string fileName)
        {
            var content = "%PDF-1.7\nSample";
            var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(content));
            return new FormFile(stream, 0, stream.Length, "UploadedPdf", fileName);
        }

        private static string CreateTempDirectory()
        {
            var path = Path.Combine(Path.GetTempPath(), $"summary-generator-tests-{Guid.NewGuid():N}");
            Directory.CreateDirectory(path);
            return path;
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
            public IReadOnlyList<string> GetAvailableVoices() => Array.Empty<string>();

            public Task<string> GenerateAudioAsync(string markdownContent, string outputPath, string? selectedVoice = null, CancellationToken cancellationToken = default)
            {
                // Optional: create an empty file to simulate generated audio output
                var dir = Path.GetDirectoryName(outputPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.WriteAllText(outputPath, string.Empty);

                return Task.FromResult(outputPath);
            }
        }

        private sealed class InMemoryDocumentRepository : IDocumentRepository
        {
            private readonly List<Document> _documents = [];
            private readonly List<Summary> _summaries = [];

            public Task<Document> SaveDocumentAsync(
                string fileName,
                byte[] pdfBytes,
                string extractedText,
                IReadOnlyList<string> chunkTexts,
                CancellationToken cancellationToken = default)
            {
                var document = new Document
                {
                    FileName = fileName,
                    PdfBytes = pdfBytes,
                    ExtractedText = extractedText
                };
                _documents.Add(document);
                return Task.FromResult(document);
            }

            public Task<IReadOnlyList<DocumentListItem>> GetAllDocumentsAsync(CancellationToken cancellationToken = default)
            {
                IReadOnlyList<DocumentListItem> items = _documents
                    .Select(document => new DocumentListItem
                    {
                        Id = document.Id,
                        FileName = document.FileName,
                        UploadedAtUtc = document.UploadedAtUtc
                    })
                    .ToList();
                return Task.FromResult(items);
            }

            public Task<Document?> GetDocumentAsync(Guid documentId, CancellationToken cancellationToken = default)
            {
                return Task.FromResult(_documents.FirstOrDefault(document => document.Id == documentId));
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
                _summaries.Add(summary);
                return Task.FromResult(summary);
            }

            public Task<IReadOnlyList<Summary>> GetSummariesForDocumentAsync(Guid documentId, CancellationToken cancellationToken = default)
            {
                IReadOnlyList<Summary> items = _summaries.Where(summary => summary.DocumentId == documentId).ToList();
                return Task.FromResult(items);
            }
        }

        private sealed class InMemoryPromptStore : IPromptProfileStore
        {
            private readonly List<PromptProfile> _profiles =
            [
                new PromptProfile
                {
                    Id = "pme-mid-senior",
                    Name = "PME Student (Mid-Senior)",
                    Prompt = "Prompt",
                    IsBuiltIn = true
                }
            ];

            public string DefaultProfileId => "pme-mid-senior";

            public IReadOnlyList<PromptProfile> GetAll() => _profiles;

            public PromptProfile? GetById(string profileId)
            {
                return _profiles.FirstOrDefault(profile => string.Equals(profile.Id, profileId, StringComparison.OrdinalIgnoreCase));
            }

            public PromptProfile SaveCustom(string name, string prompt)
            {
                var profile = new PromptProfile
                {
                    Id = "custom-profile",
                    Name = name,
                    Prompt = prompt,
                    IsBuiltIn = false
                };
                _profiles.Add(profile);
                return profile;
            }
        }

        private sealed class InMemoryQueue : IProcessingQueue
        {
            public Dictionary<Guid, ProcessingTask> Tasks { get; } = new Dictionary<Guid, ProcessingTask>();

            public ProcessingTask Enqueue(string sourcePdfPath, ModelDetails model, PromptProfile promptProfile)
            {
                var task = new ProcessingTask
                {
                    SourcePdfPath = sourcePdfPath,
                    Model = model,
                    PromptProfileId = promptProfile.Id,
                    PromptProfileName = promptProfile.Name,
                    SystemPrompt = promptProfile.Prompt
                };
                Tasks[task.Id] = task;
                return task;
            }

            // Implemented to satisfy IProcessingQueue
            public ProcessingTask EnqueueAudio(string sourceMarkdownPath, string? selectedVoice = null)
            {
                var task = new ProcessingTask
                {
                    SourceMarkdownPath = sourceMarkdownPath,
                    SelectedVoice = selectedVoice
                };
                Tasks[task.Id] = task;
                return task;
            }

            // Implemented to satisfy IProcessingQueue
            public ProcessingTask EnqueueAudioFromSummary(Guid summaryTaskId, string? selectedVoice = null)
            {
                var task = new ProcessingTask
                {
                    // Link to the originating summary task id could be set in a real implementation.
                    SelectedVoice = selectedVoice
                };
                Tasks[task.Id] = task;
                return task;
            }

            // Implemented to satisfy IProcessingQueue
            public ProcessingTask EnqueueFromDocument(Guid documentId, ModelDetails model, PromptProfile promptProfile)
            {
                var task = new ProcessingTask
                {
                    SourceDocumentId = documentId,
                    Model = model,
                    PromptProfileId = promptProfile.Id,
                    PromptProfileName = promptProfile.Name,
                    SystemPrompt = promptProfile.Prompt
                };
                Tasks[task.Id] = task;
                return task;
            }

            public bool TryGetTask(Guid taskId, out ProcessingTask? task)
            {
                var found = Tasks.TryGetValue(taskId, out var localTask);
                task = localTask;
                return found;
            }

            public IReadOnlyCollection<ProcessingTask> GetAllTasks()
            {
                return Tasks.Values.ToList();
            }

            public void AddTask(ProcessingTask task)
            {
                Tasks[task.Id] = task;
            }
        }
    }
}
