namespace HshVisionLab;

internal static class ModelComboBoxNames
{
    internal static void Configure(ComboBox combo, string capability)
    {
        DelayedModelToolTip.Attach(combo);
        // Keep the original string items for existing selection and save logic.
        combo.FormattingEnabled = true;
        combo.Format += (_, args) =>
        {
            if (args.ListItem is string file && file.Length > 0)
                args.Value = ModelDisplayNames.Get(file, UiLocalization.IsPersian, capability);
        };
    }
}
