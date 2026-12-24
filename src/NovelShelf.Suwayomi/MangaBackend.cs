namespace NovelShelf.Suwayomi;

public sealed class MangaBackend
{
    private readonly SuwayomiInstaller _installer;
    private readonly SemaphoreSlim _flareGate = new(1, 1);
    private Task? _starting;

    public MangaBackend(SuwayomiInstaller installer, SuwayomiServer server, SuwayomiClient client, FlareSolverr flare, bool useFlare)
    {
        _installer = installer;
        (Server, Client, Flare, UseFlare) = (server, client, flare, useFlare);
        flare.StateChanged += () =>
        {
            if (flare.State == SuwayomiState.Failed)
                FlareError = flare.Error;
            FlareChanged?.Invoke();
            if (flare.State == SuwayomiState.Failed)
                FlareReady = ApplyFlareAsync();
        };
    }

    public SuwayomiServer Server { get; }
    public SuwayomiClient Client { get; }
    public FlareSolverr Flare { get; }
    public bool UseFlare { get; private set; }
    public bool IsInstalled => _installer.IsInstalled;
    public bool IsReady => Server.State == SuwayomiState.Running && _starting is null;

    // Termina sem erro mesmo se o FlareSolverr falhar: as fontes comuns não dependem dele.
    public string? FlareError { get; private set; }
    public event Action? FlareChanged;
    public Task FlareReady { get; private set; } = Task.CompletedTask;

    public Task InstallAsync(IProgress<InstallProgress> progress, CancellationToken ct) => _installer.InstallAsync(progress, ct);

    public Task EnsureStartedAsync()
    {
        if (Server.State == SuwayomiState.Running && _starting is null)
            return Task.CompletedTask;
        return _starting ??= StartAsync();
    }

    public Task SetFlareEnabledAsync(bool enabled)
    {
        UseFlare = enabled;
        return FlareReady = ApplyFlareAsync(retry: true);
    }

    public void StopNow() => Parallel.Invoke(Server.StopNow, Flare.StopNow);

    private async Task StartAsync()
    {
        try
        {
            await Server.StartAsync();
            await Client.EnsureNoxStoreAsync();
            FlareReady = ApplyFlareAsync(retry: true);
        }
        finally
        {
            _starting = null;
        }
    }

    private async Task ApplyFlareAsync(bool retry = false)
    {
        await _flareGate.WaitAsync();
        try
        {
            if (retry)
                FlareError = null;
            Uri? url = null;
            if (!UseFlare)
                await Flare.StopAsync();
            else if (Flare.IsInstalled && (retry || Flare.State != SuwayomiState.Failed))
                url = await Flare.StartAsync();
            if (Server.State == SuwayomiState.Running)
                await Client.SetFlareSolverrAsync(url);
        }
        catch (Exception e)
        {
            FlareError = e.Message;
        }
        finally
        {
            _flareGate.Release();
        }
        FlareChanged?.Invoke();
    }
}
