using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 时间戳页（对齐 WinForms TimeToolPanel）：当前时间三种单位；秒/毫秒/纳秒分栏换算；
    /// 年月日时分秒全下拉选择的时间转时间戳；顶部当前时间每秒刷新且只在页签可见时跑计时器。
    /// </summary>
    internal sealed class TimeToolPanel : ToolPanelBase
    {
        private const double HeaderRowH = 24;
        private const double DataRowH = 32;
        private const double LiveSectionH = 64;
        private const double TimestampSectionH = 132;
        private const double DateTimeSectionH = 100;

        private readonly ToolField _secInput = MakeInput("如 1700000000");
        private readonly ToolField _msInput = MakeInput("如 1700000000123");
        private readonly ToolField _nsInput = MakeInput("如 1700000000123456789");
        private readonly ToolField _secResult = MakeReadOnlyField();
        private readonly ToolField _msResult = MakeReadOnlyField();
        private readonly ToolField _nsResult = MakeReadOnlyField();

        private readonly ComboBox _year = MakeCombo();
        private readonly ComboBox _month = MakeCombo();
        private readonly ComboBox _day = MakeCombo();
        private readonly ComboBox _hour = MakeTimeCombo();
        private readonly ComboBox _minute = MakeTimeCombo();
        private readonly ComboBox _second = MakeTimeCombo();
        private readonly ComboBox _dateUnit = MakeCombo();
        private readonly ToolField _dateResult = MakeReadOnlyField();
        private readonly Button _dateConvert;

        private readonly TextBlock _lblNow;
        private readonly ToolField _liveSec = MakeLiveField(120);
        private readonly ToolField _liveMs = MakeLiveField(150);
        private readonly ToolField _liveNs = MakeLiveField(200);

        private readonly TextBox _output = MakeEditor(readOnly: true);
        private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
        private bool _dateUpdating;

        internal TimeToolPanel()
        {
            System.Windows.Automation.AutomationProperties.SetAutomationId(_secInput.Edit, "timeSecInput");
            System.Windows.Automation.AutomationProperties.SetAutomationId(_msInput.Edit, "timeMsInput");
            System.Windows.Automation.AutomationProperties.SetAutomationId(_nsInput.Edit, "timeNsInput");
            System.Windows.Automation.AutomationProperties.SetAutomationId(_secResult.Edit, "timeSecResult");
            System.Windows.Automation.AutomationProperties.SetAutomationId(_msResult.Edit, "timeMsResult");
            System.Windows.Automation.AutomationProperties.SetAutomationId(_nsResult.Edit, "timeNsResult");
            System.Windows.Automation.AutomationProperties.SetAutomationId(_dateResult.Edit, "timeDateResult");
            System.Windows.Automation.AutomationProperties.SetAutomationId(_year, "timeYear");
            System.Windows.Automation.AutomationProperties.SetAutomationId(_month, "timeMonth");
            System.Windows.Automation.AutomationProperties.SetAutomationId(_day, "timeDay");
            System.Windows.Automation.AutomationProperties.SetAutomationId(_hour, "timeHour");
            System.Windows.Automation.AutomationProperties.SetAutomationId(_minute, "timeMinute");
            System.Windows.Automation.AutomationProperties.SetAutomationId(_second, "timeSecond");
            System.Windows.Automation.AutomationProperties.SetAutomationId(_dateUnit, "timeDateUnit");
            System.Windows.Automation.AutomationProperties.SetAutomationId(_output, "timeOutput");
            _dateConvert = new Button
            {
                Content = "转换",
                Width = ToolUi.FitWidth("转换"),
                Height = ToolUi.RowH,
                Margin = new Thickness(3),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center
            };
            _dateConvert.SetResourceReference(FrameworkElement.StyleProperty, "TkGhostButton");
            _dateConvert.Click += (_, _) => ConvertDate(reportErrors: true);

            AddButton("填入当前", (_, _) => FillNow(), primary: true);
            AddButton("复制详细结果", (_, _) => CopyToClipboard(_output.Text));

            var root = new Grid
            {
                Margin = new Thickness(ToolUi.Edge, ToolUi.RowPad, ToolUi.Edge, ToolUi.RowPad)
            };
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(LiveSectionH) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TimestampSectionH) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(DateTimeSectionH) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var nowSection = BuildNowSection(out _lblNow);
            Grid.SetRow(nowSection, 0);
            root.Children.Add(nowSection);
            var tsSection = BuildTimestampSection();
            Grid.SetRow(tsSection, 1);
            root.Children.Add(tsSection);
            var dateSection = BuildDateTimeSection();
            Grid.SetRow(dateSection, 2);
            root.Children.Add(dateSection);
            var reportSection = BuildReportSection();
            Grid.SetRow(reportSection, 3);
            root.Children.Add(reportSection);

            FinishChrome(root);

            InitDateInputs();

            _clock.Tick += (_, _) => UpdateNowLabel();
            IsVisibleChanged += (_, _) => UpdateClock();
            Unloaded += (_, _) => _clock.Stop();

            _output.Text = "上方按单位分栏换算时间戳；下方可选择年月日和时间，再转成秒 / 毫秒 / 纳秒时间戳。"
                         + Environment.NewLine + "当前时间每秒刷新；纳秒按 .NET tick 精度显示到 100ns。";
            SetStatus("秒 / 毫秒 / 纳秒分栏换算；具体时间可选择年月日。");
            UpdateNowLabel();
        }

        // ==================== 布局 ====================

        private static Grid NewGrid(int columns, int rows)
        {
            var grid = new Grid { Margin = new Thickness(0) };
            for (int i = 0; i < columns; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < rows; i++) grid.RowDefinitions.Add(new RowDefinition());
            return grid;
        }

        private Grid BuildNowSection(out TextBlock lblNow)
        {
            var section = new Grid();
            section.RowDefinitions.Add(new RowDefinition { Height = new GridLength(HeaderRowH) });
            section.RowDefinitions.Add(new RowDefinition { Height = new GridLength(DataRowH) });

            var now = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(3, 0, 3, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            now.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.FontMono");
            now.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSizeMono");
            now.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            lblNow = now;
            Grid.SetRow(now, 0);
            section.Children.Add(now);

            var units = new StackPanel { Orientation = Orientation.Horizontal };
            units.Children.Add(MakeLiveLabel("秒"));
            units.Children.Add(_liveSec);
            units.Children.Add(MakeLiveLabel("毫秒"));
            units.Children.Add(_liveMs);
            units.Children.Add(MakeLiveLabel("纳秒"));
            units.Children.Add(_liveNs);
            Grid.SetRow(units, 1);
            section.Children.Add(units);
            return section;
        }

        private Grid BuildTimestampSection()
        {
            var table = NewGrid(4, 4);
            table.ColumnDefinitions[0] = new ColumnDefinition { Width = new GridLength(52) };
            table.ColumnDefinitions[1] = new ColumnDefinition { Width = new GridLength(260) };
            table.ColumnDefinitions[2] = new ColumnDefinition { Width = new GridLength(82) };
            table.ColumnDefinitions[3] = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
            table.RowDefinitions[0] = new RowDefinition { Height = new GridLength(HeaderRowH) };
            for (int i = 1; i < 4; i++) table.RowDefinitions[i] = new RowDefinition { Height = new GridLength(DataRowH) };

            var header = ToolUi.MakeLabel("时间戳 → 时间", bold: true, margin: new Thickness(3, 3, 3, 3));
            Grid.SetRow(header, 0);
            Grid.SetColumnSpan(header, 4);
            table.Children.Add(header);

            AddTimestampRow(table, 1, "秒", _secInput, _secResult, TimeUnit.Seconds);
            AddTimestampRow(table, 2, "毫秒", _msInput, _msResult, TimeUnit.Milliseconds);
            AddTimestampRow(table, 3, "纳秒", _nsInput, _nsResult, TimeUnit.Nanoseconds);
            return table;
        }

        private void AddTimestampRow(Grid table, int row, string label,
            ToolField input, ToolField result, TimeUnit unit)
        {
            var lbl = ToolUi.MakeLabel(label, margin: new Thickness(3, 7, 3, 3));
            Grid.SetRow(lbl, row);
            Grid.SetColumn(lbl, 0);
            table.Children.Add(lbl);

            input.Margin = new Thickness(3);
            input.Height = ToolUi.RowH;
            input.VerticalAlignment = VerticalAlignment.Center;
            input.HorizontalAlignment = HorizontalAlignment.Stretch;
            Grid.SetRow(input, row);
            Grid.SetColumn(input, 1);
            table.Children.Add(input);

            var button = new Button
            {
                Content = "转换",
                Width = ToolUi.FitWidth("转换"),
                Height = ToolUi.RowH,
                Margin = new Thickness(3),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center
            };
            button.SetResourceReference(FrameworkElement.StyleProperty, "TkGhostButton");
            button.Click += (_, _) => ConvertTimestamp(unit, input, result);
            Grid.SetRow(button, row);
            Grid.SetColumn(button, 2);
            table.Children.Add(button);

            result.Margin = new Thickness(3);
            result.Height = ToolUi.RowH;
            result.VerticalAlignment = VerticalAlignment.Center;
            result.HorizontalAlignment = HorizontalAlignment.Stretch;
            Grid.SetRow(result, row);
            Grid.SetColumn(result, 3);
            table.Children.Add(result);
        }

        private Grid BuildDateTimeSection()
        {
            var section = new Grid();
            section.RowDefinitions.Add(new RowDefinition { Height = new GridLength(HeaderRowH) });
            section.RowDefinitions.Add(new RowDefinition { Height = new GridLength(DataRowH) });
            section.RowDefinitions.Add(new RowDefinition { Height = new GridLength(DataRowH) });

            var header = ToolUi.MakeLabel("具体时间 → 时间戳", bold: true, margin: new Thickness(3, 3, 3, 3));
            Grid.SetRow(header, 0);
            section.Children.Add(header);

            var dateRow = NewDateTimeGrid();
            AddCell(dateRow, ToolUi.MakeLabel("时间", margin: new Thickness(3, 7, 3, 3)), 0, 0);
            AddCell(dateRow, _year, 1, 0);
            AddCell(dateRow, MakeTinyLabel("年"), 2, 0);
            AddCell(dateRow, _month, 3, 0);
            AddCell(dateRow, MakeTinyLabel("月"), 4, 0);
            AddCell(dateRow, _day, 5, 0);
            AddCell(dateRow, MakeTinyLabel("日"), 6, 0);
            AddCell(dateRow, _hour, 7, 0);
            AddCell(dateRow, MakeTinyLabel("时"), 8, 0);
            AddCell(dateRow, _minute, 9, 0);
            AddCell(dateRow, MakeTinyLabel("分"), 10, 0);
            AddCell(dateRow, _second, 11, 0);
            AddCell(dateRow, MakeTinyLabel("秒"), 12, 0);
            Grid.SetRow(dateRow, 1);
            section.Children.Add(dateRow);

            var outputRow = NewDateTimeGrid();
            AddCell(outputRow, ToolUi.MakeLabel("输出", margin: new Thickness(3, 7, 3, 3)), 0, 0);
            AddCell(outputRow, _dateUnit, 1, 0);
            AddCell(outputRow, _dateConvert, 3, 0);
            Grid.SetColumnSpan(_dateConvert, 2);
            _dateResult.Height = ToolUi.RowH;
            _dateResult.Margin = new Thickness(3);
            _dateResult.VerticalAlignment = VerticalAlignment.Center;
            _dateResult.HorizontalAlignment = HorizontalAlignment.Stretch;
            AddCell(outputRow, _dateResult, 5, 0);
            Grid.SetColumnSpan(_dateResult, 9);
            Grid.SetRow(outputRow, 2);
            section.Children.Add(outputRow);
            return section;
        }

        private static void AddCell(Grid grid, UIElement el, int col, int row)
        {
            Grid.SetColumn(el, col);
            Grid.SetRow(el, row);
            grid.Children.Add(el);
        }

        private static Grid NewDateTimeGrid()
        {
            var grid = new Grid();
            double[] widths = { 40, 90, 16, 60, 16, 60, 16, 60, 16, 60, 16, 60, 16 };
            foreach (double width in widths)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(DataRowH) });
            return grid;
        }

        private Grid BuildReportSection()
        {
            var section = new Grid();
            section.RowDefinitions.Add(new RowDefinition { Height = new GridLength(HeaderRowH) });
            section.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var header = ToolUi.MakeLabel("详细结果（UTC / 本地 / 秒 · 毫秒 · 纳秒）", bold: true,
                margin: new Thickness(3, 3, 3, 3));
            Grid.SetRow(header, 0);
            section.Children.Add(header);
            var border = ToolUi.Bordered(_output, new Thickness(3, 0, 3, 0));
            Grid.SetRow(border, 1);
            section.Children.Add(border);
            return section;
        }

        private static TextBlock MakeTinyLabel(string text)
        {
            var tb = new TextBlock
            {
                Text = text,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0)
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            tb.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            tb.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            return tb;
        }

        private static TextBlock MakeLiveLabel(string text)
        {
            var tb = new TextBlock
            {
                Text = text,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 4, 0)
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            tb.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            tb.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            return tb;
        }

        // ==================== 初始化 ====================

        private void InitDateInputs()
        {
            for (int year = 1900; year <= 2100; year++) _year.Items.Add(year);
            for (int month = 1; month <= 12; month++)
                _month.Items.Add(month.ToString("D2", CultureInfo.InvariantCulture));
            for (int hour = 0; hour <= 23; hour++)
                _hour.Items.Add(hour.ToString("D2", CultureInfo.InvariantCulture));
            for (int value = 0; value <= 59; value++)
            {
                string text = value.ToString("D2", CultureInfo.InvariantCulture);
                _minute.Items.Add(text);
                _second.Items.Add(text);
            }
            _dateUnit.Items.Add("秒");
            _dateUnit.Items.Add("毫秒");
            _dateUnit.Items.Add("纳秒");
            _dateUnit.SelectedIndex = 0;
            _year.MaxDropDownHeight = 260;
            _hour.MaxDropDownHeight = _minute.MaxDropDownHeight = _second.MaxDropDownHeight = 240;

            FillDateSelectors(DateTimeOffset.Now);

            _year.SelectionChanged += (_, _) =>
            {
                UpdateDayOptions();
                ConvertDate(reportErrors: false);
            };
            _month.SelectionChanged += (_, _) =>
            {
                UpdateDayOptions();
                ConvertDate(reportErrors: false);
            };
            _day.SelectionChanged += (_, _) => ConvertDate(reportErrors: false);
            _hour.SelectionChanged += (_, _) => ConvertDate(reportErrors: false);
            _minute.SelectionChanged += (_, _) => ConvertDate(reportErrors: false);
            _second.SelectionChanged += (_, _) => ConvertDate(reportErrors: false);
            _dateUnit.SelectionChanged += (_, _) => ConvertDate(reportErrors: false);

            WireTimestamp(_secInput, _secResult, TimeUnit.Seconds);
            WireTimestamp(_msInput, _msResult, TimeUnit.Milliseconds);
            WireTimestamp(_nsInput, _nsResult, TimeUnit.Nanoseconds);
        }

        private void WireTimestamp(ToolField input, ToolField result, TimeUnit unit)
        {
            input.Edit.TextChanged += (_, _) =>
            {
                input.Edit.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
                result.Edit.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
                result.Edit.Text = "";
            };
            input.Edit.PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                ConvertTimestamp(unit, input, result);
            };
        }

        private void FillDateSelectors(DateTimeOffset now)
        {
            bool previous = _dateUpdating;
            _dateUpdating = true;
            try
            {
                int year = Math.Clamp(now.Year, 1900, 2100);
                int index = _year.Items.IndexOf(year);
                _year.SelectedIndex = index >= 0 ? index : 0;
                _month.SelectedIndex = now.Month - 1;
                UpdateDayOptions();
                _day.SelectedIndex = Math.Clamp(now.Day, 1, _day.Items.Count) - 1;
                _hour.SelectedIndex = now.Hour;
                _minute.SelectedIndex = now.Minute;
                _second.SelectedIndex = now.Second;
            }
            finally
            {
                _dateUpdating = previous;
            }
        }

        private void UpdateDayOptions()
        {
            int year = SelectedYear();
            int month = Math.Clamp(_month.SelectedIndex + 1, 1, 12);
            int maxDay = DateTime.DaysInMonth(year, month);
            int selected = _day.SelectedIndex >= 0 ? _day.SelectedIndex + 1 : DateTime.Now.Day;

            bool previous = _dateUpdating;
            _dateUpdating = true;
            try
            {
                _day.Items.Clear();
                for (int day = 1; day <= maxDay; day++)
                    _day.Items.Add(day.ToString("D2", CultureInfo.InvariantCulture));
                _day.SelectedIndex = Math.Clamp(selected, 1, maxDay) - 1;
            }
            finally
            {
                _dateUpdating = previous;
            }
        }

        // ==================== 当前时间 ====================

        private void UpdateClock()
        {
            if (IsVisible)
            {
                if (!_clock.IsEnabled) _clock.Start();
                UpdateNowLabel();
            }
            else if (_clock.IsEnabled)
            {
                _clock.Stop();
            }
        }

        private void UpdateNowLabel()
        {
            var now = DateTimeOffset.Now;
            _lblNow.Text = "当前本地时间  "
                + now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                + "  (UTC" + ToolUi.FormatOffset(now.Offset) + ")";

            _liveSec.Edit.Text = now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            _liveMs.Edit.Text = now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
            _liveNs.Edit.Text = TimeToolEngine.TryToUnixTime(now, TimeUnit.Nanoseconds, out long ns, out _)
                ? ns.ToString(CultureInfo.InvariantCulture)
                : "超出范围";
        }

        private void FillNow()
        {
            var now = DateTimeOffset.Now;
            _secInput.Edit.Text = now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            _msInput.Edit.Text = now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
            _nsInput.Edit.Text = TimeToolEngine.TryToUnixTime(now, TimeUnit.Nanoseconds, out long ns, out _)
                ? ns.ToString(CultureInfo.InvariantCulture)
                : "";

            FillDateSelectors(now);
            _dateResult.Edit.Text = "";
            _dateResult.Edit.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
            _output.Text = "已填入当前时间。时间戳各栏和下方的时间可以分别点击「转换」。";
            UpdateNowLabel();
            SetStatus("已填入当前时间；秒 / 毫秒 / 纳秒和年月日时间都可单独转换。");
        }

        // ==================== 换算 ====================

        private void ConvertTimestamp(TimeUnit unit, ToolField input, ToolField result)
        {
            var converted = TimeToolEngine.Convert(input.Edit.Text, unit);
            if (!converted.Success)
            {
                input.Edit.SetResourceReference(Control.ForegroundProperty, "Tk.DangerFg");
                result.Edit.Text = "转换失败";
                result.Edit.SetResourceReference(Control.ForegroundProperty, "Tk.DangerFg");
                SetStatus(converted.Error ?? "时间戳转换失败", error: true);
                return;
            }

            input.Edit.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
            result.Edit.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
            var local = converted.Value.ToLocalTime();
            string format = unit == TimeUnit.Nanoseconds
                ? "yyyy-MM-dd HH:mm:ss.fffffff"
                : "yyyy-MM-dd HH:mm:ss.fff";
            result.Edit.Text = local.ToString(format, CultureInfo.InvariantCulture)
                             + "  (UTC" + ToolUi.FormatOffset(local.Offset) + ")";
            _output.Text = converted.Report;
            SetStatus("已换算 · " + converted.InputKind);
        }

        private void ConvertDate(bool reportErrors)
        {
            if (_dateUpdating) return;

            if (!TryGetDateTime(out DateTime local, out string error))
            {
                _dateResult.Edit.Text = "";
                _dateResult.Edit.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
                if (reportErrors) SetStatus(error, error: true);
                return;
            }

            var value = new DateTimeOffset(local);
            TimeUnit unit = SelectedDateUnit();
            if (!TimeToolEngine.TryToUnixTime(value, unit, out long timestamp, out string? unitError))
            {
                _dateResult.Edit.Text = "超出范围";
                _dateResult.Edit.SetResourceReference(Control.ForegroundProperty, "Tk.DangerFg");
                if (reportErrors) SetStatus(unitError ?? "时间戳超出范围", error: true);
                return;
            }

            _dateResult.Edit.SetResourceReference(Control.ForegroundProperty, "Tk.Text");
            _dateResult.Edit.Text = timestamp.ToString(CultureInfo.InvariantCulture);
            _output.Text = TimeToolEngine.Describe(value, "指定时间（本地）").Report;
            SetStatus("已换算 · 指定时间 → " + TimeToolEngine.UnitName(unit) + "时间戳 " + timestamp);
        }

        private bool TryGetDateTime(out DateTime value, out string error)
        {
            value = default;
            if (_year.SelectedItem is not int year)
            {
                error = "请选择年份";
                return false;
            }

            int month = _month.SelectedIndex + 1;
            int day = _day.SelectedIndex + 1;
            if (month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
            {
                error = "请选择有效的年月日";
                return false;
            }

            if (_hour.SelectedIndex < 0 || _minute.SelectedIndex < 0 || _second.SelectedIndex < 0)
            {
                error = "请选择时、分、秒";
                return false;
            }

            value = new DateTime(year, month, day,
                _hour.SelectedIndex, _minute.SelectedIndex, _second.SelectedIndex, DateTimeKind.Local);
            error = "";
            return true;
        }

        private int SelectedYear() => _year.SelectedItem is int year ? year : DateTime.Now.Year;

        private TimeUnit SelectedDateUnit() => _dateUnit.SelectedIndex switch
        {
            1 => TimeUnit.Milliseconds,
            2 => TimeUnit.Nanoseconds,
            _ => TimeUnit.Seconds
        };

        // ==================== 控件工厂 ====================

        private static ToolField MakeInput(string placeholder)
        {
            return new ToolField
            {
                Margin = new Thickness(3),
                Placeholder = placeholder,
                Height = ToolUi.RowH,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
        }

        private static ToolField MakeReadOnlyField()
        {
            var field = MakeInput("");
            field.Edit.IsReadOnly = true;
            field.Edit.IsTabStop = false;
            return field;
        }

        private static ComboBox MakeTimeCombo()
        {
            var combo = MakeCombo();
            combo.MaxDropDownHeight = 240;
            return combo;
        }

        private static ToolField MakeLiveField(double width)
        {
            var field = new ToolField
            {
                Width = width,
                Height = ToolUi.RowH,
                Margin = new Thickness(0, 3, 0, 3)
            };
            field.Edit.IsReadOnly = true;
            field.Edit.IsTabStop = false;
            field.Edit.TextAlignment = TextAlignment.Center;
            return field;
        }

        private static ComboBox MakeCombo()
        {
            var combo = new ComboBox
            {
                Height = ToolUi.RowH,
                MinHeight = ToolUi.RowH,
                Margin = new Thickness(3),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            combo.SetResourceReference(FrameworkElement.StyleProperty, "TkCombo");
            return combo;
        }
    }
}
