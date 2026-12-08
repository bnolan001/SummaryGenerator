namespace SummaryGenerator.Models
{
    public class ProcessingTask
    {
        public Guid Id { get; init; } = Guid.NewGuid();

        public ProcessingTaskType TaskType { get; init; } = ProcessingTaskType.Summary;

        public string? SourcePdfPath { get; init; }

        public string? SourceMarkdownPath { get; init; }

        public string? SelectedVoice { get; init; }

        /// <summary>
        /// When summarizing from a saved document, the id of the stored <see cref="Document"/>. For a
        /// fresh PDF upload this starts null and is set once the extracted text is persisted, so the
        /// completed summary can always be linked back to a document.
        /// </summary>
        public Guid? SourceDocumentId { get; set; }

        public ModelDetails? Model { get; init; }

        public string? PromptProfileId { get; init; }

        public string? PromptProfileName { get; init; }

        public string? SystemPrompt { get; init; }

        public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;

        public DateTimeOffset? StartedAtUtc { get; set; }

        public DateTimeOffset? CompletedAtUtc { get; set; }

        public ProcessingTaskStatus Status { get; set; } = ProcessingTaskStatus.Queued;

        public string? ErrorMessage { get; set; }

        public SummaryResult? Result { get; set; }
    }
}
