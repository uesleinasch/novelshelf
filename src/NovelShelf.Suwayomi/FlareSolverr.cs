using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;

namespace NovelShelf.Suwayomi;

public sealed class FlareSolverr(string root, SuwayomiInstaller installer, HttpClient http)
{
    // O Chrome sai do grupo de processos e o Xvfb fica vivo quando o FlareSolverr morre. A varredura só pega o que está
    // na pasta do FlareSolverr ou herdou a marca dela no ambiente; ela também roda antes de subir, para o que sobrou de uma queda.
    private const string Watchdog = """
        root=$NOVELSHELF_FLARE_ROOT
        folder=$(cd -P -- "$root" && pwd -P | sed 's/[][*?\\]/\\&/g')
        : "${folder:=$root}"
        signal() {
            found=1
            for entry in $(cd /proc && find [0-9]* -maxdepth 1 -name exe -lname "$folder/app/*" 2>/dev/null; cd /proc && grep -lszxF "NOVELSHELF_FLARE=$root" [0-9]*/environ 2>/dev/null); do
                kill "-$1" "${entry%%/*}" 2>/dev/null && found=0
            done
            return $found
        }
        sweep() {
            signal TERM || return
            for _ in 1 2 3 4 5; do
                sleep 0.2
                signal 0 || return
            done
            for _ in 1 2 3; do
                signal KILL || return
                sleep 0.1
            done
        }
        sweep
        exec 3<&0
        NOVELSHELF_FLARE=$root "$@" </dev/null 3<&- &
        child=$!
        { read -r _ <&3; kill -TERM "$child"; sleep 2; kill -KILL "$child"; } >/dev/null 2>&1 &
        reader=$!
        trap 'kill -TERM "$child" 2>/dev/null' TERM INT HUP
        wait "$child"
        kill "$reader" 2>/dev/null
        sweep
        """;

    private const string ChromeLauncher = """
        #!/bin/sh
        export LD_LIBRARY_PATH="/usr/lib/x86_64-linux-gnu:/usr/lib64:/usr/lib${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
        exec "${0%/*}/chrome-bin" "$@"

        """;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly GuardedProcess _process = new(Path.Combine(root, "flaresolverr.log"));
    private readonly CancellationTokenSource _closing = new();

    private string App => Path.Combine(root, "app");
    private string Marker => Path.Combine(root, "app.sha256");
    private string Executable => Path.Combine(App, OperatingSystem.IsWindows() ? "flaresolverr.exe" : "flaresolverr");

    public string Log => Path.Combine(root, "flaresolverr.log");
    public SuwayomiState State { get; private set; }
    public string? Error { get; private set; }
    public Uri? BaseUrl { get; private set; }

    public bool IsInstalled => File.Exists(Executable) && SuwayomiInstaller.ReadMarker(Marker) == SuwayomiRelease.FlareSolverr.Sha256;

    public static bool MissingXvfb => OperatingSystem.IsLinux()
        && !(Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries).Any(p => File.Exists(Path.Combine(p, "Xvfb")));

    public event Action? StateChanged;

    public async Task InstallAsync(IProgress<InstallProgress>? progress = null, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (IsInstalled)
                return;
            await _process.StopAsync();
            Directory.CreateDirectory(root);
            await installer.InstallArchiveAsync(SuwayomiRelease.FlareSolverr, root, App, Marker, progress, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<Uri> StartAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (State == SuwayomiState.Running && BaseUrl is { } running && _process.IsRunning)
                return running;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, _closing.Token);
            try
            {
                if (!IsInstalled)
                    throw new InvalidOperationException("o FlareSolverr ainda não foi instalado.");
                if (MissingXvfb)
                    throw new InvalidOperationException("falta o programa Xvfb no sistema.");
                await _process.StopAsync();
                SetState(SuwayomiState.Starting);
                if (!OperatingSystem.IsWindows())
                    PreferSystemLibraries();
                var port = GuardedProcess.FreePort();
                var url = new Uri($"http://127.0.0.1:{port}/");
                _process.Start(Watchdog, "novelshelf-flaresolverr", StartInfo(port), [Executable], () => OnExited(url));
                await WaitUntilReadyAsync(url, stop.Token);
                BaseUrl = url;
                SetState(SuwayomiState.Running);
                return url;
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                await _process.StopAsync();
                SetState(SuwayomiState.Stopped);
                throw;
            }
            catch (Exception e)
            {
                await _process.StopAsync();
                SetState(SuwayomiState.Failed, e.Message);
                throw new InvalidOperationException($"O FlareSolverr não subiu: {e.Message}", e);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync();
        try
        {
            BaseUrl = null;
            SetState(SuwayomiState.Stopped);
            await _process.StopAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    // No Windows, o Chrome segue vivo depois de uma queda até o Job Object ser fechado.
    public async Task ClearCrashAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (State == SuwayomiState.Failed)
                await _process.StopAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    public void StopNow()
    {
        _closing.Cancel();
        BaseUrl = null;
        _process.StopNow();
    }

    // O pacote traz só parte do NSS. Misturada com a do sistema, ela derruba o Chrome segundos depois de abrir;
    // por isso as bibliotecas do sistema vêm primeiro e as do pacote só completam o que falta.
    [UnsupportedOSPlatform("windows")]
    private void PreferSystemLibraries()
    {
        var chrome = Path.Combine(App, "_internal", "chrome", "chrome");
        if (!File.Exists(chrome + "-bin"))
        {
            if (!File.Exists(chrome))
                return;
            File.Move(chrome, chrome + "-bin");
        }
        File.WriteAllText(chrome, ChromeLauncher);
        File.SetUnixFileMode(chrome, File.GetUnixFileMode(chrome + "-bin"));
    }

    private void OnExited(Uri url)
    {
        if (State != SuwayomiState.Running || BaseUrl != url)
            return;
        BaseUrl = null;
        SetState(SuwayomiState.Failed, $"o FlareSolverr encerrou sozinho. Veja {Log}");
    }

    private ProcessStartInfo StartInfo(int port)
    {
        var info = new ProcessStartInfo { WorkingDirectory = root };
        info.Environment["HOST"] = "127.0.0.1";
        info.Environment["PORT"] = port.ToString(CultureInfo.InvariantCulture);
        info.Environment["LOG_LEVEL"] = "info";
        info.Environment["HEADLESS"] = "true";
        if (!OperatingSystem.IsWindows())
        {
            var home = Path.Combine(root, "home");
            Directory.CreateDirectory(home);
            info.Environment["NOVELSHELF_FLARE_ROOT"] = Path.GetFullPath(root);
            info.Environment["HOME"] = home;
            info.Environment["XDG_SESSION_TYPE"] = "x11";
            info.Environment.Remove("WAYLAND_DISPLAY");
        }
        return info;
    }

    private async Task WaitUntilReadyAsync(Uri url, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(120);
        while (DateTime.UtcNow < deadline)
        {
            if (!_process.IsRunning)
                throw new InvalidOperationException($"o programa encerrou. Veja {Log}");
            try
            {
                using var response = await http.GetAsync(new Uri(url, "health"), ct);
                if (response.IsSuccessStatusCode)
                    return;
            }
            catch (HttpRequestException)
            {
            }
            await Task.Delay(300, ct);
        }
        throw new TimeoutException($"sem resposta em 120 s. Veja {Log}");
    }

    private void SetState(SuwayomiState state, string? error = null)
    {
        State = state;
        Error = error;
        StateChanged?.Invoke();
    }
}
