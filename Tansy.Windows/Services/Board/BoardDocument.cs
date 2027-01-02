using System.Windows.Threading;
using Tansy.Windows.Models.Board;

namespace Tansy.Windows.Services.Board;

// The pages of the board and every change to them. Used on the UI thread only.
public sealed class BoardDocument
{
    private readonly BoardStore store;
    private readonly List<BoardPage> pages;
    private readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(800) };
    private (BoardPage Page, int Index)? deletedPage;

    // Raised with the page that changed, or the one now showing.
    public event Action<BoardPage>? Changed;

    public BoardDocument(BoardStore initializedStore)
    {
        store = initializedStore;
        pages = store.Load();
        if (pages.Count == 0)
        {
            pages.Add(new BoardPage());
        }
        // Opens on the page that was worked on last.
        CurrentIndex = pages.IndexOf(pages.MaxBy(page => page.UpdatedAt)!);
        saveTimer.Tick += (_, _) => SaveNow();
    }

    public int CurrentIndex { get; private set; }
    public int PageCount => pages.Count;
    public BoardPage CurrentPage => pages[CurrentIndex];

    public void ShowPage(int index)
    {
        CurrentIndex = Math.Clamp(index, 0, pages.Count - 1);
        Changed?.Invoke(CurrentPage);
    }

    // A blank page at the end is used before another one is added.
    public BoardPage StartPage(string title)
    {
        if (!pages[^1].IsBlank)
        {
            pages.Add(new BoardPage());
        }
        pages[^1].Title = title;
        ShowPage(pages.Count - 1);
        return CurrentPage;
    }

    public void DeleteCurrentPage()
    {
        deletedPage = (CurrentPage, CurrentIndex);
        pages.RemoveAt(CurrentIndex);
        if (pages.Count == 0)
        {
            pages.Add(new BoardPage());
        }
        ShowPage(CurrentIndex);
        SaveSoon();
    }

    public void RestoreDeletedPage()
    {
        if (deletedPage is not { } deleted)
        {
            return;
        }
        deletedPage = null;
        int index = Math.Min(deleted.Index, pages.Count);
        pages.Insert(index, deleted.Page);
        ShowPage(index);
        SaveSoon();
    }

    public void Rename(BoardPage page, string title)
    {
        if (page.Title != title)
        {
            page.Title = title;
            Changed?.Invoke(page);
            SaveSoon();
        }
    }

    // Steps of one change, such as the positions during a drag, share the undo step of the first.
    public void SetItems(BoardPage page, IReadOnlyList<BoardItem> items, bool isNewStep = true)
    {
        if (isNewStep)
        {
            page.RememberForUndo(page.Items);
        }
        page.Items = items;
        ReportChange(page);
    }

    public void Undo()
    {
        if (CurrentPage.CanUndo)
        {
            CurrentPage.Undo();
            ReportChange(CurrentPage);
        }
    }

    public void Redo()
    {
        if (CurrentPage.CanRedo)
        {
            CurrentPage.Redo();
            ReportChange(CurrentPage);
        }
    }

    public void SaveNow()
    {
        if (saveTimer.IsEnabled)
        {
            saveTimer.Stop();
            store.Save(pages);
        }
    }

    private void ReportChange(BoardPage page)
    {
        page.UpdatedAt = DateTimeOffset.Now;
        Changed?.Invoke(page);
        SaveSoon();
    }

    private void SaveSoon()
    {
        saveTimer.Stop();
        saveTimer.Start();
    }
}
