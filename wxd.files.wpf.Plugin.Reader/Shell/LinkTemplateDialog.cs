using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 关联配置模板管理对话框（对齐 WinForms LinkTemplateDialog）— 新增、编辑、删除模板；
    /// mode=true 为选择模式（底部多一颗「引用此模板」主按钮）。
    /// </summary>
    public sealed class LinkTemplateDialog : Window
    {
        private readonly ListBox _lstTemplates = new();
        private readonly TextBox _txtName;
        private readonly Button _btnNew;
        private readonly Button _btnSave;
        private readonly Button _btnDelete;
        private readonly Button _btnEditConfig;
        private readonly Button? _btnSelect;
        private readonly TextBlock _lblPreview;

        private readonly string _directoryPath;
        private List<LinkTemplate> _templates = new();
        private LinkTemplate? _editingTemplate;
        private readonly List<(string display, string fullPath)> _fileEntries;
        private readonly int _frozenRows;
        private readonly int _headerRowIndex;

        public bool TemplatesChanged { get; private set; }
        public string? SelectedTemplateUid { get; private set; }
        public bool IsTemplateSelected { get; private set; }

        public LinkTemplateDialog(bool mode = false,
            List<(string display, string fullPath)>? fileEntries = null,
            int frozenRows = 0, int headerRowIndex = -1,
            string directoryPath = "")
        {
            _directoryPath = directoryPath;
            _fileEntries = fileEntries ?? new();
            _frozenRows = frozenRows;
            _headerRowIndex = headerRowIndex;
            _templates = LinkTemplateManager.GetTemplates();

            Title = mode ? "选择关联配置模板" : "管理关联配置模板";
            Width = 576; Height = 439; MinWidth = 560; MinHeight = 400;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.CanResize;
            ShowInTaskbar = false;
            SetResourceReference(StyleProperty, "TkWindow");

            // 左侧：模板列表
            var lblList = DialogUi.Label("模板列表：", muted: true);
            _lstTemplates.SetResourceReference(StyleProperty, "TkList");
            _lstTemplates.SelectionChanged += (_, _) => OnTemplateSelected();
            var left = new DockPanel { Margin = new Thickness(0, 0, 12, 0) };
            DockPanel.SetDock(lblList, Dock.Top);
            left.Children.Add(lblList);
            var listHost = new Border
            {
                BorderBrush = (Brush)FindResource("Tk.Border"),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 6, 0, 0),
                Child = _lstTemplates
            };
            left.Children.Add(listHost);

            // 右侧：编辑区
            var lblName = DialogUi.Label("模板名称：", muted: true);
            Grid nameHost;
            (nameHost, _txtName) = DialogUi.Field("输入模板名称...");
            nameHost.Margin = new Thickness(0, 6, 0, 0);
            var lblPrev = DialogUi.Label("配置预览：", muted: true);
            lblPrev.Margin = new Thickness(0, 12, 0, 0);
            _lblPreview = new TextBlock
            {
                Text = "（选择模板后显示预览）",
                TextWrapping = TextWrapping.Wrap,
                Padding = new Thickness(4)
            };
            _lblPreview.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            _lblPreview.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            var prevHost = new Border
            {
                Background = (Brush)FindResource("Tk.Surface"),
                BorderBrush = (Brush)FindResource("Tk.Border"),
                BorderThickness = new Thickness(1),
                Height = 120,
                Margin = new Thickness(0, 6, 0, 0),
                ClipToBounds = true,
                Child = _lblPreview
            };

            _btnNew = DialogUi.Btn("新增");
            _btnNew.Click += (_, _) => OnNewClick();
            _btnSave = DialogUi.Btn("保存");
            _btnSave.IsEnabled = false;
            _btnSave.Margin = new Thickness(6, 0, 0, 0);
            _btnSave.Click += (_, _) => OnSaveClick();
            _btnDelete = DialogUi.Btn("删除");
            _btnDelete.IsEnabled = false;
            _btnDelete.Margin = new Thickness(6, 0, 0, 0);
            _btnDelete.Click += (_, _) => OnDeleteClick();
            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            btnRow.Children.Add(_btnNew);
            btnRow.Children.Add(_btnSave);
            btnRow.Children.Add(_btnDelete);
            _btnEditConfig = DialogUi.Btn("编辑配置");
            _btnEditConfig.IsEnabled = false;
            _btnEditConfig.Margin = new Thickness(0, 6, 0, 0);
            _btnEditConfig.HorizontalAlignment = HorizontalAlignment.Left;
            _btnEditConfig.Click += (_, _) => OnEditConfigClick();

            var right = new StackPanel();
            right.Children.Add(lblName);
            right.Children.Add(nameHost);
            right.Children.Add(lblPrev);
            right.Children.Add(prevHost);
            right.Children.Add(btnRow);
            right.Children.Add(_btnEditConfig);

            var body = new Grid { Margin = new Thickness(12) };
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(left, 0);
            Grid.SetColumn(right, 1);
            body.Children.Add(left);
            body.Children.Add(right);

            // 底部：选择模式把「引用此模板」当主操作，管理模式只留关闭
            var bar = new DockPanel();
            var rightBtns = new StackPanel { Orientation = Orientation.Horizontal };
            if (mode)
            {
                var btnCancel = DialogUi.Btn("取消");
                btnCancel.IsCancel = true;
                btnCancel.Click += (_, _) => Close();
                _btnSelect = DialogUi.Btn("引用此模板", primary: true);
                _btnSelect.IsEnabled = false;
                _btnSelect.IsDefault = true;
                _btnSelect.Margin = new Thickness(8, 0, 0, 0);
                _btnSelect.Click += (_, _) =>
                {
                    if (_editingTemplate == null) return;
                    SelectedTemplateUid = _editingTemplate.Uid;
                    IsTemplateSelected = true;
                    DialogResult = true;
                };
                rightBtns.Children.Add(btnCancel);
                rightBtns.Children.Add(_btnSelect);
            }
            else
            {
                var btnClose = DialogUi.Btn("关闭");
                btnClose.IsCancel = true;
                btnClose.Click += (_, _) => Close();
                rightBtns.Children.Add(btnClose);
            }
            DockPanel.SetDock(rightBtns, Dock.Right);
            bar.Children.Add(rightBtns);
            var bottom = DialogUi.ChromeBar(bar, top: false);

            var root = new DockPanel();
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(bottom);
            root.Children.Add(body);
            Content = root;

            RefreshTemplateList();
        }

        private void RefreshTemplateList()
        {
            _lstTemplates.Items.Clear();
            foreach (var t in _templates)
            {
                string summary = LinkTemplateManager.GetTemplateSummary(t);
                _lstTemplates.Items.Add($"{t.Name}  —  {summary}");
            }
        }

        private void OnTemplateSelected()
        {
            if (_lstTemplates.SelectedIndex < 0) return;
            _editingTemplate = _templates[_lstTemplates.SelectedIndex];
            _txtName.Text = _editingTemplate.Name;
            _btnSave.IsEnabled = true;
            _btnDelete.IsEnabled = true;
            _btnEditConfig.IsEnabled = true;
            if (_btnSelect != null) _btnSelect.IsEnabled = true;
            UpdatePreview();
        }

        private void UpdatePreview()
        {
            if (_editingTemplate == null)
            {
                _lblPreview.Text = "（选择模板后显示预览）";
                return;
            }
            var lines = new List<string>();
            if (_editingTemplate.ValueExtractionEnabled && _editingTemplate.ExtractSteps.Count > 0)
            {
                var descs = _editingTemplate.ExtractSteps.Select((s, i) =>
                    s.PartIndex >= 0
                        ? $"{i + 1}. \"{s.Delimiter}\" → 取第{s.PartIndex}段"
                        : $"{i + 1}. \"{s.Delimiter}\" → 保留全部");
                lines.Add("【切割方案】");
                lines.AddRange(descs);
            }
            if (!string.IsNullOrEmpty(_editingTemplate.DisplayColumnHeaders))
                lines.Add($"【表头】{_editingTemplate.DisplayColumnHeaders}");
            int linkedFields = _editingTemplate.FieldLinks?.Count(f => !string.IsNullOrEmpty(f.TargetFile)) ?? 0;
            if (linkedFields > 0)
            {
                lines.Add($"【关联】{linkedFields}个字段已配置");
                foreach (var f in _editingTemplate.FieldLinks!.Where(f => !string.IsNullOrEmpty(f.TargetFile)))
                {
                    string colInfo = !string.IsNullOrEmpty(f.TargetColumnName)
                        ? $"[{f.TargetColumnName}]" : $"[列{f.TargetColumnIndex}]";
                    lines.Add($"  第{f.FieldIndex}段 → {Path.GetFileNameWithoutExtension(f.TargetFile)} {colInfo}");
                }
            }
            _lblPreview.Text = lines.Count > 0 ? string.Join(GlobalConst.NewLine, lines) : "（空模板）";
        }

        private void OnNewClick()
        {
            var template = new LinkTemplate
            {
                Name = "新建模板",
                ValueExtractionEnabled = false,
                ExtractSteps = new List<ExtractStep>
                {
                    new ExtractStep { Delimiter = "|", PartIndex = -1 },
                    new ExtractStep { Delimiter = "#", PartIndex = 0 }
                },
                FieldLinks = new()
            };
            // 立即持久化到文件，确保后续 UpdateTemplate 能找到
            LinkTemplateManager.AddTemplate(template);
            TemplatesChanged = true;
            _templates = LinkTemplateManager.GetTemplates();
            RefreshTemplateList();
            _lstTemplates.SelectedIndex = _templates.Count - 1;
            OnTemplateSelected();
        }

        private void OnSaveClick()
        {
            if (_editingTemplate == null) return;
            string name = _txtName.Text.Trim();
            if (string.IsNullOrEmpty(name))
            {
                Alert.Show(this, "请输入模板名称");
                return;
            }
            _editingTemplate.Name = name;
            LinkTemplateManager.UpdateTemplate(_editingTemplate);
            TemplatesChanged = true;
            _templates = LinkTemplateManager.GetTemplates();
            RefreshTemplateList();
            int idx = _templates.FindIndex(t => t.Uid == _editingTemplate.Uid);
            if (idx >= 0)
            {
                _lstTemplates.SelectedIndex = idx;
                OnTemplateSelected();
            }
            Alert.Show(this, "模板已保存");
        }

        private void OnDeleteClick()
        {
            if (_editingTemplate == null) return;
            string msg = $"确定要删除模板「{_editingTemplate.Name}」吗？";
            var refLinks = LinkTemplateManager.GetReferencingLinks(_directoryPath, _editingTemplate.Uid);
            if (refLinks.Count > 0)
            {
                var refDetails = refLinks
                    .GroupBy(l => l.SourceFile)
                    .Select(g => $"  文件: {g.Key} → 列 {string.Join(", ", g.Select(l => l.SourceColumnIndex))}")
                    .ToList();
                msg += $"{GlobalConst.NewLine}{GlobalConst.NewLine}⚠ 以下 {refLinks.Count} 个列关联配置引用了此模板，删除后将无法从模板获取配置：{GlobalConst.NewLine}{string.Join(GlobalConst.NewLine, refDetails)}";
            }

            if (Alert.ShowConfirm(this, msg, "确认删除") != MessageBoxResult.Yes) return;

            LinkTemplateManager.UnlinkAllReferences(_directoryPath, _editingTemplate.Uid);
            LinkTemplateManager.DeleteTemplate(_editingTemplate.Uid);
            TemplatesChanged = true;
            _templates = LinkTemplateManager.GetTemplates();
            _editingTemplate = null;
            _txtName.Text = "";
            _lblPreview.Text = "（选择模板后显示预览）";
            _btnSave.IsEnabled = false;
            _btnDelete.IsEnabled = false;
            _btnEditConfig.IsEnabled = false;
            RefreshTemplateList();
        }

        private void OnEditConfigClick()
        {
            if (_editingTemplate == null) return;

            // 优先用外部传入的文件列表（覆盖跨窗格/跨目录）；没有则降级扫描目录
            var fileEntries = _fileEntries;
            if (fileEntries.Count == 0 && Directory.Exists(_directoryPath))
            {
                bool showHidden = CsvSettings.ShowHiddenFiles;
                foreach (var ext in new[] { "*.csv", "*.xls", "*.xlsx" })
                {
                    foreach (var file in Directory.GetFiles(_directoryPath, ext))
                    {
                        if (!showHidden && (File.GetAttributes(file) & FileAttributes.Hidden) == FileAttributes.Hidden)
                            continue;
                        fileEntries.Add((Path.GetFileName(file), file));
                    }
                }
            }

            var tempLink = new ColumnLinkConfig { TemplateUid = _editingTemplate.Uid };
            tempLink.RefreshFromTemplate();

            var dialog = new ColumnLinkSetupDialog(
                fileEntries, "", 0, _directoryPath, _frozenRows,
                tempLink, _headerRowIndex)
            { Owner = this, Title = $"编辑模板配置 - {_editingTemplate.Name}" };

            if (dialog.ShowDialog() == true)
            {
                var result = dialog.GetResult();
                if (result != null)
                {
                    _editingTemplate.ValueExtractionEnabled = result.ValueExtractionEnabled;
                    _editingTemplate.ExtractSteps = result.ExtractSteps;
                    _editingTemplate.DisplayColumnHeaders = result.DisplayColumnHeaders;
                    _editingTemplate.FieldLinks = result.FieldLinks;

                    LinkTemplateManager.UpdateTemplate(_editingTemplate);
                    TemplatesChanged = true;
                    _templates = LinkTemplateManager.GetTemplates();
                    int idx = _templates.FindIndex(t => t.Uid == _editingTemplate.Uid);
                    RefreshTemplateList();
                    if (idx >= 0)
                    {
                        _lstTemplates.SelectedIndex = idx;
                        OnTemplateSelected();
                    }
                    else
                    {
                        UpdatePreview();
                    }
                    Alert.Show(this, "模板配置已更新");
                }
            }
        }
    }
}