using NovelShelf.Comics;
using NovelShelf.Core.Comics;
using NovelShelf.Core.Library;

namespace NovelShelf.Tests.Library;

public sealed class PageCutHistoryTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory().FullName;
    private readonly PageCutHistory _history;

    public PageCutHistoryTests()
    {
        var store = new LibraryStore(Path.Combine(_root, "library.db"));
        var comic = store.UpsertComic(new ComicDetails("123", "HQ", "/hq/x", "HQ", null, null, null, [], null, null, 1));
        _history = new PageCutHistory(store, comic.Id, "1");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static PageCuts Row(double y) => new() { Rows = [y] };

    [Fact]
    public void Undo_and_redo_walk_across_pages_back_to_automatic()
    {
        _history.Set(0, Row(0.3));
        _history.Set(0, Row(0.4));
        _history.Set(2, Row(0.5));

        Assert.Equal(2, _history.Undo());
        Assert.Null(_history.Get(2));
        Assert.Equal(0, _history.Undo());
        Assert.Equal([0.3], _history.Get(0)!.Rows);
        Assert.Equal(0, _history.Undo());
        Assert.Null(_history.Get(0));
        Assert.False(_history.CanUndo);

        Assert.Equal(0, _history.Redo());
        Assert.Equal([0.3], _history.Get(0)!.Rows);
    }

    [Fact]
    public void Back_to_automatic_can_be_undone()
    {
        _history.Set(0, Row(0.3));
        _history.Set(0, null);

        _history.Undo();

        Assert.Equal([0.3], _history.Get(0)!.Rows);
    }

    [Fact]
    public void New_edit_drops_redo_and_an_equal_edit_is_not_a_step()
    {
        _history.Set(0, Row(0.3));
        _history.Undo();
        _history.Set(0, Row(0.6));
        _history.Set(0, Row(0.6));

        Assert.False(_history.CanRedo);
        _history.Undo();
        Assert.False(_history.CanUndo);
    }
}
