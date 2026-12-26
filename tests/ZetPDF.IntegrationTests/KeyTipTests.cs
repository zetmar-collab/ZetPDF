using System.Globalization;
using System.Windows.Controls;
using Fluent;
using ZetPDF.App.Shell;
using ZetPDF.Core.Commands;
using ZetPDF.Core.Contracts;
using ZetPDF.IntegrationTests.Infrastructure;

namespace ZetPDF.IntegrationTests;

/// <summary>KeyTips wstążki (Alt + litera): każda karta i każdy przycisk karty ma literę, bez powtórzeń, w obu językach.</summary>
public class KeyTipTests
{
    [Fact]
    public void Assigner_uses_first_free_letter_without_diacritics_then_pairs_then_digits()
    {
        var keys = KeyTipAssigner.Assign(new[] { "Początek", "Plik", "Organizuj", "Ochrona", "Łącza", "O", "OO" }, new[] { "Q" });
        // „O” i „OO” mają tylko jedną literę, więc O zaczyna skróty dwuliterowe i nie jest samodzielnym skrótem
        Assert.Equal(new[] { "P", "L", "R", "C", "A" }, keys.Take(5)); // Ł → L zajęte, więc A
        Assert.All(keys.Skip(5), k => Assert.Matches("^O.$", k));
        AssertReachable(keys);
        Assert.DoesNotContain("Q", KeyTipAssigner.Assign(new[] { "Q" }, new[] { "Q" }));
    }

    /// <summary>Wstążka uruchamia polecenie po pierwszym pełnym dopasowaniu, więc skrót zaczynający się od innego skrótu jest nieosiągalny.</summary>
    private static void AssertReachable(IReadOnlyList<string?> keys)
    {
        Assert.All(keys, k => Assert.False(string.IsNullOrEmpty(k)));
        for (int i = 0; i < keys.Count; i++)
            for (int j = 0; j < keys.Count; j++)
                Assert.False(i != j && keys[j]!.StartsWith(keys[i]!, StringComparison.Ordinal), $"{keys[i]} zasłania {keys[j]}");
    }

    [Fact]
    public void Many_similar_labels_get_reachable_keys() =>
        AssertReachable(KeyTipAssigner.Assign(Enumerable.Range(0, 60).Select(i => i % 3 == 0 ? "A" : i % 3 == 1 ? "" : "Ab").ToList()));

    [Fact]
    public void Every_tab_and_tab_button_has_unique_key_tip_in_both_languages() => Sta.Run(() =>
    {
        using var host = new TestHost(initializeModules: true);
        var loc = host.Get<ILocalizationService>();
        loc.RegisterResources(new System.Resources.ResourceManager("ZetPDF.App.Resources.Strings", typeof(ZetPDF.App.ModuleCatalog).Assembly));
        var builder = new RibbonBuilder((CommandRegistry)host.Get<ICommandRegistry>(), loc);
        builder.Build(new Grid(), null);
        foreach (var culture in new[] { new CultureInfo("pl"), new CultureInfo("en") })
        {
            loc.SetCulture(culture);
            var tabKeys = builder.TabsById.Values.Select(t => KeyTip.GetKeys(t)).Append(KeyTip.GetKeys(builder.Backstage)).ToList();
            AssertReachable(tabKeys);
            Assert.DoesNotContain("Q", tabKeys);
            foreach (var tab in builder.TabsById.Values)
            {
                var keys = tab.Groups.SelectMany(g => g.Items.OfType<Control>()).Where(builder.IdsByElement.ContainsKey).Select(KeyTip.GetKeys).ToList();
                AssertReachable(keys);
            }
        }
        return Task.CompletedTask;
    });
}
