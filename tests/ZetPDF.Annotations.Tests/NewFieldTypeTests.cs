using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using ZetPDF.Annotations.Forms;
using ZetPDF.Core.Contracts;
using ZetPDF.TestData;

namespace ZetPDF.Annotations.Tests;

public class NewFieldTypeTests
{
    private readonly FormService _forms = new FormService();

    private Task<byte[]> Create(byte[] pdf, FormFieldSpec spec) => _forms.CreateFieldAsync(pdf, spec);

    private static FormFieldSpec Spec(FormFieldKind kind, string name) => new() { Kind = kind, Name = name, PageIndex = 0, Rect = new PdfRect(50, 600, 250, 660) };

    [Fact]
    public async Task Comb_field_keeps_its_length_limit_and_cells()
    {
        var pdf = await Create(SamplePdfFactory.Text(1), Spec(FormFieldKind.Text, "pesel") with { MaxLength = 11, Comb = true });
        var info = (await _forms.GetFieldsAsync(pdf)).Single();
        Assert.True(info.Comb);
        Assert.Equal(11, info.MaxLength);
        pdf = await _forms.SetValuesAsync(pdf, new Dictionary<string, string> { ["pesel"] = "440514014589999" });
        Assert.Equal("44051401458", (await _forms.GetFieldsAsync(pdf)).Single().Value);

        var spec = await _forms.DescribeAsync(pdf, "pesel");
        Assert.True(spec.Comb);
        pdf = await _forms.UpdateFieldAsync(pdf, "pesel", spec with { Comb = false, MaxLength = 0 });
        info = (await _forms.GetFieldsAsync(pdf)).Single();
        Assert.False(info.Comb);
        Assert.Equal(0, info.MaxLength);
    }

    [Fact]
    public async Task Password_value_is_never_written_to_the_file()
    {
        var pdf = await Create(SamplePdfFactory.Text(1), Spec(FormFieldKind.Text, "haslo") with { Password = true });
        pdf = await _forms.SetValuesAsync(pdf, new Dictionary<string, string> { ["haslo"] = "bardzo-tajne" });
        var info = (await _forms.GetFieldsAsync(pdf)).Single();
        Assert.True(info.Password);
        Assert.Equal(string.Empty, info.Value);
    }

    [Fact]
    public async Task Password_default_value_is_never_written_to_the_file()
    {
        var pdf = await Create(SamplePdfFactory.Text(1), Spec(FormFieldKind.Text, "haslo") with { Password = true, DefaultValue = "bardzo-tajne" });
        Assert.Equal(string.Empty, (await _forms.GetFieldsAsync(pdf)).Single().DefaultValue);
        Assert.Equal(string.Empty, (await _forms.GetFieldsAsync(pdf)).Single().Value);

        var plain = await Create(SamplePdfFactory.Text(1), Spec(FormFieldKind.Text, "pole") with { DefaultValue = "jawne" });
        var changed = await _forms.UpdateFieldAsync(plain, "pole", (await _forms.DescribeAsync(plain, "pole")) with { Password = true });
        var info = (await _forms.GetFieldsAsync(changed)).Single();
        Assert.Equal(string.Empty, info.DefaultValue);
        Assert.Equal(string.Empty, info.Value);
    }

    [Fact]
    public async Task Multi_select_list_keeps_all_choices_and_exports_them()
    {
        var pdf = await Create(SamplePdfFactory.Text(1), Spec(FormFieldKind.ListBox, "owoce") with { Options = new[] { "jabłko", "gruszka", "śliwka" }, MultiSelect = true });
        pdf = await _forms.SetValuesAsync(pdf, new Dictionary<string, string> { ["owoce"] = "śliwka\njabłko" });
        var info = (await _forms.GetFieldsAsync(pdf)).Single();
        Assert.True(info.MultiSelect);
        Assert.Equal("jabłko\nśliwka", info.Value);

        foreach (var format in new[] { FormDataFormat.Fdf, FormDataFormat.Xfdf, FormDataFormat.Csv })
        {
            var data = new MemoryStream();
            await _forms.ExportDataAsync(pdf, data, format);
            var empty = await _forms.SetValuesAsync(pdf, new Dictionary<string, string> { ["owoce"] = "" });
            Assert.Equal(string.Empty, (await _forms.GetFieldsAsync(empty)).Single().Value);
            var back = await _forms.ImportDataAsync(empty, new MemoryStream(data.ToArray()), format);
            Assert.Equal("jabłko\nśliwka", (await _forms.GetFieldsAsync(back)).Single().Value);
        }
    }
}
