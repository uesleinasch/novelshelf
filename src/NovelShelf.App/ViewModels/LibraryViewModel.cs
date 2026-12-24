using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NovelShelf.App.Services;
using NovelShelf.Core.Books;
using NovelShelf.Core.Comics;
using NovelShelf.Core.Downloading;
using NovelShelf.Core.Import;
using NovelShelf.Core.Library;
using NovelShelf.Devices;

namespace NovelShelf.App.ViewModels;

public sealed partial class LibraryItemViewModel : ViewModelBase
{
    private readonly LibraryStore _store;

    public LibraryItemViewModel(LibraryNovel novel, CoverLoader covers, LibraryStore store, LibraryViewModel owner)
    {
        Owner = owner;
        SiteName = owner.SiteNameFor(novel);
        _novel = novel;
        _store = store;
        _rightToLeft = novel.RightToLeft;
        _ = LoadCoverAsync(covers);
    }

    public LibraryViewModel Owner { get; }
    public string SiteName { get; }

    public bool IsComic => Novel.Kind == WorkKind.Comic;
    public bool CanReplaceFile => Novel.IsLocal && !IsComic;

    [ObservableProperty]
    private bool _rightToLeft;

    partial void OnRightToLeftChanged(bool value) => _store.SetRightToLeft(Novel.Id, value);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Progress), nameof(KindleStatus), nameof(KindleBadge), nameof(PendingForKindle), nameof(VolumeSize), nameof(VolumeSummary))]
    private LibraryNovel _novel;

    [ObservableProperty]
    private Bitmap? _cover;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QueueText), nameof(InQueue), nameof(CanPauseDownload), nameof(CanResumeDownload), nameof(QueueMaximum), nameof(QueueValue))]
    private DownloadJob? _job;

    public bool InQueue => Job is { IsPending: true } or { State: DownloadState.Failed };
    public string? QueueText => InQueue ? DownloadText.Describe(Job!) : null;
    public bool CanPauseDownload => Job?.State is DownloadState.Queued or DownloadState.Running;
    public bool CanResumeDownload => Job?.State is DownloadState.Paused or DownloadState.Failed;
    public double QueueMaximum => Math.Max(1, Job?.Requested ?? 1);
    public double QueueValue => Job?.Done ?? 0;

    public string Progress => Novel.IsLocal ? $"{Novel.DownloadedChapters} capítulos"
        : Novel.RemoteChapterCount is { } total
        ? $"{Novel.DownloadedChapters} de {total} capítulos baixados"
        : $"{Novel.DownloadedChapters} capítulos baixados";

    public int PendingForKindle => Math.Max(0, Novel.DownloadedChapters - Novel.SentChapterCount);

    public string KindleStatus => Novel.SentAt is null
        ? "Ainda não enviado ao Kindle"
        : PendingForKindle > 0
            ? $"Kindle tem {Novel.SentChapterCount} capítulos — {PendingForKindle} novos para enviar"
            : MarkedForResend
                ? $"Kindle tem {Novel.SentChapterCount} capítulos — marcado para reenviar"
                : $"Kindle em dia ({Novel.SentChapterCount} capítulos)";

    private bool MarkedForResend => Novel.NeedsResend || Novel.VolumeLayoutChanged || Novel.ResendMarked;

    public double VolumeSize
    {
        get => Novel.VolumeSize;
        set
        {
            var size = double.IsNaN(value) ? 0 : (int)Math.Clamp(value, 0, 5000);
            if (size == Novel.VolumeSize)
                return;
            _store.SetVolumeSize(Novel.Id, size);
            Novel = _store.GetNovel(Novel.Id) ?? Novel;
        }
    }

    public string VolumeSummary => Volumes.Describe(Novel.DownloadedChapters, Novel.VolumeSize)
        + (Novel.VolumeLayoutChanged ? " No próximo envio os arquivos antigos desta obra saem do Kindle." : "");

    public string ExportMenuHeader => IsComic ? "Converter para Kindle" : "Gerar livro";

    public string KindleBadge => Novel.SentAt is null
        ? "Não enviado"
        : PendingForKindle > 0
            ? $"{PendingForKindle} novos para o Kindle"
            : MarkedForResend
                ? "Reenviar ao Kindle"
                : "Kindle em dia";

    private async Task LoadCoverAsync(CoverLoader covers) => Cover = await covers.LoadAsync(Novel);
}

public sealed partial class LibraryViewModel(AppServices services, KindleViewModel kindle, Action<long> openLayout) : ViewModelBase
{
    private List<LibraryItemViewModel> _all = [];
    private bool _rebuildingSites;

    public ObservableCollection<LibraryItemViewModel> Novels { get; } = [];
    public KindleViewModel Kindle => kindle;

    public static IReadOnlyList<Choice<WorkKind?>> KindOptions { get; } =
    [
        new("Todos os tipos", null),
        new("Novels e livros", WorkKind.Novel),
        new("Mangás e HQs", WorkKind.Comic),
    ];

    public static IReadOnlyList<Choice<KindleState?>> KindleOptions { get; } =
    [
        new("Qualquer situação", null),
        new("Novos para enviar", KindleState.Pending),
        new("Kindle em dia", KindleState.UpToDate),
        new("Nunca enviados", KindleState.NeverSent),
    ];

    public static IReadOnlyList<Choice<LibrarySort>> SortOptions { get; } =
    [
        new("Atualizados", LibrarySort.Updated),
        new("Título (A–Z)", LibrarySort.Title),
        new("Adicionados", LibrarySort.Added),
    ];

    public ObservableCollection<Choice<string?>> SiteOptions { get; } = [new("Todos os sites", null)];

    [ObservableProperty]
    private Choice<WorkKind?>? _kindFilter = KindOptions[0];

    [ObservableProperty]
    private Choice<string?>? _siteFilter;

    [ObservableProperty]
    private Choice<KindleState?>? _kindleFilter = KindleOptions[0];

    [ObservableProperty]
    private Choice<LibrarySort>? _sortOrder = SortOptions[0];

    [ObservableProperty]
    private string _searchText = "";

    partial void OnKindFilterChanged(Choice<WorkKind?>? value) => ApplyFilter();
    partial void OnSiteFilterChanged(Choice<string?>? value)
    {
        if (!_rebuildingSites)
            ApplyFilter();
    }
    partial void OnKindleFilterChanged(Choice<KindleState?>? value) => ApplyFilter();
    partial void OnSortOrderChanged(Choice<LibrarySort>? value) => ApplyFilter();
    partial void OnSearchTextChanged(string value) => ApplyFilter();

    private LibraryFilter CurrentFilter => new(KindFilter?.Value, SiteFilter?.Value, KindleFilter?.Value, SearchText,
        SortOrder?.Value ?? LibrarySort.Updated);

    public bool IsFiltered => CurrentFilter.IsActive;
    public bool HasNoMatches => _all.Count > 0 && Novels.Count == 0;

    [RelayCommand]
    private void ClearFilters()
    {
        KindFilter = KindOptions[0];
        SiteFilter = SiteOptions[0];
        KindleFilter = KindleOptions[0];
        SearchText = "";
    }

    public string SiteNameFor(LibraryNovel novel) => novel.SourceName
        ?? services.Sources.All.FirstOrDefault(s => s.Id == novel.SourceId)?.Name ?? novel.SourceId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(DownloadDescription), nameof(ExportHeader), nameof(ExportDescription), nameof(ExportButton))]
    [NotifyCanExecuteChangedFor(nameof(DownloadCommand), nameof(SendToKindleCommand), nameof(ExportCommand), nameof(RemoveCommand), nameof(AdjustLayoutCommand))]
    private LibraryItemViewModel? _selected;

    public string DownloadDescription => Selected?.IsComic == true
        ? "Baixa as páginas dos próximos capítulos para o PC."
        : "Continua do último capítulo salvo no PC.";

    public string ExportHeader => Selected?.IsComic == true ? "Converter para Kindle" : "Arquivos no PC";

    public string ExportDescription => Selected?.IsComic == true
        ? $"Corta as margens e ajusta as páginas à tela do {services.KindleProfile.Name}. Troque o modelo na página Kindle."
        : "Gera EPUB e AZW3 com todos os capítulos salvos no PC.";

    public string ExportButton => Selected?.IsComic == true ? "Converter" : "Gerar livro";

    [ObservableProperty]
    private double _chaptersToDownload = 50;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DownloadCommand), nameof(SendToKindleCommand), nameof(ExportCommand), nameof(RemoveCommand), nameof(EjectKindleCommand), nameof(AdjustLayoutCommand))]
    [NotifyCanExecuteChangedFor(nameof(SendItemToKindleCommand), nameof(ExportItemCommand), nameof(RemoveItemCommand), nameof(ResendItemCommand), nameof(ReplaceFileItemCommand), nameof(EditItemCommand))]
    private bool _isBusy;

    public Func<ResendViewModel, Task<bool>>? ConfirmResend { get; set; }
    public Func<IReadOnlyList<SeriesChoice>, Task<bool>>? ConfirmSeries { get; set; }
    public Func<LibraryNovel, Task<string?>>? ChooseReplacement { get; set; }
    public Func<EditWorkViewModel, Task<bool>>? EditDetails { get; set; }

    [ObservableProperty]
    private bool _isGridView = services.Settings.LibraryGrid;

    partial void OnIsGridViewChanged(bool value)
    {
        services.Settings.LibraryGrid = value;
        services.Settings.Save();
    }

    [RelayCommand]
    private void ShowList() => IsGridView = false;

    [RelayCommand]
    private void ShowGrid() => IsGridView = true;

    [ObservableProperty]
    private double _progressValue;

    [ObservableProperty]
    private double _progressMaximum = 1;

    [ObservableProperty]
    private string? _statusTitle;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private bool _statusIsError;

    public bool HasSelection => Selected is not null;
    public bool HasNovels => _all.Count > 0;

    public void Reload(long? select = null)
    {
        var keep = select ?? Selected?.Novel.Id;
        _all = services.Library.GetNovels()
            .Select(novel => new LibraryItemViewModel(novel, services.Covers, services.Library, this)
            {
                Job = services.Downloads.Queue.Find(novel.Id),
            })
            .ToList();
        RebuildSites();
        if (select is not null && _all.FirstOrDefault(n => n.Novel.Id == select) is { } wanted
            && CurrentFilter.Apply([wanted], i => i.Novel, i => i.SiteName).Count == 0)
            ClearFilters();
        ApplyFilter(keep);
        OnPropertyChanged(nameof(HasNovels));
        ResendItemCommand.NotifyCanExecuteChanged();
    }

    private void RebuildSites()
    {
        var current = SiteFilter?.Value;
        _rebuildingSites = true;
        try
        {
            SiteOptions.Clear();
            SiteOptions.Add(new Choice<string?>("Todos os sites", null));
            foreach (var site in _all.Select(i => i.SiteName).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase))
                SiteOptions.Add(new Choice<string?>(site, site));
            SiteFilter = SiteOptions.FirstOrDefault(o => o.Value == current) ?? SiteOptions[0];
        }
        finally
        {
            _rebuildingSites = false;
        }
    }

    private void ApplyFilter(long? keep = null)
    {
        keep ??= Selected?.Novel.Id;
        var visible = CurrentFilter.Apply(_all, i => i.Novel, i => i.SiteName);
        Novels.Clear();
        foreach (var item in visible)
            Novels.Add(item);
        Selected = Novels.FirstOrDefault(n => n.Novel.Id == keep) ?? Novels.FirstOrDefault();
        OnPropertyChanged(nameof(HasNoMatches));
        OnPropertyChanged(nameof(IsFiltered));
    }

    private bool CanAct() => Selected is not null && !IsBusy;

    private bool HasSelectionToDownload() => Selected is not null;

    [RelayCommand(CanExecute = nameof(HasSelectionToDownload))]
    private void Download() => Enqueue(Selected!);

    private void Enqueue(LibraryItemViewModel item)
    {
        services.Downloads.Enqueue(item.Novel, (int)ChaptersToDownload);
        item.Job = services.Downloads.Queue.Find(item.Novel.Id);
    }

    [RelayCommand]
    private void PauseDownload(LibraryItemViewModel item) => services.Downloads.Queue.Pause(item.Novel.Id);

    [RelayCommand]
    private void ResumeDownload(LibraryItemViewModel item) => services.Downloads.Queue.Resume(item.Novel.Id);

    [RelayCommand]
    private void CancelDownload(LibraryItemViewModel item) => services.Downloads.Queue.Remove(item.Novel.Id);

    public void OnDownloadsUpdated()
    {
        foreach (var item in _all)
        {
            var job = services.Downloads.Queue.Find(item.Novel.Id);
            if (job is not null && (job.Done != item.Job?.Done || job.State != item.Job?.State))
                Refresh(item);
            item.Job = job;
        }
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task ExportAsync()
    {
        var item = Selected!;
        await RunAsync(item.IsComic ? "Convertendo para o Kindle" : "Gerando livro", async () =>
        {
            var export = await services.Delivery.ExportAsync(item.Novel, ComicProgress(item));
            var formats = export.Books[0].EpubPath is null ? "AZW3" : "EPUB e AZW3";
            Success(item.IsComic ? "Convertido" : "Livro gerado", (export.Books.Count == 1
                ? $"{formats} com {export.TotalChapters} capítulos em {services.Paths.Books}"
                : $"{export.Books.Count} volumes ({formats}) com {export.TotalChapters} capítulos em {services.Paths.Books}") + MissingImages(export.MissingImages));
        });
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task SendToKindleAsync()
    {
        var item = Selected!;
        await RunAsync("Enviando para o Kindle", async () =>
        {
            var device = await kindle.EnsureDeviceAsync()
                ?? throw new InvalidOperationException("Nenhum Kindle encontrado. Conecte o cabo USB e desbloqueie a tela do Kindle.");
            var status = new Progress<string>(m => StatusMessage = m);
            var result = await services.Delivery.SendAsync(device, item.Novel, ComicProgress(item), status);
            Refresh(item);
            var what = result.Volumes == 1 ? "1 livro" : $"{result.Volumes} volumes";
            var removed = result.Removed.Count == 0 ? "" : $" Arquivos antigos removidos: {string.Join(", ", result.Removed)}.";
            Success("Enviado", $"{what} ({result.ChapterCount} capítulos) em {device.Name}: {result.TargetFolder}.{removed} Ejete o Kindle para ele atualizar a biblioteca.{MissingImages(result.MissingImages)}");
        });
    }

    private static string MissingImages(int count) => count == 0 ? ""
        : $" (Imagens do texto que não estão neste PC: {count}. Importe o arquivo original de novo para repor.)";

    private Progress<ComicExportProgress>? ComicProgress(LibraryItemViewModel item) => !item.IsComic ? null : new(p =>
    {
        ProgressMaximum = Math.Max(1, p.Total);
        ProgressValue = p.Done;
        StatusMessage = p.Done < p.Total ? $"Ajustando páginas: {p.Done + 1}/{p.Total} — {p.ChapterTitle}" : "Montando o AZW3...";
    });

    private bool CanEject() => !IsBusy;

    [RelayCommand]
    private void DownloadItem(LibraryItemViewModel item)
    {
        Selected = item;
        Enqueue(item);
    }

    [RelayCommand(CanExecute = nameof(CanEject))]
    private Task SendItemToKindleAsync(LibraryItemViewModel item) => RunOnAsync(item, SendToKindleCommand);

    [RelayCommand(CanExecute = nameof(CanResend))]
    private async Task ResendItemAsync(LibraryItemViewModel item)
    {
        Selected = item;
        if (ConfirmResend is null)
            return;
        var resend = new ResendViewModel(item.Novel);
        if (!await ConfirmResend(resend))
            return;
        var what = resend.Apply(services.Library);
        Refresh(item);
        Success("Marcado para reenviar", $"{item.Novel.Title} — {what}. Sai no próximo envio ao Kindle.");
    }

    private bool CanResend(LibraryItemViewModel? item) => !IsBusy && item?.Novel.SentAt is not null;

    [RelayCommand(CanExecute = nameof(CanEject))]
    private Task ExportItemAsync(LibraryItemViewModel item) => RunOnAsync(item, ExportCommand);

    [RelayCommand(CanExecute = nameof(CanEject))]
    private void RemoveItem(LibraryItemViewModel item)
    {
        Selected = item;
        if (RemoveCommand.CanExecute(null))
            RemoveCommand.Execute(null);
    }

    private async Task RunOnAsync(LibraryItemViewModel item, IAsyncRelayCommand command)
    {
        Selected = item;
        if (command.CanExecute(null))
            await command.ExecuteAsync(null);
    }

    [RelayCommand(CanExecute = nameof(CanEject))]
    private async Task EjectKindleAsync()
    {
        await RunAsync("Ejetando o Kindle", async () =>
        {
            if (!kindle.IsConnected)
                await kindle.DetectAsync();
            Success("Pode desconectar", await kindle.EjectSelectedAsync());
        });
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void AdjustLayout() => openLayout(Selected!.Novel.Id);

    [RelayCommand]
    private void OpenBooksFolder()
    {
        Process.Start(new ProcessStartInfo(services.Paths.Books) { UseShellExecute = true });
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void Remove()
    {
        var item = Selected!;
        services.Downloads.Queue.Remove(item.Novel.Id);
        services.Library.DeleteNovel(item.Novel.Id);
        try
        {
            services.Covers.Forget(item.Novel.Id);
            services.Covers.ForgetOwn(item.Novel.BookId);
            if (item.IsComic && Directory.Exists(services.ComicDownloader.ChapterRoot(item.Novel.Id)))
                Directory.Delete(services.ComicDownloader.ChapterRoot(item.Novel.Id), recursive: true);
            if (item.Novel.IsLocal)
                services.Importer.Forget(item.Novel);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ShowSyncMessage(new SyncMessage("Obra removida", $"Alguns arquivos dela ficaram no disco: {e.Message}", IsError: true));
        }
        Reload();
    }

    private void Refresh(LibraryItemViewModel item)
    {
        if (services.Library.GetNovel(item.Novel.Id) is { } updated)
            item.Novel = updated;
        ResendItemCommand.NotifyCanExecuteChanged();
    }

    private async Task RunAsync(string title, Func<Task> action)
    {
        IsBusy = true;
        StatusIsError = false;
        StatusTitle = title;
        StatusMessage = "";
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
            Refresh(Selected!);
            Success("Cancelado", "Os capítulos já baixados continuam salvos.");
        }
        catch (Exception e) when (e is HttpRequestException or InvalidOperationException or IOException or UnauthorizedAccessException or FormatException)
        {
            StatusIsError = true;
            StatusTitle = "Erro";
            StatusMessage = e.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [ObservableProperty]
    private string? _syncTitle;

    [ObservableProperty]
    private string? _syncText;

    [ObservableProperty]
    private FluentAvalonia.UI.Controls.FAInfoBarSeverity _syncSeverity;

    [ObservableProperty]
    private bool _isSyncOpen;

    [RelayCommand]
    private void CheckForNewChapters()
    {
        var count = services.AutoSync.StartRound();
        ShowSyncMessage(new SyncMessage("Capítulos novos", count == 0
            ? "Nenhuma obra para atualizar. Só entram as obras já baixadas até o último capítulo."
            : $"Procurando capítulos novos em {count} obras. Acompanhe na página Downloads."));
    }

    [ObservableProperty]
    private bool _isFileTaskRunning;

    public Task ImportFilesAsync(IReadOnlyList<string> paths) => RunHoldingAsync("Importar arquivo", () => ImportAsync(paths));

    [RelayCommand(CanExecute = nameof(CanReplaceFile))]
    private async Task ReplaceFileItemAsync(LibraryItemViewModel item)
    {
        Selected = item;
        if (ChooseReplacement is null || await ChooseReplacement(item.Novel) is not { } path)
            return;
        await RunHoldingAsync("Trocar arquivo", async () =>
        {
            var name = Path.GetFileName(path);
            ShowSyncMessage(new SyncMessage("Trocando arquivo", name));
            var (work, replaced, skippedImages) = await Task.Run(() => services.Importer.Replace(item.Novel.Id, path));
            services.Covers.Refresh(work.Id);
            Reload(work.Id);
            ShowSyncMessage(new SyncMessage("Trocar arquivo", !replaced
                ? $"{name} é o mesmo arquivo que {work.Title} já usa. Nada mudou."
                : $"{work.Title} agora usa {name}, com {work.DownloadedChapters} capítulos."
                    + SkippedImages(skippedImages) + (work.NeedsResend ? " Ficou marcada para reenvio ao Kindle." : "")));
        });
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task EditItemAsync(LibraryItemViewModel item)
    {
        Selected = item;
        var edit = new EditWorkViewModel(item.Novel, item.Cover, services.Covers);
        do
        {
            if (EditDetails is null || !await EditDetails(edit))
                return;
            edit.Error = IsHolding ? HoldingMessage : null;
        }
        while (edit.Error is not null);
        await RunHoldingAsync("Editar detalhes", () =>
        {
            edit.Apply(services.Library);
            Reload(item.Novel.Id);
            var work = Selected!.Novel;
            ShowSyncMessage(new SyncMessage("Editar detalhes", $"{work.Title} foi atualizada." + (work.NeedsResend ? " Está marcada para reenvio ao Kindle." : "")));
            return Task.CompletedTask;
        });
    }

    private bool CanEdit(LibraryItemViewModel? item) => !IsBusy && item is not null;

    private bool CanReplaceFile(LibraryItemViewModel? item) => !IsBusy && item is { CanReplaceFile: true };

    private static string SkippedImages(int count) => count switch
    {
        0 => "",
        1 => " 1 imagem do texto ficou de fora.",
        _ => $" {count} imagens do texto ficaram de fora.",
    };

    private const string HoldingMessage = "Há um livro sendo gerado ou enviado. Espere terminar e tente de novo.";

    private bool IsHolding => IsBusy || services.AutoSync.IsSending;

    private Task RunHoldingAsync(string title, Func<Task> action) => RunFileTaskAsync(title, async () =>
    {
        if (IsHolding)
            throw new InvalidOperationException(HoldingMessage);
        IsBusy = true;
        services.AutoSync.HoldSending();
        try
        {
            await action();
        }
        finally
        {
            services.AutoSync.ReleaseSending();
            IsBusy = false;
        }
    });

    private async Task ImportAsync(IReadOnlyList<string> paths)
    {
        var done = new List<string>();
        var failed = new List<string>();
        async Task Try(string path, Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                failed.Add($"{Path.GetFileName(path)}: {e.Message}");
            }
        }

        var comics = new List<ComicFile>();
        long? last = null;
        async Task ImportText(string path)
        {
            var (work, added, skippedImages, restoredImages) = await Task.Run(() => services.Importer.Import(path));
            last = work.Id;
            done.Add(added
                ? $"{work.Title} entrou na biblioteca com {work.DownloadedChapters} capítulos." + SkippedImages(skippedImages)
                : restoredImages > 0
                    ? $"As imagens de {work.Title} voltaram. Se ela já foi ao Kindle, ficou marcada para reenvio."
                    : AlreadyThere(path, work));
        }

        foreach (var path in paths)
            await Try(path, async () =>
            {
                if (LocalComicImporter.Accepts(path))
                {
                    comics.Add(await Task.Run(() => services.ComicImporter.Inspect(path)));
                    return;
                }
                await ImportText(path);
            });

        var choices = comics.Where(c => c.Work is null).GroupBy(c => (LocalComicImporter.SeriesKey(c.Info.Series), LocalComicImporter.IsPdf(c.Path), c.LooksLikeText))
            .Select(g => new SeriesChoice(g.ToList())).ToList();
        if (choices.Count > 0 && (ConfirmSeries is null || !await ConfirmSeries(choices)))
            comics.RemoveAll(c => c.Work is null);

        foreach (var file in comics)
            await Try(file.Path, async () =>
            {
                var choice = choices.FirstOrDefault(c => c.Files.Contains(file));
                var name = Path.GetFileName(file.Path);
                ShowSyncMessage(new SyncMessage("Importando", name));
                if (choice?.AsText ?? file.Work is { Kind: WorkKind.Novel })
                {
                    await ImportText(file.Path);
                    return;
                }
                var series = choice?.Chosen ?? file.Info.Series;
                var progress = new Progress<string>(p => SyncText = $"{name}: {p}");
                var (work, result) = await Task.Run(() => services.ComicImporter.Import(file, series, progress));
                services.Covers.Refresh(work.Id);
                last = work.Id;
                done.Add(result switch
                {
                    ComicImport.Added => $"{Path.GetFileName(file.Path)} entrou em {work.Title}.",
                    ComicImport.PagesRestored => $"As páginas de {Path.GetFileName(file.Path)} voltaram para {work.Title}.",
                    _ => AlreadyThere(file.Path, work),
                });
            });

        if (last is { } id)
            Reload(id);
        if (done.Count + failed.Count > 0)
            ShowSyncMessage(new SyncMessage("Importar arquivo", string.Join('\n', failed.Concat(done)), IsError: failed.Count > 0));
    }

    private static string AlreadyThere(string path, LibraryNovel work) =>
        $"{Path.GetFileName(path)} já está na biblioteca: {work.Title}" + (LocalComicImporter.IsPdf(path)
            ? $" ({(work.Kind == WorkKind.Comic ? "como páginas" : "como texto")}). Para importar do outro jeito, remova a obra antes."
            : ".");

    public Task ExportBackupAsync(string path) => RunFileTaskAsync("Backup", async () =>
    {
        await Task.Run(() => services.Backup.Export(path));
        ShowSyncMessage(new SyncMessage("Backup", $"Backup salvo em {path}. Livros gerados e páginas de mangás e HQs não entram no arquivo, nem os originais importados e as imagens deles."));
    });

    public Task RestoreBackupAsync(string path) => RunFileTaskAsync("Restaurar backup", async () =>
    {
        if (IsBusy || services.AutoSync.IsSending)
            throw new InvalidOperationException("Há um livro sendo gerado ou enviado. Espere terminar e tente de novo.");
        IsBusy = true;
        services.AutoSync.HoldSending();
        try
        {
            await Task.Run(() => services.Backup.PrepareRestore(path));
        }
        catch
        {
            services.AutoSync.ReleaseSending();
            throw;
        }
        finally
        {
            IsBusy = false;
        }
        (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
    });

    private async Task RunFileTaskAsync(string title, Func<Task> action)
    {
        IsFileTaskRunning = true;
        try
        {
            await action();
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            ShowSyncMessage(new SyncMessage(title, e.Message, IsError: true));
        }
        finally
        {
            IsFileTaskRunning = false;
        }
    }

    public void ShowSyncMessage(SyncMessage message)
    {
        SyncSeverity = message.IsError
            ? FluentAvalonia.UI.Controls.FAInfoBarSeverity.Error
            : FluentAvalonia.UI.Controls.FAInfoBarSeverity.Informational;
        SyncTitle = message.Title;
        SyncText = message.Text;
        IsSyncOpen = true;
    }

    private void Success(string title, string message)
    {
        StatusIsError = false;
        StatusTitle = title;
        StatusMessage = message;
    }
}
