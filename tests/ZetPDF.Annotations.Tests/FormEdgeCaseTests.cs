using System.Text;
using Microsoft.Extensions.DependencyInjection;
using ZetPDF.Annotations.UI;
using ZetPDF.Core.Contracts;
using ZetPDF.TestData;

namespace ZetPDF.Annotations.Tests;

public class FormEdgeCaseTests
{
    private static byte[] Pdf(string fields, params string[] objects)
    {
        var all = new List<string> { $"<</Type/Catalog/Pages 2 0 R/AcroForm<</Fields[{fields}]/DA(/Helv 10 Tf 0 g)>>>>", "<</Type/Pages/Kids[3 0 R]/Count 1>>" };
        all.AddRange(objects);
        var sb = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (int i = 0; i < all.Count; i++) { offsets.Add(sb.Length); sb.Append($"{i + 1} 0 obj\n{all[i]}\nendobj\n"); }
        int xref = sb.Length;
        sb.Append($"xref\n0 {all.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append($"{o:D10} 00000 n \n");
        sb.Append($"trailer<</Size {all.Count + 1}/Root 1 0 R>>\nstartxref\n{xref}\n%%EOF");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    [Fact]
    public void Clicking_other_box_of_multi_value_check_box_selects_it()
    {
        const string form = "<</Type/XObject/Subtype/Form/BBox[0 0 20 20]/Length 0>>stream\n\nendstream";
        string Box(string state, int x) => $"<</Type/Annot/Subtype/Widget/Parent 4 0 R/P 3 0 R/Rect[{x} 700 {x + 20} 720]/AS/Off/AP<</N<</{state} 7 0 R/Off 7 0 R>>>>>>";
        var pdf = Pdf("4 0 R", "<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Annots[5 0 R 6 0 R]>>",
            "<</FT/Btn/T(plec)/V/Off/Kids[5 0 R 6 0 R]>>", Box("K", 100), Box("M", 200), form);
        ViewerIntegrationTests.RunSta(async () =>
        {
            using var sp = ViewerIntegrationTests.BuildServices();
            var docs = sp.GetRequiredService<IDocumentManager>();
            var session = await docs.CreateNewAsync(pdf, "t.pdf");
            docs.ActiveDocument = session;
            var view = sp.GetRequiredService<IDocumentViewFactory>().CreateView(session);
            ViewerIntegrationTests.Layout(view.Element);
            await ViewerIntegrationTests.WaitFor(() => view.GetPageTransform(0) is not null, "page placed");
            var ctx = sp.GetRequiredService<AnnotContext>();
            var fill = new FormFillController(ctx, new UI.Tools.SelectAnnotationTool(ctx));
            async Task<string> Click(string state)
            {
                await fill.ActivateAsync(view, "plec", state);
                return (await sp.GetRequiredService<IFormService>().GetFieldsAsync(session.Current.GetBytes())).First(f => f.FullName == "plec").Value;
            }
            Assert.Equal("K", await Click("K"));
            Assert.Equal("M", await Click("M"));
            Assert.Equal("Off", await Click("M"));
            view.Dispose();
        });
    }

    [Fact]
    public async Task Tab_order_can_be_changed_when_field_names_repeat()
    {
        string Field(string name, int y) => $"<</Type/Annot/Subtype/Widget/FT/Tx/T({name})/P 3 0 R/Rect[100 {y} 200 {y + 20}]>>";
        var pdf = Pdf("6 0 R 5 0 R 4 0 R", "<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Annots[4 0 R 5 0 R 6 0 R]>>", Field("a", 700), Field("b", 600), Field("a", 500));
        var forms = new FormService();
        async Task<List<int>> Order(byte[] p) => (await forms.GetWidgetsAsync(p)).Count is 3
            ? PdfSharpEditRead(p) : throw new InvalidOperationException();
        Assert.Equal(new[] { 700, 600, 500 }, await Order(await forms.SetTabOrderAsync(pdf, 0, new[] { "a", "b", "a" })));
        Assert.Equal(new[] { 600, 700, 500 }, await Order(await forms.SetTabOrderAsync(pdf, 0, new[] { "b", "a", "a" })));
        Assert.Equal(new[] { 600, 700, 500 }, await Order(await forms.SetTabOrderAsync(pdf, 0, new[] { "b", "a" })));
    }

    /// <summary>Dolne krawędzie pól w kolejności tablicy /Annots, czyli w kolejności tabulacji.</summary>
    private static List<int> PdfSharpEditRead(byte[] pdf)
    {
        using var doc = PdfSharp.Pdf.IO.PdfReader.Open(new MemoryStream(pdf), PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
        var annots = doc.Pages[0].Elements.GetArray("/Annots")!;
        return Enumerable.Range(0, annots.Elements.Count).Select(i => (int)Math.Round(annots.Elements.GetDictionary(i)!.Elements.GetRectangle("/Rect").Y1)).ToList();
    }
}
