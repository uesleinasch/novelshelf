using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;
using NovelShelf.Suwayomi;

namespace NovelShelf.Tests.Suwayomi;

public sealed class FlareSolverrTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("novelshelf-flare-").FullName;
    private readonly Handler _handler = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private string FlareRoot => Path.Combine(_dir, "flare solverr");
    private string Pids => Path.Combine(_dir, "pids");

    public void Dispose()
    {
        foreach (var pid in Started().Where(IsAlive))
            Process.GetProcessById(pid).Kill();
        Directory.Delete(_dir, recursive: true);
    }

    private sealed class Handler : HttpMessageHandler
    {
        public bool Healthy { get; set; } = true;
        public List<Uri> Health { get; } = [];
        public List<string> Settings { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath == "/health")
            {
                lock (Health)
                    Health.Add(request.RequestUri);
                return new HttpResponseMessage(Healthy ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable);
            }
            var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct)).RootElement;
            var data = """{"extensionStores":{"nodes":[{"indexUrl":"https://raw.githubusercontent.com/ProjectNox-org/manga-extensoes/repo/x"}]}}""";
            if (body.GetProperty("query").GetString()!.Contains("setSettings"))
            {
                var settings = body.GetProperty("variables").GetProperty("settings").GetRawText();
                lock (Settings)
                    Settings.Add(settings);
                data = $$$"""{"setSettings":{"settings":{{{settings}}}}}""";
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($$"""{"data":{{data}}}""", Encoding.UTF8, "application/json") };
        }
    }

    private void Script(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "#!/bin/sh\n" + content);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    // Imita o de verdade: um filho em outra sessão com executável da pasta (Chrome) e um do sistema (Xvfb), que ficam vivos quando o pai morre.
    private FlareSolverr Flare(string script = "")
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "O FlareSolverr falso é um script de shell.");
        Assert.SkipWhen(FlareSolverr.MissingXvfb, "Precisa do Xvfb no PATH.");
        var app = Path.Combine(FlareRoot, "app");
        Script(Path.Combine(app, "flaresolverr"), $"""
            {script}
            env > "{_dir}/env"
            env -i setsid "{app}/sleep" 300 & echo $! >> "{Pids}"
            sleep 300 & echo $! >> "{Pids}"
            echo $$ >> "{Pids}"
            wait
            """);
        File.Copy(new FileInfo("/bin/sleep").ResolveLinkTarget(true)?.FullName ?? "/bin/sleep", Path.Combine(app, "sleep"), overwrite: true);
        File.WriteAllText(Path.Combine(FlareRoot, "app.sha256"), SuwayomiRelease.FlareSolverr.Sha256);
        var http = new HttpClient(_handler);
        return new FlareSolverr(FlareRoot, new SuwayomiInstaller(new SuwayomiPaths(_dir), http), http);
    }

    private MangaBackend Backend(FlareSolverr flare, bool useFlare)
    {
        var paths = new SuwayomiPaths(Path.Combine(_dir, "suwayomi"));
        Script(paths.JavaExecutable, "exec sleep 300");
        Directory.CreateDirectory(Path.GetDirectoryName(paths.ServerJar)!);
        File.WriteAllText(paths.ServerJar, "");
        File.WriteAllText(Path.Combine(paths.Root, "jre.sha256"), SuwayomiRelease.Java.Sha256);
        File.WriteAllText(Path.Combine(paths.Root, "server.sha256"), SuwayomiRelease.Server.Sha256);
        var http = new HttpClient(_handler);
        var installer = new SuwayomiInstaller(paths, http);
        var server = new SuwayomiServer(paths, installer, http);
        return new MangaBackend(installer, server, new SuwayomiClient(http, () => server.BaseUrl), flare, useFlare);
    }

    private int[] Started() => File.Exists(Pids) ? File.ReadAllLines(Pids).Select(int.Parse).ToArray() : [];

    private static bool IsAlive(int pid) =>
        File.Exists($"/proc/{pid}/stat") && File.ReadAllText($"/proc/{pid}/stat").Split(") ")[^1][0] != 'Z';

    private async Task<int[]> AllStarted(int count = 3)
    {
        await Until(() => Started().Length >= count);
        Assert.All(Started()[^3..], pid => Assert.True(IsAlive(pid)));
        return Started();
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
            await Task.Delay(100, Ct);
        Assert.True(condition());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Stopping_leaves_no_process_behind(bool now, bool linked)
    {
        if (linked)
            Directory.CreateSymbolicLink(FlareRoot, Directory.CreateDirectory(Path.Combine(_dir, "outro disco [1]")).FullName);
        var flare = Flare();
        var url = await flare.StartAsync(Ct);
        var pids = await AllStarted();
        Assert.Equal((SuwayomiState.Running, "127.0.0.1"), (flare.State, url.Host));
        var env = File.ReadAllLines(Path.Combine(_dir, "env"));
        Assert.Contains("HOST=127.0.0.1", env);
        Assert.Contains($"PORT={url.Port}", env);
        Assert.Contains($"HOME={FlareRoot}/home", env);

        if (now)
            flare.StopNow();
        else
            await flare.StopAsync();

        Assert.DoesNotContain(pids, IsAlive);
        Assert.Null(flare.BaseUrl);
    }

    [Fact]
    public async Task Leftovers_of_a_crash_go_away_and_other_programs_stay()
    {
        var flare = Flare();
        using var other = Process.Start("sleep", "300");
        var chrome = new ProcessStartInfo(Path.Combine(FlareRoot, "app", "sleep"), "300");
        using var leftover = Process.Start(chrome)!;
        using var marked = Process.Start(new ProcessStartInfo("sleep", "300") { Environment = { ["NOVELSHELF_FLARE"] = FlareRoot } })!;
        using var otherRoot = Process.Start(new ProcessStartInfo("sleep", "300") { Environment = { ["NOVELSHELF_FLARE"] = FlareRoot + "2" } })!;
        try
        {
            await flare.StartAsync(Ct);
            await Until(() => leftover.HasExited && marked.HasExited);
            await AllStarted();
            await flare.StopAsync();

            Assert.False(other.HasExited);
            Assert.False(otherRoot.HasExited);
        }
        finally
        {
            other.Kill();
            otherRoot.Kill();
        }
    }

    [Fact]
    public async Task Program_that_ends_at_once_says_so()
    {
        _handler.Healthy = false;
        var flare = Flare("exit 1");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => flare.StartAsync(Ct));

        Assert.Contains("encerrou", error.Message);
        Assert.Equal(SuwayomiState.Failed, flare.State);
    }

    [Fact]
    public async Task Backend_turns_it_on_and_off_and_survives_its_crash()
    {
        var flare = Flare();
        var backend = Backend(flare, useFlare: true);
        try
        {
            await backend.EnsureStartedAsync();
            await backend.FlareReady;
            var pids = await AllStarted();
            Assert.Null(backend.FlareError);
            Assert.Contains($"\"flareSolverrUrl\":\"{flare.BaseUrl!.ToString().TrimEnd('/')}\"", _handler.Settings[^1]);

            Process.GetProcessById(pids[^1]).Kill();
            await Until(() => _handler.Settings.Count == 2);
            Assert.Contains("\"flareSolverrEnabled\":false", _handler.Settings[^1]);
            Assert.Contains("encerrou sozinho", backend.FlareError);
            Assert.Equal(SuwayomiState.Running, backend.Server.State);
            Assert.DoesNotContain(pids, IsAlive);

            await backend.SetFlareEnabledAsync(true);
            pids = await AllStarted(6);
            Assert.Equal((null, SuwayomiState.Running), (backend.FlareError, flare.State));

            await backend.SetFlareEnabledAsync(false);
            Assert.Contains("\"flareSolverrEnabled\":false", _handler.Settings[^1]);
            Assert.DoesNotContain(pids, IsAlive);
        }
        finally
        {
            backend.StopNow();
        }
    }

    [Fact]
    public async Task Backend_leaves_it_alone_when_off_and_common_sources_work_when_it_fails()
    {
        var off = Backend(Flare(), useFlare: false);
        await off.EnsureStartedAsync();
        await off.FlareReady;
        off.StopNow();
        Assert.Empty(_handler.Health);
        Assert.Empty(Started());

        _handler.Healthy = false;
        var on = Backend(Flare("exit 1"), useFlare: true);
        try
        {
            await on.EnsureStartedAsync();
            await on.FlareReady;
            Assert.Contains("não subiu", on.FlareError);
            Assert.Equal(SuwayomiState.Running, on.Server.State);
        }
        finally
        {
            on.StopNow();
        }
    }

    [Fact]
    public async Task Turning_it_off_does_not_wait_for_it_to_start()
    {
        _handler.Healthy = false;
        var backend = Backend(Flare(), useFlare: true);
        try
        {
            await backend.EnsureStartedAsync();
            var pids = await AllStarted();

            await backend.SetFlareEnabledAsync(false).WaitAsync(TimeSpan.FromSeconds(15), Ct);

            Assert.Equal((null, SuwayomiState.Stopped), (backend.FlareError, backend.Flare.State));
            Assert.DoesNotContain(pids, IsAlive);
        }
        finally
        {
            backend.StopNow();
        }
    }

    [Fact]
    public async Task Server_starts_after_a_first_failure_is_fixed()
    {
        var backend = Backend(Flare(), useFlare: false);
        var marker = Path.Combine(_dir, "suwayomi", "server.sha256");
        File.Move(marker, marker + ".fora");
        await Assert.ThrowsAsync<InvalidOperationException>(backend.EnsureStartedAsync);
        File.Move(marker + ".fora", marker);
        try
        {
            await backend.EnsureStartedAsync();
            Assert.True(backend.IsReady);
        }
        finally
        {
            backend.StopNow();
        }
    }

    [Fact]
    public async Task Corrupted_download_installs_nothing()
    {
        var http = new HttpClient(new Fixed());
        var flare = new FlareSolverr(FlareRoot, new SuwayomiInstaller(new SuwayomiPaths(_dir), http), http);

        await Assert.ThrowsAsync<InvalidDataException>(() => flare.InstallAsync(ct: Ct));

        Assert.False(flare.IsInstalled);
        Assert.Empty(Directory.GetFileSystemEntries(FlareRoot));
    }

    private sealed class Fixed : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) });
    }

    [Fact]
    public async Task Real_program_starts_answers_and_leaves_nothing_behind()
    {
        var root = Environment.GetEnvironmentVariable("NOVELSHELF_FLARESOLVERR_ROOT");
        Assert.SkipWhen(string.IsNullOrEmpty(root), "Defina NOVELSHELF_FLARESOLVERR_ROOT para testar o FlareSolverr de verdade.");
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        var flare = new FlareSolverr(root!, new SuwayomiInstaller(new SuwayomiPaths(root!), http), http);
        await flare.InstallAsync(ct: Ct);

        var url = await flare.StartAsync(Ct);
        Assert.Contains("FlareSolverr is ready", await http.GetStringAsync(url, Ct));
        using var site = new HttpListener();
        var page = $"http://127.0.0.1:{GuardedProcess.FreePort()}/";
        site.Prefixes.Add(page);
        site.Start();
        _ = Task.Run(async () =>
        {
            while (site.IsListening)
            {
                var context = await site.GetContextAsync();
                context.Response.ContentType = "text/html";
                context.Response.Close("<title>Oi</title><p>pagina local</p>"u8.ToArray(), willBlock: false);
            }
        }, Ct);
        for (var i = 0; i < 5; i++)
        {
            using var answer = await http.PostAsync(new Uri(url, "v1"), new StringContent(
                $$"""{"cmd":"request.get","session":"teste","session_ttl_minutes":15,"url":"{{page}}","maxTimeout":20000}""", Encoding.UTF8, "application/json"), Ct);
            Assert.Contains("pagina local", await answer.Content.ReadAsStringAsync(Ct));
            await Task.Delay(1000, Ct);
        }
        if (Environment.GetEnvironmentVariable("NOVELSHELF_SUWAYOMI_ROOT") is { Length: > 0 } suwayomiRoot)
        {
            var paths = new SuwayomiPaths(suwayomiRoot);
            var installer = new SuwayomiInstaller(paths, http);
            await installer.InstallAsync(ct: Ct);
            await using var server = new SuwayomiServer(paths, installer, http);
            var client = new SuwayomiClient(http, () => server.BaseUrl);
            async Task<bool> IsOn() => (bool)(await client.GraphAsync("{ settings { flareSolverrEnabled } }", null, Ct))["settings"]!["flareSolverrEnabled"]!;

            await server.StartAsync(Ct);
            Assert.False(await IsOn());
            await client.SetFlareSolverrAsync(url, Ct);
            Assert.True(await IsOn());
            await server.StopAsync();
            await server.StartAsync(Ct);
            Assert.False(await IsOn());
        }

        await flare.StopAsync();
        Assert.DoesNotContain(IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners(), l => l.Port == url.Port);
        if (OperatingSystem.IsLinux())
            Assert.DoesNotContain(Process.GetProcesses(), p => Belongs(p.Id, root!));
    }

    private static bool Belongs(int pid, string root)
    {
        try
        {
            return File.ResolveLinkTarget($"/proc/{pid}/exe", false)?.FullName.StartsWith(root, StringComparison.Ordinal) == true
                || File.ReadAllText($"/proc/{pid}/environ").Contains($"NOVELSHELF_FLARE={root}\0", StringComparison.Ordinal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
