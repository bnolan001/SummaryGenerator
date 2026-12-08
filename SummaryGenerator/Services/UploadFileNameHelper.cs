using System.Text.RegularExpressions;

namespace SummaryGenerator.Services
{
    /// <summary>
    /// Strips the internal upload-collision GUID prefix (e.g. "3f2b9c7a1d4e4f6ab8c9d0e1f2a3b4c5-")
    /// that is added to uploaded file names before they are written to temp storage, so the
    /// original file name can be shown to users without the unique id.
    /// </summary>
    public static partial class UploadFileNameHelper
    {
        public static string RemoveUploadPrefix(string? fileName)
        {
            if (string.IsNullOrEmpty(fileName))
            {
                return fileName ?? string.Empty;
            }

            return UploadPrefixRegex().Replace(fileName, string.Empty, 1);
        }

        [GeneratedRegex("^[0-9a-fA-F]{32}-")]
        private static partial Regex UploadPrefixRegex();
    }
}
