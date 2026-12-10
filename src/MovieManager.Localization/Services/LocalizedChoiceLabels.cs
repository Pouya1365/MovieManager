using System.Windows.Controls;

namespace MovieManager.Localization;

/// <summary>
/// Localizes user-facing ComboBoxItem labels while retaining the stable persisted
/// codes in each item Tag. Callers must read Tag, never the translated Content.
/// </summary>
public static class LocalizedChoiceLabels
{
    public static void Attach(ComboBox box)
    {
        Refresh(box);
        box.Loaded += (_, _) => Refresh(box);
        box.DropDownOpened += (_, _) => Refresh(box);
    }

    public static void Refresh(ComboBox box)
    {
        foreach (var choice in box.Items.OfType<ComboBoxItem>())
        {
            var code = choice.Tag?.ToString();
            if (string.IsNullOrWhiteSpace(code)) continue;
            var label = LocalizationService.Current.TranslateText(code);
            if (!string.Equals(choice.Content?.ToString(), label, StringComparison.Ordinal))
                choice.Content = label;
        }
    }

    public static string SelectedCode(ComboBox box, string fallback) =>
        (box.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? fallback;
}
