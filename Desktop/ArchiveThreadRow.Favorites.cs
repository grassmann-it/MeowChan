using System;
using System.ComponentModel;
using System.Threading.Tasks;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

internal sealed partial record ArchiveThreadRow : INotifyPropertyChanged
{
    private ThreadFavoriteAction? _favoriteAction;
    internal ThreadFavoriteAction FavoriteAction => _favoriteAction ??= new(Summary.Id);
    public event PropertyChangedEventHandler? PropertyChanged;
    public bool? ThreadFavorite => FavoriteAction.Marked;
    public bool CanToggleThreadFavorite => FavoriteAction.Available;
    public string? ThreadFavoriteError => FavoriteAction.Error;
    public Func<Task>? ToggleThreadFavoriteAsync
    {
        get => FavoriteAction.ToggleAsync;
        set => FavoriteAction.ToggleAsync = value;
    }
    /// <summary>Sort key of the favourite column: marked threads first on the first click, unmarked next, a state still loading last.</summary>
    public int FavoriteSortKey => ThreadFavorite switch { true => 0, false => 1, null => 2 };
    public string ThreadFavoriteLabel => ThreadFavoriteText.Action(ThreadFavorite == true);

    internal void SetThreadFavorite(bool? marked, bool available, string? error)
    {
        if (FavoriteAction.SetState(marked, available, error))
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ThreadFavorite)));
    }
}

internal sealed class ThreadFavoriteAction(ResourceId id)
{
    private string? _language;
    internal ResourceId Id { get; } = id;
    internal bool? Marked { get; private set; }
    internal bool Available { get; private set; }
    internal string? Error { get; private set; }
    internal Func<Task>? ToggleAsync { get; set; }
    internal event Action? Changed;

    internal bool SetState(bool? marked, bool available, string? error)
    {
        if (Marked == marked && Available == available && Error == error && _language == Texts.Language) return false;
        Marked = marked;
        Available = available;
        Error = error;
        _language = Texts.Language;
        Changed?.Invoke();
        return true;
    }
}

internal static class ThreadFavoriteText
{
    internal static string Action(bool marked) => Texts.T(marked ? "archive.threadFavorite.remove" : "archive.threadFavorite.add");
    internal static string TitleAction(bool marked) => Texts.T(marked ? "archive.threadFavorite.title.remove" : "archive.threadFavorite.title.add");
    internal static string Hint(bool marked) => Action(marked) + " · " + Texts.T("archive.threadFavorite.hint");
    internal static string LoadError(string details) => Texts.T("archive.threadFavorite.loadError", details);
    internal static string SaveError(ResourceId id, string details) =>
        Texts.T("archive.threadFavorite.saveError", id.Source, id.Board, id.Thread, details);
}
