using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NovelShelf.Comics;
using NovelShelf.Core.Comics;
using NovelShelf.Core.Library;

namespace NovelShelf.App.ViewModels;

public sealed partial class CutPageItem(int index, PageCut plan, bool isManual) : ObservableObject
{
    public int Index { get; } = index;
    public string Label => $"Página {Index + 1}";
    public int Revision { get; set; }

    [ObservableProperty]
    private bool _isStale;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Detail), nameof(IsSuspect))]
    private PageCut _plan = plan;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Detail), nameof(IsSuspect))]
    private bool _isManual = isManual;

    public bool IsSuspect => !IsManual && Plan.IsSuspect;

    public string Detail => IsManual
        ? $"corte manual · {Screens(Plan.ScreenCount)}"
        : Plan.Kind is PageCutKind.PanelRows or PageCutKind.Panels && !Plan.IsSuspect
            ? $"{(Plan.Kind == PageCutKind.Panels ? "quadros" : "linhas de quadros")} · {Screens(Plan.ScreenCount)}"
        : Plan.IsSuspect
            ? $"{Describe(Plan.Suspicion)} · confiança {Plan.Confidence:P0}"
            : Screens(Plan.ScreenCount);

    private static string Screens(int count) => count == 1 ? "1 tela" : $"{count} telas";

    private static string Describe(PageSuspicion suspicion)
    {
        var reasons = new List<string>();
        if (suspicion.HasFlag(PageSuspicion.NoClearGutter))
            reasons.Add("sem calha clara");
        if (suspicion.HasFlag(PageSuspicion.TinyPiece))
            reasons.Add("pedaço minúsculo");
        if (suspicion.HasFlag(PageSuspicion.HugePiece))
            reasons.Add("pedaço gigante");
        if (suspicion.HasFlag(PageSuspicion.ModelInDoubt))
            reasons.Add("IA em dúvida");
        return string.Join(", ", reasons);
    }
}

public sealed partial class CutEditorViewModel : ViewModelBase
{
    private readonly LibraryStore _store;
    private readonly long _comicId;
    private readonly StoredComicChapter _chapter;
    private readonly PageCutHistory _history;
    private readonly IReadOnlyList<byte[]> _pages;
    private readonly ComicPageOptions _options;
    private readonly Action _close;
    private List<CutPageItem> _all = [];
    private bool _showingPage;

    public CutEditorViewModel(LibraryStore store, long comicId, StoredComicChapter chapter, IReadOnlyList<byte[]> pages,
        ComicPageOptions options, Action close)
    {
        _store = store;
        _comicId = comicId;
        _chapter = chapter;
        _history = new PageCutHistory(store, comicId, chapter.Key);
        _pages = pages;
        _options = options;
        _close = close;
    }

    public string ChapterTitle => _chapter.Title;
    public bool EditsPanels => _options.EffectiveLayout.Mode == ComicReadingMode.Panels;
    public bool RightToLeft => _options.RightToLeft;
    public ObservableCollection<CutPageItem> Visible { get; } = [];
    public bool Changed { get; private set; }

    [ObservableProperty]
    private bool _isLoading = true;

    [ObservableProperty]
    private bool _onlySuspect = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageTitle))]
    [NotifyCanExecuteChangedFor(nameof(PreviousCommand), nameof(NextCommand), nameof(ResetPageCommand))]
    private CutPageItem? _selected;

    [ObservableProperty]
    private Bitmap? _source;

    [ObservableProperty]
    private PageCuts? _cuts;

    [ObservableProperty]
    private string? _summary;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownPanels))]
    private bool _showPanels = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownPanels))]
    private IReadOnlyList<PanelFrame>? _panels;

    public IReadOnlyList<PanelFrame>? ShownPanels => ShowPanels && !EditsPanels ? Panels : null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownBubbles))]
    private IReadOnlyList<PanelFrame>? _bubbles;

    public IReadOnlyList<PanelFrame>? ShownBubbles => ShowPanels ? Bubbles : null;

    partial void OnShowPanelsChanged(bool value) => OnPropertyChanged(nameof(ShownBubbles));

    public string PageTitle => Selected is { } item ? $"{item.Label} de {_pages.Count} — {item.Detail}" : "";

    public async Task LoadAsync(int? startPage)
    {
        var manual = _store.GetPageCuts(_comicId, _chapter.Key);
        var plans = await Task.Run(() => _pages
            .AsParallel().AsOrdered()
            .Select((page, i) => ComicPageProcessor.PlanPage(page, _options, manual.GetValueOrDefault(i)))
            .ToList());
        _all = plans.Select((plan, i) => plan is null ? null : new CutPageItem(i, plan, manual.ContainsKey(i)))
            .OfType<CutPageItem>()
            .ToList();
        IsLoading = false;
        if (startPage is { } page && _all.FirstOrDefault(i => i.Index == page) is { IsSuspect: false })
            OnlySuspect = false;
        else
            Refilter();
        Selected = (startPage is { } start ? Visible.FirstOrDefault(i => i.Index == start) : null) ?? Visible.FirstOrDefault();
    }

    partial void OnOnlySuspectChanged(bool value) => Refilter();

    private void Refilter()
    {
        var keep = Selected;
        var suspects = _all.Where(i => i.IsSuspect || i.IsManual).ToList();
        Visible.Clear();
        foreach (var item in OnlySuspect ? suspects : _all)
            Visible.Add(item);
        Summary = suspects.Count(i => i.IsSuspect) switch
        {
            0 => "Nenhuma página suspeita neste capítulo.",
            1 => "1 página suspeita neste capítulo.",
            var n => $"{n} páginas suspeitas neste capítulo.",
        };
        Selected = keep is not null && Visible.Contains(keep) ? keep : Visible.FirstOrDefault();
        PreviousCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedChanged(CutPageItem? value)
    {
        _showingPage = true;
        try
        {
            Panels = null;
            Bubbles = null;
            if (value is null)
            {
                Source = null;
                Cuts = null;
                return;
            }
            _ = DetectPanelsAsync(value);
            using (var stream = new MemoryStream(_pages[value.Index]))
                Source = new Bitmap(stream);
            Cuts = CutsFor(value);
        }
        finally
        {
            _showingPage = false;
        }
    }

    partial void OnCutsChanged(PageCuts? value)
    {
        if (_showingPage || value is null || Selected is not { } item)
            return;
        _history.Set(item.Index, value);
        HistoryChanged();
        item.IsManual = true;
        _ = ReplanAsync(item, value);
    }

    private async Task DetectPanelsAsync(CutPageItem item)
    {
        var page = _pages[item.Index];
        if (!EditsPanels)
        {
            var panels = await Task.Run(() => ComicPageProcessor.DetectPanels(page, _options));
            if (ReferenceEquals(Selected, item))
                Panels = panels;
        }
        if (_options.Bubbles is null)
            return;
        var bubbles = await Task.Run(() => ComicPageProcessor.DetectTextRegions(page, _options));
        if (ReferenceEquals(Selected, item))
            Bubbles = bubbles;
    }

    private async Task ReplanAsync(CutPageItem item, PageCuts? cuts)
    {
        var page = _pages[item.Index];
        var revision = ++item.Revision;
        var plan = await Task.Run(() => ComicPageProcessor.PlanPage(page, _options, cuts));
        if (revision != item.Revision)
            return;
        item.Plan = plan ?? item.Plan;
        item.IsStale = false;
        OnPropertyChanged(nameof(PageTitle));
    }

    private PageCuts CutsFor(CutPageItem item)
    {
        var stored = item.IsManual ? _history.Get(item.Index) : null;
        if (!EditsPanels)
            return stored ?? new PageCuts { Rows = RowsFrom(item.Plan) };
        var cuts = stored ?? new PageCuts();
        return cuts.Panels.Count > 0
            ? cuts
            : cuts with { Columns = [], Panels = item.Plan.Panels.Select(item.Plan.ToSourceFrame).ToList() };
    }

    private static List<double> RowsFrom(PageCut plan) => plan.Screens.Zip(plan.Screens.Skip(1))
        .Select(pair => plan.ToSourceFraction((pair.First.Bottom + pair.Second.Top) / 2))
        .ToList();

    private bool HasSelection() => Selected is not null;
    private bool CanGoBack() => Selected is not null && Visible.IndexOf(Selected) > 0;
    private bool CanGoForward() => Selected is not null && Visible.IndexOf(Selected) < Visible.Count - 1;

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void Previous() => Selected = Visible[Visible.IndexOf(Selected!) - 1];

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private void Next() => Selected = Visible[Visible.IndexOf(Selected!) + 1];

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task ResetPageAsync()
    {
        _history.Set(Selected!.Index, null);
        return ShowStoredAsync(Selected.Index);
    }

    private bool CanUndo() => _history.CanUndo;
    private bool CanRedo() => _history.CanRedo;

    [RelayCommand(CanExecute = nameof(CanUndo), AllowConcurrentExecutions = true)]
    private Task UndoAsync() => ShowStoredAsync(_history.Undo());

    [RelayCommand(CanExecute = nameof(CanRedo), AllowConcurrentExecutions = true)]
    private Task RedoAsync() => ShowStoredAsync(_history.Redo());

    private void HistoryChanged()
    {
        Changed = true;
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
    }

    private async Task ShowStoredAsync(int page)
    {
        HistoryChanged();
        var item = _all.First(i => i.Index == page);
        var cuts = _history.Get(page);
        item.IsManual = cuts is not null;
        if (!Visible.Contains(item))
            OnlySuspect = false;
        item.IsStale = cuts is null;
        if (ReferenceEquals(Selected, item))
            OnSelectedChanged(item);
        else
            Selected = item;
        await ReplanAsync(item, cuts);
        if (cuts is null && !item.IsStale && !item.IsManual && ReferenceEquals(Selected, item))
            OnSelectedChanged(item);
    }

    [RelayCommand]
    private void Close() => _close();
}
