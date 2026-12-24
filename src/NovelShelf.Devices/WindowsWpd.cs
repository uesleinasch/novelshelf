using System.Runtime.Versioning;
using MediaDevices;

namespace NovelShelf.Devices;

// Acesso por MTP no Windows, onde o Kindle não vira pasta do sistema. Os caminhos começam pelo nome do armazenamento.
public interface IWpd
{
    IReadOnlyList<(string Id, string Name)> Devices();
    IWpdSession Open(string id);
}

public interface IWpdSession : IDisposable
{
    IReadOnlyList<string> Folders(string path);
    IReadOnlyList<string> Files(string path);
    long? Length(string path);
    void CreateFolder(string path);
    void Upload(Stream content, string path);
    void Delete(string path);
    void Rename(string path, string newName);
}

[SupportedOSPlatform("windows")]
internal sealed class WindowsWpd : IWpd
{
    public IReadOnlyList<(string Id, string Name)> Devices()
    {
        var devices = All();
        try
        {
            return devices.Select(d => (d.DeviceId, d.FriendlyName is { Length: > 0 } name ? name : d.Description ?? "Kindle")).ToList();
        }
        finally
        {
            devices.ForEach(d => d.Dispose());
        }
    }

    public IWpdSession Open(string id)
    {
        var devices = All();
        var device = devices.Find(d => d.DeviceId == id);
        devices.Where(d => d != device).ToList().ForEach(d => d.Dispose());
        if (device is null)
            throw new IOException("o aparelho não está mais conectado.");
        try
        {
            device.Connect();
            return new Session(device);
        }
        catch
        {
            device.Dispose();
            throw;
        }
    }

    private static List<MediaDevice> All() => MediaDeviceManager.Instance.GetDevices()?.ToList() ?? [];

    private sealed class Session(MediaDevice device) : IWpdSession
    {
        public IReadOnlyList<string> Folders(string path) =>
            device.DirectoryExists(path) ? device.GetDirectories(path).Select(p => Path.GetFileName(p)).ToList() : [];

        public IReadOnlyList<string> Files(string path) =>
            device.DirectoryExists(path) ? device.GetFiles(path).Select(p => Path.GetFileName(p)).ToList() : [];

        public long? Length(string path) => device.FileExists(path) ? (long)device.GetFileInfo(path).Length : null;
        public void CreateFolder(string path) => device.CreateDirectory(path);
        public void Upload(Stream content, string path) => device.UploadFile(content, path);
        public void Delete(string path) => device.DeleteFile(path);
        public void Rename(string path, string newName) => device.Rename(path, newName);

        public void Dispose()
        {
            try
            {
                device.Disconnect();
            }
            // O aparelho pode já ter saído do cabo; o erro que importa é o da operação.
            catch (Exception)
            {
            }
            device.Dispose();
        }
    }
}
