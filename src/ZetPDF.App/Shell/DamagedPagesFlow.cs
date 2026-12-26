using System.IO;
using ZetPDF.Core.Contracts;

namespace ZetPDF.App.Shell;

/// <summary>Plik z nieczytelnymi stronami: komunikat po otwarciu i propozycja przeniesienia zdrowych stron do nowego dokumentu. Plik zostaje bez zmian.</summary>
internal sealed class DamagedPagesFlow
{
    private const int MaxListed = 20;
    private readonly IDocumentManager _documents;
    private readonly IPdfRenderer _renderer;
    private readonly IDialogService _dialogs;
    private readonly ILocalizationService _loc;

    public DamagedPagesFlow(IDocumentManager documents, IPdfRenderer renderer, IDialogService dialogs, ILocalizationService loc)
    {
        _documents = documents;
        _renderer = renderer;
        _dialogs = dialogs;
        _loc = loc;
    }

    /// <summary>Jednorazowo, po pierwszym wczytaniu widoku.</summary>
    public void Watch(IDocumentView view)
    {
        async void Loaded(object? sender, EventArgs e)
        {
            if (view.PageCount == 0) return;
            view.ViewStateChanged -= Loaded;
            if (view.DamagedPages.Count > 0) await OfferAsync(view.Session, view.DamagedPages, view.PageCount);
        }
        view.ViewStateChanged += Loaded;
    }

    public async Task OfferAsync(IPdfDocumentSession session, IReadOnlyList<int> damaged, int pageCount)
    {
        try
        {
            var list = string.Join(", ", damaged.Take(MaxListed).Select(p => p + 1)) + (damaged.Count > MaxListed ? "…" : string.Empty);
            // Nowy dokument nie ma zabezpieczeń oryginału, więc z chronionego pliku stron nie przenosimy.
            if (session.Current.Encryption is not null || !session.Can(DocumentPermissions.CopyContent))
            {
                _dialogs.ShowMessage(_loc.Format("Shell.Damaged.Info", session.DisplayName, list), null, MessageSeverity.Warning);
                return;
            }
            if (!_dialogs.Confirm(_loc.Format("Shell.Damaged.Offer", session.DisplayName, list))) return;
            var healthy = Enumerable.Range(0, pageCount).Except(damaged).ToList();
            var bytes = await _renderer.CopyPagesAsync(session.Current.GetSharedBytes(), healthy);
            await _documents.CreateNewAsync(bytes, _loc.Format("Shell.Damaged.NewName", Path.GetFileNameWithoutExtension(session.DisplayName)) + ".pdf");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _dialogs.ShowError(ex, session.DisplayName); }
    }
}
