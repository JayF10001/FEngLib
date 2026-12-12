using System;
using System.Drawing;
using System.Windows.Forms;

namespace FEngViewer;

/// <summary>
/// Drop-in replacement for <see cref="System.Windows.Forms.MessageBox"/>: the native box always
/// uses the Windows display language for its buttons, which would stay Chinese in English mode.
/// The API mirrors the overloads used by the editor; text and caption come from the caller.
/// </summary>
internal static class MessageBox
{
    private const string DefaultCaption = "FEngEditor";

    public static DialogResult Show(string text) =>
        Show(null, text, DefaultCaption, MessageBoxButtons.OK, MessageBoxIcon.None, MessageBoxDefaultButton.Button1);

    public static DialogResult Show(string text, string caption) =>
        Show(null, text, caption, MessageBoxButtons.OK, MessageBoxIcon.None, MessageBoxDefaultButton.Button1);

    public static DialogResult Show(string text, string caption, MessageBoxButtons buttons) =>
        Show(null, text, caption, buttons, MessageBoxIcon.None, MessageBoxDefaultButton.Button1);

    public static DialogResult Show(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon) =>
        Show(null, text, caption, buttons, icon, MessageBoxDefaultButton.Button1);

    public static DialogResult Show(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon,
        MessageBoxDefaultButton defaultButton) =>
        Show(null, text, caption, buttons, icon, defaultButton);

    public static DialogResult Show(IWin32Window owner, string text) =>
        Show(owner, text, DefaultCaption, MessageBoxButtons.OK, MessageBoxIcon.None, MessageBoxDefaultButton.Button1);

    public static DialogResult Show(IWin32Window owner, string text, string caption) =>
        Show(owner, text, caption, MessageBoxButtons.OK, MessageBoxIcon.None, MessageBoxDefaultButton.Button1);

    public static DialogResult Show(IWin32Window owner, string text, string caption, MessageBoxButtons buttons) =>
        Show(owner, text, caption, buttons, MessageBoxIcon.None, MessageBoxDefaultButton.Button1);

    public static DialogResult Show(IWin32Window owner, string text, string caption, MessageBoxButtons buttons,
        MessageBoxIcon icon) =>
        Show(owner, text, caption, buttons, icon, MessageBoxDefaultButton.Button1);

    public static DialogResult Show(IWin32Window owner, string text, string caption, MessageBoxButtons buttons,
        MessageBoxIcon icon, MessageBoxDefaultButton defaultButton)
    {
        using var dialog = new MessageDialog(text ?? "", caption ?? DefaultCaption, buttons, icon, defaultButton);
        return owner == null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
    }

    private sealed class MessageDialog : Form
    {
        private readonly TableLayoutPanel _root;
        private readonly Label _messageLabel;

        public MessageDialog(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon,
            MessageBoxDefaultButton defaultButton)
        {
            Text = caption;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            ControlBox = false;
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = SystemFonts.MessageBoxFont;
            BackColor = SystemColors.Window;
            ForeColor = SystemColors.WindowText;
            Padding = Padding.Empty;

            var root = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 2,
                Padding = new Padding(18, 18, 18, 14),
                Margin = Padding.Empty
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var bitmap = IconFor(icon);
            var picture = new PictureBox
            {
                Size = new Size(32, 32),
                SizeMode = PictureBoxSizeMode.Zoom,
                Margin = new Padding(0, 0, 16, 0),
                Visible = bitmap != null,
                Image = bitmap
            };
            if (bitmap != null) picture.Disposed += (_, _) => picture.Image?.Dispose();

            var label = new Label
            {
                Text = text,
                AutoSize = true,
                MaximumSize = new Size(480, 0),
                Margin = new Padding(0, 0, 0, 18)
            };

            root.Controls.Add(picture, 0, 0);
            root.Controls.Add(label, 1, 0);

            var buttonPanel = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = false,
                FlowDirection = FlowDirection.LeftToRight,
                Anchor = AnchorStyles.Right,
                Margin = Padding.Empty
            };

            var definitions = Definitions(buttons);
            var defaultIndex = defaultButton switch
            {
                MessageBoxDefaultButton.Button2 => 1,
                MessageBoxDefaultButton.Button3 => 2,
                _ => 0
            };
            if (defaultIndex >= definitions.Length) defaultIndex = definitions.Length - 1;

            Button defaultControl = null;
            Button cancelControl = null;
            for (var i = 0; i < definitions.Length; i++)
            {
                var definition = definitions[i];
                var button = new Button
                {
                    Text = definition.Text,
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    MinimumSize = new Size(80, 0),
                    Padding = new Padding(6, 0, 6, 0),
                    DialogResult = definition.Result,
                    Margin = new Padding(i == 0 ? 0 : 8, 0, 0, 0)
                };
                if (i == defaultIndex) defaultControl = button;
                if (definition.Result == DialogResult.Cancel) cancelControl = button;
                buttonPanel.Controls.Add(button);
            }

            root.Controls.Add(buttonPanel, 0, 1);
            root.SetColumnSpan(buttonPanel, 2);
            Controls.Add(root);
            _root = root;
            _messageLabel = label;

            if (defaultControl != null && !ReferenceEquals(defaultControl, cancelControl)) AcceptButton = defaultControl;
            CancelButton = cancelControl ?? (buttons is MessageBoxButtons.OK or MessageBoxButtons.OKCancel ? defaultControl : null);
            ActiveControl = defaultControl;
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            var scale = DeviceDpi / 96f;
            _messageLabel.MaximumSize = new Size((int)Math.Round(480 * scale), 0);
            _root.Padding = new Padding((int)Math.Round(18 * scale), (int)Math.Round(18 * scale),
                (int)Math.Round(18 * scale), (int)Math.Round(14 * scale));
            _root.PerformLayout();

            var preferred = _root.PreferredSize;
            var working = Screen.FromControl(this).WorkingArea;
            ClientSize = new Size(
                Math.Max((int)Math.Round(300 * scale), Math.Min(preferred.Width, (int)(working.Width * 0.8))),
                Math.Max((int)Math.Round(110 * scale), Math.Min(preferred.Height, (int)(working.Height * 0.8))));
            _root.Dock = DockStyle.Fill;
            PerformLayout();

            var anchor = Owner != null ? Owner.Bounds : Screen.FromControl(this).WorkingArea;
            Location = new Point(anchor.Left + (anchor.Width - Width) / 2,
                anchor.Top + (anchor.Height - Height) / 2);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (DialogResult == DialogResult.None) DialogResult = DialogResult.Cancel;
            base.OnFormClosing(e);
        }

        private (string Text, DialogResult Result)[] Definitions(MessageBoxButtons buttons) => buttons switch
        {
            MessageBoxButtons.OKCancel => new[]
            {
                (EditorStrings.T("确定", "OK"), DialogResult.OK),
                (EditorStrings.T("取消", "Cancel"), DialogResult.Cancel)
            },
            MessageBoxButtons.YesNo => new[]
            {
                (EditorStrings.T("是", "Yes"), DialogResult.Yes),
                (EditorStrings.T("否", "No"), DialogResult.No)
            },
            MessageBoxButtons.YesNoCancel => new[]
            {
                (EditorStrings.T("是", "Yes"), DialogResult.Yes),
                (EditorStrings.T("否", "No"), DialogResult.No),
                (EditorStrings.T("取消", "Cancel"), DialogResult.Cancel)
            },
            MessageBoxButtons.RetryCancel => new[]
            {
                (EditorStrings.T("重试", "Retry"), DialogResult.Retry),
                (EditorStrings.T("取消", "Cancel"), DialogResult.Cancel)
            },
            MessageBoxButtons.AbortRetryIgnore => new[]
            {
                (EditorStrings.T("中止", "Abort"), DialogResult.Abort),
                (EditorStrings.T("重试", "Retry"), DialogResult.Retry),
                (EditorStrings.T("忽略", "Ignore"), DialogResult.Ignore)
            },
            _ => new[] { (EditorStrings.T("确定", "OK"), DialogResult.OK) }
        };

        private Image IconFor(MessageBoxIcon icon) => icon switch
        {
            MessageBoxIcon.Error or MessageBoxIcon.Hand or MessageBoxIcon.Stop => SystemIcons.Error.ToBitmap(),
            MessageBoxIcon.Warning or MessageBoxIcon.Exclamation => SystemIcons.Warning.ToBitmap(),
            MessageBoxIcon.Question => SystemIcons.Question.ToBitmap(),
            MessageBoxIcon.Information or MessageBoxIcon.Asterisk => SystemIcons.Information.ToBitmap(),
            _ => null
        };
    }
}
