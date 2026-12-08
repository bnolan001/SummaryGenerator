using SummaryGenerator.Services;

namespace SummaryGenerator.Tests.Services
{
    public class UploadFileNameHelperTests
    {
        [Theory]
        [InlineData("3f2b9c7a1d4e4f6a8b9c0d1e2f3a4b5c-lesson.pdf", "lesson.pdf")]
        [InlineData("ABCDEF0123456789abcdef0123456789-Leadership Notes.pdf", "Leadership Notes.pdf")]
        public void RemoveUploadPrefix_StripsExactGuidPrefix(string input, string expected)
        {
            var result = UploadFileNameHelper.RemoveUploadPrefix(input);

            Assert.Equal(expected, result);
        }

        [Theory]
        [InlineData("lesson.pdf")]
        [InlineData("2024-annual-report.pdf")]
        [InlineData("not-quite-a-guid-but-close-enough.pdf")]
        [InlineData("3f2b9c7a1d4e4f6a8b9c0d1e2f3a4b5-lesson.pdf")]
        public void RemoveUploadPrefix_LeavesOrdinaryFileNamesUnchanged(string input)
        {
            var result = UploadFileNameHelper.RemoveUploadPrefix(input);

            Assert.Equal(input, result);
        }

        [Fact]
        public void RemoveUploadPrefix_NullOrEmpty_ReturnsEmptyString()
        {
            Assert.Equal(string.Empty, UploadFileNameHelper.RemoveUploadPrefix(null));
            Assert.Equal(string.Empty, UploadFileNameHelper.RemoveUploadPrefix(string.Empty));
        }
    }
}
