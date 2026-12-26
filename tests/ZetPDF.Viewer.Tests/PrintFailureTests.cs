using System.IO;
using System.Printing;
using System.Windows;
using System.Windows.Documents.Serialization;
using System.Windows.Media;
using ZetPDF.Core.Contracts;
using ZetPDF.Rendering;
using ZetPDF.TestData;
using ZetPDF.Viewer.Printing;

namespace ZetPDF.Viewer.Tests;

/// <summary>Zadanie rozpoczęte w kolejce musi zostać zakończone albo anulowane, także gdy druk przerwie błąd.</summary>
public class PrintFailureTests
{
    /// <summary>Zapisuje wywołania zamiast wysyłać arkusze do sterownika; drugi arkusz może zgłosić awarię.</summary>
    private sealed class Recorder(bool fail) : SerializerWriterCollator
    {
        public List<string> Calls { get; } = new();
        public override void BeginBatchWrite() => Calls.Add("begin");
        public override void EndBatchWrite() => Calls.Add("end");
        public override void Cancel() => Calls.Add("cancel");
        public override void CancelAsync() => throw new NotSupportedException();
        public override void Write(Visual visual)
        {
            if (fail && Calls.Contains("write")) throw new IOException("awaria sterownika");
            Calls.Add("write");
        }
        public override void Write(Visual visual, PrintTicket printTicket) => Write(visual);
        public override void WriteAsync(Visual visual) => throw new NotSupportedException();
        public override void WriteAsync(Visual visual, object userState) => throw new NotSupportedException();
        public override void WriteAsync(Visual visual, PrintTicket printTicket) => throw new NotSupportedException();
        public override void WriteAsync(Visual visual, PrintTicket printTicket, object userState) => throw new NotSupportedException();
    }

    private static async Task<(Recorder Recorder, Exception? Error)> PrintAsync(bool fail)
    {
        using var doc = await new PdfiumRenderer().OpenAsync(SamplePdfFactory.Text(2));
        var recorder = new Recorder(fail);
        Exception? error = null;
        var t = new Thread(() =>
        {
            try { PrintService.WriteSheets(recorder, null, doc, new PrintOptions(null, ""), new Size(794, 1123), new Rect(24, 24, 746, 1075), 72, null, default); }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        return (recorder, error);
    }

    [Fact]
    public async Task Driver_failure_cancels_the_job_and_reports_the_original_error()
    {
        var (recorder, error) = await PrintAsync(fail: true);
        Assert.Equal(new[] { "begin", "write", "cancel" }, recorder.Calls);
        Assert.Equal("awaria sterownika", Assert.IsType<IOException>(error).Message);
    }

    [Fact]
    public async Task Successful_print_ends_the_job()
    {
        var (recorder, error) = await PrintAsync(fail: false);
        Assert.Null(error);
        Assert.Equal(new[] { "begin", "write", "write", "end" }, recorder.Calls);
    }
}
