namespace SummaryGenerator.Models
{
    public class DatabaseOptions
    {
        public const string SectionName = "Database";

        /// <summary>Path to the SQLite database file. Relative paths are resolved against the content root.</summary>
        public string SqlitePath { get; set; } = "App_Data/summarygenerator.db";
    }
}
