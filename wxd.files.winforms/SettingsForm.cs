using System;
using System.Drawing;
using System.Windows.Forms;

namespace wxd.files.winforms;

/// <summary>
/// 界面设置：分「界面」「背景图」两个页签。
/// 界面页：字体族（系统字体）、字号(px)、托盘图标；背景图页：预览、选图
/// （自动 base64 缓存，原图删除不失效）、铺放方式、不透明度、启用开关。
/// 所有改动即时生效并持久化。
/// </summary>
internal sealed class SettingsForm : WallpaperForm
{
    public event EventHandler? TrayPreferenceChanged;

    // 页签与页面
    private readonly ThemeButton _tabUi;
    private readonly ThemeButton _tabBg;
    private readonly GlassPanel _pageUi;
    private readonly GlassPanel _pageBg;

    // 界面页
    private readonly Label _lblFontHeader;
    private readonly Label _lblFontCaption;
    private readonly ComboBox _cboFontFamily;
    private readonly Label _lblFontSizeCaption;
    private readonly ComboBox _cboFontSize;
    private readonly Label _lblFontHint;
    private readonly Panel _divider;
    private readonly Label _lblTrayHeader;
    private readonly CheckBox _chkTray;
    private readonly Label _lblTrayHint;

    // 背景图页
    private readonly Label _lblBgHeader;
    private readonly Panel _preview;
    private readonly Label _lblFileCaption;
    private readonly Label _lblFile;
    private readonly ThemeButton _btnPick;
    private readonly Label _lblLayoutCaption;
    private readonly ComboBox _cboLayout;
    private readonly Label _lblOpacityCaption;
    private readonly TrackBar _barOpacity;
    private readonly Label _lblOpacity;
    private readonly CheckBox _chkEnable;
    private readonly ThemeButton _btnRemove;

    private readonly Panel _bar;
    private readonly ThemeButton _btnClose;

    private bool _syncing;
    private int _tab; // 0 = 界面，1 = 背景图

    private const int Pad = 16;
    private const int DialogWidth = 520;

    private static readonly string[] LayoutNames =
    {
        "等比填满（裁边）",
        "等比适应（留边）",
        "拉伸铺满（变形）",
        "居中",
        "平铺",
    };

    private static readonly string[] FontSizeNames =
    {
        "11 px（小）",
        "12 px（标准）",
        "13 px（大）",
        "15 px（较大）",
        "16 px（特大）",
    };

    private static readonly int[] FontSizePx = { 11, 12, 13, 15, 16 };

    public SettingsForm()
    {
        Text = "设置";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Font = Theme.Body;
        BackColor = Theme.P.Window;
        ForeColor = Theme.P.Text;

        // ==================== 页签 ====================
        _tabUi = MakeTab("界面", 0);
        _tabBg = MakeTab("背景图", 1);
        _pageUi = MakePage();
        _pageBg = MakePage();

        // ==================== 界面页 ====================
        _lblFontHeader = Header("字体");
        _lblFontCaption = Caption("字体：");
        _cboFontFamily = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Font = Theme.Body
        };
        _cboFontFamily.Items.Add("默认（微软雅黑）");
        try
        {
            using var installed = new System.Drawing.Text.InstalledFontCollection();
            foreach (var fam in installed.Families)
                if (!string.IsNullOrEmpty(fam.Name)) _cboFontFamily.Items.Add(fam.Name);
        }
        catch { /* 字体枚举失败就只剩默认项 */ }
        _cboFontFamily.SelectedIndexChanged += (_, _) =>
        {
            if (_syncing) return;
            Theme.SetFontFamily(_cboFontFamily.SelectedIndex > 0
                ? (string)_cboFontFamily.SelectedItem!
                : "");
        };

        _lblFontSizeCaption = Caption("字号：");
        _cboFontSize = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Font = Theme.Body
        };
        _cboFontSize.Items.AddRange(FontSizeNames);
        _cboFontSize.SelectedIndexChanged += (_, _) =>
        {
            if (_syncing) return;
            Theme.SetFontSize(FontSizePx[Math.Max(0, _cboFontSize.SelectedIndex)]);
        };
        _lblFontHint = Caption("立即生效，布局随之缩放");
        _lblFontHint.AutoEllipsis = true;

        _divider = new Panel { Height = 1, BackColor = Theme.P.Divider };

        _lblTrayHeader = Header("托盘");
        _chkTray = new CheckBox
        {
            Text = "启用托盘图标",
            AutoSize = true,
            BackColor = Color.Transparent
        };
        _chkTray.CheckedChanged += (_, _) =>
        {
            if (_syncing) return;
            CsvSettings.TrayIconEnabled = _chkTray.Checked;
            UpdateTrayHint();
            TrayPreferenceChanged?.Invoke(this, EventArgs.Empty);
        };
        _lblTrayHint = Caption("");
        _lblTrayHint.AutoEllipsis = true;
        UpdateTrayHint();

        _pageUi.Controls.AddRange(new Control[]
        {
            _lblFontHeader, _lblFontCaption, _cboFontFamily,
            _lblFontSizeCaption, _cboFontSize, _lblFontHint,
            _divider, _lblTrayHeader, _chkTray, _lblTrayHint
        });

        // ==================== 背景图页 ====================
        _lblBgHeader = Header("背景图");

        _preview = new Panel { BackColor = Theme.P.Window };
        _preview.Paint += (_, e) =>
        {
            var rect = _preview.ClientRectangle;
            e.Graphics.Clear(Theme.P.Window);
            using var img = AppBackground.RenderPreview(rect.Width, rect.Height);
            if (img != null)
            {
                e.Graphics.DrawImageUnscaled(img, 0, 0);
                using var pen = new Pen(Theme.P.Border);
                e.Graphics.DrawRectangle(pen, 0, 0, rect.Width - 1, rect.Height - 1);
            }
            else
            {
                TextRenderer.DrawText(e.Graphics, "未选择图片", Theme.Caption, rect, Theme.P.Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        };

        _lblFileCaption = Caption("图片：");
        _lblFile = new Label
        {
            AutoSize = false,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft,
            BackColor = Color.Transparent
        };

        _btnPick = new ThemeButton
        {
            Text = "选择图片…",
            Font = Theme.Body
        };
        _btnPick.Click += (_, _) => PickImage();

        _lblLayoutCaption = Caption("铺放方式：");
        _cboLayout = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Font = Theme.Body
        };
        _cboLayout.Items.AddRange(LayoutNames);
        _cboLayout.SelectedIndexChanged += (_, _) =>
        {
            if (_syncing) return;
            AppBackground.SetLayout((WallpaperLayout)Math.Max(0, _cboLayout.SelectedIndex));
        };

        _lblOpacityCaption = Caption("不透明度：");
        _barOpacity = new TrackBar
        {
            Minimum = 0,
            Maximum = 100,
            TickFrequency = 10,
            SmallChange = 1,
            LargeChange = 10,
            BackColor = Theme.P.Window
        };
        _barOpacity.ValueChanged += (_, _) =>
        {
            if (_syncing) return;
            _lblOpacity.Text = _barOpacity.Value + "%";
            AppBackground.SetOpacity(_barOpacity.Value);
        };
        _lblOpacity = Caption("");

        _chkEnable = new CheckBox
        {
            Text = "启用背景图（关闭后保留缓存，可随时再开）",
            AutoSize = true,
            BackColor = Color.Transparent
        };
        _chkEnable.CheckedChanged += (_, _) =>
        {
            if (_syncing) return;
            AppBackground.SetEnabled(_chkEnable.Checked);
            if (_chkEnable.Checked && !AppBackground.Enabled)
                ToastForm.ShowToast("背景图缓存已丢失，请重新选择图片", ToastKind.Error, 4000);
            RefreshUi();
        };

        _btnRemove = new ThemeButton
        {
            Text = "移除背景图",
            Font = Theme.Body
        };
        _btnRemove.Click += (_, _) =>
        {
            AppBackground.Clear();
            RefreshUi();
        };

        _pageBg.Controls.AddRange(new Control[]
        {
            _lblBgHeader, _preview, _lblFileCaption, _lblFile, _btnPick,
            _lblLayoutCaption, _cboLayout,
            _lblOpacityCaption, _barOpacity, _lblOpacity,
            _chkEnable, _btnRemove
        });

        // ==================== 底部按钮条 ====================
        _bar = new GlassPanel
        {
            Dock = DockStyle.Bottom,
            Height = ThemeMetrics.BarHeight,
            BackColor = Theme.P.Chrome,
            Padding = new Padding(0)
        };
        var barDivider = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Theme.P.Divider };
        _bar.Controls.Add(barDivider);
        _btnClose = DialogButtonBar.Make("关闭", (_, _) => Close(), primary: true);
        _bar.Controls.Add(_btnClose);

        Controls.AddRange(new Control[] { _pageUi, _pageBg, _bar, _tabUi, _tabBg });

        Theme.Changed += ApplyTheme;
        AppBackground.Changed += OnBackgroundChanged;
        Disposed += (_, _) =>
        {
            Theme.Changed -= ApplyTheme;
            AppBackground.Changed -= OnBackgroundChanged;
        };

        ApplyTheme();
        SwitchTab(0);
        RefreshUi();
    }

    // ==================== 页签与页面 ====================

    private ThemeButton MakeTab(string text, int index)
    {
        var tab = new ThemeButton
        {
            Text = text,
            Font = Theme.Body,
            Size = new Size(ThemeButton.FitWidth(text), ThemeMetrics.RowH)
        };
        tab.Click += (_, _) => SwitchTab(index);
        return tab;
    }

    private static GlassPanel MakePage() => new()
    {
        Visible = false,
        BackColor = Theme.P.Window
    };

    private void SwitchTab(int index)
    {
        _tab = Math.Clamp(index, 0, 1);
        _pageUi.Visible = _tab == 0;
        _pageBg.Visible = _tab == 1;
        _tabUi.Primary = _tab == 0;
        _tabBg.Primary = _tab == 1;
        _tabUi.Invalidate();
        _tabBg.Invalidate();
        LayoutCurrent();
    }

    private static Label Header(string text) => new()
    {
        Text = text,
        AutoSize = false,
        Font = Theme.BodyBold,
        TextAlign = ContentAlignment.MiddleLeft,
        BackColor = Color.Transparent
    };

    private static Label Caption(string text) => new()
    {
        Text = text,
        AutoSize = false,
        TextAlign = ContentAlignment.MiddleLeft,
        BackColor = Color.Transparent
    };

    private void PickImage()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "选择背景图",
            Filter = "图片文件|*.png;*.jpg;*.jpeg;*.bmp;*.gif|所有文件|*.*",
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        var error = AppBackground.TrySetImage(dialog.FileName);
        if (error != null)
        {
            ToastForm.ShowToast("背景图设置失败：" + error, ToastKind.Error, 4000);
            return;
        }
        RefreshUi();
    }

    /// <summary>背景图任何变化（开关/换图/铺放/透明度/主题）都同步到控件与预览</summary>
    private void OnBackgroundChanged()
    {
        if (IsDisposed) return;
        RefreshUi();
    }

    private void RefreshUi()
    {
        _syncing = true;
        try
        {
            // HasImage 而不是 IsActive：关掉背景重启后图还在缓存里，开关必须仍可用
            bool hasImage = AppBackground.HasImage;
            _lblFile.Text = AppBackground.ImageName.Length > 0
                ? $"{AppBackground.ImageName}（已缓存，原图可删除）"
                : "未选择图片";
            _lblFile.ForeColor = AppBackground.ImageName.Length > 0 ? Theme.P.Text : Theme.P.Muted;

            _chkEnable.Checked = hasImage && AppBackground.Enabled;
            _chkEnable.Enabled = hasImage;
            _cboLayout.SelectedIndex = (int)AppBackground.Layout;
            _cboLayout.Enabled = hasImage;
            _barOpacity.Value = Math.Clamp(AppBackground.Opacity, 0, 100);
            _barOpacity.Enabled = hasImage;
            _lblOpacity.Text = AppBackground.Opacity + "%";
            _btnRemove.Enabled = AppBackground.ImageName.Length > 0;
            _preview.Invalidate();

            int sizeIdx = Array.IndexOf(FontSizePx, Theme.UiFontSize);
            _cboFontSize.SelectedIndex = sizeIdx >= 0 ? sizeIdx : 1;
            int famIdx = 0;
            if (!string.IsNullOrEmpty(Theme.UiFontFamily))
            {
                for (int i = 1; i < _cboFontFamily.Items.Count; i++)
                {
                    if (string.Equals((string)_cboFontFamily.Items[i]!, Theme.UiFontFamily,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        famIdx = i;
                        break;
                    }
                }
            }
            _cboFontFamily.SelectedIndex = famIdx;
            _chkTray.Checked = CsvSettings.TrayIconEnabled;
            UpdateTrayHint();
        }
        finally
        {
            _syncing = false;
        }
    }

    private void UpdateTrayHint()
    {
        _lblTrayHint.Text = _chkTray.Checked
            ? "关闭窗口时收起到托盘，双击托盘图标可恢复"
            : "关闭窗口直接退出程序，不再收起到托盘";
    }

    private void ApplyTheme()
    {
        if (IsDisposed) return;

        BackColor = Theme.P.Window;
        ForeColor = Theme.P.Text;
        Font = Theme.Body;

        foreach (var header in new[] { _lblFontHeader, _lblTrayHeader, _lblBgHeader })
        {
            header.Font = Theme.BodyBold;
            header.ForeColor = Theme.P.Text;
        }
        foreach (var caption in new[] { _lblFileCaption, _lblLayoutCaption, _lblOpacityCaption, _lblFontCaption })
            caption.ForeColor = Theme.P.Text;
        _lblOpacity.ForeColor = Theme.P.Text;

        _divider.BackColor = Theme.P.Divider;
        foreach (var page in new[] { _pageUi, _pageBg })
        {
            page.BackColor = Theme.P.Window;
            page.Invalidate();
        }

        _lblFontHint.Font = Theme.Caption;
        _lblFontHint.ForeColor = Theme.P.Muted;
        _lblTrayHint.Font = Theme.Caption;
        _lblTrayHint.ForeColor = Theme.P.Muted;

        _chkEnable.ForeColor = Theme.P.Text;
        _chkTray.ForeColor = Theme.P.Text;

        _cboLayout.Font = Theme.Body;
        _cboFontFamily.Font = Theme.Body;
        _cboFontSize.Font = Theme.Body;
        _cboLayout.BackColor = Theme.P.Surface;
        _cboFontFamily.BackColor = Theme.P.Surface;
        _cboFontSize.BackColor = Theme.P.Surface;
        _cboLayout.ForeColor = Theme.P.Text;
        _cboFontFamily.ForeColor = Theme.P.Text;
        _cboFontSize.ForeColor = Theme.P.Text;

        _preview.Invalidate();

        _barOpacity.BackColor = Theme.P.Window;
        _bar.BackColor = Theme.P.Chrome;
        foreach (Control c in _bar.Controls)
            if (c is Panel { Height: 1 } divider)
                divider.BackColor = Theme.P.Divider;

        _lblFile.ForeColor = AppBackground.ImageName.Length > 0 ? Theme.P.Text : Theme.P.Muted;

        _btnPick.Font = Theme.Body;
        _btnRemove.Font = Theme.Body;
        _btnClose.Font = Theme.Body;
        _tabUi.Font = Theme.Body;
        _tabBg.Font = Theme.Body;
        _btnPick.Invalidate();
        _btnRemove.Invalidate();
        _btnClose.Invalidate();
        _tabUi.Invalidate();
        _tabBg.Invalidate();

        LayoutCurrent();
    }

    // ==================== 布局 ====================

    /// <summary>界面页重排，返回页面内容高度</summary>
    private int LayoutUiPage()
    {
        int width = DialogWidth;
        int rowH = ThemeMetrics.RowH;
        int gap = ThemeMetrics.Gap;
        int captionW = Math.Max(76, TextRenderer.MeasureText("字号：", Font).Width + 4);
        int fieldX = Pad + captionW + gap;
        int headerH = Math.Max(22, Font.Height + 4);

        int y = 14;
        _lblFontHeader.Bounds = new Rectangle(Pad, y, 200, headerH);
        y += headerH + 6;

        _lblFontCaption.Bounds = new Rectangle(Pad, y, captionW, rowH);
        _cboFontFamily.Bounds = new Rectangle(fieldX, y, width - Pad - fieldX, rowH);
        y += rowH + 8;

        _lblFontSizeCaption.Bounds = new Rectangle(Pad, y, captionW, rowH);
        _cboFontSize.Bounds = new Rectangle(fieldX, y, 150, rowH);
        _lblFontHint.Bounds = new Rectangle(
            _cboFontSize.Right + gap, y, width - Pad - _cboFontSize.Right - gap, rowH);
        y += rowH + 14;

        _divider.Bounds = new Rectangle(Pad, y, width - Pad * 2, 1);
        y += 12;

        _lblTrayHeader.Bounds = new Rectangle(Pad, y, 200, headerH);
        y += headerH + 6;

        _chkTray.Location = new Point(Pad, y);
        y += _chkTray.PreferredSize.Height + 4;

        _lblTrayHint.Bounds = new Rectangle(Pad + _chkTray.PreferredSize.Width + gap, _chkTray.Top,
            width - Pad * 2 - _chkTray.PreferredSize.Width - gap, Math.Max(20, _chkTray.PreferredSize.Height));
        _lblTrayHint.TextAlign = ContentAlignment.MiddleLeft;
        y += Math.Max(_chkTray.PreferredSize.Height, _lblTrayHint.Height) + 12;

        return y;
    }

    /// <summary>背景图页重排，返回页面内容高度</summary>
    private int LayoutBgPage()
    {
        int width = DialogWidth;
        int rowH = ThemeMetrics.RowH;
        int gap = ThemeMetrics.Gap;
        int captionW = Math.Max(76, TextRenderer.MeasureText("铺放方式：", Font).Width + 4);
        int fieldX = Pad + captionW + gap;
        int fieldW = width - Pad - fieldX;
        int headerH = Math.Max(22, Font.Height + 4);

        int y = 14;
        _lblBgHeader.Bounds = new Rectangle(Pad, y, 200, headerH);
        y += headerH + 6;

        int fileRow = y;
        _lblFileCaption.Bounds = new Rectangle(Pad, fileRow, captionW, rowH);
        int pickW = 112;
        _btnPick.Bounds = new Rectangle(width - Pad - pickW, fileRow, pickW, rowH);
        _lblFile.Bounds = new Rectangle(fieldX, fileRow,
            width - Pad - pickW - gap - fieldX, rowH);
        y += rowH + 12;

        _preview.Bounds = new Rectangle(Pad, y, width - Pad * 2, 150);
        y += 150 + 12;

        _lblLayoutCaption.Bounds = new Rectangle(Pad, y, captionW, rowH);
        _cboLayout.Bounds = new Rectangle(fieldX, y, Math.Min(240, fieldW), rowH);
        y += rowH + 12;

        int barH = Math.Max(42, rowH + 12);
        _lblOpacityCaption.Bounds = new Rectangle(Pad, y, captionW, rowH);
        _barOpacity.Bounds = new Rectangle(fieldX, y - (barH - rowH) / 2, Math.Min(280, fieldW - 60), barH);
        _lblOpacity.Bounds = new Rectangle(_barOpacity.Right + gap, y, 56, rowH);
        y += barH + 8;

        _chkEnable.Location = new Point(Pad, y);
        y += _chkEnable.PreferredSize.Height + 10;

        _btnRemove.Bounds = new Rectangle(Pad, y, 120, rowH);
        y += rowH + 12;

        return y;
    }

    private void LayoutCurrent()
    {
        int width = DialogWidth;
        int rowH = ThemeMetrics.RowH;
        int tabsY = 12;
        int tabW = Math.Max(88, ThemeButton.FitWidth("背景图"));
        _tabUi.Bounds = new Rectangle(Pad, tabsY, tabW, rowH);
        _tabBg.Bounds = new Rectangle(_tabUi.Right + 8, tabsY, tabW, rowH);

        int pagesY = tabsY + rowH + 10;
        int uiH = LayoutUiPage();
        int bgH = LayoutBgPage();
        _pageUi.Bounds = new Rectangle(0, pagesY, width, uiH);
        _pageBg.Bounds = new Rectangle(0, pagesY, width, bgH);

        int pageH = _tab == 0 ? uiH : bgH;
        ClientSize = new Size(width, pagesY + pageH + ThemeMetrics.BarHeight);

        _bar.Width = ClientSize.Width;
        DialogButtonBar.LayoutRight(_bar, _btnClose);
    }
}
