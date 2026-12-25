using TELAS.Core.EnvironmentConfig;
using Xunit;

namespace TELAS.Core.Tests;

public class SystemPathManagerTests
{
    [Fact]
    public void MergePathEntries_DeduplicatesCaseInsensitivelyAndNormalizesTrailingSlash()
    {
        string existing = @"C:\Windows\System32;C:\Program Files\nodejs\;C:\Tools\ffmpeg\bin";
        var (merged, added) = SystemPathManager.MergePathEntries(
            existing,
            [
                @"c:\program files\nodejs",
                @"C:\Tools\ffmpeg\bin\",
                @"C:\Program Files\Git\cmd"
            ]);

        Assert.Single(added);
        Assert.Equal(@"C:\Program Files\Git\cmd", added[0]);
        Assert.Contains(@"C:\Program Files\Git\cmd", merged);
        Assert.Equal(4, merged.Split(';').Length);
    }

    [Fact]
    public void MergePathEntries_HandlesEmptyExistingPath()
    {
        var (merged, added) = SystemPathManager.MergePathEntries(null, [@"C:\Tools\bin", ""]);
        Assert.Single(added);
        Assert.Equal(@"C:\Tools\bin", merged);
    }
}
