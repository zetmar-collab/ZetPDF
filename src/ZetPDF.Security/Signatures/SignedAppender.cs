using System.Globalization;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Documents;
using ZetPDF.Security.Pdf;

namespace ZetPDF.Security.Signatures;

/// <summary>
/// Dopisanie wypełnionych pól i komentarzy do podpisanego pliku (docs/DECYZJE.md D-48). Edytor zapisuje dokument od nowa z inną numeracją
/// obiektów, więc różnice są szukane w strukturze: pola według nazw, komentarze według treści. Dopisywane są tylko one, a podpisane bajty
/// zostają nietknięte. Każda inna zmiana, zakaz w podpisie lub niepewność oznacza null, czyli zwykłe pytanie przy zapisie.
/// </summary>
public sealed class SignedAppender : ISignedAppendService
{
    private readonly IPdfRenderer _renderer;

    public SignedAppender(IPdfRenderer renderer) => _renderer = renderer;

    public Task<SignedAppendResult?> TryAppendAsync(byte[] signedFile, string? password, byte[] edited, DocumentChangeKind changes, CancellationToken ct = default)
    {
        const DocumentChangeKind allowed = DocumentChangeKind.Annotations | DocumentChangeKind.FormFields;
        if (changes == DocumentChangeKind.None || (changes & ~allowed) != 0) return Task.FromResult<SignedAppendResult?>(null);
        return Task.Run<SignedAppendResult?>(async () =>
        {
            try
            {
                var signed = CosDocument.Open(signedFile, password);
                if (signed.WasRebuilt || (signed.IsEncrypted && signed.Security?.FileKey is null)) return null;
                var target = CosDocument.Open(edited, null);
                var merge = new Merge(signed, target, ct);
                var (result, count) = merge.Run();
                if (result is null || count == 0) return null;

                // Kontrola gotowego pliku: podpisy, brak dalszych różnic i ten sam wygląd co w edytorze.
                var before = SignatureValidator.Validate(signedFile, password, CultureInfo.InvariantCulture);
                var after = SignatureValidator.Validate(result, password, CultureInfo.InvariantCulture);
                if (before.Count == 0 || before.Any(b => !b.IntegrityOk || after.All(a => a.FieldName != b.FieldName || !a.IntegrityOk))) return null;
                if (new Merge(CosDocument.Open(result, password), target, ct).Run().Changes != 0) return null;
                var plain = signed.IsEncrypted ? await _renderer.RemoveSecurityAsync(result, password ?? string.Empty, ct).ConfigureAwait(false) : result;
                return (await PageComparison.FindDifferentPagesAsync(_renderer, edited, plain, lossy: false, null, ct).ConfigureAwait(false)).Count == 0 ? new SignedAppendResult(result, merge.OldContentRemains) : null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException) { return null; }
        }, ct);
    }

    private sealed class NotAllowedException : Exception;

    private sealed class Merge
    {
        private const int MaxVisits = 2_000_000, MaxCopied = 50_000, MaxDepth = 150;
        /// <summary>Klucze pola i widżetu, które zmienia wypełnianie. Różnica w innym kluczu to zmiana projektu formularza.</summary>
        private static readonly string[] FillKeys = { "V", "I", "RV", "AS", "AP", "DA", "M", "MK" };
        private static readonly HashSet<string> Links = new() { "P", "Parent", "Kids", "StructParent" };

        private readonly CosDocument _signed, _edited;
        private readonly CancellationToken _ct;
        private readonly IncrementalUpdate _update;
        private readonly IReadOnlyList<CosReference> _signedPages, _editedPages;
        private readonly Dictionary<int, int> _signedPageIndex, _editedPageIndex;
        /// <summary>Obiekt z edytora → obiekt w wyniku (istniejący albo dopisany).</summary>
        private readonly Dictionary<int, CosReference> _map = new();
        private readonly HashSet<(int, int)> _comparing = new();
        private int _visits, _copied, _changes;

        /// <summary>Usunięty lub zmieniony komentarz albo zastąpiona wartość pola: poprzednia treść zostaje w podpisanej części pliku.</summary>
        public bool OldContentRemains { get; private set; }

        public Merge(CosDocument signed, CosDocument edited, CancellationToken ct)
        {
            _signed = signed;
            _edited = edited;
            _ct = ct;
            _update = new IncrementalUpdate(signed);
            _signedPages = signed.GetPageReferences();
            _editedPages = edited.GetPageReferences();
            _signedPageIndex = Index(_signedPages);
            _editedPageIndex = Index(_editedPages);
        }

        private static Dictionary<int, int> Index(IReadOnlyList<CosReference> pages) => pages.Select((p, i) => (p.Number, i)).ToDictionary(x => x.Number, x => x.i);

        public (byte[]? Pdf, int Changes) Run()
        {
            if (_signedPages.Count != _editedPages.Count) throw new NotAllowedException();
            for (int i = 0; i < _editedPages.Count; i++) _map[_editedPages[i].Number] = _signedPages[i];
            var (level, locked) = Restrictions();
            if (level <= 1) return (null, 1);
            Fields(locked);
            Annotations(level);
            RejectOtherChanges();
            return (_changes == 0 ? null : _update.Write(), _changes);
        }

        // -------------------------------------------------------------- ograniczenia z podpisów

        /// <summary>DocMDP: 1 = nic, 2 = wypełnianie, 3 = także komentarze. FieldMDP i /Lock: pola zablokowane po podpisie.</summary>
        private (int Level, Func<string, bool> Locked) Restrictions()
        {
            int level = 3;
            var locks = new List<Func<string, bool>>();
            void Read(CosDictionary? p)
            {
                if (p is null) return;
                if (_signed.Resolve(p["P"]) is CosNumber n) level = Math.Min(level, n.AsInt);
                if (p.GetName("Action") is not { } action) return;
                var names = (_signed.Resolve(p["Fields"]) as CosArray)?.Items.Select(i => (_signed.Resolve(i) as CosString)?.Text).OfType<string>().ToList() ?? new List<string>();
                bool Named(string f) => names.Any(x => f == x || f.StartsWith(x + ".", StringComparison.Ordinal));
                locks.Add(action switch { "Include" => Named, "Exclude" => f => !Named(f), _ => _ => true });
            }
            foreach (var field in _signed.GetFields().Where(f => f.FieldType == "Sig"))
            {
                if (_signed.ResolveDict(field.Dictionary["V"]) is not { } signature) continue;
                Read(_signed.ResolveDict(field.Dictionary["Lock"]));
                if (_signed.Resolve(signature["Reference"]) is not CosArray references) continue;
                foreach (var r in references.Items.Select(_signed.ResolveDict).OfType<CosDictionary>())
                {
                    var parameters = _signed.ResolveDict(r["TransformParams"]);
                    if (r.GetName("TransformMethod") == "DocMDP") level = Math.Min(level, (_signed.Resolve(parameters?["P"]) as CosNumber)?.AsInt ?? 2);
                    else if (r.GetName("TransformMethod") == "FieldMDP") Read(parameters);
                }
            }
            return (level, f => locks.Any(l => l(f)));
        }

        // -------------------------------------------------------------- pola

        private void Fields(Func<string, bool> locked)
        {
            var before = _signed.GetFields();
            var after = _edited.GetFields();
            if (before.Count != after.Count) throw new NotAllowedException();
            var byName = after.ToLookup(f => f.FullName);
            foreach (var old in before)
            {
                var same = byName[old.FullName].ToList();
                if (same.Count != 1 || same[0].FieldType != old.FieldType || same[0].Widgets.Count != old.Widgets.Count) throw new NotAllowedException();
                var now = same[0];
                for (int i = 0; i < old.Widgets.Count; i++) _map[now.Widgets[i].Number] = old.Widgets[i];
                if (now.Reference is { } nr && old.Reference is { } or) _map[nr.Number] = or;
                if (old.FieldType == "Sig")
                {
                    if (_signed.Resolve(old.Dictionary["V"]) is CosDictionary != _edited.Resolve(now.Dictionary["V"]) is CosDictionary) throw new NotAllowedException();
                    continue;
                }
                bool changed = Update(old.Reference, old.Dictionary, now.Dictionary, old.FieldType);
                for (int i = 0; i < old.Widgets.Count; i++)
                    if (!old.Widgets[i].Equals(old.Reference))
                        changed |= Update(old.Widgets[i], _signed.ResolveDict(old.Widgets[i])!, _edited.ResolveDict(now.Widgets[i])!, old.FieldType);
                if (changed && locked(old.FullName)) throw new NotAllowedException();
            }
            if (_changes > 0) KeepAppearances();
        }

        /// <summary>Dopisany wygląd pól jest gotowy; z /NeedAppearances czytnik narysowałby je po swojemu, inaczej niż edytor.</summary>
        private void KeepAppearances()
        {
            if (_signed.ResolveDict(_signed.Catalog["AcroForm"]) is not { } form || _signed.Resolve(form["NeedAppearances"]) is not CosBoolean { Value: true }) return;
            var copy = (CosDictionary)form.Clone();
            copy["NeedAppearances"] = null;
            if (_signed.Catalog["AcroForm"] is CosReference r) { _update.Set(r, copy); return; }
            var catalog = (CosDictionary)_signed.Catalog.Clone();
            catalog["AcroForm"] = copy;
            _update.Set(_signed.CatalogReference, catalog);
        }

        private bool Update(CosReference? reference, CosDictionary before, CosDictionary after, string? fieldType)
        {
            foreach (var key in before.Keys.Union(after.Keys))
                if (!Links.Contains(key) && !FillKeys.Contains(key) && !Same(before[key], after[key], 0)) throw new NotAllowedException();
            var changed = FillKeys.Where(k => !Same(before[k], after[k], 0)).ToList();
            if (changed.Count == 0) return false;
            if (reference is null) throw new NotAllowedException();
            OldContentRemains |= changed.Any(k => k is "V" or "RV" && HadValue(before, k))
                || (fieldType is "Tx" or "Ch" && changed.Contains("AP") && ShowedText(before["AP"]));
            var result = (CosDictionary)before.Clone();
            foreach (var key in changed) result[key] = after[key] is { } value ? Copy(value, 0) : null;
            _update.Set(reference, result);
            _changes++;
            return true;
        }

        /// <summary>Czy pole miało wpisaną treść, własną albo dziedziczoną z pola nadrzędnego. Nazwa (stan pola wyboru) nią nie jest.</summary>
        private bool HadValue(CosDictionary field, string key)
        {
            var d = field;
            for (int i = 0; i < 64; i++)
            {
                if (_signed.Resolve(d[key]) is { } value and not CosNull)
                    return value is CosString { Bytes.Length: > 0 } or CosArray { Count: > 0 } or CosStream;
                if (_signed.ResolveDict(d["Parent"]) is not { } parent) return false;
                d = parent;
            }
            return true; // zapętlone drzewo pól: nie wiadomo, więc lepiej ostrzec
        }

        /// <summary>Czy zapisany wygląd pola rysował tekst (stara wartość bywa tylko tam). Nieczytelny wygląd liczy się jak tekst.</summary>
        private bool ShowedText(CosObject? appearance)
        {
            var normal = _signed.Resolve(_signed.ResolveDict(appearance)?["N"]);
            if (normal is CosDictionary states) return states.Entries.Any(e => _signed.Resolve(e.Value) is CosStream s && DrawsText(s));
            return normal is CosStream stream && DrawsText(stream);
        }

        private bool DrawsText(CosStream stream)
        {
            try
            {
                var content = CosFilters.Decode(stream, _signed.Resolve).AsSpan();
                return content.IndexOf("Tj"u8) >= 0 || content.IndexOf("TJ"u8) >= 0 || content.IndexOf("Do"u8) >= 0 || content.IndexOfAny((byte)'\'', (byte)'"') >= 0;
            }
            catch (Exception ex) when (ex is FormatException or NotSupportedException or InvalidDataException or PdfContentLimitException) { return true; }
        }

        /// <summary>Zmiany formularza zapisane poza polami: kolejność tabulacji i obliczeń.</summary>
        private void RejectOtherChanges()
        {
            for (int i = 0; i < _signedPages.Count; i++)
                if (!Same(_signed.ResolveDict(_signedPages[i])?["Tabs"], _edited.ResolveDict(_editedPages[i])?["Tabs"], 0)) throw new NotAllowedException();
            if (!Same(_signed.ResolveDict(_signed.Catalog["AcroForm"])?["CO"], _edited.ResolveDict(_edited.Catalog["AcroForm"])?["CO"], 0)) throw new NotAllowedException();
        }

        // -------------------------------------------------------------- komentarze

        private sealed record PageAnnotations(int Page, List<CosObject> Before, List<CosObject> After, List<CosObject?> Matches);

        private void Annotations(int level)
        {
            var pages = new List<PageAnnotations>();
            for (int i = 0; i < _signedPages.Count; i++)
            {
                var before = Items(_signed, _signedPages[i]);
                var after = Items(_edited, _editedPages[i]);
                var free = new List<CosObject>(before);
                var matches = new List<CosObject?>();
                foreach (var item in after)
                {
                    _ct.ThrowIfCancellationRequested();
                    // widżety przypisało już porównanie pól; ten sam komentarz rozpoznaje jego treść
                    var match = item is CosReference r && _map.TryGetValue(r.Number, out var known) ? free.Find(known.Equals)
                        : free.Find(f => !IsWidget(_signed, f) && Same(f, item, 0));
                    if (match is null && IsWidget(_edited, item)) throw new NotAllowedException();
                    if (match is not null) free.Remove(match);
                    if (match is CosReference mr && item is CosReference ir) _map[ir.Number] = mr;
                    matches.Add(match);
                }
                if (free.Any(f => IsWidget(_signed, f))) throw new NotAllowedException();
                pages.Add(new PageAnnotations(i, before, after, matches));
            }

            // Numery dla nowych i zmienionych komentarzy przed kopiowaniem: odpowiedzi i okienka odwołują się do siebie nawzajem.
            var toCopy = new List<(CosReference Target, CosObject Source)>();
            foreach (var p in pages)
            {
                var gone = p.Before.Where(b => !p.Matches.Contains(b)).ToList();
                for (int k = 0; k < p.After.Count; k++)
                {
                    if (p.Matches[k] is not null) continue;
                    var name = Name(_edited, p.After[k]);
                    var target = (name is null ? null : gone.Find(g => g is CosReference && Name(_signed, g) == name)) as CosReference;
                    if (target is not null)
                    {
                        gone.Remove(target);
                        OldContentRemains = true;
                    }
                    else target = _update.Reserve();
                    p.Matches[k] = target;
                    if (p.After[k] is CosReference source) _map[source.Number] = target;
                    toCopy.Add((target, p.After[k]));
                }
                OldContentRemains |= gone.Count > 0;
                if (p.Before.SequenceEqual(p.Matches.OfType<CosObject>())) continue;
                _changes++;
                SetAnnotations(p);
            }
            _changes += toCopy.Count;
            if (_changes > 0 && (toCopy.Count > 0 || pages.Any(p => !p.Before.SequenceEqual(p.Matches.OfType<CosObject>()))) && level < 3) throw new NotAllowedException();
            foreach (var (target, source) in toCopy) _update.Set(target, Copy(_edited.Resolve(source)!, 0));
        }

        private void SetAnnotations(PageAnnotations p)
        {
            var array = new CosArray(p.Matches.OfType<CosObject>());
            var page = _signed.ResolveDict(_signedPages[p.Page])!;
            if (page["Annots"] is CosReference shared) { _update.Set(shared, array); return; }
            var copy = (CosDictionary)page.Clone();
            copy["Annots"] = array;
            _update.Set(_signedPages[p.Page], copy);
        }

        private static List<CosObject> Items(CosDocument doc, CosReference page) =>
            doc.Resolve(doc.ResolveDict(page)?["Annots"]) is CosArray a ? a.Items.Where(i => doc.ResolveDict(i) is not null).ToList() : new List<CosObject>();

        private static bool IsWidget(CosDocument doc, CosObject item) => doc.ResolveDict(item)?.GetName("Subtype") == "Widget";
        private static string? Name(CosDocument doc, CosObject item) => (doc.Resolve(doc.ResolveDict(item)?["NM"]) as CosString)?.Text is { Length: > 0 } n ? n : null;

        // -------------------------------------------------------------- porównanie i kopiowanie między dokumentami

        /// <summary>Ta sama treść mimo innej numeracji, zapisu liczb, kodowania napisów i kompresji strumieni.</summary>
        private bool Same(CosObject? before, CosObject? after, int depth)
        {
            if (++_visits > MaxVisits || depth > MaxDepth) throw new NotAllowedException();
            if (before is CosReference x && after is CosReference y)
            {
                bool px = _signedPageIndex.TryGetValue(x.Number, out var ix), py = _editedPageIndex.TryGetValue(y.Number, out var iy);
                if (px || py) return px && py && ix == iy;
                if (_map.TryGetValue(y.Number, out var known)) return known.Equals(x);
                if (!_comparing.Add((x.Number, y.Number))) return true; // cykl: rozstrzyga reszta porównania
                try { return Same(_signed.Resolve(x), _edited.Resolve(y), depth + 1); }
                finally { _comparing.Remove((x.Number, y.Number)); }
            }
            var a = _signed.Resolve(before);
            var b = _edited.Resolve(after);
            if (a is CosNull) a = null;
            if (b is CosNull) b = null;
            switch (a, b)
            {
                case (null, null): return true;
                case (CosName p, CosName q): return p.Value == q.Value;
                case (CosNumber p, CosNumber q): return Math.Abs(p.AsDouble - q.AsDouble) <= 0.001 * Math.Max(1, Math.Abs(p.AsDouble));
                case (CosBoolean p, CosBoolean q): return p.Value == q.Value;
                case (CosString p, CosString q): return p.Bytes.AsSpan().SequenceEqual(q.Bytes) || p.Text == q.Text;
                case (CosArray p, CosArray q):
                    if (p.Count != q.Count) return false;
                    for (int i = 0; i < p.Count; i++)
                        if (!Same(p[i], q[i], depth + 1)) return false;
                    return true;
                case (CosDictionary p, CosDictionary q): return SameEntries(p, q, depth, stream: false);
                case (CosStream p, CosStream q): return SameEntries(p.Dictionary, q.Dictionary, depth, stream: true) && SameData(p, q);
                default: return false;
            }
        }

        private bool SameEntries(CosDictionary a, CosDictionary b, int depth, bool stream)
        {
            foreach (var key in a.Keys.Union(b.Keys))
            {
                if (key == "StructParent" || (stream && key is "Length" or "Filter" or "DecodeParms")) continue;
                if (!Same(a[key], b[key], depth + 1)) return false;
            }
            return true;
        }

        private bool SameData(CosStream a, CosStream b)
        {
            if (a.Data.AsSpan().SequenceEqual(b.Data)) return true;
            try { return CosFilters.Decode(a, _signed.Resolve).AsSpan().SequenceEqual(CosFilters.Decode(b, _edited.Resolve)); }
            catch (Exception ex) when (ex is FormatException or NotSupportedException or InvalidDataException or PdfContentLimitException) { return false; }
        }

        private CosObject Copy(CosObject o, int depth)
        {
            if (depth > MaxDepth) throw new NotAllowedException();
            switch (o)
            {
                case CosReference r:
                    if (_map.TryGetValue(r.Number, out var known)) return known;
                    if (++_copied > MaxCopied) throw new NotAllowedException();
                    var source = _edited.Resolve(r);
                    if (source is null or CosNull) return CosNull.Instance;
                    // komentarz nie może wciągnąć do pliku drugiego drzewa stron, katalogu ani formularza
                    if (source is CosDictionary d && (d.GetName("Type") is "Page" or "Pages" or "Catalog" or "StructElem" || d.ContainsKey("Fields"))) throw new NotAllowedException();
                    var target = _update.Reserve();
                    _map[r.Number] = target;
                    _update.Set(target, Copy(source, depth + 1));
                    return target;
                case CosArray a: return new CosArray(a.Items.Select(i => Copy(i, depth + 1)));
                case CosDictionary d2: return CopyEntries(d2, depth);
                case CosStream s: return new CosStream(CopyEntries(s.Dictionary, depth), s.Data);
                default: return o;
            }
        }

        private CosDictionary CopyEntries(CosDictionary d, int depth)
        {
            var copy = new CosDictionary();
            foreach (var e in d.Entries)
                if (e.Key != "StructParent") copy[e.Key] = Copy(e.Value, depth + 1);
            return copy;
        }
    }
}
