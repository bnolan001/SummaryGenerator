using Ganss.Xss;
using Markdig;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SummaryGenerator.Services;

namespace SummaryGenerator.Pages
{
    public class ViewMarkdownModel(IProcessingQueue processingQueue) : PageModel
    {
        private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
            .UseAdvancedExtensions()
            .DisableHtml()
            .Build();

        public string FileName { get; private set; } = string.Empty;

        public string RenderedHtml { get; private set; } = string.Empty;

        public async Task<IActionResult> OnGetAsync(Guid taskId, CancellationToken cancellationToken)
        {
            if (!processingQueue.TryGetTask(taskId, out var task) ||
                task?.Result is null ||
                !System.IO.File.Exists(task.Result.OutputMarkdownPath))
            {
                return NotFound();
            }

            FileName = UploadFileNameHelper.RemoveUploadPrefix(Path.GetFileName(task.Result.OutputMarkdownPath));
            var markdown = await System.IO.File.ReadAllTextAsync(task.Result.OutputMarkdownPath, cancellationToken);
            var sanitizer = new HtmlSanitizer();
            sanitizer.AllowedTags.Remove("img");
            RenderedHtml = sanitizer.Sanitize(Markdown.ToHtml(markdown, Pipeline));
            return Page();
        }
    }
}
