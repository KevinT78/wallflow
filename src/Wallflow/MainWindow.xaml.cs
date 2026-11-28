using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;
using MenuItem = System.Windows.Controls.MenuItem;
using TextBlock = System.Windows.Controls.TextBlock;
using Image = System.Windows.Controls.Image;

namespace Wallflow;

public partial class MainWindow : Wpf.Ui.Controls.FluentWindow
{
    private const string AccentKey = "VermillonAccentBrush";

    private readonly AppService _service;
    private bool _refreshing;
    private string? _gridKey;

    public MainWindow(AppService service)
    {
        _service = service;
        InitializeComponent();

        FitCover.Checked += OnVideoFitChanged;
        FitFit.Checked += OnVideoFitChanged;
        FitFill.Checked += OnVideoFitChanged;
        Speed05.Checked += OnSpeedChanged;
        Speed10.Checked += OnSpeedChanged;
        Speed15.Checked += OnSpeedChanged;
        Speed20.Checked += OnSpeedChanged;
        LoopToggle.Click += OnLoopToggle;
        AutoStartToggle.Click += OnAutoStartToggle;
        AutoPauseToggle.Click += OnAutoPauseToggle;

        _service.StateChanged += () => Dispatcher.Invoke(RefreshUi);
        // L'erreur de lecture arrive sur la thread d'événements mpv → marshaling vers le thread UI.
        _service.PlaybackError += message => Dispatcher.BeginInvoke(() => ShowError(message));
        _service.SettingsSaveFailed += () => Dispatcher.BeginInvoke(() => ShowError(
            "Ce réglage sera perdu au prochain démarrage (settings.json inaccessible, voir le journal).",
            "Réglage non enregistré"));
        RefreshUi();
    }

    private void RefreshUi()
    {
        _refreshing = true;

        PlayPauseIcon.Symbol = _service.ManualPause ? SymbolRegular.Play24 : SymbolRegular.Pause24;

        AutoStartToggle.IsChecked = _service.Settings.AutoStart;
        AutoPauseToggle.IsChecked = _service.Settings.AutoPauseEnabled;
        LoopToggle.IsChecked = _service.Settings.Loop;
        switch (_service.Settings.VideoFit)
        {
            case "cover": FitCover.IsChecked = true; break;
            case "fit": FitFit.IsChecked = true; break;
            case "fill": FitFill.IsChecked = true; break;
        }
        switch (SpeedPaliers.Nearest(_service.Settings.Speed))
        {
            case 0.5: Speed05.IsChecked = true; break;
            case 1.0: Speed10.IsChecked = true; break;
            case 1.5: Speed15.IsChecked = true; break;
            case 2.0: Speed20.IsChecked = true; break;
        }

        _refreshing = false;

        RefreshGrid();
    }

    // La grille (et le décodage des vignettes via l'API shell) ne se reconstruit que si la liste
    // des récents ou le wallpaper actif a bougé — pas à chaque StateChanged (ex. toggle pause/vitesse).
    private void RefreshGrid()
    {
        // Clé calculée sur les récents BRUTS (zéro I/O) : _service.Recents fait un File.Exists par
        // entrée (potentiellement un UNC/NAS éteint → gel jusqu'au timeout SMB), et cette méthode
        // tourne à chaque StateChanged (toggle pause/vitesse/fit/loop), pas seulement au vrai
        // changement de grille. Le filtrage réel n'a lieu que si la clé a effectivement bougé.
        var key = AppService.GridKey(_service.Settings.Recents, _service.ActiveWallpaper);
        if (key == _gridKey) return;
        _gridKey = key;

        var recents = _service.Recents;
        RecentsList.Items.Clear();
        RecentsList.Items.Add(BuildPlusTile(empty: recents.Count == 0));
        foreach (var path in recents)
        {
            var isActive = string.Equals(path, _service.ActiveWallpaper, StringComparison.OrdinalIgnoreCase);
            RecentsList.Items.Add(BuildRecentTile(path, isActive));
        }
    }

    // Tuile « + » en tête de grille — même format que les vignettes ; résout aussi l'état vide.
    private Button BuildPlusTile(bool empty)
    {
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        stack.Children.Add(new SymbolIcon { Symbol = SymbolRegular.Add24, FontSize = 28, HorizontalAlignment = HorizontalAlignment.Center });
        if (empty)
            stack.Children.Add(new TextBlock
            {
                Text = "Dépose un fichier ou clique",
                Opacity = 0.7, FontSize = 12, Margin = new Thickness(0, 6, 0, 0),
                TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
            });

        var button = new Button
        {
            Margin = new Thickness(0, 0, 8, 8),
            Padding = new Thickness(3),
            ToolTip = "Parcourir",
            Content = new Grid { Width = 160, Height = 90, Children = { stack } },
        };
        button.Click += OnBrowse;
        return button;
    }

    private Button BuildRecentTile(string path, bool isActive)
    {
        var visual = new Grid { Width = 160, Height = 90, ClipToBounds = true };
        visual.Children.Add(BuildThumb(path));
        if (isActive)
        {
            var badge = new Border
            {
                Margin = new Thickness(4),
                Padding = new Thickness(6, 2, 6, 2),
                CornerRadius = new CornerRadius(0),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock { Text = "Actif", FontSize = 11, Foreground = Brushes.White },
            };
            badge.SetResourceReference(Border.BackgroundProperty, AccentKey);
            visual.Children.Add(badge);
        }

        var button = new Button
        {
            Margin = new Thickness(0, 0, 8, 8),
            Padding = new Thickness(3),
            ToolTip = path,
            Content = visual,
            BorderThickness = new Thickness(isActive ? 2 : 1),
        };
        if (isActive)
            button.SetResourceReference(Control.BorderBrushProperty, AccentKey);
        button.Click += (_, _) => TryApply(path);
        button.ContextMenu = BuildRecentMenu(path);
        return button;
    }

    // Placeholder (nom du fichier) affiché immédiatement, décodage shell sur le thread pool,
    // remplacement à l'arrivée : l'ouverture ne bloque plus sur IShellItemImageFactory
    // (plusieurs centaines de ms par fichier jamais miniaturisé par l'Explorateur).
    // Si la grille est reconstruite entre-temps, le host capturé est détaché — écrire dedans
    // est un no-op inoffensif. Échec de décodage : le placeholder reste, comme avant.
    private FrameworkElement BuildThumb(string path)
    {
        var host = new Grid();
        host.Children.Add(new TextBlock
        {
            Text = Path.GetFileName(path),
            TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Center, Margin = new Thickness(4),
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
        });
        Task.Run(() =>
        {
            if (Thumbnail.For(path) is { } bitmap) // Freeze() dans Thumbnail.For → transférable entre threads
                Dispatcher.BeginInvoke(() =>
                {
                    host.Children.Clear();
                    host.Children.Add(new Image { Source = bitmap, Stretch = Stretch.UniformToFill });
                });
        });
        return host;
    }

    private ContextMenu BuildRecentMenu(string path)
    {
        var remove = new MenuItem { Header = "Retirer des récents" };
        remove.Click += (_, _) => _service.RemoveFromRecents(path);
        var open = new MenuItem { Header = "Ouvrir l'emplacement du fichier" };
        open.Click += (_, _) => OpenLocation(path);
        return new ContextMenu { Items = { remove, open } };
    }

    private static void OpenLocation(string path)
    {
        if (File.Exists(path))
            // Chemin absolu : « explorer.exe » seul serait d'abord cherché dans le dossier de l'exe
            // (docs/securite-a-implementer.md §2). Chaîne et pas ArgumentList, par exception : explorer
            // ne comprend pas "/select,C:\a b\c" (ouvre Documents, vérifié le 2026-11-28) et exige
            // /select,"chemin". Sans risque d'injection : Windows interdit " dans un nom de fichier.
            Process.Start(new ProcessStartInfo(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                $"/select,\"{path}\""));
    }

    private void TryApply(string path)
    {
        if (!_service.Apply(path))
            ShowError("Format non supporté ou fichier introuvable");
    }

    private void ShowError(string message, string title = "Impossible d'appliquer")
    {
        new Snackbar(SnackbarHost)
        {
            Title = title,
            Content = message,
            Appearance = ControlAppearance.Danger,
            Timeout = TimeSpan.FromSeconds(4),
        }.Show();
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
            TryApply(files[0]);
    }

    private void OnDragEnter(object sender, DragEventArgs e)
    {
        var ok = e.Data.GetDataPresent(DataFormats.FileDrop);
        DropOverlay.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDragLeave(object sender, DragEventArgs e) =>
        DropOverlay.Visibility = Visibility.Collapsed;

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Médias|" + string.Join(";", AppService.SupportedExtensions.Select(x => "*" + x)),
        };
        if (dialog.ShowDialog() == true)
            TryApply(dialog.FileName);
    }

    private void OnSettingsButtonClick(object sender, RoutedEventArgs e) => SettingsFlyout.Show();

    private void OnVideoFitChanged(object sender, RoutedEventArgs e)
    {
        if (_refreshing) return;
        if (FitCover.IsChecked == true) _service.Settings.VideoFit = "cover";
        else if (FitFit.IsChecked == true) _service.Settings.VideoFit = "fit";
        else if (FitFill.IsChecked == true) _service.Settings.VideoFit = "fill";
        _service.ApplyPlaybackSettings();
    }

    private void OnSpeedChanged(object sender, RoutedEventArgs e)
    {
        if (_refreshing) return;
        _service.Settings.Speed = sender switch
        {
            _ when sender == Speed05 => 0.5,
            _ when sender == Speed10 => 1.0,
            _ when sender == Speed15 => 1.5,
            _ => 2.0,
        };
        _service.ApplyPlaybackSettings();
    }

    private void OnLoopToggle(object sender, RoutedEventArgs e)
    {
        _service.Settings.Loop = LoopToggle.IsChecked == true;
        _service.ApplyPlaybackSettings();
    }

    private void OnPauseToggle(object sender, RoutedEventArgs e) =>
        _service.ManualPause = !_service.ManualPause;

    private void OnAutoStartToggle(object sender, RoutedEventArgs e) =>
        _service.SetAutoStart(AutoStartToggle.IsChecked == true);

    private void OnAutoPauseToggle(object sender, RoutedEventArgs e) =>
        _service.SetAutoPauseEnabled(AutoPauseToggle.IsChecked == true);

    private void OnRemoveWallpaper(object sender, RoutedEventArgs e) =>
        _service.RemoveWallpaper();

    private void OnQuit(object sender, RoutedEventArgs e) =>
        Application.Current.Shutdown();

    // Fermer = cacher : l'app vit dans le tray.
    protected override void OnClosing(CancelEventArgs e)
    {
        e.Cancel = true;
        Hide();
    }
}
