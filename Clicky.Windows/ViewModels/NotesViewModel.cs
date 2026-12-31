using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using Clicky.Windows.Configuration;
using Clicky.Windows.Models.Assistant;
using Clicky.Windows.Services.Notes;

namespace Clicky.Windows.ViewModels;

public sealed class NotesViewModel : INotifyPropertyChanged
{
    private readonly NotesStore notesStore;
    private readonly UiPreferences preferences;
    private readonly ObservableCollection<SavedNote> notes;
    private string searchText = "";
    private SavedNote? selectedNote;
    private (SavedNote Note, int Index)? deletedNote;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ICollectionView VisibleNotes { get; }

    public NotesViewModel(NotesStore initializedNotesStore, UiPreferences initializedPreferences)
    {
        notesStore = initializedNotesStore;
        preferences = initializedPreferences;
        preferences.Changed += () => OnPropertyChanged(nameof(TextScale));
        notes = new ObservableCollection<SavedNote>(notesStore.Load());
        VisibleNotes = CollectionViewSource.GetDefaultView(notes);
        VisibleNotes.GroupDescriptions.Add(new PropertyGroupDescription(nameof(SavedNote.DayGroup)));
        VisibleNotes.Filter = item => item is SavedNote note
            && (note.Title.Contains(searchText.Trim(), StringComparison.CurrentCultureIgnoreCase)
                || note.PlainText.Contains(searchText.Trim(), StringComparison.CurrentCultureIgnoreCase));
        selectedNote = notes.FirstOrDefault();
    }

    public double TextScale => preferences.NoteScale;
    public bool HasNotes => notes.Count > 0;
    public bool HasSelection => SelectedNote is not null;
    public bool HasNoMatches => HasNotes && VisibleNotes.IsEmpty;
    public bool CanUndoDelete => deletedNote is not null;

    public SavedNote? SelectedNote
    {
        get => selectedNote;
        set { selectedNote = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasSelection)); }
    }

    public string SearchText
    {
        get => searchText;
        set
        {
            searchText = value;
            VisibleNotes.Refresh();
            if (SelectedNote is null || !VisibleNotes.Contains(SelectedNote))
            {
                SelectedNote = VisibleNotes.Cast<SavedNote>().FirstOrDefault();
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasNoMatches));
        }
    }

    public void Add(SavedNote note)
    {
        notes.Insert(0, note);
        if (searchText.Length > 0)
        {
            SearchText = "";
        }
        SelectedNote = note;
        SaveAndNotify();
    }

    // Selects a note, even when a search was hiding it.
    public void Reveal(SavedNote note)
    {
        SearchText = "";
        if (notes.Contains(note))
        {
            SelectedNote = note;
        }
    }

    public void DeleteSelected()
    {
        if (SelectedNote is not { } note)
        {
            return;
        }

        int index = notes.IndexOf(note);
        deletedNote = (note, index);
        notes.RemoveAt(index);
        SelectedNote = VisibleNotes.Cast<SavedNote>().ElementAtOrDefault(Math.Min(index, notes.Count - 1));
        SaveAndNotify();
    }

    public void UndoDelete()
    {
        if (deletedNote is { } deleted)
        {
            notes.Insert(Math.Min(deleted.Index, notes.Count), deleted.Note);
            SelectedNote = deleted.Note;
            DismissUndo();
            SaveAndNotify();
        }
    }

    public void DismissUndo()
    {
        deletedNote = null;
        OnPropertyChanged(nameof(CanUndoDelete));
    }

    public void ChangeTextSize(double step) => preferences.ChangeNoteScale(step);

    private void SaveAndNotify()
    {
        notesStore.Save(notes);
        OnPropertyChanged(nameof(HasNotes));
        OnPropertyChanged(nameof(HasNoMatches));
        OnPropertyChanged(nameof(CanUndoDelete));
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
