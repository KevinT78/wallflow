using Xunit;

namespace Wallflow.Tests;

// HEVC et VP9 demandent les extensions vidéo du Microsoft Store : le runner GitHub Actions ne les a
// pas. Sur GitHub ces tests s'ignorent (« skipped », pas « passed ») ; sur un PC qui les a, ils tournent.
public sealed class TheoryNeedsStoreCodecsAttribute : TheoryAttribute
{
    public TheoryNeedsStoreCodecsAttribute()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
            Skip = "extensions vidéo HEVC/VP9 du Microsoft Store absentes du runner GitHub";
    }
}
