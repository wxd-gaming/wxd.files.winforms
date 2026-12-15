using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ExcelDataReader;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// Tips 显示设置对话框（对齐 WinForms ColumnLinkSetupDialog）：
    /// 第一步切割方案 → 第二步表头 → 第三步各段关联；未保存修改在关闭/切换段时三按钮确认。
    /// </summary>
    public sealed class ColumnLinkSetupDialog : Window
    {
        // ===== 第一步控件 =====
        private readonly CheckBox _chkExtract = new();
        private readonly ListBox _lstSteps = new();
        private readonly Button _btnAddStep;
        private readonly Button _btnDeleteStep;
        private readonly TextBlock _lblStepDelimiter;
        private readonly TextBox _txtStepDelimiter;
        private readonly Grid _fldDelimiterHost;
        private readonly TextBlock _lblStepPartIndex;
        private readonly ComboBox _cboPart = new();
        private readonly Button _btnUpdateStep;
        private readonly TextBlock _lblPreview;
        private bool _hasUnsavedChanges;
        private bool _isLoadingStep;
        // ===== 第二步 =====
        private readonly TextBox _txtDisplayHeaders;
        // ===== 第三步控件 =====
        private readonly ListBox _lstFieldLinks = new();
        private readonly Button _btnAddFieldLink;
        private readonly Button _btnDeleteFieldLink;
        private readonly Button _btnUpdateFieldLink;
        private readonly TextBlock _lblFieldLinkInfo;
        private readonly Button _btnSelectFieldFile;
        private readonly Button _btnSelectFieldCol;
        private readonly Button _btnSelectFieldDisplayCol;
        private int _editingFieldIndex = -1;
        private bool _refreshingFieldList;
        // ===== 底部 =====
        private readonly Button _btnDelete;
        // ===== 状态 =====
        private readonly List<(string display, string fullPath)> _fileEntries;
        private readonly string _sourceFile;
        private readonly int _sourceColumnIndex;
        private readonly string _rootDir;
        private readonly int _frozenRows;
        private readonly int _targetHeaderRowIndex;
        private ColumnLinkConfig? _existingLink;
        private string _fieldEditTargetPath = "";
        private int _fieldEditTargetColIndex = -1;
        private string _fieldEditTargetColName = "";
        private int _fieldEditDisplayColIndex = -1;
        private string _fieldEditDisplayColName = "";
        private bool _isClosingConfirmed;

        /// <param name="existingLink">传入的对象必须是深拷贝副本，对话框会直接修改此对象。确认时返回此对象，取消时返回 null。</param>
        public ColumnLinkSetupDialog(
            List<(string display, string fullPath)> fileEntries,
            string sourceFile, int sourceColumnIndex,
            string rootDir, int frozenRows,
            ColumnLinkConfig? existingLink,
            int targetHeaderRowIndex = -1)
        {
            _fileEntries = fileEntries;
            _sourceFile = sourceFile;
            _sourceColumnIndex = sourceColumnIndex;
            _rootDir = rootDir;
            _frozenRows = frozenRows;
            _targetHeaderRowIndex = targetHeaderRowIndex;
            _existingLink = existingLink;

            Title = "Tips 显示设置 - 列 " + _sourceColumnIndex;
            Width = 556; Height = 579;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            SetResourceReference(StyleProperty, "TkWindow");

            // ===== 第一步：切割方案 =====
            _chkExtract.Content = "启用切割（如 \"4002#1|3001#2\" → 按规则提取）";
            _chkExtract.Style = (Style)FindResource("TkCheck");
            _chkExtract.Checked += (_, _) => SetExtractEnabled(true);
            _chkExtract.Unchecked += (_, _) => SetExtractEnabled(false);

            _lstSteps.SetResourceReference(StyleProperty, "TkList");
            _lstSteps.Width = 350; _lstSteps.Height = 66;
            _lstSteps.IsEnabled = false;
            _lstSteps.SelectionChanged += OnStepSelected;

            _btnAddStep = DialogUi.Btn("添加");
            _btnAddStep.IsEnabled = false;
            _btnAddStep.Click += (_, _) => AddStep();
            _btnDeleteStep = DialogUi.Btn("删除");
            _btnDeleteStep.IsEnabled = false;
            _btnDeleteStep.Margin = new Thickness(0, 6, 0, 0);
            _btnDeleteStep.Click += (_, _) => DeleteStep();
            var stepBtns = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
            stepBtns.Children.Add(_btnAddStep);
            stepBtns.Children.Add(_btnDeleteStep);
            var stepsRow = new Grid();
            stepsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            stepsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(_lstSteps, 0);
            Grid.SetColumn(stepBtns, 1);
            stepsRow.Children.Add(_lstSteps);
            stepsRow.Children.Add(stepBtns);

            _lblStepDelimiter = DialogUi.Label("分隔符:");
            (_fldDelimiterHost, _txtStepDelimiter) = DialogUi.Field("# | :", 60);
            _fldDelimiterHost.Margin = new Thickness(2, 0, 0, 0);
            _fldDelimiterHost.IsEnabled = false;
            _txtStepDelimiter.TextChanged += (_, _) => MarkUnsaved();
            _lblStepPartIndex = DialogUi.Label("取段:");
            _lblStepPartIndex.Margin = new Thickness(6, 0, 0, 0);
            _cboPart.Style = (Style)FindResource("TkCombo");
            _cboPart.Width = 120;
            _cboPart.Margin = new Thickness(2, 0, 0, 0);
            _cboPart.IsEnabled = false;
            foreach (var s in new[]
            {
                "-1 = 保留全部", "0 = 取第 0 段", "1 = 取第 1 段", "2 = 取第 2 段",
                "3 = 取第 3 段", "4 = 取第 4 段", "5 = 取第 5 段", "6 = 取第 6 段",
                "7 = 取第 7 段", "8 = 取第 8 段", "9 = 取第 9 段"
            })
                _cboPart.Items.Add(s);
            _cboPart.SelectedIndex = 1;
            _cboPart.SelectionChanged += (_, _) => MarkUnsaved();
            _btnUpdateStep = DialogUi.Btn("更新");
            _btnUpdateStep.IsEnabled = false;
            _btnUpdateStep.Margin = new Thickness(12, 0, 0, 0);
            _btnUpdateStep.Click += (_, _) => UpdateStep();
            var editRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            editRow.Children.Add(_lblStepDelimiter);
            editRow.Children.Add(_fldDelimiterHost);
            editRow.Children.Add(_lblStepPartIndex);
            editRow.Children.Add(_cboPart);
            editRow.Children.Add(_btnUpdateStep);

            _lblPreview = DialogUi.Label("预览: 输入示例 \"2#1|3#1\"  →  结果: [\"2\",\"3\"]", muted: true);
            _lblPreview.Margin = new Thickness(0, 6, 0, 0);
            _lblPreview.Visibility = Visibility.Collapsed;

            var extractBody = new StackPanel();
            extractBody.Children.Add(_chkExtract);
            stepsRow.Margin = new Thickness(0, 6, 0, 0);
            extractBody.Children.Add(stepsRow);
            extractBody.Children.Add(editRow);
            extractBody.Children.Add(_lblPreview);
            var grpExtract = Group("第一步：切割方案 — 从单元格值中提取多个显示值", extractBody);

            // ===== 第二步：表头 =====
            var lblHeaders = DialogUi.Label("第二步：表头（可选，用分隔符分隔，如 \"道具#数量#权重\"，留空不显示表头）:");
            lblHeaders.Margin = new Thickness(0, 12, 0, 0);
            Grid fldHeadersHost;
            (fldHeadersHost, _txtDisplayHeaders) = DialogUi.Field("道具#数量#权重");
            fldHeadersHost.Margin = new Thickness(0, 6, 0, 0);

            // ===== 第三步：各段关联 =====
            _lstFieldLinks.SetResourceReference(StyleProperty, "TkList");
            _lstFieldLinks.Width = 340; _lstFieldLinks.Height = 80;
            _lstFieldLinks.SelectionChanged += OnFieldLinkSelectionChanged;
            _btnAddFieldLink = DialogUi.Btn("添加");
            _btnAddFieldLink.Click += OnAddFieldLinkClick;
            _btnDeleteFieldLink = DialogUi.Btn("删除");
            _btnDeleteFieldLink.Margin = new Thickness(0, 6, 0, 0);
            _btnDeleteFieldLink.Click += OnDeleteFieldLinkClick;
            _btnUpdateFieldLink = DialogUi.Btn("更新");
            _btnUpdateFieldLink.Margin = new Thickness(0, 6, 0, 0);
            _btnUpdateFieldLink.Click += OnUpdateFieldLinkClick;
            var linkBtns = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
            linkBtns.Children.Add(_btnAddFieldLink);
            linkBtns.Children.Add(_btnDeleteFieldLink);
            linkBtns.Children.Add(_btnUpdateFieldLink);
            var linksRow = new Grid();
            linksRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            linksRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(_lstFieldLinks, 0);
            Grid.SetColumn(linkBtns, 1);
            linksRow.Children.Add(_lstFieldLinks);
            linksRow.Children.Add(linkBtns);

            _lblFieldLinkInfo = DialogUi.Label("请选择一段进行关联配置");
            _lblFieldLinkInfo.Margin = new Thickness(0, 6, 0, 0);
            var lblEditHint = DialogUi.Label("编辑当前选中段：", muted: true);
            lblEditHint.Margin = new Thickness(0, 2, 0, 0);
            _btnSelectFieldFile = DialogUi.Btn("选择目标文件");
            _btnSelectFieldFile.IsEnabled = false;
            _btnSelectFieldFile.Click += OnSelectFieldFileClick;
            _btnSelectFieldCol = DialogUi.Btn("选择关联列");
            _btnSelectFieldCol.IsEnabled = false;
            _btnSelectFieldCol.Margin = new Thickness(6, 0, 0, 0);
            _btnSelectFieldCol.Click += OnSelectFieldColClick;
            _btnSelectFieldDisplayCol = DialogUi.Btn("显示列（可选）");
            _btnSelectFieldDisplayCol.IsEnabled = false;
            _btnSelectFieldDisplayCol.Margin = new Thickness(6, 0, 0, 0);
            _btnSelectFieldDisplayCol.Click += OnSelectFieldDisplayColClick;
            var selectRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            selectRow.Children.Add(_btnSelectFieldFile);
            selectRow.Children.Add(_btnSelectFieldCol);
            selectRow.Children.Add(_btnSelectFieldDisplayCol);
            var lblHowTo = DialogUi.Label("操作：选中一段 → 编辑（文件/关联列/显示列）→ 点击 [更新] 保存", muted: true);
            lblHowTo.Margin = new Thickness(0, 6, 0, 0);

            var linksBody = new StackPanel();
            linksBody.Children.Add(linksRow);
            linksBody.Children.Add(_lblFieldLinkInfo);
            linksBody.Children.Add(lblEditHint);
            linksBody.Children.Add(selectRow);
            linksBody.Children.Add(lblHowTo);
            var grpFieldLinks = Group("第三步：各段关联配置 — 每段可以关联不同的表", linksBody);
            grpFieldLinks.Margin = new Thickness(0, 12, 0, 0);

            // ===== 底部按钮：清除设置靠左，窗口动作靠右 =====
            _btnDelete = DialogUi.Btn("清除设置");
            _btnDelete.Visibility = _existingLink != null ? Visibility.Visible : Visibility.Collapsed;
            _btnDelete.Click += OnDeleteClick;
            var btnCancel = DialogUi.Btn("取消");
            btnCancel.Margin = new Thickness(8, 0, 0, 0);
            btnCancel.Click += (_, _) => OnCancelClick();
            var btnOk = DialogUi.Btn("确定", primary: true);
            btnOk.IsDefault = true;
            btnOk.Margin = new Thickness(8, 0, 0, 0);
            btnOk.Click += (_, _) => OnOKClick();
            var bar = new DockPanel();
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            right.Children.Add(btnCancel);
            right.Children.Add(btnOk);
            DockPanel.SetDock(right, Dock.Right);
            DockPanel.SetDock(_btnDelete, Dock.Left);
            bar.Children.Add(_btnDelete);
            bar.Children.Add(right);
            var bottom = DialogUi.ChromeBar(bar, top: false);

            var body = new StackPanel { Margin = new Thickness(12) };
            var lblTitle = new TextBlock { Text = $"设置列 {_sourceColumnIndex} 的 Tips 显示" };
            lblTitle.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            lblTitle.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontHead");
            lblTitle.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeTitle");
            body.Children.Add(lblTitle);
            grpExtract.Margin = new Thickness(0, 6, 0, 0);
            body.Children.Add(grpExtract);
            body.Children.Add(lblHeaders);
            body.Children.Add(fldHeadersHost);
            body.Children.Add(grpFieldLinks);

            var root = new DockPanel();
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(bottom);
            root.Children.Add(body);
            Content = root;

            // 加载已有配置
            if (_existingLink != null)
            {
                _chkExtract.IsChecked = _existingLink.GetEffectiveValueExtractionEnabled();
                _txtDisplayHeaders.Text = _existingLink.GetEffectiveDisplayColumnHeaders();
                RefreshStepList();
                if (_lstSteps.Items.Count > 0)
                    _lstSteps.SelectedIndex = 0;
                RefreshFieldLinkList();
            }

            // 在标题显示模板信息
            if (_existingLink != null && !string.IsNullOrEmpty(_existingLink.TemplateUid))
            {
                var template = LinkTemplateManager.GetTemplate(_existingLink.TemplateUid);
                Title = template != null
                    ? $"Tips 显示设置 - 列{_sourceColumnIndex} [模板: {template.Name}]"
                    : $"Tips 显示设置 - 列{_sourceColumnIndex} [模板已删除]";
            }

            // 拦截所有关闭操作（取消按钮、ESC、点 X）
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) { e.Handled = true; OnCancelClick(); }
            };
            Closing += (_, e) =>
            {
                if (_isClosingConfirmed) return;
                e.Cancel = true;
                if (TryCloseWithPendingCheck())
                {
                    _isClosingConfirmed = true;
                    // WmClose 还没走完，同步 Close() 会重入并抛 VerifyNotClosing；排到消息循环下一拍再关
                    Dispatcher.BeginInvoke(new Action(Close));
                }
            };
        }

        private Border Group(string title, UIElement content)
        {
            var header = DialogUi.Label(title);
            header.Margin = new Thickness(10, 8, 10, 4);
            DockPanel.SetDock(header, Dock.Top);
            var panel = new DockPanel();
            panel.Children.Add(header);
            var host = new Border { Child = content, Margin = new Thickness(10, 0, 10, 10) };
            panel.Children.Add(host);
            return new Border
            {
                BorderBrush = (Brush)FindResource("Tk.Border"),
                BorderThickness = new Thickness(1),
                Background = (Brush)FindResource("Tk.Window"),
                Child = panel
            };
        }

        public ColumnLinkConfig? GetResult()
        {
            if (_existingLink == null) return null;
            _existingLink.ValueExtractionEnabled = _chkExtract.IsChecked == true;
            _existingLink.DisplayColumnHeaders = _txtDisplayHeaders.Text.Trim();
            // ExtractSteps/FieldLinks 已在各操作中直接修改 _existingLink；TemplateUid 保持传入值
            bool hasConfig = _chkExtract.IsChecked == true ||
                             _txtDisplayHeaders.Text.Trim().Length > 0 ||
                             _existingLink.FieldLinks.Count > 0;
            return hasConfig ? _existingLink : null;
        }

        // ==================== 切割步骤管理 ====================

        private void SetExtractEnabled(bool en)
        {
            _lstSteps.IsEnabled = en;
            _btnAddStep.IsEnabled = en;
            _btnDeleteStep.IsEnabled = en;
            _fldDelimiterHost.IsEnabled = en;
            _cboPart.IsEnabled = en;
            _btnUpdateStep.IsEnabled = en;
            _lblStepDelimiter.SetResourceReference(TextBlock.ForegroundProperty, en ? "Tk.Text" : "Tk.Muted");
            _lblStepPartIndex.SetResourceReference(TextBlock.ForegroundProperty, en ? "Tk.Text" : "Tk.Muted");
            _lblPreview.Visibility = en ? Visibility.Visible : Visibility.Collapsed;
            if (en) UpdatePreview();
        }

        private void EnsureExistingLink()
        {
            _existingLink ??= new ColumnLinkConfig
            {
                SourceFile = _sourceFile,
                SourceColumnIndex = _sourceColumnIndex,
                ExtractSteps = new List<ExtractStep>()
            };
        }

        private void RefreshStepList()
        {
            _lstSteps.Items.Clear();
            var steps = _existingLink != null
                ? _existingLink.GetEffectiveExtractSteps()
                : new List<ExtractStep>();
            for (int i = 0; i < steps.Count; i++)
            {
                var step = steps[i];
                string desc = step.PartIndex >= 0
                    ? $"{i + 1}. 用 \"{step.Delimiter}\" 切割 → 取第 {step.PartIndex} 段"
                    : $"{i + 1}. 用 \"{step.Delimiter}\" 切割 → 保留全部";
                _lstSteps.Items.Add(desc);
            }
        }

        private void MarkUnsaved()
        {
            if (!_isLoadingStep && _lstSteps.SelectedIndex >= 0)
                _hasUnsavedChanges = true;
        }

        private void OnStepSelected(object sender, SelectionChangedEventArgs e)
        {
            _isLoadingStep = true;
            if (_lstSteps.SelectedIndex < 0) { _isLoadingStep = false; return; }
            var steps = _existingLink?.GetEffectiveExtractSteps();
            if (steps == null || _lstSteps.SelectedIndex >= steps.Count) { _isLoadingStep = false; return; }
            var step = steps[_lstSteps.SelectedIndex];
            _txtStepDelimiter.Text = step.Delimiter;
            int cbIdx = step.PartIndex + 1;
            if (cbIdx >= 0 && cbIdx < _cboPart.Items.Count)
                _cboPart.SelectedIndex = cbIdx;
            _isLoadingStep = false;
        }

        private void AddStep()
        {
            EnsureExistingLink();
            _existingLink!.ExtractSteps.Add(new ExtractStep { Delimiter = "#", PartIndex = 0 });
            RefreshStepList();
            _lstSteps.SelectedIndex = _lstSteps.Items.Count - 1;
            UpdatePreview();
            RefreshFieldLinkList();
            _hasUnsavedChanges = false;
        }

        private void DeleteStep()
        {
            if (_existingLink == null || _lstSteps.SelectedIndex < 0) return;
            _existingLink.ExtractSteps.RemoveAt(_lstSteps.SelectedIndex);
            RefreshStepList();
            if (_lstSteps.Items.Count > 0)
                _lstSteps.SelectedIndex = 0;
            UpdatePreview();
            RefreshFieldLinkList();
            _hasUnsavedChanges = false;
        }

        private void UpdateStep()
        {
            EnsureExistingLink();
            if (_lstSteps.SelectedIndex < 0) return;
            var steps = _existingLink!.ExtractSteps;
            if (_lstSteps.SelectedIndex >= steps.Count) return;
            var step = steps[_lstSteps.SelectedIndex];
            step.Delimiter = _txtStepDelimiter.Text.Trim();
            if (string.IsNullOrEmpty(step.Delimiter)) step.Delimiter = "#";
            step.PartIndex = _cboPart.SelectedIndex - 1;
            RefreshStepList();
            _lstSteps.SelectedIndex = Math.Min(_lstSteps.SelectedIndex, _lstSteps.Items.Count - 1);
            UpdatePreview();
            RefreshFieldLinkList();
            _hasUnsavedChanges = false;
        }

        private List<ExtractStep> GetExtractStepsFromUI()
        {
            if (_existingLink != null)
                return _existingLink.ExtractSteps;
            return new List<ExtractStep>
            {
                new ExtractStep { Delimiter = "|", PartIndex = -1 },
                new ExtractStep { Delimiter = "#", PartIndex = 0 }
            };
        }

        private void UpdatePreview()
        {
            var steps = GetExtractStepsFromUI();
            if (_chkExtract.IsChecked != true)
            {
                _lblPreview.Text = "预览: 未启用提取";
                return;
            }
            if (steps.Count == 0)
            {
                _lblPreview.Text = "预览: 已启用提取，但无切割步骤（请添加）";
                return;
            }
            var stepDescs = steps.Select(s =>
                s.PartIndex >= 0 ? $"\"{s.Delimiter}\"切取{s.PartIndex}段" : $"\"{s.Delimiter}\"切全部").ToList();
            string flow = string.Join(" → ", stepDescs);
            var tempConfig = new ColumnLinkConfig
            {
                ValueExtractionEnabled = true,
                ExtractSteps = steps
            };
            string sample1 = "2#1|3#1";
            string sample2 = "1:2#1|2:3#1";
            var result1 = tempConfig.ExtractValues(sample1);
            var result2 = tempConfig.ExtractValues(sample2);
            string r1 = $"[{string.Join(",", result1.Select(v => $"\"{v}\""))}]";
            string r2 = $"[{string.Join(",", result2.Select(v => $"\"{v}\""))}]";
            _lblPreview.Text = $"预览: {flow}  |  例 \"{sample1}\"→{r1}  \"{sample2}\"→{r2}";
        }

        // ==================== 多字段关联管理 ====================

        private int GetFieldCount()
        {
            var steps = GetExtractStepsFromUI();
            if (steps.Count == 0) return 1;
            var lastStep = steps[steps.Count - 1];
            if (lastStep.PartIndex >= 0)
            {
                int maxConfigured = _existingLink?.FieldLinks?.Count > 0 ? _existingLink.FieldLinks.Max(f => f.FieldIndex) + 1 : 0;
                return Math.Max(1, maxConfigured);
            }
            int maxConfigured2 = _existingLink?.FieldLinks?.Count > 0 ? _existingLink.FieldLinks.Max(f => f.FieldIndex) + 1 : 0;
            return Math.Max(5, maxConfigured2);
        }

        public int GetEffectiveFieldCount() => GetFieldCount();

        private void RefreshFieldLinkList()
        {
            // WinForms BeginUpdate 期间不触发 SelectedIndexChanged；WPF 用守卫避免清空时把 _editingFieldIndex 重置
            _refreshingFieldList = true;
            _lstFieldLinks.Items.Clear();
            int fieldCount = GetFieldCount();
            for (int i = 0; i < fieldCount; i++)
            {
                var existing = _existingLink?.FieldLinks?.FirstOrDefault(f => f.FieldIndex == i);
                if (existing != null && !string.IsNullOrEmpty(existing.TargetFile))
                {
                    string colInfo = !string.IsNullOrEmpty(existing.TargetColumnName)
                        ? $"[{existing.TargetColumnName}]"
                        : $"[列{existing.TargetColumnIndex}]";
                    string displayInfo = existing.TargetDisplayColumnIndex >= 0
                        ? (!string.IsNullOrEmpty(existing.TargetDisplayColumnName)
                            ? $", 显示:{existing.TargetDisplayColumnName}"
                            : $", 显示:列{existing.TargetDisplayColumnIndex}")
                        : "";
                    string fn = Path.GetFileNameWithoutExtension(existing.TargetFile);
                    _lstFieldLinks.Items.Add($"第{i}段 - {fn} {colInfo}{displayInfo}");
                }
                else
                {
                    _lstFieldLinks.Items.Add($"第{i}段 - (未配置)");
                }
            }
            _refreshingFieldList = false;
            if (_editingFieldIndex >= 0 && _editingFieldIndex < _lstFieldLinks.Items.Count)
                _lstFieldLinks.SelectedIndex = _editingFieldIndex;
            else
                UpdateFieldLinkInfo();
        }

        private bool HasPendingFieldEditForCurrent()
        {
            if (_editingFieldIndex < 0) return false;
            if (string.IsNullOrEmpty(_fieldEditTargetPath)) return false;
            var existing = _existingLink?.FieldLinks?.FirstOrDefault(f => f.FieldIndex == _editingFieldIndex);
            if (existing == null) return true;
            return existing.TargetFile != _fieldEditTargetPath ||
                   existing.TargetColumnIndex != _fieldEditTargetColIndex ||
                   existing.TargetDisplayColumnIndex != _fieldEditDisplayColIndex;
        }

        private void UpdateFieldLinkInfo()
        {
            if (_lstFieldLinks.SelectedIndex < 0)
            {
                _lblFieldLinkInfo.Text = "请选择一段进行关联配置";
                _btnSelectFieldFile.IsEnabled = false;
                _btnSelectFieldCol.IsEnabled = false;
                _btnSelectFieldDisplayCol.IsEnabled = false;
                _editingFieldIndex = -1;
                return;
            }
            _editingFieldIndex = _lstFieldLinks.SelectedIndex;

            // 每次切换段时先清空暂存值，然后从已保存值加载（如果已配置）
            _fieldEditTargetPath = "";
            _fieldEditTargetColIndex = -1;
            _fieldEditTargetColName = "";
            _fieldEditDisplayColIndex = -1;
            _fieldEditDisplayColName = "";
            var existing = _existingLink?.FieldLinks?.FirstOrDefault(f => f.FieldIndex == _editingFieldIndex);
            if (existing != null && !string.IsNullOrEmpty(existing.TargetFile))
            {
                _fieldEditTargetPath = existing.TargetFile;
                _fieldEditTargetColIndex = existing.TargetColumnIndex;
                _fieldEditTargetColName = existing.TargetColumnName;
                _fieldEditDisplayColIndex = existing.TargetDisplayColumnIndex;
                _fieldEditDisplayColName = existing.TargetDisplayColumnName;
            }

            string filePart = !string.IsNullOrEmpty(_fieldEditTargetPath)
                ? Path.GetFileName(_fieldEditTargetPath)
                : "(未选择文件)";
            string colPart = "";
            string displayPart = "";
            if (_fieldEditTargetColIndex >= 0)
                colPart = !string.IsNullOrEmpty(_fieldEditTargetColName) ? $"[{_fieldEditTargetColName}]" : $"[列{_fieldEditTargetColIndex}]";
            if (_fieldEditDisplayColIndex >= 0)
                displayPart = !string.IsNullOrEmpty(_fieldEditDisplayColName) ? $" 显示:{_fieldEditDisplayColName}" : $" 显示:列{_fieldEditDisplayColIndex}";

            string info = $"第{_editingFieldIndex}段: {filePart}";
            if (!string.IsNullOrEmpty(colPart))
                info += $" {colPart}";
            if (!string.IsNullOrEmpty(displayPart))
                info += $",{displayPart}";
            if (HasPendingFieldEditForCurrent())
                info += " (未保存，请点击 [更新])";

            _lblFieldLinkInfo.Text = info;
            _btnSelectFieldFile.IsEnabled = true;
            _btnSelectFieldCol.IsEnabled = true;
            _btnSelectFieldDisplayCol.IsEnabled = true;
        }

        private void OnAddFieldLinkClick(object sender, RoutedEventArgs e)
        {
            EnsureExistingLink();
            var fieldLinks = _existingLink!.FieldLinks;
            int newIndex = fieldLinks.Count > 0 ? fieldLinks.Max(f => f.FieldIndex) + 1 : 0;
            fieldLinks.Add(new FieldLinkConfig
            {
                FieldIndex = newIndex,
                TargetFile = "",
                TargetColumnIndex = -1,
                TargetColumnName = "",
                TargetDisplayColumnIndex = -1,
                TargetDisplayColumnName = "",
            });
            RefreshFieldLinkList();
            UpdateFieldLinkInfo();
        }

        private void SaveCurrentFieldEdit()
        {
            if (_editingFieldIndex < 0) return;
            if (string.IsNullOrEmpty(_fieldEditTargetPath)) return;
            if (_existingLink == null) return;
            _existingLink.FieldLinks.RemoveAll(f => f.FieldIndex == _editingFieldIndex);
            _existingLink.FieldLinks.Add(new FieldLinkConfig
            {
                FieldIndex = _editingFieldIndex,
                TargetFile = _fieldEditTargetPath,
                TargetColumnIndex = _fieldEditTargetColIndex,
                TargetColumnName = _fieldEditTargetColName,
                TargetDisplayColumnIndex = _fieldEditDisplayColIndex,
                TargetDisplayColumnName = _fieldEditDisplayColName,
            });
            RefreshFieldLinkList();
            _lstFieldLinks.SelectedIndex = _editingFieldIndex;
        }

        private void OnDeleteFieldLinkClick(object sender, RoutedEventArgs e)
        {
            if (_lstFieldLinks.SelectedIndex < 0) return;
            int fieldIdx = _lstFieldLinks.SelectedIndex;
            if (_existingLink == null) return;
            _existingLink.FieldLinks.RemoveAll(f => f.FieldIndex == fieldIdx);
            RefreshFieldLinkList();
            if (_lstFieldLinks.Items.Count > 0)
                _lstFieldLinks.SelectedIndex = Math.Min(fieldIdx, _lstFieldLinks.Items.Count - 1);
        }

        private void OnUpdateFieldLinkClick(object sender, RoutedEventArgs e)
        {
            if (_editingFieldIndex < 0)
            {
                Alert.Show(this, "请先在列表中选择一段");
                return;
            }
            if (string.IsNullOrEmpty(_fieldEditTargetPath))
            {
                Alert.Show(this, "请先选择目标文件");
                return;
            }
            SaveCurrentFieldEdit();
        }

        private void OnSelectFieldFileClick(object sender, RoutedEventArgs e)
        {
            if (_editingFieldIndex < 0) return;
            var fileDlg = new LinkTableSelectorDialog(_fileEntries) { Owner = this };
            if (fileDlg.ShowDialog() != true) return;

            string selectedPath = fileDlg.SelectedFilePath;
            if (string.IsNullOrEmpty(selectedPath) || !File.Exists(selectedPath)) return;

            _fieldEditTargetPath = GetRelativePath(selectedPath);
            _fieldEditTargetColIndex = -1;
            _fieldEditTargetColName = "";
            _fieldEditDisplayColIndex = -1;
            _fieldEditDisplayColName = "";
            _lblFieldLinkInfo.Text = $"第{_editingFieldIndex}段: {Path.GetFileName(_fieldEditTargetPath)} (未保存，请点击 [更新])";
        }

        private void OnSelectFieldColClick(object sender, RoutedEventArgs e)
        {
            if (_editingFieldIndex < 0) return;
            string targetPath = _fieldEditTargetPath;
            if (string.IsNullOrEmpty(targetPath))
            {
                var existing = _existingLink?.FieldLinks?.FirstOrDefault(f => f.FieldIndex == _editingFieldIndex);
                if (existing != null && !string.IsNullOrEmpty(existing.TargetFile))
                    targetPath = existing.TargetFile;
            }
            if (string.IsNullOrEmpty(targetPath))
            {
                Alert.Show(this, "请先选择目标文件");
                return;
            }
            string fullPath = ResolveTargetPath(targetPath);
            if (!File.Exists(fullPath))
            {
                Alert.ShowError(this, "目标文件不存在");
                return;
            }
            DataTable? targetFrozenTable = ReadTargetFileForColumnSelect(fullPath);
            if (targetFrozenTable == null) return;

            int currentCol = _fieldEditTargetColIndex >= 0 ? _fieldEditTargetColIndex : -1;
            var colDlg = new TargetColumnSelectDialog(targetFrozenTable, _frozenRows, currentCol,
                _targetHeaderRowIndex >= 0 ? _targetHeaderRowIndex : GetTargetHeaderRowIndexStatic(fullPath))
            { Owner = this };
            if (colDlg.ShowDialog() == true && colDlg.SelectedColumnIndex >= 0)
            {
                _fieldEditTargetColIndex = colDlg.SelectedColumnIndex;
                _fieldEditTargetColName = colDlg.SelectedColumnName;
                if (string.IsNullOrEmpty(_fieldEditTargetPath))
                    _fieldEditTargetPath = targetPath;
                string colInfo = !string.IsNullOrEmpty(_fieldEditTargetColName)
                    ? $"[{_fieldEditTargetColName}]"
                    : $"[列{_fieldEditTargetColIndex}]";
                string displayInfo = _fieldEditDisplayColIndex >= 0
                    ? (!string.IsNullOrEmpty(_fieldEditDisplayColName)
                        ? $", 显示:{_fieldEditDisplayColName}"
                        : $", 显示:列{_fieldEditDisplayColIndex}")
                    : "";
                _lblFieldLinkInfo.Text = $"第{_editingFieldIndex}段: {Path.GetFileName(_fieldEditTargetPath)} {colInfo}{displayInfo} (未保存，请点击 [更新])";
            }
        }

        private void OnSelectFieldDisplayColClick(object sender, RoutedEventArgs e)
        {
            if (_editingFieldIndex < 0) return;
            string targetPath = _fieldEditTargetPath;
            if (string.IsNullOrEmpty(targetPath))
            {
                var existing = _existingLink?.FieldLinks?.FirstOrDefault(f => f.FieldIndex == _editingFieldIndex);
                if (existing != null && !string.IsNullOrEmpty(existing.TargetFile))
                    targetPath = existing.TargetFile;
            }
            if (string.IsNullOrEmpty(targetPath))
            {
                Alert.Show(this, "请先选择目标文件");
                return;
            }
            string fullPath = ResolveTargetPath(targetPath);
            if (!File.Exists(fullPath))
            {
                Alert.ShowError(this, "目标文件不存在");
                return;
            }
            DataTable? targetFrozenTable = ReadTargetFileForColumnSelect(fullPath);
            if (targetFrozenTable == null) return;

            int currentCol = _fieldEditDisplayColIndex >= 0 ? _fieldEditDisplayColIndex : -1;
            var colDlg = new TargetColumnSelectDialog(targetFrozenTable, _frozenRows, currentCol,
                _targetHeaderRowIndex >= 0 ? _targetHeaderRowIndex : GetTargetHeaderRowIndexStatic(fullPath),
                title: "选择显示列 — 用于提示中显示中文名称")
            { Owner = this };
            if (colDlg.ShowDialog() == true && colDlg.SelectedColumnIndex >= 0)
            {
                _fieldEditDisplayColIndex = colDlg.SelectedColumnIndex;
                _fieldEditDisplayColName = colDlg.SelectedColumnName;
                if (string.IsNullOrEmpty(_fieldEditTargetPath))
                    _fieldEditTargetPath = targetPath;
                string colInfo = !string.IsNullOrEmpty(_fieldEditTargetColName)
                    ? $"[{_fieldEditTargetColName}]"
                    : $"[列{_fieldEditTargetColIndex}]";
                string displayInfo = !string.IsNullOrEmpty(_fieldEditDisplayColName)
                    ? $" 显示:{_fieldEditDisplayColName}"
                    : $" 显示:列{_fieldEditDisplayColIndex}";
                _lblFieldLinkInfo.Text = $"第{_editingFieldIndex}段: {Path.GetFileName(_fieldEditTargetPath)} {colInfo},{displayInfo} (未保存，请点击 [更新])";
            }
        }

        // ==================== 辅助方法 ====================

        private string GetRelativePath(string fullPath)
        {
            if (!string.IsNullOrEmpty(_rootDir) && fullPath.StartsWith(_rootDir, StringComparison.OrdinalIgnoreCase))
                return fullPath.Substring(_rootDir.Length).TrimStart(Path.DirectorySeparatorChar);
            return Path.GetFileName(fullPath);
        }

        private string ResolveTargetPath(string targetRel)
        {
            string candidate = Path.Combine(_rootDir, targetRel);
            if (File.Exists(candidate)) return candidate;
            var match = _fileEntries.FirstOrDefault(f =>
                Path.GetFileName(f.fullPath).Equals(Path.GetFileName(targetRel), StringComparison.OrdinalIgnoreCase));
            return match.fullPath ?? candidate;
        }

        private DataTable? ReadTargetFileForColumnSelect(string fullPath)
        {
            try
            {
                var ext = Path.GetExtension(fullPath).ToLowerInvariant();
                DataTable readOnlyData;
                if (ext == ".csv")
                {
                    // 只做列选择预览：直接解析、不进阅读器窗口的缓存（口径同 WinForms）
                    readOnlyData = FileDataCache.LoadFileDirect(fullPath).Item1;
                }
                else
                {
                    Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                    using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var excelReader = ExcelReaderFactory.CreateReader(fs);
                    var dataSet = excelReader.AsDataSet(new ExcelDataSetConfiguration
                    {
                        ConfigureDataTable = _ => new ExcelDataTableConfiguration { UseHeaderRow = false }
                    });
                    if (dataSet.Tables.Count > 0)
                        readOnlyData = dataSet.Tables[0];
                    else
                        return new DataTable();
                }

                var dt = new DataTable();
                if (readOnlyData.Columns.Count > 0)
                {
                    for (int i = 0; i < readOnlyData.Columns.Count; i++)
                        dt.Columns.Add($"Col{i}", typeof(string));
                    int maxRows = Math.Min(_frozenRows > 0 ? _frozenRows : 2, readOnlyData.Rows.Count);
                    for (int r = 0; r < maxRows; r++)
                    {
                        var row = dt.NewRow();
                        for (int i = 0; i < Math.Min(readOnlyData.Columns.Count, dt.Columns.Count); i++)
                            row[i] = readOnlyData.Rows[r][i]?.ToString() ?? "";
                        dt.Rows.Add(row);
                    }
                }
                return dt;
            }
            catch
            {
                return null;
            }
        }

        private void OnOKClick()
        {
            bool hasPendingFieldEdit = HasPendingFieldEditForCurrent() && _editingFieldIndex >= 0;
            bool hasPendingStepEdit = _hasUnsavedChanges;

            if (hasPendingFieldEdit || hasPendingStepEdit)
            {
                var sb = new StringBuilder();
                if (hasPendingFieldEdit)
                    sb.AppendLine($"第{_editingFieldIndex}段关联配置有未保存的修改。");
                if (hasPendingStepEdit)
                    sb.AppendLine("切割步骤有未保存的修改。");
                sb.AppendLine();
                sb.Append("「保存并关闭」— 保存修改并关闭对话框" + GlobalConst.NewLine);
                sb.Append("「放弃并关闭」— 放弃修改并关闭对话框" + GlobalConst.NewLine);
                sb.Append("「继续编辑」— 返回对话框继续编辑");

                var result = Alert.ShowConfirmThreeButton(this, sb.ToString(), "未保存的修改",
                    yesText: "保存并关闭", noText: "放弃并关闭", cancelText: "继续编辑");
                if (result == MessageBoxResult.Yes)
                {
                    if (hasPendingFieldEdit) SaveCurrentFieldEdit();
                    if (hasPendingStepEdit) UpdateStep();
                    _isClosingConfirmed = true;
                    DialogResult = true;
                }
                else if (result == MessageBoxResult.No)
                {
                    _isClosingConfirmed = true;
                    DialogResult = true;
                }
                return;
            }
            _isClosingConfirmed = true;
            DialogResult = true;
        }

        private void OnFieldLinkSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_refreshingFieldList) return;
            int newSelectedIndex = _lstFieldLinks.SelectedIndex;
            if (newSelectedIndex < 0) { UpdateFieldLinkInfo(); return; }

            if (HasPendingFieldEditForCurrent() && _editingFieldIndex >= 0 && newSelectedIndex != _editingFieldIndex)
            {
                string msg = $"第{_editingFieldIndex}段有未保存的修改。{GlobalConst.NewLine}{GlobalConst.NewLine}" +
                             $"「保存并切换」— 保存当前段的编辑并切换到第{newSelectedIndex}段{GlobalConst.NewLine}" +
                             $"「放弃并切换」— 放弃当前段的修改并切换到第{newSelectedIndex}段";
                var result = Alert.ShowConfirmThreeButton(this, msg, "未保存的修改",
                    yesText: "保存并切换", noText: "放弃并切换", cancelText: "继续编辑");
                if (result == MessageBoxResult.Yes)
                {
                    SaveCurrentFieldEdit();
                }
                else if (result == MessageBoxResult.Cancel)
                {
                    // 取消切换：恢复选中到原段
                    _lstFieldLinks.SelectionChanged -= OnFieldLinkSelectionChanged;
                    _lstFieldLinks.SelectedIndex = _editingFieldIndex;
                    _lstFieldLinks.SelectionChanged += OnFieldLinkSelectionChanged;
                    return;
                }
            }
            UpdateFieldLinkInfo();
        }

        private void OnCancelClick()
        {
            if (TryCloseWithPendingCheck())
            {
                _isClosingConfirmed = true;
                DialogResult = false;
            }
        }

        private bool TryCloseWithPendingCheck()
        {
            bool hasPendingFieldEdit = HasPendingFieldEditForCurrent() && _editingFieldIndex >= 0;
            bool hasPendingStepEdit = _hasUnsavedChanges;

            if (hasPendingFieldEdit || hasPendingStepEdit)
            {
                var sb = new StringBuilder();
                if (hasPendingFieldEdit)
                    sb.AppendLine($"第{_editingFieldIndex}段关联配置有未保存的修改。");
                if (hasPendingStepEdit)
                    sb.AppendLine("切割步骤有未保存的修改。");
                sb.AppendLine();
                sb.Append("「保存并关闭」— 保存修改并关闭对话框" + GlobalConst.NewLine);
                sb.Append("「放弃并关闭」— 放弃修改并关闭对话框" + GlobalConst.NewLine);
                sb.Append("「继续编辑」— 返回对话框继续编辑");

                var result = Alert.ShowConfirmThreeButton(this, sb.ToString(), "未保存的修改",
                    yesText: "保存并关闭", noText: "放弃并关闭", cancelText: "继续编辑");
                if (result == MessageBoxResult.Yes)
                {
                    if (hasPendingFieldEdit) SaveCurrentFieldEdit();
                    if (hasPendingStepEdit) UpdateStep();
                    return true;
                }
                return result == MessageBoxResult.No;
            }
            return true;
        }

        private void OnDeleteClick(object sender, RoutedEventArgs e)
        {
            _existingLink = null;
            RefreshFieldLinkList();
            RefreshStepList();
            _txtDisplayHeaders.Text = "";
            _chkExtract.IsChecked = false;
        }

        private static int GetTargetHeaderRowIndexStatic(string targetFullPath)
        {
            if (string.IsNullOrEmpty(targetFullPath)) return -1;
            string targetDir = Path.GetDirectoryName(targetFullPath) ?? "";
            var ext = Path.GetExtension(targetFullPath).ToLowerInvariant();
            if (ext == ".csv")
                return CsvSettings.GetCsvHeaderRowIndexByDirectory(targetDir);
            if (ext == ".xls" || ext == ".xlsx")
                return CsvSettings.GetExcelHeaderRowIndexByDirectory(targetDir);
            return -1;
        }
    }
}