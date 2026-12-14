using System.Drawing;
using System.Windows.Forms;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.ConfigTool.Forms;

internal static class ContextHelp
{
    internal static Button Button(Control owner, string title, System.Func<string> text, ToolTip tips)
    {
        var button = new FlatButton
        {
            Text = "?",
            AccessibleName = "Informazioni: " + title,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = Metrics.HelpButtonMin,
            Margin = new Padding(4, 2, 4, 2)
        };
        tips.SetToolTip(button, L.T("Apre la descrizione di «", "Opens the description of «") + title + "».");
        button.Click += (_, _) =>
        {
            Show(owner, title, text());
            if (!button.IsDisposed && button.Visible && button.Enabled) button.Focus();
        };
        return button;
    }
    internal static void Show(Control owner, string title, string text)
    {
        using var dialog = new Form
        {
            Text = title,
            StartPosition = FormStartPosition.CenterParent,
            ShowInTaskbar = false,
            MinimizeBox = false,
            MaximizeBox = false,
            Size = new Size(560, 350),
            MinimumSize = Metrics.HelpPopupMin,
            Font = owner.Font
        };
        var content = new ThemedTextBox
        {
            Text = text,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Fill,
            AccessibleName = title
        };
        var close = new FlatButton { Text = L.T("Chiudi", "Close"), DialogResult = DialogResult.Cancel, Dock = DockStyle.Bottom, Height = 36 };
        dialog.Controls.Add(content); dialog.Controls.Add(close);
        dialog.CancelButton = close;
        Ui.ScaleFromDesignDpi(dialog);
        dialog.Shown += (_, _) => { Theme.Apply(dialog); Theme.ApplyWindowChrome(dialog); content.Focus(); content.Select(0, 0); content.ScrollToCaret(); };
        dialog.ShowDialog(owner.FindForm());
    }
}
