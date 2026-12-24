namespace NovelShelf.Devices;

public sealed class KindleSender(IProcessRunner? runner = null, IWpd? wpd = null)
{
    public const string Folder = "NovelShelf";

    private readonly IProcessRunner _runner = runner ?? new ProcessRunner();
    private readonly IWpd? _wpd = wpd ?? (OperatingSystem.IsWindows() ? new WindowsWpd() : null);

    public async Task<SendResult> SendAsync(KindleDevice device, SendRequest request, CancellationToken ct = default)
    {
        if (device.WpdId is not null)
            return await OverWpdAsync(device, session => SendOverWpd(session, device, request, ct), ct);

        var targetDir = Path.Combine(device.DocumentsPath, Folder);
        var target = Path.Combine(targetDir, request.TargetFileName);

        if (device.Connection == KindleConnection.Mtp && OperatingSystem.IsLinux())
            await CopyWithGioAsync(request.LocalFile, targetDir, target, ct);
        else
            CopyWithFileSystem(request.LocalFile, targetDir, target);

        var thumbnailWritten = false;
        if (request.ThumbnailJpeg is { } thumb && request.ThumbnailFileName is { } thumbName && Directory.Exists(device.ThumbnailsPath))
        {
            try
            {
                var thumbPath = Path.Combine(device.ThumbnailsPath, thumbName);
                if (device.Connection == KindleConnection.Mtp && OperatingSystem.IsLinux())
                {
                    var temp = Path.Combine(Path.GetTempPath(), thumbName);
                    await File.WriteAllBytesAsync(temp, thumb, ct);
                    await CopyWithGioAsync(temp, device.ThumbnailsPath, thumbPath, ct);
                    File.Delete(temp);
                }
                else
                {
                    await File.WriteAllBytesAsync(thumbPath, thumb, ct);
                }
                thumbnailWritten = true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
            }
        }

        return new SendResult(target, thumbnailWritten);
    }

    public async Task<IReadOnlyList<string>> RemoveAsync(KindleDevice device, Func<string, bool> shouldRemove, CancellationToken ct = default)
    {
        if (device.WpdId is not null)
            return await OverWpdAsync(device, session => RemoveOverWpd(session, device, shouldRemove), ct);

        var targetDir = Path.Combine(device.DocumentsPath, Folder);
        if (!Directory.Exists(targetDir))
            return [];
        var removed = new List<string>();
        foreach (var file in Directory.EnumerateFiles(targetDir).Where(f => shouldRemove(Path.GetFileName(f))).ToList())
        {
            if (device.Connection == KindleConnection.Mtp && OperatingSystem.IsLinux())
                await RunGioAsync(["remove", file], ct);
            else
                File.Delete(file);
            removed.Add(Path.GetFileName(file));
        }
        return removed;
    }

    private Task<T> OverWpdAsync<T>(KindleDevice device, Func<IWpdSession, T> action, CancellationToken ct) => Task.Run(() =>
    {
        try
        {
            using var session = _wpd!.Open(device.WpdId!);
            return action(session);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new InvalidOperationException(
                $"A cópia para o {device.Name} falhou: {e.GetBaseException().Message} Confira o cabo, desbloqueie a tela do Kindle e tente de novo.", e);
        }
    }, ct);

    // O WPD não substitui arquivo: o livro novo chega inteiro com outro nome e só então o antigo sai.
    private static SendResult SendOverWpd(IWpdSession session, KindleDevice device, SendRequest request, CancellationToken ct)
    {
        var targetDir = Path.Combine(device.DocumentsPath, Folder);
        var target = Path.Combine(targetDir, request.TargetFileName);
        var temp = target + ".part";
        if (!session.Folders(device.DocumentsPath).Contains(Folder, StringComparer.OrdinalIgnoreCase))
            session.CreateFolder(targetDir);

        UploadWhole(session, request.LocalFile, temp);
        ct.ThrowIfCancellationRequested();
        if (session.Length(target) is not null)
            session.Delete(target);
        if (!Renamed(session, temp, target))
        {
            UploadWhole(session, request.LocalFile, target);
            if (session.Length(temp) is not null)
                session.Delete(temp);
        }
        return new SendResult(target, WriteThumbnail(session, device, request));
    }

    private static void UploadWhole(IWpdSession session, string source, string target)
    {
        if (session.Length(target) is not null)
            session.Delete(target);
        using var content = File.OpenRead(source);
        try
        {
            session.Upload(content, target);
            if (session.Length(target) is var arrived && arrived != content.Length)
                throw new IOException($"chegaram {arrived ?? 0} de {content.Length} bytes.");
        }
        catch
        {
            try
            {
                if (session.Length(target) is not null)
                    session.Delete(target);
            }
            catch (Exception)
            {
            }
            throw;
        }
    }

    private static bool Renamed(IWpdSession session, string temp, string target)
    {
        var size = session.Length(temp);
        try
        {
            session.Rename(temp, Path.GetFileName(target));
        }
        // O MediaDevices 2.0.0 pode lançar mesmo depois de renomear, e nem todo aparelho aceita: quem decide é a conferência abaixo.
        catch (Exception)
        {
        }
        return size is not null && session.Length(target) == size;
    }

    private static bool WriteThumbnail(IWpdSession session, KindleDevice device, SendRequest request)
    {
        if (request is not { ThumbnailJpeg: { } jpeg, ThumbnailFileName: { } name })
            return false;
        try
        {
            if (!session.Folders(Path.GetDirectoryName(device.ThumbnailsPath)!).Contains(Path.GetFileName(device.ThumbnailsPath), StringComparer.OrdinalIgnoreCase))
                return false;
            var target = Path.Combine(device.ThumbnailsPath, name);
            if (session.Length(target) is not null)
                session.Delete(target);
            session.Upload(new MemoryStream(jpeg), target);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static IReadOnlyList<string> RemoveOverWpd(IWpdSession session, KindleDevice device, Func<string, bool> shouldRemove)
    {
        var targetDir = Path.Combine(device.DocumentsPath, Folder);
        var removed = session.Files(targetDir).Where(shouldRemove).ToList();
        foreach (var name in removed)
            session.Delete(Path.Combine(targetDir, name));
        return removed;
    }

    private static void CopyWithFileSystem(string source, string targetDir, string target)
    {
        Directory.CreateDirectory(targetDir);
        var temp = target + ".part";
        File.Copy(source, temp, overwrite: true);
        File.Move(temp, target, overwrite: true);
    }

    // gvfs-mtp can't truncate files in place, so an existing book is removed before the copy.
    private async Task CopyWithGioAsync(string source, string targetDir, string target, CancellationToken ct)
    {
        if (!Directory.Exists(targetDir))
            await RunGioAsync(["mkdir", "-p", targetDir], ct);
        if (File.Exists(target))
            await RunGioAsync(["remove", target], ct);
        await RunGioAsync(["copy", source, target], ct);
    }

    private async Task RunGioAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
        var (code, output) = await _runner.RunAsync("gio", args, ct);
        if (code != 0)
            throw new InvalidOperationException($"gio {string.Join(' ', args)} falhou: {output.Trim()}");
    }
}
