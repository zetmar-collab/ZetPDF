using ZetPDF.Core.Commands;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Documents;
using ZetPDF.TestData;

namespace ZetPDF.Core.Tests;

/// <summary>Historia zmian: niezmienione dane kolejnych wersji dokumentu są w pamięci raz.</summary>
public class SnapshotSharingTests
{
    private static byte[] Noise(int length, int seed)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    [Fact]
    public void Shifted_data_shares_almost_all_chunks_and_reads_back_identical()
    {
        var pool = new ChunkPool();
        var first = Noise(4_000_000, 1);
        var second = Noise(1234, 2).Concat(first).ToArray(); // ta sama treść przesunięta o 1234 bajty

        var a = ChunkedBytes.Create(first, pool);
        var b = ChunkedBytes.Create(second, pool);

        Assert.Equal(first, a.ToArray());
        Assert.Equal(second, b.ToArray());
        long unique = a.Chunks.Concat(b.Chunks).Distinct(ReferenceEqualityComparer.Instance).Cast<byte[]>().Sum(c => (long)c.Length);
        Assert.True(unique < first.Length * 1.15, $"unique {unique}");
    }

    [Fact]
    public async Task History_of_document_with_large_image_keeps_unchanged_data_once_and_undo_restores_exact_bytes()
    {
        var pdf = PdfSharpEdit.Modify(SamplePdfFactory.Text(1), d =>
        {
            var attachment = new PdfSharp.Pdf.PdfDictionary(d);
            attachment.CreateStream(Noise(6_000_000, 3));
            d.Internals.AddObject(attachment);
            d.Internals.Catalog.Elements["/ZetTest"] = attachment.Reference;
        });
        using var session = new PdfDocumentSession(null, "t.pdf", DocumentSnapshot.FromBytes(pdf), PdfSecurityInfo.None, DocumentPermissions.All,
            new SnapshotStorageOptions(TestPaths.NewDirectory()));
        for (int i = 0; i < 10; i++)
        {
            int n = i;
            await session.ExecuteAsync(new DelegateDocumentCommand("Test", (p, _, _) => Task.FromResult(PdfSharpEdit.Modify(p, d => d.Info.Keywords = "wersja " + n)), DocumentChangeKind.Metadata, DocumentPermissions.None));
        }

        long memory = ((UndoRedoHistory)session.History).MemoryBytes;
        Assert.True(memory < pdf.Length * 2.5, $"history uses {memory / 1e6:0.0} MB for {pdf.Length / 1e6:0.0} MB document");

        for (int i = 0; i < 10; i++) await session.History.UndoAsync();
        Assert.Equal(pdf, session.Current.GetBytes());
        for (int i = 0; i < 10; i++) await session.History.RedoAsync();
        Assert.Equal("wersja 9", PdfSharpEdit.Read(session.Current.GetSharedBytes(), d => d.Info.Keywords));
    }
    [Fact]
    public void Spilled_snapshot_returns_to_memory_on_shared_read()
    {
        var snapshot = DocumentSnapshot.FromBytes(Noise(700_000, 5));
        var copy = snapshot.GetBytes();
        var dir = TestPaths.NewDirectory();
        snapshot.SpillToDisk(dir, protect: true);
        Assert.False(snapshot.IsInMemory);
        Assert.Equal(copy, snapshot.GetSharedBytes());
        Assert.True(snapshot.IsInMemory);
        Assert.Same(snapshot.GetSharedBytes(), snapshot.GetSharedBytes());
        Assert.Empty(Directory.GetFiles(dir));
    }

}
