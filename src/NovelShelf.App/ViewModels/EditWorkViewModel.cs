using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NovelShelf.App.Services;
using NovelShelf.Core.Library;

namespace NovelShelf.App.ViewModels;

public sealed partial class EditWorkViewModel : ViewModelBase
{
    private readonly LibraryNovel _work;
    private readonly CoverLoader _covers;
    private readonly bool _hadOwnCover;
    private byte[]? _newCover;

    public EditWorkViewModel(LibraryNovel work, Bitmap? cover, CoverLoader covers)
    {
        _work = work;
        _covers = covers;
        _cover = cover;
        _title = work.Title;
        _author = work.Author;
        _hadOwnCover = _hasOwnCover = covers.HasOwn(work.BookId);
    }

    public string SourceTitle => _work.SourceTitle ?? _work.Title;
    public string SourceAuthor => _work.SourceAuthor ?? "Sem autor";

    [ObservableProperty]
    private string? _title;

    [ObservableProperty]
    private string? _author;

    [ObservableProperty]
    private Bitmap? _cover;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestoreCoverCommand))]
    private bool _hasOwnCover;

    [ObservableProperty]
    private string? _error;

    public async Task ChooseCoverAsync(string path)
    {
        try
        {
            _newCover = await Task.Run(() => CoverCache.ReadImage(path));
            Cover = CoverLoader.Decode(_newCover);
            HasOwnCover = true;
            Error = null;
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Error = e.Message;
        }
    }

    [RelayCommand(CanExecute = nameof(HasOwnCover))]
    private async Task RestoreCoverAsync()
    {
        _newCover = null;
        HasOwnCover = false;
        Error = null;
        var original = await _covers.LoadAsync(_work.CoverUrl, _work.Id);
        if (!HasOwnCover)
            Cover = original;
    }

    public void Apply(LibraryStore store)
    {
        if (_newCover is not null)
            _covers.SaveOwn(_work.BookId, _newCover);
        else if (_hadOwnCover && !HasOwnCover)
            _covers.ForgetOwn(_work.BookId);
        if (_newCover is not null || _hadOwnCover != HasOwnCover)
            store.MarkResendAll(_work.Id);
        store.SetOwnDetails(_work.Id, Title == _work.SourceTitle ? null : Title, Author == _work.SourceAuthor ? null : Author);
    }
}
