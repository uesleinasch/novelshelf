using NovelShelf.Comics;
using NovelShelf.Core.Books;
using NovelShelf.Core.Comics;
using NovelShelf.Vision;
using NovelShelf.Core.Downloading;
using NovelShelf.Core.Import;
using NovelShelf.Core.Library;
using NovelShelf.Core.Net;
using NovelShelf.Core.Sources;
using NovelShelf.Devices;
using NovelShelf.Sources.Illusia;
using NovelShelf.Sources.NovelMania;
using NovelShelf.Suwayomi;

namespace NovelShelf.App.Services;

public sealed class AppServices
{
    public AppServices(AppPaths paths)
    {
        paths.EnsureCreated();
        Paths = paths;
        Backup = new LibraryBackup(paths);
        Settings = AppSettings.Load(paths.Settings);
        Http = new PoliteHttpClient(TimeSpan.FromSeconds(1.5));
        Sources = new SourceRegistry([new NovelManiaSource(Http), new IllusiaSource(Http)]);
        Library = new LibraryStore(paths.Database);
        Importer = new LocalImporter(Library, paths);
        Downloader = new ChapterDownloader(Library, Sources);
        Exporter = new BookExporter(Library, paths, Http, Sources);
        Locator = new KindleLocator();
        Sender = new KindleSender();
        Ejector = new KindleEjector();

        var mangaPaths = new SuwayomiPaths(Path.Combine(paths.Root, "suwayomi"));
        var downloads = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        downloads.DefaultRequestHeaders.UserAgent.ParseAdd("NovelShelf");
        var local = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        var installer = new SuwayomiInstaller(mangaPaths, downloads);
        var server = new SuwayomiServer(mangaPaths, installer, local);
        var client = new SuwayomiClient(local, () => server.BaseUrl);
        Manga = new MangaBackend(installer, server, client,
            new FlareSolverr(Path.Combine(paths.Root, "flaresolverr"), installer, local), Settings.UseFlareSolverr);
        ComicDownloader = new ComicDownloader(Library, client, paths);
        ComicImporter = new LocalComicImporter(Library, paths, ComicDownloader);
        TextModel = new TextModel(Path.Combine(paths.Root, "models"), downloads);
        PanelModel = new PanelModel(Path.Combine(paths.Root, "models"), downloads);
        ComicExporter = new ComicExporter(Library, paths, ComicDownloader, () => TextModel.Detector, () => PanelModel.Detector);
        ComicPageCache = new ComicPageCache(paths);
        Covers = new CoverLoader(paths);
        Downloads = new DownloadService(this);
        Delivery = new KindleDelivery(this);
        AutoSync = new AutoSyncService(this);
    }

    public AppPaths Paths { get; }
    public LibraryBackup Backup { get; }
    public AppSettings Settings { get; }
    public PoliteHttpClient Http { get; }
    public SourceRegistry Sources { get; }
    public LibraryStore Library { get; }
    public LocalImporter Importer { get; }
    public LocalComicImporter ComicImporter { get; }
    public ChapterDownloader Downloader { get; }
    public BookExporter Exporter { get; }
    public KindleLocator Locator { get; }
    public KindleSender Sender { get; }
    public KindleEjector Ejector { get; }
    public MangaBackend Manga { get; }
    public ComicDownloader ComicDownloader { get; }
    public ComicExporter ComicExporter { get; }
    public ComicPageCache ComicPageCache { get; }
    public TextModel TextModel { get; }
    public PanelModel PanelModel { get; }
    public CoverLoader Covers { get; }
    public DownloadService Downloads { get; }
    public KindleDelivery Delivery { get; }
    public AutoSyncService AutoSync { get; }

    public KindleProfile KindleProfile => KindleProfile.Get(Settings.KindleProfile);
}
