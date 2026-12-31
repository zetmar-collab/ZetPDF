using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;

namespace ZetPDF.Pages.Engine;

/// <summary>
/// Warstwy (OCG) przy imporcie stron. Ustawienia widoczności leżą w katalogu dokumentu, więc bez przeniesienia
/// ukryta treść stałaby się widoczna. PDFsharp kopiuje grupy razem ze stroną – znacznik mówi potem, która kopia była ukryta.
/// </summary>
internal static class LayerCarry
{
    private const string Tag = "/ZetPDFLayer";

    /// <summary>Przed importem: oznacza każdą grupę źródła jej stanem początkowym.</summary>
    public static void Prepare(PdfDocument src)
    {
        if (PdfIo.GetDict(src.Internals.Catalog, "/OCProperties") is not { } props || PdfIo.GetArray(props, "/OCGs") is not { } groups) return;
        var config = PdfIo.GetDict(props, "/D");
        bool baseOff = config is not null && PdfIo.GetName(config, "/BaseState") == "/OFF";
        var listed = Ids(config, baseOff ? "/ON" : "/OFF");
        foreach (var r in groups.Elements.OfType<PdfReference>())
        {
            if (r.Value is not PdfDictionary group) continue;
            bool off = baseOff ? !listed.Contains(r.ObjectID) : listed.Contains(r.ObjectID);
            group.Elements[Tag] = new PdfBoolean(off);
        }
    }

    /// <summary>Po imporcie: skopiowane grupy trafiają do /OCProperties dokumentu docelowego, z zachowaniem ukrycia.</summary>
    public static void Complete(PdfDocument dest)
    {
        var tagged = dest.Internals.GetAllObjects().OfType<PdfDictionary>().Where(d => d.Elements.ContainsKey(Tag)).ToList();
        if (tagged.Count == 0) return;
        var catalog = dest.Internals.Catalog;
        var props = PdfIo.GetDict(catalog, "/OCProperties") ?? new PdfDictionary(dest);
        catalog.Elements["/OCProperties"] = props;
        var groups = Array(dest, props, "/OCGs");
        var config = PdfIo.GetDict(props, "/D") ?? new PdfDictionary(dest);
        props.Elements["/D"] = config;
        var order = Array(dest, config, "/Order");
        var off = Array(dest, config, "/OFF");
        foreach (var group in tagged)
        {
            bool hidden = group.Elements.GetBoolean(Tag);
            group.Elements.Remove(Tag);
            if (group.Reference is not { } reference) continue;
            groups.Elements.Add(reference);
            order.Elements.Add(reference);
            if (hidden) off.Elements.Add(reference);
        }
    }

    private static PdfArray Array(PdfDocument doc, PdfDictionary owner, string key)
    {
        if (PdfIo.GetArray(owner, key) is { } existing) return existing;
        var array = new PdfArray(doc);
        owner.Elements[key] = array;
        return array;
    }

    private static HashSet<PdfObjectID> Ids(PdfDictionary? config, string key) =>
        config is not null && PdfIo.GetArray(config, key) is { } a ? a.Elements.OfType<PdfReference>().Select(r => r.ObjectID).ToHashSet() : new();
}
