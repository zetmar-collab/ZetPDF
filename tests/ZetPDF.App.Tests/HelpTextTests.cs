using ZetPDF.App.Dialogs;
using ZetPDF.Core.Localization;

namespace ZetPDF.App.Tests;

/// <summary>Instrukcja obsługi ma wszystkie rozdziały w obu językach, a licencja programu jest osadzona.</summary>
public class HelpTextTests
{
    [Fact]
    public void Program_license_names_the_author() => Assert.Contains("Marek Zettel", HelpTextWindow.ReadProgramLicense());

    [Theory]
    [InlineData("Strings.resx")]
    [InlineData("Strings.pl.resx")]
    public void Manual_has_every_section(string file)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ZetPDF.sln"))) dir = dir.Parent;
        var text = File.ReadAllText(Path.Combine(dir!.FullName, "src", "ZetPDF.App", "Resources", file));
        for (int i = 1; i <= HelpTextWindow.ManualSectionCount; i++)
        {
            Assert.Contains($"\"Shell.Manual.{i}.Title\"", text);
            Assert.Contains($"\"Shell.Manual.{i}.Body\"", text);
        }
    }
}
