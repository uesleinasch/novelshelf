using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NovelShelf.App.Services;
using NovelShelf.Suwayomi;

namespace NovelShelf.App.ViewModels;

public sealed partial class FlareSolverrViewModel : ViewModelBase
{
    private readonly AppServices _services;
    private readonly MangaBackend _manga;

    public FlareSolverrViewModel(AppServices services)
    {
        (_services, _manga) = (services, services.Manga);
        _isEnabled = _manga.UseFlare;
        _manga.FlareChanged += () => Dispatcher.UIThread.Post(Refresh);
    }

    public static string DownloadText => $"Baixar e ativar ({SuwayomiRelease.FlareSolverr.ApproximateBytes / 1_000_000} MB)";

    [ObservableProperty]
    private bool _isEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstall))]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    private bool _isInstalling;

    [ObservableProperty]
    private string? _installStep;

    [ObservableProperty]
    private double _installPercent;

    [ObservableProperty]
    private string? _installError;

    public bool IsInstalled => _manga.Flare.IsInstalled;
    public bool MissingXvfb => FlareSolverr.MissingXvfb;
    public bool CanInstall => !IsInstalling && !MissingXvfb;
    public bool CanRetry => IsInstalled && IsEnabled && _manga.FlareError is not null;

    public string? Status => !IsInstalled ? null
        : !IsEnabled ? "Desligado."
        : _manga.FlareError is { } error ? error
        : _manga.Flare.State switch
        {
            SuwayomiState.Running => "Ligado.",
            SuwayomiState.Starting => "Ligando...",
            _ => null,
        };

    private void Refresh()
    {
        OnPropertyChanged(nameof(IsInstalled));
        OnPropertyChanged(nameof(MissingXvfb));
        OnPropertyChanged(nameof(CanInstall));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(CanRetry));
        InstallCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsEnabledChanged(bool value)
    {
        _services.Settings.UseFlareSolverr = value;
        _services.Settings.Save();
        _ = _manga.SetFlareEnabledAsync(value);
        Refresh();
    }

    [RelayCommand(CanExecute = nameof(CanInstall), IncludeCancelCommand = true)]
    private async Task InstallAsync(CancellationToken ct)
    {
        InstallError = null;
        IsInstalling = true;
        try
        {
            var progress = new Progress<InstallProgress>(p =>
            {
                InstallStep = p.Total > 1 ? $"{p.Step}: {p.Done / 1_000_000} de {p.Total / 1_000_000} MB" : p.Step;
                InstallPercent = p.Total > 0 ? 100.0 * p.Done / p.Total : 0;
            });
            await _manga.Flare.InstallAsync(progress, ct);
            if (IsEnabled)
                _ = _manga.SetFlareEnabledAsync(true);
            IsEnabled = true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            InstallError = "Instalação cancelada.";
        }
        catch (Exception e) when (e is HttpRequestException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            InstallError = $"Não deu para instalar: {e.Message}";
        }
        finally
        {
            IsInstalling = false;
            Refresh();
        }
    }

    [RelayCommand]
    private void Recheck() => Refresh();

    [RelayCommand]
    private Task RetryAsync() => _manga.SetFlareEnabledAsync(true);
}
