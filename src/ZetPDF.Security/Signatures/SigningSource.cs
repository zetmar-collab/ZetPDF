using ZetPDF.Core.Contracts;
using ZetPDF.Core.Documents;

namespace ZetPDF.Security.Signatures;

/// <param name="Password">Hasło do dopisania podpisu.</param>
/// <param name="ReopenPassword">Hasło do otwarcia podpisanego pliku.</param>
internal sealed record SigningBytes(byte[] Pdf, string? Password, string? ReopenPassword);

/// <summary>
/// Bajty do podpisu lub znacznika czasu oraz pytania, które muszą paść wcześniej: plik zmieniony na dysku, podpisy, które
/// zmiana unieważni, ochrona bez hasła właściciela (DECYZJE D-23) i plik docelowy otwarty w innej karcie.
/// </summary>
internal sealed class SigningSource
{
    private readonly IDocumentManager _documents;
    private readonly IDialogService _dialogs;
    private readonly ILocalizationService _loc;
    private readonly IOwnerProtection? _owner;

    public SigningSource(IDocumentManager documents, IDialogService dialogs, ILocalizationService loc, IOwnerProtection? owner)
    {
        _documents = documents;
        _dialogs = dialogs;
        _loc = loc;
        _owner = owner;
    }

    public async Task<SigningBytes?> PrepareAsync(IPdfDocumentSession session)
    {
        var dm = _documents as DocumentManager;
        if (dm is not null)
        {
            if (!session.IsModified && dm.HasChangedOnDisk(session))
            {
                _dialogs.ShowMessage(_loc.Format("Security.Sign.ChangedOnDisk", session.DisplayName), null, MessageSeverity.Warning);
                return null;
            }
            var password = session.SecurityInfo.Password;
            if (await dm.TryGetUnchangedFileAsync(session) is { } original) return new(original, password, password);
            if (await dm.TryAppendToSignedAsync(session) is { } appended)
                return appended.OldContentRemains && !_dialogs.Confirm(_loc.Format("Security.Sign.KeepsOldContent", session.DisplayName)) ? null
                    : new(appended.Pdf, password, password);
            if (dm.HasSignatures(session) && !await dm.SaveKeepsSignaturesAsync(session)
                && !_dialogs.Confirm(_loc.Format("Security.Sign.BreaksSignatures", session.DisplayName))) return null;
        }
        if (_owner is not null && !await _owner.EnsureAsync(session)) return null;
        var bytes = await _documents.GetBytesForSaveAsync(session);
        var enc = dm is null ? session.Current.Encryption : dm.GetEffectiveSaveEncryption(session);
        return new(bytes, enc?.OwnerPassword, enc is null ? null : enc.UserPassword ?? enc.OwnerPassword);
    }

    public static bool IsOwnFile(IPdfDocumentSession session, string target) =>
        session.FilePath is { } own && string.Equals(Path.GetFullPath(own), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase);

    /// <summary>Czy można zapisać wynik w tym miejscu. Pliku z innej karty nie wolno nadpisać: karta pokazywałaby starą treść.</summary>
    public bool ConfirmTarget(IPdfDocumentSession session, string target)
    {
        var name = Path.GetFileName(target);
        if (_documents.Documents.Any(o => !ReferenceEquals(o, session) && IsOwnFile(o, target)))
        {
            _dialogs.ShowMessage(_loc.Format("Security.Sign.TargetOpen", name), null, MessageSeverity.Warning);
            return false;
        }
        return !IsOwnFile(session, target) || _documents is not DocumentManager dm || !dm.HasChangedOnDisk(session)
            || _dialogs.Confirm(_loc.Format("Security.Sign.OverwriteChanged", name));
    }
}
