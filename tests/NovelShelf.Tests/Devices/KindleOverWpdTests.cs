using NovelShelf.Devices;

namespace NovelShelf.Tests.Devices;

public sealed class KindleOverWpdTests : IDisposable
{
    private const string KindleId = @"\\?\usb#vid_1949&pid_9981#g000aa#{6ac27878-a6fa-4155-ba85-f98f491d4f33}";
    private const string Thumbnail = "thumbnail_x_EBOK_portrait.jpg";
    private static readonly string Root = P("", "Internal Storage");
    private static readonly string Books = P(Root, "documents", "NovelShelf");

    private readonly string _dir = Directory.CreateTempSubdirectory("novelshelf-wpd-").FullName;
    private readonly FakeWpd _wpd = new();
    private readonly KindleDevice _device = new("Kindle", Root, KindleConnection.Mtp, KindleId);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string P(params string[] parts) => string.Join(Path.DirectorySeparatorChar, parts);

    public KindleOverWpdTests() => _wpd.Add(KindleId, "Kindle Paperwhite", P(Root, "documents"), P(Root, "system", "thumbnails"));

    public void Dispose()
    {
        Assert.Equal(0, _wpd.OpenSessions);
        Directory.Delete(_dir, recursive: true);
    }

    private sealed class FakeWpd : IWpd
    {
        private readonly Dictionary<string, string> _names = [];
        private readonly Dictionary<string, HashSet<string>> _folders = [];

        public Dictionary<string, byte[]> Files { get; } = [];
        public List<string> Log { get; } = [];
        public int OpenSessions { get; private set; }
        public int Opened { get; private set; }
        public bool Broken { get; set; }
        public Action<string>? Before { get; set; }
        public bool RenameThrowsAfterwards { get; set; }
        public int? CutUploadAt { get; set; }

        public void Add(string id, string name, params string[] folders)
        {
            _names[id] = name;
            _folders[id] = [.. folders];
        }

        public void Unplug(string id) => _names.Remove(id);

        public IReadOnlyList<(string Id, string Name)> Devices() =>
            Broken ? throw new AggregateException("COM") : _names.Select(n => (n.Key, n.Value)).ToList();

        public IWpdSession Open(string id)
        {
            if (!_names.ContainsKey(id))
                throw new IOException("o aparelho não está mais conectado.");
            Opened++;
            OpenSessions++;
            return new Session(this, id);
        }

        private sealed class Session(FakeWpd wpd, string id) : IWpdSession
        {
            private void Do(string action)
            {
                wpd.Before?.Invoke(action);
                if (!wpd._names.ContainsKey(id))
                    throw new AggregateException("Exception inside ThreadSafeWorker", new InvalidOperationException("E_DEVICE_GONE"));
                wpd.Log.Add(action);
            }

            public IReadOnlyList<string> Folders(string path)
            {
                Do("folders");
                var prefix = path.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                return wpd._folders[id].Where(f => f.StartsWith(prefix)).Select(f => f[prefix.Length..].Split(Path.DirectorySeparatorChar)[0]).Distinct().ToList();
            }

            public IReadOnlyList<string> Files(string path) =>
                wpd.Files.Keys.Where(f => Path.GetDirectoryName(f) == path).Select(f => Path.GetFileName(f)).ToList();

            public long? Length(string path)
            {
                Do("length");
                return wpd.Files.TryGetValue(path, out var content) ? content.Length : null;
            }

            public void CreateFolder(string path)
            {
                Do("mkdir " + path);
                wpd._folders[id].Add(path);
            }

            public void Upload(Stream content, string path)
            {
                Do("upload " + Path.GetFileName(path));
                if (wpd.Files.ContainsKey(path))
                    throw new IOException($"File {path} already exists");
                Assert.Contains(Path.GetDirectoryName(path)!, wpd._folders[id]);
                using var copy = new MemoryStream();
                content.CopyTo(copy);
                wpd.Files[path] = copy.ToArray()[..Math.Min((int)copy.Length, wpd.CutUploadAt ?? int.MaxValue)];
            }

            public void Delete(string path)
            {
                Do("delete " + Path.GetFileName(path));
                Assert.True(wpd.Files.Remove(path));
            }

            public void Rename(string path, string newName)
            {
                Do("rename " + newName);
                if (!wpd.Files.Remove(path, out var content))
                    throw new FileNotFoundException(path);
                wpd.Files[P(Path.GetDirectoryName(path)!, newName)] = content;
                if (wpd.RenameThrowsAfterwards)
                    throw new AggregateException(new NullReferenceException());
            }

            public void Dispose() => wpd.OpenSessions--;
        }
    }

    private async Task<SendResult> Send(string content, byte[]? thumbnail = null)
    {
        var book = Path.Combine(_dir, "livro.azw3");
        await File.WriteAllTextAsync(book, content, Ct);
        return await new KindleSender(wpd: _wpd).SendAsync(_device, new SendRequest(book, "x.azw3", thumbnail, thumbnail is null ? null : Thumbnail), Ct);
    }

    private string[] Changes() => _wpd.Log.Where(l => l is not ("folders" or "length")).ToArray();
    private string Book() => System.Text.Encoding.UTF8.GetString(_wpd.Files[P(Books, "x.azw3")]);

    [Fact]
    public async Task New_book_arrives_whole_before_the_old_one_leaves()
    {
        await Send("v1");
        _wpd.Files[P(Root, "documents", "outro.azw3")] = [1];
        _wpd.Log.Clear();

        var result = await Send("versão 2", [1, 2, 3]);

        Assert.Equal(["upload x.azw3.part", "delete x.azw3", "rename x.azw3", $"upload {Thumbnail}"], Changes());
        Assert.Equal(("versão 2", P(Books, "x.azw3"), true), (Book(), result.TargetPath, result.ThumbnailWritten));
        Assert.Equal([1, 2, 3], _wpd.Files[P(Root, "system", "thumbnails", Thumbnail)]);
        Assert.Equal(3, _wpd.Files.Count);

        Assert.True((await Send("v3", [4])).ThumbnailWritten);
        Assert.Equal([4], _wpd.Files[P(Root, "system", "thumbnails", Thumbnail)]);
    }

    [Fact]
    public async Task Short_copy_keeps_the_old_book_and_leaves_no_rest()
    {
        await Send("v1");
        _wpd.CutUploadAt = 3;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Send("versão 2"));

        Assert.Contains("chegaram 3 de", error.Message);
        Assert.Equal("v1", Book());
        Assert.Single(_wpd.Files);
    }

    [Fact]
    public async Task Unplugging_during_the_copy_is_a_clear_error_and_the_next_send_recovers()
    {
        await Send("v1");
        _wpd.Before = action =>
        {
            if (!action.StartsWith("upload"))
                return;
            _wpd.Files[P(Books, "x.azw3.part")] = [1];
            _wpd.Unplug(KindleId);
        };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Send("versão 2"));
        Assert.Contains("Confira o cabo", error.Message);
        Assert.Contains("E_DEVICE_GONE", error.Message);
        Assert.Equal("v1", Book());
        Assert.Contains("não está mais conectado", (await Assert.ThrowsAsync<InvalidOperationException>(() => Send("versão 2"))).Message);

        _wpd.Before = null;
        _wpd.Add(KindleId, "Kindle", P(Root, "documents"), Books);
        Assert.False((await Send("versão 2", [1])).ThumbnailWritten);
        Assert.Equal("versão 2", Book());
        Assert.Single(_wpd.Files);
    }

    [Fact]
    public async Task Device_that_cannot_rename_gets_the_book_by_its_final_name()
    {
        await Send("v1");
        _wpd.Before = action => { if (action.StartsWith("rename")) throw new NotSupportedException(); };

        await Send("versão 2");

        Assert.Equal("versão 2", Book());
        Assert.Single(_wpd.Files);
    }

    [Fact]
    public async Task Rename_that_works_but_throws_is_not_sent_again()
    {
        await Send("v1");
        _wpd.RenameThrowsAfterwards = true;
        _wpd.Log.Clear();

        await Send("versão 2");

        Assert.Equal(["upload x.azw3.part", "delete x.azw3", "rename x.azw3"], Changes());
        Assert.Equal("versão 2", Book());
    }

    [Fact]
    public async Task Copy_that_vanishes_before_the_rename_is_sent_again()
    {
        await Send("v1");
        _wpd.Before = action => { if (action == "delete x.azw3") _wpd.Files.Remove(P(Books, "x.azw3.part")); };

        await Send("versão 2");

        Assert.Equal("versão 2", Book());
        Assert.Single(_wpd.Files);
    }

    [Fact]
    public async Task Thumbnail_failure_does_not_fail_the_book()
    {
        _wpd.Before = action => { if (action == "upload " + Thumbnail) throw new IOException("negado"); };

        Assert.False((await Send("v1", [1])).ThumbnailWritten);
        Assert.Equal("v1", Book());
    }

    [Fact]
    public async Task Only_the_chosen_files_of_our_folder_are_removed()
    {
        await Send("v1");
        _wpd.Files[P(Books, "x-vol-2.azw3")] = [1];
        _wpd.Files[P(Root, "documents", "x-vol-2.azw3")] = [1];

        var removed = await new KindleSender(wpd: _wpd).RemoveAsync(_device, name => name.Contains("vol"), Ct);

        Assert.Equal(["x-vol-2.azw3"], removed);
        Assert.Equal([P(Books, "x.azw3"), P(Root, "documents", "x-vol-2.azw3")], _wpd.Files.Keys.Order());
    }

    [Fact]
    public async Task Finds_only_amazon_devices_with_documents_and_opens_each_once()
    {
        var second = KindleId.Replace("g000aa", "g000bb").Replace("usb#vid", "USB#VID");
        _wpd.Add(second, "Kindle", P(Root, "documents"));
        _wpd.Add(KindleId.Replace("g000aa", "bloqueado"), "Kindle", Root);
        _wpd.Add(KindleId.Replace("1949", "04e8"), "Celular", P(Root, "documents"));
        _wpd.Add(@"\\?\swd#wpdbusenum#_??_usbstor#disk&ven_kindle#g000cc", "E:", P(Root, "documents"));
        var locator = new KindleLocator(new NoGio(), _ => [], _wpd);

        var found = await locator.FindAsync(Ct);

        Assert.Equal([_device with { Name = "Kindle Paperwhite" }, new KindleDevice("Kindle", Root, KindleConnection.Mtp, second)], found);
        Assert.Equal(2, found.Select(d => d.Id).Distinct().Count());
        Assert.Equal(3, _wpd.Opened);
        Assert.Equal(found, await locator.FindAsync(Ct));
        Assert.Equal(4, _wpd.Opened);

        Assert.True(await locator.IsReachableAsync(found[0]));
        _wpd.Unplug(KindleId);
        Assert.False(await locator.IsReachableAsync(found[0]));
        Assert.Equal([found[1]], await locator.FindAsync(Ct));

        _wpd.Broken = true;
        Assert.Empty(await locator.FindAsync(Ct));
        Assert.False(await locator.IsReachableAsync(found[1]));
    }

    [Fact]
    public async Task Ejecting_runs_no_command() => await new KindleEjector(new NoGio(fail: true)).EjectAsync(_device, Ct);

    private sealed class NoGio(bool fail = false) : IProcessRunner
    {
        public Task<(int ExitCode, string Output)> RunAsync(string file, IReadOnlyList<string> args, CancellationToken ct = default) =>
            fail ? throw new InvalidOperationException(file) : Task.FromResult((1, ""));
    }
}
