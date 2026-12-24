using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace NovelShelf.Suwayomi;

// No Linux o comando roda sob um script que recebe a entrada padrão: quando ela fecha, porque o app parou ou morreu, o script encerra tudo.
internal sealed class GuardedProcess(string logFile)
{
    private Process? _process;
    private IDisposable? _job;
    private StreamWriter? _log;

    public bool IsRunning => _process is { HasExited: false };

    public int Start(string watchdog, string name, ProcessStartInfo info, IReadOnlyList<string> command, Action? exited = null)
    {
        if (OperatingSystem.IsWindows())
        {
            info.FileName = command[0];
        }
        else
        {
            info.FileName = "/bin/sh";
            info.RedirectStandardInput = true;
            foreach (var arg in new[] { "-c", watchdog, name, command[0] })
                info.ArgumentList.Add(arg);
        }
        foreach (var arg in command.Skip(1))
            info.ArgumentList.Add(arg);
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;

        _log = new StreamWriter(File.Create(logFile), Encoding.UTF8) { AutoFlush = true };
        var process = new Process { StartInfo = info, EnableRaisingEvents = exited is not null };
        process.OutputDataReceived += (_, e) => WriteLog(e.Data);
        process.ErrorDataReceived += (_, e) => WriteLog(e.Data);
        if (exited is not null)
            process.Exited += (_, _) => exited();
        process.Start();
        _process = process;
        if (OperatingSystem.IsWindows())
        {
            var job = new WindowsJob();
            _job = job;
            job.Assign(process);
        }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process.Id;
    }

    public void StopNow()
    {
        if (Interlocked.Exchange(ref _process, null) is not { } process)
            return;
        try
        {
            if (!OperatingSystem.IsWindows() && !process.HasExited)
                process.StandardInput.Close();
            if (!process.WaitForExit(TimeSpan.FromSeconds(5)))
                process.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
        }
        process.Dispose();
        Interlocked.Exchange(ref _job, null)?.Dispose();
        Interlocked.Exchange(ref _log, null)?.Dispose();
    }

    public async Task StopAsync()
    {
        if (Interlocked.Exchange(ref _process, null) is { } process)
        {
            try
            {
                if (!process.HasExited)
                {
                    if (OperatingSystem.IsWindows())
                        process.Kill(entireProcessTree: true);
                    else
                        process.StandardInput.Close();
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                    try
                    {
                        await process.WaitForExitAsync(timeout.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
            {
            }
            process.Dispose();
        }
        Interlocked.Exchange(ref _job, null)?.Dispose();
        Interlocked.Exchange(ref _log, null)?.Dispose();
    }

    public static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private void WriteLog(string? line)
    {
        if (line is null)
            return;
        try
        {
            _log?.WriteLine(line);
        }
        catch (Exception e) when (e is ObjectDisposedException or IOException)
        {
        }
    }
}
