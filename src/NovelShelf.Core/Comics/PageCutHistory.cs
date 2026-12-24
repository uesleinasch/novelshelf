using NovelShelf.Comics;
using NovelShelf.Core.Library;

namespace NovelShelf.Core.Comics;

public sealed class PageCutHistory(LibraryStore store, long comicId, string chapterKey)
{
    private readonly Stack<Step> _undo = new();
    private readonly Stack<Step> _redo = new();

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public PageCuts? Get(int page) => store.GetPageCuts(comicId, chapterKey).GetValueOrDefault(page);

    public void Set(int page, PageCuts? cuts)
    {
        var before = Get(page);
        if (before?.ToJson() == cuts?.Normalized().ToJson())
            return;
        store.SetPageCuts(comicId, chapterKey, page, cuts);
        _undo.Push(new Step(page, before, cuts));
        _redo.Clear();
    }

    public int Undo()
    {
        var step = _undo.Pop();
        store.SetPageCuts(comicId, chapterKey, step.Page, step.Before);
        _redo.Push(step);
        return step.Page;
    }

    public int Redo()
    {
        var step = _redo.Pop();
        store.SetPageCuts(comicId, chapterKey, step.Page, step.After);
        _undo.Push(step);
        return step.Page;
    }

    private sealed record Step(int Page, PageCuts? Before, PageCuts? After);
}
