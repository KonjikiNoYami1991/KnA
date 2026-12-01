namespace KnA.Core.Tests;

/// <summary>Downloads from GitHub: which failures are tried again.</summary>
public sealed class DownloadRetryTests
{
    [Theory]
    [InlineData(618, true)]   // GitHub: the signed asset link expired on the way ("jwt:expired")
    [InlineData(503, true)]
    [InlineData(429, true)]
    [InlineData(408, true)]
    [InlineData(404, false)]
    [InlineData(403, false)]
    public void Transient_failures_are_tried_again(int code, bool again) =>
        Assert.Equal(again, KnA.Core.Tools.GitHubReleases.Transient((System.Net.HttpStatusCode)code));
}
