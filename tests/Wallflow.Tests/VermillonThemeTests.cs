using System.Windows;
using System.Windows.Media;
using Xunit;

namespace Wallflow.Tests;

// Le thème Vermillon est chargé par MainWindow depuis Resources/Vermillon.xaml : une police
// introuvable n'y lève rien, WPF se rabat en silence sur la police système. Ce test lit la
// police réellement résolue (coût mesuré : chargement XAML, ~0,3 s).
public class VermillonThemeTests
{
    [Fact]
    public void TitleFont_ResolvesToEmbeddedShipporiMincho()
    {
        string? family = null;
        Exception? error = null;
        // Les objets du dictionnaire (brushes, effets) exigent un thread STA.
        var sta = new Thread(() =>
        {
            try
            {
                // Le constructeur statique d'Application enregistre pack:// et les ressources de l'app.
                System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(Application).TypeHandle);
                var dict = new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/wallflow;component/Resources/Vermillon.xaml"),
                };
                var font = (FontFamily)dict["VermillonTitleFont"];
                var typeface = font.GetTypefaces().First();
                if (typeface.TryGetGlyphTypeface(out var glyphs))
                    family = glyphs.FamilyNames.Values.FirstOrDefault();
            }
            catch (Exception ex) { error = ex; }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();

        Assert.Null(error);
        Assert.Equal("Shippori Mincho", family);
    }
}
