using System.IO;
using Xunit;

namespace Wallflow.Tests;

public class MpvPlayerTests
{
    [Fact]
    public void LoadLibmpvFrom_EmptyFolder_ThrowsInsteadOfSearchingElsewhere()
    {
        // Le dossier des tests contient une vraie libmpv : une recherche hors du dossier donné
        // la trouverait et ne lèverait pas.
        var appDir = Path.Combine(Path.GetTempPath(), "WallflowTests_App_" + Guid.NewGuid());
        Directory.CreateDirectory(appDir);
        try { Assert.Throws<DllNotFoundException>(() => MpvPlayer.LoadLibmpvFrom(appDir)); }
        finally { Directory.Delete(appDir, true); }
    }
}
