using System.IO;
using Xunit;

namespace Wallflow.Tests;

// 27 appelants dépendent du contrat de CreateTempMedia sans qu'aucun test ne le vérifie
// directement — ce test verrouille ce contrat pour que toute régression casse ici, pas
// en cascade dans les tests d'AppService.
public class TestIsolationTests
{
    [Fact]
    public void CreateTempMedia_ReturnsRealFileWithGivenExtension()
    {
        using var iso = new TestIsolation();

        var path = iso.CreateTempMedia(".mp4");

        Assert.EndsWith(".mp4", path);
        Assert.True(File.Exists(path));
        Assert.StartsWith(Settings.DirOverride!, path);
    }

    [Fact]
    public void CreateTempMedia_CalledTwice_ReturnsDistinctPaths()
    {
        using var iso = new TestIsolation();

        var a = iso.CreateTempMedia(".jpg");
        var b = iso.CreateTempMedia(".jpg");

        Assert.NotEqual(a, b);
    }
}
