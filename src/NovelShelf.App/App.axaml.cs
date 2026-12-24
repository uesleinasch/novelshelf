using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using NovelShelf.App.Services;
using NovelShelf.App.ViewModels;
using NovelShelf.App.Views;
using NovelShelf.Core.Library;
using NovelShelf.Suwayomi;

namespace NovelShelf.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            try
            {
                new LibraryBackup(AppPaths.Default).ApplyPendingRestore();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                desktop.MainWindow = RestoreFailedWindow(e.Message);
                base.OnFrameworkInitializationCompleted();
                return;
            }
            var services = new AppServices(AppPaths.Default);
            desktop.ShutdownRequested += (_, _) => services.Manga.StopNow();
            desktop.Exit += (_, _) => services.Manga.StopNow();
            AppDomain.CurrentDomain.ProcessExit += (_, _) => services.Manga.StopNow();
            var window = new MainWindow { DataContext = new MainViewModel(services) };
            desktop.MainWindow = window;
            Program.Instance?.Listen(() => Dispatcher.UIThread.Post(() =>
            {
                if (window.WindowState == WindowState.Minimized)
                    window.WindowState = WindowState.Normal;
                window.Show();
                window.Activate();
            }));
            if (services.Manga.IsInstalled)
                _ = StartMangaServerAsync(services.Manga);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static Window RestoreFailedWindow(string error) => new()
    {
        Title = "NovelShelf",
        Width = 520,
        SizeToContent = SizeToContent.Height,
        Content = new TextBlock
        {
            Text = $"Não foi possível concluir a restauração do backup.\n\n{error}\n\nFeche programas que estejam usando a pasta {AppPaths.Default.Root} e abra o NovelShelf de novo. A restauração continua de onde parou.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Margin = new Thickness(24),
        },
    };

    private static async Task StartMangaServerAsync(MangaBackend manga)
    {
        try
        {
            await manga.EnsureStartedAsync();
        }
        catch (Exception e) when (e is InvalidOperationException or HttpRequestException or TaskCanceledException)
        {
        }
    }
}
