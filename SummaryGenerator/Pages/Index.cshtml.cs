using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Options;
using SummaryGenerator.Models;
using SummaryGenerator.Repositories.Documents;
using SummaryGenerator.Repositories.HuggingFace;
using SummaryGenerator.Services;
using System.Text.Json;

namespace SummaryGenerator.Pages
{
    public class IndexModel : PageModel
    {
        private readonly ModelsOptions _modelsOptions;
        private readonly StorageOptions _storageOptions;
        private readonly UploadOptions _uploadOptions;
        private readonly IWebHostEnvironment _environment;
        private readonly IProcessingQueue _processingQueue;
        private readonly IPromptProfileStore _promptProfileStore;
        private readonly IHuggingFaceRepository _huggingFaceRepository;
        private readonly IDocumentRepository _documentRepository;
        private readonly IDocumentChangeNotifier _documentChangeNotifier;
        private readonly IAudioGenerator _audioGenerator;
        private readonly IHardwareProfileService _hardwareProfileService;
        private readonly SummarizationOptions _summarizationOptions;
        private readonly ILogger<IndexModel> _logger;

        public IndexModel(
            IOptions<ModelsOptions> modelsOptions,
            IOptions<StorageOptions> storageOptions,
            IOptions<UploadOptions> uploadOptions,
            IWebHostEnvironment environment,
            IProcessingQueue processingQueue,
            IPromptProfileStore promptProfileStore,
            IHuggingFaceRepository huggingFaceRepository,
            IDocumentRepository documentRepository,
            IDocumentChangeNotifier documentChangeNotifier,
            IAudioGenerator audioGenerator,
            IHardwareProfileService hardwareProfileService,
            IOptions<SummarizationOptions> summarizationOptions,
            ILogger<IndexModel> logger)
        {
            _modelsOptions = modelsOptions.Value;
            _storageOptions = storageOptions.Value;
            _uploadOptions = uploadOptions.Value;
            _environment = environment;
            _processingQueue = processingQueue;
            _promptProfileStore = promptProfileStore;
            _huggingFaceRepository = huggingFaceRepository;
            _documentRepository = documentRepository;
            _documentChangeNotifier = documentChangeNotifier;
            _audioGenerator = audioGenerator;
            _hardwareProfileService = hardwareProfileService;
            _summarizationOptions = summarizationOptions.Value;
            _logger = logger;
        }

        [BindProperty]
        public string SelectedModelName { get; set; } = string.Empty;

        [BindProperty]
        public string SelectedPromptProfileId { get; set; } = string.Empty;

        [BindProperty]
        public string? CustomPromptName { get; set; }

        [BindProperty]
        public string? CustomPromptText { get; set; }

        [BindProperty]
        public IFormFile? UploadedPdf { get; set; }

        [BindProperty]
        public IFormFile? UploadedMd { get; set; }

        [BindProperty]
        public string? SelectedDocumentId { get; set; }

        public List<SelectListItem> ModelChoices { get; private set; } = [];

        public List<SelectListItem> PromptChoices { get; private set; } = [];

        public List<SelectListItem> VoiceChoices { get; private set; } = [];

        public List<SelectListItem> DocumentChoices { get; private set; } = [];

        [BindProperty]
        public string? SelectedVoice { get; set; }

        public List<TaskSummaryViewModel> TaskSummaries { get; private set; } = [];

        public List<ModelDownloadStatusViewModel> ModelStatuses { get; private set; } = [];

        public string TooLargeLabel { get; private set; } = string.Empty;

        [TempData]
        public string? StatusMessage { get; set; }

        [TempData]
        public string? ErrorMessage { get; set; }

        public async Task OnGetAsync(CancellationToken cancellationToken)
        {
            await LoadPageDataAsync(cancellationToken);
        }

        public async Task<IActionResult> OnPostEnqueueAsync(CancellationToken cancellationToken)
        {
            await LoadPageDataAsync(cancellationToken);
            var model = ResolveModel(SelectedModelName);
            PromptProfile? selectedPromptProfile = null;

            if (!string.IsNullOrWhiteSpace(CustomPromptText))
            {
                if (string.IsNullOrWhiteSpace(CustomPromptName))
                {
                    ModelState.AddModelError(nameof(CustomPromptName), "Provide a name to save the custom prompt.");
                }
                else
                {
                    try
                    {
                        selectedPromptProfile = _promptProfileStore.SaveCustom(CustomPromptName, CustomPromptText);
                        SelectedPromptProfileId = selectedPromptProfile.Id;
                    }
                    catch (Exception ex) when (ex is ArgumentException or IOException)
                    {
                        _logger.LogError(ex, "Failed to save custom prompt profile {PromptName}.", CustomPromptName);
                        ModelState.AddModelError(nameof(CustomPromptText), $"Failed to save custom prompt: {ex.Message}");
                    }
                }
            }

            selectedPromptProfile ??= _promptProfileStore.GetById(SelectedPromptProfileId);
            if (selectedPromptProfile is null)
            {
                ModelState.AddModelError(nameof(SelectedPromptProfileId), "Select a valid summary persona or prompt.");
            }

            if (model is null)
            {
                ModelState.AddModelError(nameof(SelectedModelName), "Select a valid model.");
            }

            if (UploadedPdf is null || UploadedPdf.Length == 0)
            {
                ModelState.AddModelError(nameof(UploadedPdf), "Select a PDF file to upload.");
            }
            else if (UploadedPdf.Length > _uploadOptions.MaxFileSizeBytes)
            {
                ModelState.AddModelError(
                    nameof(UploadedPdf),
                    $"File exceeds max size of {_uploadOptions.MaxFileSizeBytes / (1024 * 1024)} MB.");
            }
            else if (!IsAllowedExtension(UploadedPdf.FileName))
            {
                ModelState.AddModelError(nameof(UploadedPdf), "Only PDF files are allowed.");
            }
            else if (!await HasPdfSignatureAsync(UploadedPdf, cancellationToken))
            {
                ModelState.AddModelError(nameof(UploadedPdf), "Uploaded file does not appear to be a valid PDF.");
            }

            if (!ModelState.IsValid || model is null || UploadedPdf is null || selectedPromptProfile is null)
            {
                return Page();
            }

            var uploadsRoot = ResolveStorageRoot(_uploadOptions.TempPath);
            Directory.CreateDirectory(uploadsRoot);

            var fileName = $"{Guid.NewGuid():N}-{Path.GetFileName(UploadedPdf.FileName)}";
            var uploadedPdfPath = Path.Combine(uploadsRoot, fileName);

            try
            {
                await using (var stream = new FileStream(uploadedPdfPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    await UploadedPdf.CopyToAsync(stream, cancellationToken);
                }

                var task = _processingQueue.Enqueue(uploadedPdfPath, model, selectedPromptProfile);
                StatusMessage = $"Queued file '{UploadedPdf.FileName}' with task ID {task.Id} using prompt '{selectedPromptProfile.Name}'.";
                _logger.LogInformation("Queued PDF upload {FileName} as task {TaskId}.", UploadedPdf.FileName, task.Id);
                return RedirectToPage();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to queue uploaded file {FileName}.", UploadedPdf.FileName);

                if (System.IO.File.Exists(uploadedPdfPath))
                {
                    try
                    {
                        System.IO.File.Delete(uploadedPdfPath);
                    }
                    catch (Exception cleanupEx)
                    {
                        _logger.LogWarning(cleanupEx, "Failed to cleanup upload file {UploadPath}.", uploadedPdfPath);
                    }
                }

                ErrorMessage = $"Failed to queue file '{UploadedPdf.FileName}': {ex.Message}";
                return RedirectToPage();
            }
        }

        public async Task<IActionResult> OnPostDownloadModelAsync(string? modelName, CancellationToken cancellationToken)
        {
            await LoadPageDataAsync(cancellationToken);
            var resolvedModelName = string.IsNullOrWhiteSpace(modelName) ? SelectedModelName : modelName;
            var model = ResolveModel(resolvedModelName);
            if (model is null)
            {
                ModelState.AddModelError(nameof(SelectedModelName), "Select a valid model.");
                return Page();
            }

            var modelPath = GetModelPath(model);
            if (System.IO.File.Exists(modelPath))
            {
                StatusMessage = $"Model '{model.Name}' is already downloaded and will be reused.";
                return RedirectToPage();
            }

            ModelDownloadResult result;
            try
            {
                result = await _huggingFaceRepository.DownloadModelAsync(
                    model.Repository,
                    model.FileName,
                    modelPath,
                    progress: null,
                    cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Model download request failed for {ModelName}.", model.Name);
                ErrorMessage = $"Model download failed for '{model.Name}': {ex.Message}";
                return RedirectToPage();
            }

            if (!result.Succeeded)
            {
                _logger.LogWarning(
                    "Model download failed for {ModelName}: {ErrorMessage}",
                    model.Name,
                    result.ErrorMessage);
                ErrorMessage = result.ErrorMessage ?? "Model download failed.";
                return RedirectToPage();
            }

            StatusMessage = $"Downloaded model '{model.Name}'.";
            _logger.LogInformation("Model {ModelName} downloaded to {ModelPath}.", model.Name, modelPath);
            return RedirectToPage();
        }

        public async Task<IActionResult> OnPostRegenerateFromDocumentAsync(CancellationToken cancellationToken)
        {
            await LoadPageDataAsync(cancellationToken);
            var model = ResolveModel(SelectedModelName);
            var selectedPromptProfile = _promptProfileStore.GetById(SelectedPromptProfileId);

            if (!Guid.TryParse(SelectedDocumentId, out var documentId))
            {
                ModelState.AddModelError(nameof(SelectedDocumentId), "Select a saved document.");
            }

            if (model is null)
            {
                ModelState.AddModelError(nameof(SelectedModelName), "Select a valid model.");
            }

            if (selectedPromptProfile is null)
            {
                ModelState.AddModelError(nameof(SelectedPromptProfileId), "Select a valid summary persona or prompt.");
            }

            if (!ModelState.IsValid || model is null || selectedPromptProfile is null)
            {
                return Page();
            }

            try
            {
                var task = _processingQueue.EnqueueFromDocument(documentId, model, selectedPromptProfile);
                StatusMessage = $"Queued a new summary for saved document with task ID {task.Id} using prompt '{selectedPromptProfile.Name}'.";
                _logger.LogInformation("Queued regenerate task {TaskId} for document {DocumentId}.", task.Id, documentId);
                return RedirectToPage();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to queue regenerate task for document {DocumentId}.", documentId);
                ErrorMessage = $"Failed to queue summary generation: {ex.Message}";
                return RedirectToPage();
            }
        }

        public async Task<IActionResult> OnPostEnqueueAudioAsync(CancellationToken cancellationToken)
        {
            await LoadPageDataAsync(cancellationToken);

            if (UploadedMd is null || UploadedMd.Length == 0)
            {
                ModelState.AddModelError(nameof(UploadedMd), "Select a markdown file to upload.");
                return Page();
            }

            var uploadsRoot = ResolveStorageRoot(_uploadOptions.TempPath);
            Directory.CreateDirectory(uploadsRoot);

            var fileName = $"{Guid.NewGuid():N}-{Path.GetFileName(UploadedMd.FileName)}";
            var uploadedMdPath = Path.Combine(uploadsRoot, fileName);

            try
            {
                await using (var stream = new FileStream(uploadedMdPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    await UploadedMd.CopyToAsync(stream, cancellationToken);
                }

                var task = _processingQueue.EnqueueAudio(uploadedMdPath, SelectedVoice);
                StatusMessage = $"Queued markdown file '{UploadedMd.FileName}' for audio generation with task ID {task.Id}.";
                _logger.LogInformation("Queued markdown upload {FileName} for audio as task {TaskId}.", UploadedMd.FileName, task.Id);
                return RedirectToPage();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to queue uploaded markdown file {FileName}.", UploadedMd.FileName);
                ErrorMessage = $"Failed to queue file '{UploadedMd.FileName}': {ex.Message}";
                return RedirectToPage();
            }
        }

        public IActionResult OnPostGenerateAudioFromSummary(Guid taskId, string? selectedVoice)
        {
            try
            {
                var task = _processingQueue.EnqueueAudioFromSummary(taskId, selectedVoice);
                StatusMessage = $"Queued audio generation from summary task {taskId} as new task {task.Id}.";
                return RedirectToPage();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to queue audio from summary {TaskId}.", taskId);
                ErrorMessage = $"Failed to queue audio generation: {ex.Message}";
                return RedirectToPage();
            }
        }

        public IActionResult OnGetDownloadAudio(Guid taskId)
        {
            if (!_processingQueue.TryGetTask(taskId, out var task) ||
                task?.Result is null ||
                !System.IO.File.Exists(task.Result.OutputAudioPath))
            {
                return NotFound();
            }

            var fileName = Path.GetFileName(task.Result.OutputAudioPath);
            var stream = new FileStream(task.Result.OutputAudioPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            return File(stream, "audio/wav", fileName);
        }

        public async Task<IActionResult> OnGetDocumentsAsync(CancellationToken cancellationToken)
        {
            var documents = await _documentRepository.GetAllDocumentsAsync(cancellationToken);
            var payload = documents.Select(document => new
            {
                Id = document.Id.ToString(),
                Text = UploadFileNameHelper.RemoveUploadPrefix(document.FileName)
            });

            return new JsonResult(payload);
        }

        /// <summary>
        /// Server-Sent Events stream that pushes a newly saved document to connected clients the
        /// instant it is persisted (i.e. immediately after extraction/database storage), so the
        /// saved-document dropdown can update without waiting on a page refresh or a timed poll.
        /// </summary>
        public async Task<IActionResult> OnGetDocumentEventsAsync(CancellationToken cancellationToken)
        {
            Response.Headers.ContentType = "text/event-stream";
            Response.Headers.CacheControl = "no-cache";
            Response.Headers["X-Accel-Buffering"] = "no";

            var reader = _documentChangeNotifier.Subscribe();
            try
            {
                // Flush immediately so the client's EventSource connection opens without delay.
                await Response.WriteAsync(": connected\n\n", cancellationToken);
                await Response.Body.FlushAsync(cancellationToken);

                while (await reader.WaitToReadAsync(cancellationToken))
                {
                    while (reader.TryRead(out var document))
                    {
                        var payload = JsonSerializer.Serialize(new
                        {
                            id = document.Id.ToString(),
                            text = UploadFileNameHelper.RemoveUploadPrefix(document.FileName)
                        });

                        await Response.WriteAsync($"data: {payload}\n\n", cancellationToken);
                        await Response.Body.FlushAsync(cancellationToken);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Client navigated away or disconnected; nothing further to send.
            }
            finally
            {
                _documentChangeNotifier.Unsubscribe(reader);
            }

            return new EmptyResult();
        }

        public IActionResult OnGetStatus()
        {
            var statuses = _processingQueue.GetAllTasks()
                .Select(task => new
                {
                    task.Id,
                    task.TaskType,
                    SourcePdfPath = task.SourcePdfPath ?? task.SourceMarkdownPath,
                    SourceFileName = UploadFileNameHelper.RemoveUploadPrefix(
                        Path.GetFileName(task.SourcePdfPath ?? task.SourceMarkdownPath ?? string.Empty)),
                    ModelName = task.Model?.Name ?? "-",
                    PromptProfileName = task.PromptProfileName ?? "-",
                    Status = task.Status.ToString(),
                    task.CreatedAtUtc,
                    task.StartedAtUtc,
                    task.CompletedAtUtc,
                    ElapsedSeconds = CalculateElapsedSeconds(task.StartedAtUtc, task.CompletedAtUtc),
                    task.ErrorMessage,
                    HasOutput = task.Result is not null && !string.IsNullOrWhiteSpace(task.Result.OutputMarkdownPath) && System.IO.File.Exists(task.Result.OutputMarkdownPath),
                    HasAudioOutput = task.Result is not null && !string.IsNullOrWhiteSpace(task.Result.OutputAudioPath) && System.IO.File.Exists(task.Result.OutputAudioPath)
                });

            return new JsonResult(statuses);
        }

        public IActionResult OnGetDownload(Guid taskId)
        {
            if (!_processingQueue.TryGetTask(taskId, out var task) ||
                task?.Result is null ||
                !System.IO.File.Exists(task.Result.OutputMarkdownPath))
            {
                return NotFound();
            }

            var fileName = Path.GetFileName(task.Result.OutputMarkdownPath);
            var stream = new FileStream(task.Result.OutputMarkdownPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            return File(stream, "text/markdown", fileName);
        }

        public IActionResult OnGetViewMarkdown(Guid taskId)
        {
            if (!_processingQueue.TryGetTask(taskId, out var task) ||
                task?.Result is null ||
                !System.IO.File.Exists(task.Result.OutputMarkdownPath))
            {
                return NotFound();
            }

            var markdown = System.IO.File.ReadAllText(task.Result.OutputMarkdownPath);
            return Content(markdown, "text/markdown");
        }

        private List<ModelDetails> GetModels()
        {
            return _modelsOptions.Choices ?? new List<ModelDetails>();
        }

        private async Task LoadPageDataAsync(CancellationToken cancellationToken)
        {
            var models = GetModels();
            var resolvedDefaultModelName = models.FirstOrDefault(model => model.Default)?.Name
                ?? models.FirstOrDefault(model =>
                    string.Equals(model.Name, _modelsOptions.DefaultModel, StringComparison.OrdinalIgnoreCase))
                ?.Name;
            var hasValidSelection = models.Any(model =>
                string.Equals(model.Name, SelectedModelName, StringComparison.OrdinalIgnoreCase));

            if (!hasValidSelection)
            {
                SelectedModelName = resolvedDefaultModelName
                    ?? models.FirstOrDefault()?.Name
                    ?? string.Empty;
            }
            if (string.IsNullOrWhiteSpace(SelectedPromptProfileId))
            {
                SelectedPromptProfileId = _promptProfileStore.DefaultProfileId;
            }

            var plan = _hardwareProfileService.GetPlan();
            var maxModelPercentOfRam = _summarizationOptions.IntegratedGpuMaxModelPercentOfRam;
            TooLargeLabel = ModelFit.TooLargeLabel(plan.GpuTier);

            ModelChoices = models
                .Select(model => new SelectListItem
                {
                    Text = ModelFit.FitsThisPc(model, plan.TotalMemoryBytes, maxModelPercentOfRam) == false
                        ? $"{model.Name} ({char.ToLowerInvariant(TooLargeLabel[0])}{TooLargeLabel[1..]})"
                        : model.Name,
                    Value = model.Name,
                    Selected = string.Equals(model.Name, SelectedModelName, StringComparison.OrdinalIgnoreCase)
                })
                .ToList();

            PromptChoices = _promptProfileStore.GetAll()
                .Select(promptProfile => new SelectListItem
                {
                    Text = promptProfile.IsBuiltIn ? $"{promptProfile.Name} (Built-in)" : $"{promptProfile.Name} (Custom)",
                    Value = promptProfile.Id,
                    Selected = string.Equals(promptProfile.Id, SelectedPromptProfileId, StringComparison.OrdinalIgnoreCase)
                })
                .ToList();

            var voices = _audioGenerator.GetAvailableVoices();
            if (!voices.Any(v => string.Equals(v, SelectedVoice, StringComparison.OrdinalIgnoreCase)))
            {
                SelectedVoice = voices.FirstOrDefault();
            }

            VoiceChoices = voices.Select(voice => new SelectListItem
            {
                Text = voice,
                Value = voice,
                Selected = string.Equals(voice, SelectedVoice, StringComparison.OrdinalIgnoreCase)
            }).ToList();

            var documents = await _documentRepository.GetAllDocumentsAsync(cancellationToken);
            var hasValidDocumentSelection = documents.Any(document =>
                string.Equals(document.Id.ToString(), SelectedDocumentId, StringComparison.OrdinalIgnoreCase));
            if (!hasValidDocumentSelection)
            {
                SelectedDocumentId = documents.FirstOrDefault()?.Id.ToString();
            }

            DocumentChoices = documents
                .Select(document => new SelectListItem
                {
                    Text = UploadFileNameHelper.RemoveUploadPrefix(document.FileName),
                    Value = document.Id.ToString(),
                    Selected = string.Equals(document.Id.ToString(), SelectedDocumentId, StringComparison.OrdinalIgnoreCase)
                })
                .ToList();

            ModelStatuses = models
                .Select(model =>
                {
                    var modelPath = GetModelPath(model);
                    var exists = System.IO.File.Exists(modelPath);
                    long? sizeBytes = null;

                    if (exists)
                    {
                        sizeBytes = new FileInfo(modelPath).Length;
                    }

                    return new ModelDownloadStatusViewModel
                    {
                        Name = model.Name,
                        Repository = model.Repository,
                        FileName = model.FileName,
                        IsDownloaded = exists,
                        FitsThisPc = ModelFit.FitsThisPc(model, plan.TotalMemoryBytes, maxModelPercentOfRam),
                        LocalPath = modelPath,
                        SizeBytes = sizeBytes
                    };
                })
                .ToList();

            TaskSummaries = _processingQueue.GetAllTasks()
                .Select(task => new TaskSummaryViewModel
                {
                    Id = task.Id,
                    TaskType = task.TaskType,
                    SourceFileName = UploadFileNameHelper.RemoveUploadPrefix(
                        Path.GetFileName(task.SourcePdfPath ?? task.SourceMarkdownPath ?? string.Empty)),
                    ModelName = task.Model?.Name ?? "-",
                    PromptProfileName = task.PromptProfileName ?? "-",
                    Status = task.Status.ToString(),
                    CreatedAtUtc = task.CreatedAtUtc,
                    StartedAtUtc = task.StartedAtUtc,
                    CompletedAtUtc = task.CompletedAtUtc,
                    ElapsedSeconds = CalculateElapsedSeconds(task.StartedAtUtc, task.CompletedAtUtc),
                    ErrorMessage = task.ErrorMessage,
                    HasOutput = task.Result is not null && !string.IsNullOrWhiteSpace(task.Result.OutputMarkdownPath) && System.IO.File.Exists(task.Result.OutputMarkdownPath),
                    HasAudioOutput = task.Result is not null && !string.IsNullOrWhiteSpace(task.Result.OutputAudioPath) && System.IO.File.Exists(task.Result.OutputAudioPath)
                })
                .ToList();
        }

        private ModelDetails? ResolveModel(string modelName) =>
            GetModels().FirstOrDefault(model =>
                string.Equals(model.Name, modelName, StringComparison.Ordinal));

        private string ResolveStorageRoot(string configuredPath)
        {
            if (Path.IsPathRooted(configuredPath))
            {
                return configuredPath;
            }

            return Path.Combine(_environment.ContentRootPath, configuredPath);
        }

        private string GetModelPath(ModelDetails model) =>
            Path.Combine(ResolveStorageRoot(_storageOptions.ModelsPath), model.FileName);

        private bool IsAllowedExtension(string fileName)
        {
            var extension = Path.GetExtension(fileName);
            return _uploadOptions.AllowedExtensions.Any(
                allowed => string.Equals(allowed, extension, StringComparison.OrdinalIgnoreCase));
        }

        private static async Task<bool> HasPdfSignatureAsync(IFormFile file, CancellationToken cancellationToken)
        {
            await using var stream = file.OpenReadStream();
            var header = new byte[5];
            var read = await stream.ReadAsync(header.AsMemory(0, header.Length), cancellationToken);
            if (read < 5)
            {
                return false;
            }

            return header[0] == '%' &&
                   header[1] == 'P' &&
                   header[2] == 'D' &&
                   header[3] == 'F' &&
                   header[4] == '-';
        }

        private static long? CalculateElapsedSeconds(DateTimeOffset? startedAtUtc, DateTimeOffset? completedAtUtc)
        {
            if (!startedAtUtc.HasValue)
            {
                return null;
            }

            var end = completedAtUtc ?? DateTimeOffset.UtcNow;
            var elapsed = end - startedAtUtc.Value;
            return elapsed.TotalSeconds < 0 ? 0 : (long)elapsed.TotalSeconds;
        }

        public class TaskSummaryViewModel
        {
            public required Guid Id { get; init; }

            public required string SourceFileName { get; init; }

            public required string ModelName { get; init; }

            public required string PromptProfileName { get; init; }

            public required string Status { get; init; }

            public ProcessingTaskType TaskType { get; init; }

            public DateTimeOffset CreatedAtUtc { get; init; }

            public DateTimeOffset? StartedAtUtc { get; init; }

            public DateTimeOffset? CompletedAtUtc { get; init; }

            public long? ElapsedSeconds { get; init; }

            public string? ErrorMessage { get; init; }

            public bool HasOutput { get; init; }

            public bool HasAudioOutput { get; init; }
        }

        public class ModelDownloadStatusViewModel
        {
            public required string Name { get; init; }

            public required string Repository { get; init; }

            public required string FileName { get; init; }

            public required bool IsDownloaded { get; init; }

            /// <summary>True = fits comfortably, false = too large, null = size unknown.</summary>
            public bool? FitsThisPc { get; init; }

            public required string LocalPath { get; init; }

            public long? SizeBytes { get; init; }
        }
    }
}
