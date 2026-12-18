using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 界面设置（对齐 WinForms SettingsForm）：分「界面」「背景图」两个页签。
    /// 界面页：字体族（系统字体）、字号(px)、托盘图标；背景图页：预览、选图
    /// （自动 base64 缓存，原图删除不失效）、铺放方式、不透明度、启用开关。所有改动即时生效并持久化。
    /// </summary>
    public sealed class SettingsForm : Window
    {
        public event EventHandler? TrayPreferenceChanged;

        private readonly Button _tabUi;
        private readonly Button _tabBg;
        private readonly Grid _pageUi;
        private readonly Grid _pageBg;

        // 界面页
        private readonly ComboBox _cboFontFamily = new();
        private readonly ComboBox _cboFontSize = new();
        private readonly CheckBox _chkTray = new();
        private readonly TextBlock _lblTrayHint = new();

        // 截屏页
        private readonly CheckBox _chkShotHotkey = new();
        private readonly TextBox _txtShotKey = new() { IsReadOnly = true };
        private readonly TextBlock _lblShotKeyState = new();
        private readonly CheckBox _chkShotOverlay = new();
        private readonly TextBox _txtShotSkip = new();
        private readonly TextBox _txtShotKeep = new();
        private bool _winHeld;

        // 背景图页
        private readonly Image _previewImage = new();
        private Border _previewBox = null!;
        private TextBlock _lblPreviewEmpty = null!;
        private readonly TextBlock _lblFile = new();
        private Button _btnPick = null!;
        private readonly ComboBox _cboLayout = new();
        private readonly Slider _barOpacity = new();
        private readonly TextBlock _lblOpacity = new();
        private readonly CheckBox _chkEnable = new();
        private Button _btnRemove = null!;
        private Button _btnClose = null!;

        private bool _syncing;
        private int _tab; // 0 = 界面，1 = 背景图

        private const int Pad = 16;
        private int RowH => Math.Max(26, Theme.P.ButtonHeight);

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
            Title = "设置";
            Width = 536;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            SetResourceReference(StyleProperty, "TkWindow");
            // 录到一半直接关窗的话，热键会停在"放开"状态，这里兜底补注册
            Closed += (_, _) => MainWin?.ResumeShotHotkey();

            var root = new DockPanel();

            // ==================== 底部按钮条 ====================
            var bar = new Border
            {
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(16, 6, 16, 6)
            };
            bar.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            bar.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            _btnClose = DialogUi.Btn("关闭", primary: true);
            _btnClose.MinWidth = 84;
            _btnClose.Click += (_, _) => Close();
            var barRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            barRow.Children.Add(_btnClose);
            bar.Child = barRow;
            DockPanel.SetDock(bar, Dock.Bottom);
            root.Children.Add(bar);

            // ==================== 页签 ====================
            var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(Pad, 12, Pad, 0) };
            _tabUi = MakeTab("界面");
            _tabBg = MakeTab("背景图");
            _tabUi.Click += (_, _) => SwitchTab(0);
            _tabBg.Click += (_, _) => SwitchTab(1);
            top.Children.Add(_tabUi);
            top.Children.Add(_tabBg);
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);

            // ==================== 界面页 ====================
            _pageUi = BuildUiPage();
            _pageBg = BuildBgPage();

            var pages = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            // 页面区一层半透明底（背景图开启时透出壁纸）；页签行保持裸壁纸
            pages.SetResourceReference(Panel.BackgroundProperty, "Tk.Window");
            pages.Children.Add(_pageUi);
            pages.Children.Add(_pageBg);
            root.Children.Add(pages);
            Content = root;

            Theme.Changed += OnThemeChanged;
            AppBackground.Changed += OnBackgroundChanged;
            Closed += (_, _) =>
            {
                Theme.Changed -= OnThemeChanged;
                AppBackground.Changed -= OnBackgroundChanged;
            };

            AppBackground.AttachWindow(this);
            SwitchTab(0);
            RefreshUi();
        }

        private Button MakeTab(string text)
        {
            var b = new Button
            {
                Content = text,
                MinWidth = 88,
                Height = RowH,
                Margin = new Thickness(0, 0, 8, 0)
            };
            return b;
        }

        private Grid BuildUiPage()
        {
            var grid = new Grid { Margin = new Thickness(Pad, 0, Pad, 12) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < 16; i++)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            int row = 0;
            var lblFontHeader = Header("字体");
            lblFontHeader.Margin = new Thickness(0, 14, 0, 6);
            Grid.SetRow(lblFontHeader, row); Grid.SetColumnSpan(lblFontHeader, 2);
            grid.Children.Add(lblFontHeader); row++;

            // 字体
            var lblFontCaption = Caption("字体：");
            Grid.SetRow(lblFontCaption, row); Grid.SetColumn(lblFontCaption, 0);
            grid.Children.Add(lblFontCaption);
            _cboFontFamily.Style = (Style)FindResource("TkCombo");
            _cboFontFamily.Height = RowH;
            _cboFontFamily.Margin = new Thickness(0, 0, 0, 8);
            _cboFontFamily.VerticalContentAlignment = VerticalAlignment.Center;
            _cboFontFamily.Items.Add("默认（微软雅黑）");
            try
            {
                var names = Fonts.SystemFontFamilies
                    .Select(f => f.Source)
                    .Where(s => !string.IsNullOrEmpty(s))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(s => s, StringComparer.CurrentCultureIgnoreCase);
                foreach (var n in names) _cboFontFamily.Items.Add(n);
            }
            catch { /* 字体枚举失败就只剩默认项 */ }
            _cboFontFamily.SelectionChanged += (_, _) =>
            {
                if (_syncing || _cboFontFamily.SelectedIndex < 0) return;
                Theme.SetFontFamily(_cboFontFamily.SelectedIndex > 0
                    ? (string)_cboFontFamily.SelectedItem!
                    : "");
            };
            Grid.SetRow(_cboFontFamily, row); Grid.SetColumn(_cboFontFamily, 1);
            grid.Children.Add(_cboFontFamily); row++;

            // 字号
            var lblFontSizeCaption = Caption("字号：");
            Grid.SetRow(lblFontSizeCaption, row); Grid.SetColumn(lblFontSizeCaption, 0);
            grid.Children.Add(lblFontSizeCaption);
            var sizeRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 14)
            };
            _cboFontSize.Style = (Style)FindResource("TkCombo");
            _cboFontSize.Width = 150;
            _cboFontSize.Height = RowH;
            _cboFontSize.VerticalContentAlignment = VerticalAlignment.Center;
            foreach (var n in FontSizeNames) _cboFontSize.Items.Add(n);
            _cboFontSize.SelectionChanged += (_, _) =>
            {
                if (_syncing || _cboFontSize.SelectedIndex < 0) return;
                Theme.SetFontSize(FontSizePx[Math.Max(0, _cboFontSize.SelectedIndex)]);
            };
            sizeRow.Children.Add(_cboFontSize);
            var lblFontHint = new TextBlock
            {
                Text = "立即生效，布局随之缩放",
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            lblFontHint.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            lblFontHint.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            sizeRow.Children.Add(lblFontHint);
            Grid.SetRow(sizeRow, row); Grid.SetColumn(sizeRow, 1);
            grid.Children.Add(sizeRow); row++;

            // 分隔线
            var divider = new Border
            {
                Height = 1,
                Margin = new Thickness(0, 0, 0, 12)
            };
            divider.SetResourceReference(Border.BackgroundProperty, "Tk.Divider");
            Grid.SetRow(divider, row); Grid.SetColumnSpan(divider, 2);
            grid.Children.Add(divider); row++;

            // 托盘
            var lblTrayHeader = Header("托盘");
            lblTrayHeader.Margin = new Thickness(0, 0, 0, 6);
            Grid.SetRow(lblTrayHeader, row); Grid.SetColumnSpan(lblTrayHeader, 2);
            grid.Children.Add(lblTrayHeader); row++;

            var trayRow = new Grid();
            trayRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            trayRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            trayRow.Margin = new Thickness(0, 0, 0, 12);
            _chkTray.Content = "启用托盘图标";
            _chkTray.Style = (Style)FindResource("TkCheck");
            _chkTray.VerticalAlignment = VerticalAlignment.Center;
            _chkTray.Checked += (_, _) => OnTrayChanged();
            _chkTray.Unchecked += (_, _) => OnTrayChanged();
            Grid.SetColumn(_chkTray, 0);
            trayRow.Children.Add(_chkTray);
            _lblTrayHint.VerticalAlignment = VerticalAlignment.Center;
            _lblTrayHint.Margin = new Thickness(6, 0, 0, 0);
            _lblTrayHint.TextTrimming = TextTrimming.CharacterEllipsis;
            _lblTrayHint.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblTrayHint.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            Grid.SetColumn(_lblTrayHint, 1);
            trayRow.Children.Add(_lblTrayHint);
            Grid.SetRow(trayRow, row); Grid.SetColumnSpan(trayRow, 2);
            grid.Children.Add(trayRow); row++;

            // ==================== 截屏 ====================
            var shotDivider = new Border { Height = 1, Margin = new Thickness(0, 0, 0, 12) };
            shotDivider.SetResourceReference(Border.BackgroundProperty, "Tk.Divider");
            Grid.SetRow(shotDivider, row); Grid.SetColumnSpan(shotDivider, 2);
            grid.Children.Add(shotDivider); row++;

            var lblShotHeader = Header("截屏");
            lblShotHeader.Margin = new Thickness(0, 0, 0, 6);
            Grid.SetRow(lblShotHeader, row); Grid.SetColumnSpan(lblShotHeader, 2);
            grid.Children.Add(lblShotHeader); row++;

            _chkShotHotkey.Content = "启用全局截屏热键";
            _chkShotHotkey.Style = (Style)FindResource("TkCheck");
            _chkShotHotkey.Margin = new Thickness(0, 0, 0, 8);
            _chkShotHotkey.HorizontalAlignment = HorizontalAlignment.Left;
            _chkShotHotkey.Checked += (_, _) => OnShotHotkeyToggle();
            _chkShotHotkey.Unchecked += (_, _) => OnShotHotkeyToggle();
            Grid.SetRow(_chkShotHotkey, row); Grid.SetColumnSpan(_chkShotHotkey, 2);
            grid.Children.Add(_chkShotHotkey); row++;

            var lblKeyCaption = Caption("热键：");
            Grid.SetRow(lblKeyCaption, row); Grid.SetColumn(lblKeyCaption, 0);
            grid.Children.Add(lblKeyCaption);
            var keyRow = new Grid { Margin = new Thickness(0, 0, 0, 12), Height = RowH };
            keyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(168) });
            keyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _txtShotKey.Style = (Style)FindResource("TkInput");
            _txtShotKey.HorizontalContentAlignment = HorizontalAlignment.Center;
            _txtShotKey.VerticalContentAlignment = VerticalAlignment.Center;
            _txtShotKey.PreviewKeyDown += OnShotKeyDown;
            _txtShotKey.PreviewKeyUp += (_, ev) =>
            {
                var up = ev.Key == Key.System ? ev.SystemKey : ev.Key;
                if (up == Key.LWin || up == Key.RWin) _winHeld = false;
            };
            _txtShotKey.GotFocus += (_, _) =>
            {
                MainWin?.SuspendShotHotkey();
                _lblShotKeyState.Text = "录入中：直接按组合键，Esc 取消（此时全局热键暂时放开）";
            };
            _txtShotKey.LostFocus += (_, _) => RefreshShotKeyState();
            Grid.SetColumn(_txtShotKey, 0);
            keyRow.Children.Add(_txtShotKey);
            var lblKeyHint = new TextBlock
            {
                Text = "点框后按组合键，Esc 取消",
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            lblKeyHint.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            lblKeyHint.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            Grid.SetColumn(lblKeyHint, 1);
            keyRow.Children.Add(lblKeyHint);
            Grid.SetRow(keyRow, row); Grid.SetColumn(keyRow, 1);
            grid.Children.Add(keyRow); row++;

            _lblShotKeyState.Margin = new Thickness(0, 0, 0, 8);
            _lblShotKeyState.TextTrimming = TextTrimming.CharacterEllipsis;
            _lblShotKeyState.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblShotKeyState.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            Grid.SetRow(_lblShotKeyState, row); Grid.SetColumnSpan(_lblShotKeyState, 2);
            grid.Children.Add(_lblShotKeyState); row++;

            _chkShotOverlay.Content = "自动跳过水印/叠加层窗口（按窗口干净合成）";
            _chkShotOverlay.Style = (Style)FindResource("TkCheck");
            _chkShotOverlay.Margin = new Thickness(0, 0, 0, 8);
            _chkShotOverlay.HorizontalAlignment = HorizontalAlignment.Left;
            _chkShotOverlay.Checked += (_, _) => OnShotOverlayToggle();
            _chkShotOverlay.Unchecked += (_, _) => OnShotOverlayToggle();
            Grid.SetRow(_chkShotOverlay, row); Grid.SetColumnSpan(_chkShotOverlay, 2);
            grid.Children.Add(_chkShotOverlay); row++;

            var lblSkipCaption = Caption("排除：");
            Grid.SetRow(lblSkipCaption, row); Grid.SetColumn(lblSkipCaption, 0);
            grid.Children.Add(lblSkipCaption);
            _txtShotSkip.Style = (Style)FindResource("TkInput");
            _txtShotSkip.Height = RowH;
            _txtShotSkip.Margin = new Thickness(0, 0, 0, 8);
            _txtShotSkip.ToolTip = "分号分隔，按 类名/标题/进程名 子串匹配；可加 class: title: proc: 前缀限定";
            _txtShotSkip.LostFocus += (_, _) => CsvSettings.ShotSkipWindows = _txtShotSkip.Text.Trim();
            Grid.SetRow(_txtShotSkip, row); Grid.SetColumn(_txtShotSkip, 1);
            grid.Children.Add(_txtShotSkip); row++;

            var lblKeepCaption = Caption("保留：");
            Grid.SetRow(lblKeepCaption, row); Grid.SetColumn(lblKeepCaption, 0);
            grid.Children.Add(lblKeepCaption);
            _txtShotKeep.Style = (Style)FindResource("TkInput");
            _txtShotKeep.Height = RowH;
            _txtShotKeep.Margin = new Thickness(0, 0, 0, 8);
            _txtShotKeep.ToolTip = "格式同上，用于救回被当成水印层误跳过的正常全屏窗口";
            _txtShotKeep.LostFocus += (_, _) => CsvSettings.ShotKeepWindows = _txtShotKeep.Text.Trim();
            Grid.SetRow(_txtShotKeep, row); Grid.SetColumn(_txtShotKeep, 1);
            grid.Children.Add(_txtShotKeep); row++;

            // 自动布局时让第一列标题行占满宽度
            return grid;
        }

        private static MainWindow? MainWin => System.Windows.Application.Current?.MainWindow as MainWindow;

        private void RefreshShotKeyState()
        {
            var mw = MainWin;
            if (mw == null) { _lblShotKeyState.Text = ""; return; }
            if (_txtShotKey.IsKeyboardFocused) return;   // 还在录入，别覆盖提示
            mw.ResumeShotHotkey();
            _lblShotKeyState.Text = mw.ShotHotkeyStatus;
        }

        private void OnShotHotkeyToggle()
        {
            if (_syncing) return;
            CsvSettings.ShotHotkeyEnabled = _chkShotHotkey.IsChecked == true;
            var mw = MainWin;
            if (mw != null && _chkShotHotkey.IsChecked == true) mw.ResumeShotHotkey();
            else mw?.SyncShotHotkey();
            _lblShotKeyState.Text = mw?.ShotHotkeyStatus ?? "";
        }

        private void OnShotOverlayToggle()
        {
            if (_syncing) return;
            CsvSettings.ShotSkipOverlayLayers = _chkShotOverlay.IsChecked == true;
        }

        /// <summary>在录入框里按下的组合键即刻生效：写设置 → 重注册热键 → 回填文本。</summary>
        private void OnShotKeyDown(object sender, KeyEventArgs e)
        {
            e.Handled = true;
            var k = e.Key == Key.System ? e.SystemKey : e.Key;
            if (k == Key.LWin || k == Key.RWin) { _winHeld = true; return; }
            if (k == Key.Escape) { RefreshUi(); _txtShotKey.Focus(); return; }

            uint mods = 0;
            var m = Keyboard.Modifiers;
            if ((m & ModifierKeys.Control) != 0) mods |= ShotHotkey.MOD_CONTROL;
            if ((m & ModifierKeys.Alt) != 0) mods |= ShotHotkey.MOD_ALT;
            if ((m & ModifierKeys.Shift) != 0) mods |= ShotHotkey.MOD_SHIFT;
            if (_winHeld) mods |= ShotHotkey.MOD_WIN;
            uint vk = ShotHotkey.VkFromKey(k);
            if (vk == 0 || mods == 0) return;

            CsvSettings.ShotHotkeyMods = (int)mods;
            CsvSettings.ShotHotkeyVk = (int)vk;
            CsvSettings.ShotHotkeyEnabled = true;
            _chkShotHotkey.IsChecked = true;
            _txtShotKey.Text = ShotHotkey.Format(mods, vk);
            MainWin?.SyncShotHotkey();
            Keyboard.ClearFocus();   // 结束录入交还焦点，否则热键还处在"录入期间放开"状态
            _lblShotKeyState.Text = MainWin?.ShotHotkeyStatus ?? "";
        }

        private Grid BuildBgPage()
        {
            var grid = new Grid { Margin = new Thickness(Pad, 0, Pad, 12) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < 9; i++)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            int row = 0;
            var lblBgHeader = Header("背景图");
            lblBgHeader.Margin = new Thickness(0, 14, 0, 6);
            Grid.SetRow(lblBgHeader, row); Grid.SetColumnSpan(lblBgHeader, 2);
            grid.Children.Add(lblBgHeader); row++;

            // 图片行：图片： [文件名...] [选择图片…]
            var lblFileCaption = Caption("图片：");
            Grid.SetRow(lblFileCaption, row); Grid.SetColumn(lblFileCaption, 0);
            grid.Children.Add(lblFileCaption);
            var fileRow = new Grid { Margin = new Thickness(0, 0, 0, 12), Height = RowH };
            fileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            fileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _lblFile.VerticalAlignment = VerticalAlignment.Center;
            _lblFile.TextTrimming = TextTrimming.CharacterEllipsis;
            _lblFile.Margin = new Thickness(0, 0, 6, 0);
            fileRow.Children.Add(_lblFile);
            _btnPick = DialogUi.Btn("选择图片…");
            _btnPick.MinWidth = 112;
            _btnPick.Height = RowH;
            _btnPick.VerticalAlignment = VerticalAlignment.Center;
            _btnPick.Click += (_, _) => PickImage();
            Grid.SetColumn(_btnPick, 1);
            fileRow.Children.Add(_btnPick);
            Grid.SetRow(fileRow, row); Grid.SetColumn(fileRow, 1);
            grid.Children.Add(fileRow); row++;

            // 预览
            _previewImage.Stretch = Stretch.Fill;
            _previewImage.Visibility = Visibility.Collapsed;
            _lblPreviewEmpty = new TextBlock
            {
                Text = "未选择图片",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _lblPreviewEmpty.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _previewBox = new Border
            {
                Height = 150,
                BorderThickness = new Thickness(1),
                ClipToBounds = true,
                Margin = new Thickness(0, 0, 0, 12),
                Child = new Grid { Children = { _previewImage, _lblPreviewEmpty } }
            };
            _previewBox.SetResourceReference(Border.BackgroundProperty, "Tk.Window");
            _previewBox.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            _previewBox.SizeChanged += (_, _) => UpdatePreview();
            Grid.SetRow(_previewBox, row); Grid.SetColumnSpan(_previewBox, 2);
            grid.Children.Add(_previewBox); row++;

            // 铺放方式
            var lblLayoutCaption = Caption("铺放方式：");
            Grid.SetRow(lblLayoutCaption, row); Grid.SetColumn(lblLayoutCaption, 0);
            grid.Children.Add(lblLayoutCaption);
            _cboLayout.Style = (Style)FindResource("TkCombo");
            _cboLayout.Width = 240;
            _cboLayout.Height = RowH;
            _cboLayout.HorizontalAlignment = HorizontalAlignment.Left;
            _cboLayout.Margin = new Thickness(0, 0, 0, 12);
            _cboLayout.VerticalContentAlignment = VerticalAlignment.Center;
            foreach (var n in LayoutNames) _cboLayout.Items.Add(n);
            _cboLayout.SelectionChanged += (_, _) =>
            {
                if (_syncing || _cboLayout.SelectedIndex < 0) return;
                AppBackground.SetLayout((WallpaperLayout)Math.Max(0, _cboLayout.SelectedIndex));
            };
            Grid.SetRow(_cboLayout, row); Grid.SetColumn(_cboLayout, 1);
            grid.Children.Add(_cboLayout); row++;

            // 不透明度
            var lblOpacityCaption = Caption("不透明度：");
            lblOpacityCaption.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(lblOpacityCaption, row); Grid.SetColumn(lblOpacityCaption, 0);
            grid.Children.Add(lblOpacityCaption);
            var opacityRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 8)
            };
            _barOpacity.Minimum = 0;
            _barOpacity.Maximum = 100;
            _barOpacity.TickFrequency = 10;
            _barOpacity.SmallChange = 1;
            _barOpacity.LargeChange = 10;
            _barOpacity.Width = 280;
            _barOpacity.VerticalAlignment = VerticalAlignment.Center;
            _barOpacity.ValueChanged += (_, _) =>
            {
                if (_syncing) return;
                _lblOpacity.Text = (int)_barOpacity.Value + "%";
                AppBackground.SetOpacity((int)_barOpacity.Value);
            };
            opacityRow.Children.Add(_barOpacity);
            _lblOpacity.VerticalAlignment = VerticalAlignment.Center;
            _lblOpacity.Margin = new Thickness(6, 0, 0, 0);
            _lblOpacity.Width = 56;
            opacityRow.Children.Add(_lblOpacity);
            Grid.SetRow(opacityRow, row); Grid.SetColumn(opacityRow, 1);
            grid.Children.Add(opacityRow); row++;

            // 启用开关
            _chkEnable.Content = "启用背景图（关闭后保留缓存，可随时再开）";
            _chkEnable.Style = (Style)FindResource("TkCheck");
            _chkEnable.Margin = new Thickness(0, 0, 0, 10);
            _chkEnable.Checked += (_, _) => OnEnableChanged();
            _chkEnable.Unchecked += (_, _) => OnEnableChanged();
            Grid.SetRow(_chkEnable, row); Grid.SetColumnSpan(_chkEnable, 2);
            grid.Children.Add(_chkEnable); row++;

            // 移除按钮
            _btnRemove = DialogUi.Btn("移除背景图");
            _btnRemove.MinWidth = 120;
            _btnRemove.Height = RowH;
            _btnRemove.HorizontalAlignment = HorizontalAlignment.Left;
            _btnRemove.Margin = new Thickness(0, 0, 0, 12);
            _btnRemove.Click += (_, _) =>
            {
                AppBackground.Clear();
                RefreshUi();
            };
            Grid.SetRow(_btnRemove, row); Grid.SetColumnSpan(_btnRemove, 2);
            grid.Children.Add(_btnRemove); row++;

            return grid;
        }

        private static TextBlock Header(string text)
        {
            // WinForms Header 用 Theme.BodyBold（UI 字体加粗），不是 Head 半粗字体
            var tb = new TextBlock
            {
                Text = text,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            return tb;
        }

        private static TextBlock Caption(string text)
        {
            var tb = new TextBlock
            {
                Text = text,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            return tb;
        }

        // ==================== 页签切换 ====================
        private void SwitchTab(int index)
        {
            _tab = Math.Clamp(index, 0, 1);
            _pageUi.Visibility = _tab == 0 ? Visibility.Visible : Visibility.Collapsed;
            _pageBg.Visibility = _tab == 1 ? Visibility.Visible : Visibility.Collapsed;
            _tabUi.Style = (Style)FindResource(_tab == 0 ? "TkButton" : "TkGhostButton");
            _tabBg.Style = (Style)FindResource(_tab == 1 ? "TkButton" : "TkGhostButton");
            _tabUi.Height = RowH;
            _tabBg.Height = RowH;
        }

        private void PickImage()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择背景图",
                Filter = "图片文件|*.png;*.jpg;*.jpeg;*.bmp;*.gif|所有文件|*.*",
                CheckFileExists = true
            };
            if (dialog.ShowDialog(this) != true) return;

            var error = AppBackground.TrySetImage(dialog.FileName);
            if (error != null)
            {
                Toast.ShowToast("背景图设置失败：" + error, ToastKind.Error, 4000);
                return;
            }
            RefreshUi();
        }

        private void OnTrayChanged()
        {
            if (_syncing) return;
            CsvSettings.TrayIconEnabled = _chkTray.IsChecked == true;
            UpdateTrayHint();
            TrayPreferenceChanged?.Invoke(this, EventArgs.Empty);
        }

        private void OnEnableChanged()
        {
            if (_syncing) return;
            bool want = _chkEnable.IsChecked == true;
            AppBackground.SetEnabled(want);
            if (want && !AppBackground.Enabled)
                Toast.ShowToast("背景图缓存已丢失，请重新选择图片", ToastKind.Error, 4000);
            RefreshUi();
        }

        private void OnBackgroundChanged()
        {
            if (Dispatcher != null && !Dispatcher.CheckAccess())
            {
                try { Dispatcher.BeginInvoke(new Action(RefreshUi)); } catch { }
                return;
            }
            RefreshUi();
        }

        private void OnThemeChanged()
        {
            if (Dispatcher != null && !Dispatcher.CheckAccess())
            {
                try { Dispatcher.BeginInvoke(new Action(RefreshUi)); } catch { }
                return;
            }
            RefreshUi();
        }

        private void UpdateTrayHint()
        {
            _lblTrayHint.Text = _chkTray.IsChecked == true
                ? "关闭窗口时收起到托盘，双击托盘图标可恢复"
                : "关闭窗口直接退出程序，不再收起到托盘";
        }

        /// <summary>背景图任何变化（开关/换图/铺放/透明度/主题）都同步到控件与预览</summary>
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
                _lblFile.SetResourceReference(TextBlock.ForegroundProperty,
                    AppBackground.ImageName.Length > 0 ? "Tk.Text" : "Tk.Muted");

                _chkEnable.IsChecked = hasImage && AppBackground.Enabled;
                _chkEnable.IsEnabled = hasImage;
                _cboLayout.SelectedIndex = (int)AppBackground.Layout;
                _cboLayout.IsEnabled = hasImage;
                _barOpacity.Value = Math.Clamp(AppBackground.Opacity, 0, 100);
                _barOpacity.IsEnabled = hasImage;
                _lblOpacity.Text = AppBackground.Opacity + "%";
                _btnRemove.IsEnabled = AppBackground.ImageName.Length > 0;
                UpdatePreview();

                int sizeIdx = Array.IndexOf(FontSizePx, Theme.UiFontSizePx);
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
                _chkTray.IsChecked = CsvSettings.TrayIconEnabled;
                UpdateTrayHint();

                _chkShotHotkey.IsChecked = CsvSettings.ShotHotkeyEnabled;
                _txtShotKey.Text = ShotHotkey.Format((uint)CsvSettings.ShotHotkeyMods, (uint)CsvSettings.ShotHotkeyVk);
                if (!_txtShotKey.IsKeyboardFocused) _lblShotKeyState.Text = MainWin?.ShotHotkeyStatus ?? "";
                _chkShotOverlay.IsChecked = CsvSettings.ShotSkipOverlayLayers;
                _txtShotSkip.Text = CsvSettings.ShotSkipWindows;
                _txtShotKeep.Text = CsvSettings.ShotKeepWindows;
            }
            finally
            {
                _syncing = false;
            }
        }

        private void UpdatePreview()
        {
            int w = (int)Math.Round(_previewBox.ActualWidth - 2);
            int h = (int)Math.Round(_previewBox.ActualHeight - 2);
            var img = w > 0 && h > 0 ? AppBackground.RenderPreview(w, h) : null;
            if (img != null)
            {
                _previewImage.Source = img;
                _previewImage.Visibility = Visibility.Visible;
                _lblPreviewEmpty.Visibility = Visibility.Collapsed;
            }
            else
            {
                _previewImage.Source = null;
                _previewImage.Visibility = Visibility.Collapsed;
                _lblPreviewEmpty.Visibility = Visibility.Visible;
            }
        }
    }
}
