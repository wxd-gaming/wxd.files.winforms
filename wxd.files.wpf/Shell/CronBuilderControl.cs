using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// cron 可视化生成器（对齐 WinForms CronBuilderControl）：按字段页签选择“指定 / 周期 / 间隔 / 特殊”，
    /// 日、周另有 L / W / # 规则；生成结果通过 ExpressionChanged 交给面板填回表达式输入框。
    /// </summary>
    internal sealed class CronBuilderControl : UserControl
    {
        private const int FieldSecond = 0;
        private const int FieldMinute = 1;
        private const int FieldHour = 2;
        private const int FieldDom = 3;
        private const int FieldMonth = 4;
        private const int FieldDow = 5;
        private const int FieldYear = 6;

        private const int ModeAny = 0;
        private const int ModeRange = 1;
        private const int ModeStep = 2;
        private const int ModeList = 3;
        private const int ModeSpecial = 4;

        private static readonly string[] FieldNames = { "秒", "分", "时", "日", "月", "周", "年" };
        private static readonly string[] DayNames = { "SUN", "MON", "TUE", "WED", "THU", "FRI", "SAT" };
        private static readonly string[] DayLabels = { "周日", "周一", "周二", "周三", "周四", "周五", "周六" };
        private static readonly int[] WeekOrder = { 1, 2, 3, 4, 5, 6, 0 };

        private readonly ThemeSegmented _tabs = new();
        private readonly StackPanel _modesRow = new() { Orientation = Orientation.Horizontal };
        private readonly StackPanel _options = new() { Orientation = Orientation.Horizontal };
        private readonly Dictionary<int, ScrollViewer> _fieldGrids = new();
        private readonly Dictionary<int, List<CheckBox>> _fieldChecks = new();
        private readonly Grid _gridHost = new();
        private TextBlock _gridHint = null!;
        private TextBlock _preview = null!;

        private readonly RadioButton?[] _modeRadios = new RadioButton?[5];
        private readonly int[] _modes = new int[7];
        private readonly HashSet<int>[] _selected = new HashSet<int>[7];
        private readonly int[] _rangeStart = new int[7];
        private readonly int[] _rangeEnd = new int[7];
        private readonly int[] _stepStart = new int[7];
        private readonly int[] _stepStep = new int[7];

        private int _domSpecialKind;
        private int _domSpecialN = 1;
        private int _dowSpecialKind;
        private int _dowSpecialN = 1;
        private int _specialWeekday = 1;
        private int _activeField = FieldSecond;
        private bool _updating;
        private bool _hooked;

        public event EventHandler? ExpressionChanged;

        public CronDialect Dialect { get; private set; } = CronDialect.Quartz;

        public string Expression => BuildExpression();

        public CronBuilderControl()
        {
            Background = System.Windows.Media.Brushes.Transparent;
            InitState();
            BuildLayout();
            RebuildTabs();
            RefreshFromState();
            Loaded += (_, _) => Hook();
            Unloaded += (_, _) => Unhook();
        }

        private void Hook()
        {
            if (_hooked) return;
            _hooked = true;
            Theme.Changed += OnThemeChanged;
        }

        private void Unhook()
        {
            if (!_hooked) return;
            _hooked = false;
            Theme.Changed -= OnThemeChanged;
        }

        private void OnThemeChanged()
        {
            foreach (var pair in _fieldGrids)
                if (_fieldChecks.TryGetValue(pair.Key, out var checks))
                    NormalizeGridCells(checks);
            RefreshModeRadios();
            RefreshOptions();
            RefreshGrid();
            UpdatePreview();
        }

        // ==================== 初始化与布局 ====================

        private void InitState()
        {
            for (int i = 0; i < 7; i++)
            {
                _selected[i] = new HashSet<int>();
                _modes[i] = ModeList;
                _rangeStart[i] = MinOf(i);
                _rangeEnd[i] = MaxOf(i);
                _stepStart[i] = MinOf(i);
                _stepStep[i] = 1;
            }

            // 默认每天 0 点：秒/分/时为指定 0，其余字段空选即不限
            _selected[FieldSecond].Add(0);
            _selected[FieldMinute].Add(0);
            _selected[FieldHour].Add(0);
            _rangeStart[FieldSecond] = 0;
            _rangeEnd[FieldSecond] = 59;
            _rangeStart[FieldMinute] = 0;
            _rangeEnd[FieldMinute] = 59;
            _rangeStart[FieldHour] = 0;
            _rangeEnd[FieldHour] = 23;

            _rangeStart[FieldDom] = 1;
            _rangeEnd[FieldDom] = 31;
            _rangeStart[FieldMonth] = 1;
            _rangeEnd[FieldMonth] = 12;
            _rangeStart[FieldDow] = 1;
            _rangeEnd[FieldDow] = 5;
            _rangeStart[FieldYear] = 1970;
            _rangeEnd[FieldYear] = 2099;
            _stepStep[FieldSecond] = 5;
            _stepStep[FieldMinute] = 5;
            _stepStep[FieldHour] = 1;
            _stepStep[FieldDom] = 2;
            _stepStep[FieldMonth] = 1;
            _stepStep[FieldDow] = 1;
            _stepStep[FieldYear] = 1;
        }

        private void BuildLayout()
        {
            var root = new Grid { Margin = new Thickness(ToolUi.Edge, 4, ToolUi.Edge, 2) };
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(33) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });

            var head = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 5, 0, 0)
            };
            var fieldLabel = ToolUi.MakeLabel("字段", muted: true, margin: new Thickness(0, 4, 10, 0));
            _tabs.SegmentClicked += OnTabClicked;
            _tabs.VerticalAlignment = VerticalAlignment.Top;
            head.Children.Add(fieldLabel);
            head.Children.Add(_tabs);
            Grid.SetRow(head, 0);
            root.Children.Add(head);

            _modesRow.Margin = new Thickness(0, 2, 0, 0);
            var modeLabel = ToolUi.MakeLabel("模式", muted: true, margin: new Thickness(0, 4, 10, 0));
            _modesRow.Children.Add(modeLabel);
            (int Mode, string Text)[] modeOptions =
            {
                (ModeList, "指定"),
                (ModeRange, "周期"),
                (ModeStep, "间隔"),
                (ModeSpecial, "特殊")
            };
            foreach (var (mode, text) in modeOptions)
            {
                var radio = ToolUi.MakeRadio(text);
                int captured = mode;
                radio.Checked += (_, _) => SetMode(captured);
                _modeRadios[mode] = radio;
                _modesRow.Children.Add(radio);
            }
            Grid.SetRow(_modesRow, 1);
            root.Children.Add(_modesRow);

            _options.Margin = new Thickness(0, 5, 0, 0);
            _options.VerticalAlignment = VerticalAlignment.Top;
            var optionsScroll = new ScrollViewer
            {
                Content = _options,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                CanContentScroll = false,
                Focusable = false
            };
            Grid.SetRow(optionsScroll, 2);
            root.Children.Add(optionsScroll);

            _gridHint = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                TextAlignment = TextAlignment.Left,
                Margin = new Thickness(4, 0, 0, 0),
                Visibility = Visibility.Collapsed
            };
            _gridHint.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _gridHint.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _gridHint.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            _gridHost.Children.Add(_gridHint);
            Grid.SetRow(_gridHost, 3);
            root.Children.Add(_gridHost);

            _preview = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0)
            };
            _preview.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _preview.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _preview.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeCaption");
            Grid.SetRow(_preview, 4);
            root.Children.Add(_preview);

            Content = root;
        }

        // ==================== 规范切换 ====================

        public void SetDialect(CronDialect dialect)
        {
            if (dialect == Dialect) return;
            Dialect = dialect;
            if (dialect == CronDialect.Quartz && BothDayFieldsSpecific())
                MakeUnrestricted(FieldDow);
            if (dialect == CronDialect.Standard)
            {
                if (_modes[FieldDom] == ModeSpecial) MakeUnrestricted(FieldDom);
                if (_modes[FieldDow] == ModeSpecial) MakeUnrestricted(FieldDow);
            }

            var visible = VisibleFields();
            if (!visible.Contains(_activeField)) _activeField = visible[0];
            RebuildTabs();
            RefreshFromState();
        }

        private bool BothDayFieldsSpecific() =>
            !IsUnrestricted(FieldDom) && !IsUnrestricted(FieldDow);

        /// <summary>示例按钮用：把表达式解析结果灌回生成器，让下方页签、模式和勾选项跟着示例走。</summary>
        public bool LoadExpression(string expression, CronDialect dialect)
        {
            var schedule = CronToolEngine.Parse(expression, dialect);
            if (!schedule.Success || schedule.Tokens.Length != 7) return false;

            Dialect = dialect;
            int[][] values =
            {
                schedule.Seconds,
                schedule.Minutes,
                schedule.Hours,
                schedule.DaysOfMonth,
                schedule.Months,
                schedule.DaysOfWeek,
                schedule.Years
            };

            _updating = true;
            try
            {
                for (int field = 0; field < 7; field++)
                {
                    _selected[field].Clear();
                    ApplyToken(field, schedule.Tokens[field], values[field], schedule);
                }
            }
            finally
            {
                _updating = false;
            }

            _activeField = ChooseDemoField(VisibleFields());
            RebuildTabs();
            RefreshFromState();
            return true;
        }

        private void ApplyToken(int field, string token, int[] values, CronSchedule schedule)
        {
            string t = (token ?? "").Trim();
            _modes[field] = ModeList;
            _selected[field].Clear();
            if (t.Length == 0 || t == "*" || t == "?") return;

            if (field == FieldDom && ApplyDomSpecial(schedule)) return;
            if (field == FieldDow && ApplyDowSpecial(schedule)) return;

            int slash = t.IndexOf('/');
            if (slash > 0 && slash == t.LastIndexOf('/'))
            {
                string startText = t.Substring(0, slash).Trim();
                string stepText = t.Substring(slash + 1).Trim();
                bool startOk;
                int start;
                if (startText == "*")
                {
                    start = MinOf(field);
                    startOk = true;
                }
                else
                {
                    startOk = int.TryParse(startText, out start);
                }

                if (startOk && int.TryParse(stepText, out int step) && step > 0)
                {
                    _modes[field] = ModeStep;
                    _stepStart[field] = Math.Clamp(start, MinOf(field), MaxOf(field));
                    _stepStep[field] = step;
                    return;
                }
            }

            if (t.IndexOf('-') > 0 && t.IndexOf(',') < 0 && slash < 0 && values.Length > 1)
            {
                int start = values.Min();
                int end = values.Max();
                if (values.Length == end - start + 1)
                {
                    _modes[field] = ModeRange;
                    _rangeStart[field] = start;
                    _rangeEnd[field] = end;
                    return;
                }
            }

            foreach (int value in values) _selected[field].Add(value);
        }

        private bool ApplyDomSpecial(CronSchedule schedule)
        {
            if (schedule.DomIsLast)
            {
                _modes[FieldDom] = ModeSpecial;
                _domSpecialKind = 0;
                return true;
            }
            if (schedule.DomLastOffset >= 0)
            {
                _modes[FieldDom] = ModeSpecial;
                _domSpecialKind = 1;
                _domSpecialN = schedule.DomLastOffset;
                return true;
            }
            if (schedule.DomIsLastWeekday)
            {
                _modes[FieldDom] = ModeSpecial;
                _domSpecialKind = 2;
                return true;
            }
            if (schedule.DomNearestWeekday >= 0)
            {
                _modes[FieldDom] = ModeSpecial;
                _domSpecialKind = 3;
                _domSpecialN = schedule.DomNearestWeekday;
                return true;
            }
            return false;
        }

        private bool ApplyDowSpecial(CronSchedule schedule)
        {
            if (schedule.DowLastWeekday >= 0)
            {
                _modes[FieldDow] = ModeSpecial;
                _dowSpecialKind = 0;
                _specialWeekday = schedule.DowLastWeekday;
                return true;
            }
            if (schedule.DowNthWeekday >= 0)
            {
                _modes[FieldDow] = ModeSpecial;
                _dowSpecialKind = 1;
                _specialWeekday = schedule.DowNthWeekday;
                _dowSpecialN = schedule.DowNth;
                return true;
            }
            return false;
        }

        private int ChooseDemoField(int[] visible)
        {
            foreach (int field in visible)
                if (_modes[field] == ModeRange || _modes[field] == ModeStep || _modes[field] == ModeSpecial)
                    return field;

            int lastSelected = -1;
            foreach (int field in visible)
                if (_modes[field] == ModeList && _selected[field].Count > 0)
                    lastSelected = field;
            return lastSelected >= 0 ? lastSelected : visible[0];
        }

        private int[] VisibleFields()
        {
            if (Dialect == CronDialect.Standard)
                return new[] { FieldMinute, FieldHour, FieldDom, FieldMonth, FieldDow };
            if (Dialect == CronDialect.Quartz)
                return new[] { FieldSecond, FieldMinute, FieldHour, FieldDom, FieldMonth, FieldDow, FieldYear };
            return new[] { FieldSecond, FieldMinute, FieldHour, FieldDom, FieldMonth, FieldDow };
        }

        private void RebuildTabs()
        {
            var visible = VisibleFields();
            _updating = true;
            _tabs.Items = visible.Select(f => FieldNames[f]).ToArray();
            _tabs.ActiveIndex = Math.Max(0, Array.IndexOf(visible, _activeField));
            _updating = false;
        }

        private void OnTabClicked(int index)
        {
            var visible = VisibleFields();
            if (index < 0 || index >= visible.Length) return;
            if (_activeField == visible[index])
            {
                _tabs.ActiveIndex = index;
                return;
            }
            _activeField = visible[index];
            _tabs.ActiveIndex = index;
            RefreshFromState();
        }

        // ==================== 模式与选项 ====================

        private void SetMode(int mode)
        {
            if (_updating) return;
            _modes[_activeField] = mode;

            if (Dialect == CronDialect.Quartz && IsDayField(_activeField) && !IsUnrestricted(_activeField))
                MakeUnrestricted(_activeField == FieldDom ? FieldDow : FieldDom);

            RefreshModeRadios();
            RefreshOptions();
            RefreshGrid();
            UpdatePreview();
            RaiseChanged();
        }

        private void RefreshFromState()
        {
            RefreshModeRadios();
            RefreshOptions();
            RefreshGrid();
            UpdatePreview();
        }

        private void RefreshModeRadios()
        {
            _updating = true;
            bool dayField = IsDayField(_activeField);
            if (_modeRadios[ModeSpecial] != null)
                _modeRadios[ModeSpecial]!.Visibility = dayField && Dialect != CronDialect.Standard
                    ? Visibility.Visible : Visibility.Collapsed;

            int shown = _modes[_activeField] == ModeAny ? ModeList : _modes[_activeField];
            for (int i = 1; i < _modeRadios.Length; i++)
                if (_modeRadios[i] != null) _modeRadios[i]!.IsChecked = i == shown;

            _updating = false;
        }

        private void RefreshOptions()
        {
            _updating = true;
            _options.Children.Clear();

            switch (_modes[_activeField])
            {
                case ModeRange:
                    AddOptionLabel("从");
                    AddNumber(_rangeStart[_activeField], MinOf(_activeField), MaxOf(_activeField), v =>
                    {
                        _rangeStart[_activeField] = v;
                        UpdatePreview();
                        RaiseChanged();
                    });
                    AddOptionLabel("到");
                    AddNumber(_rangeEnd[_activeField], MinOf(_activeField), MaxOf(_activeField), v =>
                    {
                        _rangeEnd[_activeField] = v;
                        UpdatePreview();
                        RaiseChanged();
                    });
                    AddOptionLabel(IsDayField(_activeField) && _activeField == FieldDow
                        ? "（星期用英文缩写表示）"
                        : "");
                    break;

                case ModeStep:
                    AddOptionLabel("从");
                    AddNumber(_stepStart[_activeField], MinOf(_activeField), MaxOf(_activeField), v =>
                    {
                        _stepStart[_activeField] = v;
                        UpdatePreview();
                        RaiseChanged();
                    });
                    AddOptionLabel("每");
                    AddNumber(_stepStep[_activeField], 1, Math.Max(1, MaxOf(_activeField)), v =>
                    {
                        _stepStep[_activeField] = v;
                        UpdatePreview();
                        RaiseChanged();
                    });
                    AddOptionLabel(_activeField == FieldYear ? "年执行一次" : "执行一次");
                    break;

                case ModeAny:
                case ModeList:
                    AddOptionLabel(GridHintText());
                    AddGridAction("全选", true);
                    AddGridAction("取消全选", false);
                    break;

                case ModeSpecial:
                    if (_activeField == FieldDom) BuildDomSpecial();
                    else BuildDowSpecial();
                    break;

                default:
                    AddOptionLabel(Dialect == CronDialect.Quartz && IsDayField(_activeField)
                        ? "这一列不限制，Quartz 会写 ?。"
                        : "这一字段不限制。");
                    break;
            }

            _updating = false;
        }

        private void BuildDomSpecial()
        {
            var kind = MakeCombo(new[]
            {
                "最后一天 (L)",
                "倒数第 n 天 (L-n)",
                "最后一个工作日 (LW)",
                "最接近 n 号的工作日 (nW)"
            }, 190);
            kind.SelectedIndex = _domSpecialKind;
            _options.Children.Add(kind);
            var nLabel = AddOptionLabel("n =");
            var nField = AddNumber(_domSpecialN, 1, 31, v =>
            {
                _domSpecialN = v;
                UpdatePreview();
                RaiseChanged();
            });
            bool needN = _domSpecialKind == 1 || _domSpecialKind == 3;
            nLabel.Visibility = needN ? Visibility.Visible : Visibility.Collapsed;
            nField.Visibility = needN ? Visibility.Visible : Visibility.Collapsed;
            nField.Placeholder = _domSpecialKind == 3 ? "号" : "天";
            kind.SelectionChanged += (_, _) =>
            {
                if (_updating || kind.SelectedIndex < 0) return;
                _domSpecialKind = Math.Max(0, kind.SelectedIndex);
                bool show = _domSpecialKind == 1 || _domSpecialKind == 3;
                nLabel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                nField.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                nField.Placeholder = _domSpecialKind == 3 ? "号" : "天";
                UpdatePreview();
                RaiseChanged();
            };
        }

        private void BuildDowSpecial()
        {
            var weekday = MakeCombo(WeekOrder.Select(v => DayLabels[v]).ToArray(), 90);
            weekday.SelectedIndex = Math.Max(0, Array.IndexOf(WeekOrder, _specialWeekday));
            var kind = MakeCombo(new[] { "最后一个 (dL)", "第 n 个 (d#n)" }, 150);
            kind.SelectedIndex = _dowSpecialKind;
            _options.Children.Add(weekday);
            _options.Children.Add(kind);
            var nLabel = AddOptionLabel("n =");
            var nField = AddNumber(_dowSpecialN, 1, 5, v =>
            {
                _dowSpecialN = v;
                UpdatePreview();
                RaiseChanged();
            });
            bool needN = _dowSpecialKind == 1;
            nLabel.Visibility = needN ? Visibility.Visible : Visibility.Collapsed;
            nField.Visibility = needN ? Visibility.Visible : Visibility.Collapsed;

            weekday.SelectionChanged += (_, _) =>
            {
                if (_updating || weekday.SelectedIndex < 0) return;
                _specialWeekday = WeekOrder[weekday.SelectedIndex];
                UpdatePreview();
                RaiseChanged();
            };
            kind.SelectionChanged += (_, _) =>
            {
                if (_updating || kind.SelectedIndex < 0) return;
                _dowSpecialKind = Math.Max(0, kind.SelectedIndex);
                bool show = _dowSpecialKind == 1;
                nLabel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                nField.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                UpdatePreview();
                RaiseChanged();
            };
        }

        private TextBlock AddOptionLabel(string text)
        {
            var label = ToolUi.MakeLabel(text, margin: new Thickness(0, 8, 8, 0));
            label.VerticalAlignment = VerticalAlignment.Top;
            _options.Children.Add(label);
            return label;
        }

        private void AddGridAction(string text, bool selectAll)
        {
            var button = ToolUi.MakeButton(text, primary: false, margin: new Thickness(0, 2, ToolUi.Gap, 0));
            button.Click += (_, _) => SetAllGridValues(selectAll);
            _options.Children.Add(button);
        }

        private string GridHintText() =>
            Dialect == CronDialect.Quartz && IsDayField(_activeField)
                ? "在下方勾选允许的取值；不勾选表示不限，日/周按 Quartz 规则使用 ?。"
                : "在下方勾选允许的取值；一个都不勾选时等同不限 (*)。";

        private bool IsListMode(int field) =>
            _modes[field] == ModeList || _modes[field] == ModeAny;

        private bool IsUnrestricted(int field) =>
            _modes[field] == ModeAny
            || (_modes[field] == ModeList && _selected[field].Count == 0);

        private void MakeUnrestricted(int field)
        {
            _modes[field] = ModeList;
            _selected[field].Clear();
            if (!_fieldChecks.TryGetValue(field, out var checks)) return;
            bool wasUpdating = _updating;
            _updating = true;
            try
            {
                foreach (var check in checks) check.IsChecked = false;
            }
            finally
            {
                _updating = wasUpdating;
            }
        }

        private void EnforceQuartzDayExclusive(int field)
        {
            if (Dialect != CronDialect.Quartz || !IsDayField(field) || IsUnrestricted(field)) return;
            int other = field == FieldDom ? FieldDow : FieldDom;
            if (!IsUnrestricted(other)) MakeUnrestricted(other);
        }

        private void SetAllGridValues(bool on)
        {
            if (!IsListMode(_activeField)) return;
            if (!_fieldChecks.TryGetValue(_activeField, out var checks)) return;
            _updating = true;
            try
            {
                if (on) _selected[_activeField].UnionWith(ValuesOf(_activeField));
                else _selected[_activeField].Clear();
                foreach (var check in checks) check.IsChecked = on;
            }
            finally
            {
                _updating = false;
            }
            EnforceQuartzDayExclusive(_activeField);
            UpdatePreview();
            RaiseChanged();
        }

        private ToolField AddNumber(int value, int min, int max, Action<int> apply)
        {
            var field = new ToolField
            {
                Width = 64,
                Height = ToolUi.RowH,
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Top,
                Placeholder = "数字"
            };
            field.Edit.Text = value.ToString();
            field.Edit.TextChanged += (_, _) =>
            {
                if (_updating) return;
                if (!int.TryParse(field.Edit.Text.Trim(), out int parsed)) return;
                parsed = Math.Clamp(parsed, min, max);
                apply(parsed);
            };
            field.Edit.LostKeyboardFocus += (_, _) =>
            {
                if (!int.TryParse(field.Edit.Text.Trim(), out int parsed)) parsed = value;
                parsed = Math.Clamp(parsed, min, max);
                if (field.Edit.Text != parsed.ToString()) field.Edit.Text = parsed.ToString();
                apply(parsed);
                UpdatePreview();
                RaiseChanged();
            };
            _options.Children.Add(field);
            return field;
        }

        private static ComboBox MakeCombo(string[] items, double width)
        {
            var combo = ToolUi.MakeCombo(width, new Thickness(0, 0, 10, 0), items);
            combo.VerticalAlignment = VerticalAlignment.Top;
            return combo;
        }

        // ==================== 取值网格 ====================

        private void RefreshGrid()
        {
            bool listMode = IsListMode(_activeField);
            _updating = true;
            try
            {
                if (!listMode)
                {
                    foreach (var grid in _fieldGrids.Values) grid.Visibility = Visibility.Collapsed;
                    _gridHint.Text = _modes[_activeField] == ModeSpecial
                        ? "特殊规则由上方选项生成，不使用取值网格。"
                        : "当前模式不使用取值网格。";
                    _gridHint.Visibility = Visibility.Visible;
                    return;
                }

                _gridHint.Visibility = Visibility.Collapsed;
                var shown = EnsureFieldGrid(_activeField);
                foreach (var pair in _fieldGrids)
                    pair.Value.Visibility = pair.Key == _activeField ? Visibility.Visible : Visibility.Collapsed;
                shown.Visibility = Visibility.Visible;
                var checks = _fieldChecks[_activeField];
                int i = 0;
                foreach (int value in ValuesOf(_activeField))
                {
                    checks[i].IsChecked = _selected[_activeField].Contains(value);
                    i++;
                }
                shown.ScrollToHome();
            }
            finally
            {
                _updating = false;
            }
        }

        private const int GridColumns = 10;

        private ScrollViewer EnsureFieldGrid(int field)
        {
            if (_fieldGrids.TryGetValue(field, out var existing)) return existing;

            var stack = new StackPanel { Orientation = Orientation.Vertical };
            var checks = new List<CheckBox>();
            var values = ValuesOf(field).ToList();
            int index = 0;
            StackPanel? row = null;
            foreach (int value in values)
            {
                int captured = value;
                if (index % GridColumns == 0)
                {
                    row = new StackPanel { Orientation = Orientation.Horizontal };
                    stack.Children.Add(row);
                }
                var check = new CheckBox
                {
                    Content = ValueLabel(field, value),
                    Margin = new Thickness(2, 3, 6, 3),
                    Tag = value,
                    IsChecked = _selected[field].Contains(value)
                };
                check.SetResourceReference(FrameworkElement.StyleProperty, "TkCheck");
                check.Checked += (_, _) => OnGridCheckChanged(field, check, captured);
                check.Unchecked += (_, _) => OnGridCheckChanged(field, check, captured);
                checks.Add(check);
                row!.Children.Add(check);
                index++;
            }

            NormalizeGridCells(checks);
            var scroll = new ScrollViewer
            {
                Content = stack,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(2),
                Background = System.Windows.Media.Brushes.Transparent
            };
            _fieldChecks[field] = checks;
            _fieldGrids[field] = scroll;
            _gridHost.Children.Add(scroll);
            return scroll;
        }

        private static void NormalizeGridCells(List<CheckBox> checks)
        {
            if (checks.Count == 0) return;
            double cellWidth = 0;
            double cellHeight = 0;
            foreach (var check in checks)
            {
                check.Width = double.NaN;
                check.Height = double.NaN;
                check.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                cellWidth = Math.Max(cellWidth, check.DesiredSize.Width);
                cellHeight = Math.Max(cellHeight, check.DesiredSize.Height);
            }
            foreach (var check in checks)
            {
                check.Width = cellWidth;
                check.Height = cellHeight;
            }
        }

        private void OnGridCheckChanged(int field, CheckBox check, int value)
        {
            if (_updating) return;
            if (check.IsChecked == true) _selected[field].Add(value);
            else _selected[field].Remove(value);
            EnforceQuartzDayExclusive(field);
            UpdatePreview();
            RaiseChanged();
        }

        private static IEnumerable<int> ValuesOf(int field)
        {
            if (field == FieldDow) return WeekOrder;
            if (field == FieldYear) return Enumerable.Range(1970, 130);
            return Enumerable.Range(MinOf(field), MaxOf(field) - MinOf(field) + 1);
        }

        private static string ValueLabel(int field, int value)
        {
            if (field == FieldDow) return DayLabels[value];
            if (field == FieldMonth) return value + " 月";
            if (field == FieldSecond || field == FieldMinute) return value.ToString("00");
            return value.ToString();
        }

        // ==================== 表达式生成 ====================

        private void UpdatePreview()
        {
            _preview.Text = "生成：" + BuildExpression() + "　（" + CronToolEngine.DialectName(Dialect) + "）";
        }

        private void RaiseChanged() => ExpressionChanged?.Invoke(this, EventArgs.Empty);

        private string BuildExpression()
        {
            var fields = VisibleFields();
            var parts = new List<string>();
            foreach (int field in fields)
            {
                if (field == FieldYear && IsUnrestricted(field)) continue;
                if (field == FieldDom && Dialect == CronDialect.Quartz)
                {
                    parts.Add(QuartzDomToken());
                    continue;
                }
                if (field == FieldDow && Dialect == CronDialect.Quartz)
                {
                    parts.Add(QuartzDowToken());
                    continue;
                }
                parts.Add(BuildField(field));
            }
            return string.Join(" ", parts);
        }

        private string QuartzDomToken()
        {
            bool domFree = IsUnrestricted(FieldDom);
            bool dowFree = IsUnrestricted(FieldDow);
            if (domFree && dowFree) return "*";
            return domFree ? "?" : BuildField(FieldDom);
        }

        private string QuartzDowToken()
        {
            bool domFree = IsUnrestricted(FieldDom);
            bool dowFree = IsUnrestricted(FieldDow);
            if (domFree && dowFree) return "?";
            return dowFree ? "?" : BuildField(FieldDow);
        }

        private string BuildField(int field)
        {
            switch (_modes[field])
            {
                case ModeRange:
                    int rangeStart = _rangeStart[field];
                    int rangeEnd = _rangeEnd[field];
                    if (rangeStart > rangeEnd) (rangeStart, rangeEnd) = (rangeEnd, rangeStart);
                    string startToken = ValueToken(field, rangeStart);
                    string endToken = ValueToken(field, rangeEnd);
                    return startToken == endToken ? startToken : startToken + "-" + endToken;

                case ModeStep:
                    int step = Math.Max(1, _stepStep[field]);
                    return ValueToken(field, _stepStart[field]) + "/" + step;

                case ModeList:
                    var values = _selected[field].OrderBy(v => v).ToArray();
                    if (values.Length == 0) return "*";
                    return FormatValueList(field, values);

                case ModeSpecial:
                    if (field == FieldDom) return DomSpecialToken();
                    if (field == FieldDow) return DowSpecialToken();
                    return "*";

                default:
                    return "*";
            }
        }

        private string DomSpecialToken()
        {
            switch (_domSpecialKind)
            {
                case 1: return "L-" + Math.Clamp(_domSpecialN, 1, 30);
                case 2: return "LW";
                case 3: return Math.Clamp(_domSpecialN, 1, 31) + "W";
                default: return "L";
            }
        }

        private string DowSpecialToken()
        {
            int raw = Dialect == CronDialect.Quartz ? _specialWeekday + 1 : _specialWeekday;
            if (_dowSpecialKind == 1)
                return raw + "#" + Math.Clamp(_dowSpecialN, 1, 5);
            return raw + "L";
        }

        private string FormatValueList(int field, int[] values)
        {
            var sb = new System.Text.StringBuilder();
            int i = 0;
            while (i < values.Length)
            {
                int start = i;
                while (i + 1 < values.Length && values[i + 1] == values[i] + 1) i++;
                int length = i - start + 1;
                if (sb.Length > 0) sb.Append(',');
                if (length >= 3)
                    sb.Append(ValueToken(field, values[start])).Append('-').Append(ValueToken(field, values[i]));
                else
                {
                    for (int j = start; j <= i; j++)
                    {
                        if (j > start) sb.Append(',');
                        sb.Append(ValueToken(field, values[j]));
                    }
                }
                i++;
            }
            return sb.ToString();
        }

        private static string ValueToken(int field, int value) =>
            field == FieldDow ? DayNames[value] : value.ToString();

        private static bool IsDayField(int field) => field == FieldDom || field == FieldDow;

        private static int MinOf(int field) => field switch
        {
            FieldMonth => 1,
            FieldDom => 1,
            FieldYear => 1970,
            _ => 0
        };

        private static int MaxOf(int field) => field switch
        {
            FieldSecond or FieldMinute => 59,
            FieldHour => 23,
            FieldDom => 31,
            FieldMonth => 12,
            FieldDow => 6,
            FieldYear => 2099,
            _ => 59
        };
    }
}
