using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 把 CSV / Excel 文件导入到指定表：选文件 → 自动按列名匹配目标列 → 预览前若干行 →
    /// 以「仅追加（INSERT）」方式分批写入，整个导入落在同一个手动事务里，失败或取消整体回滚。
    /// 不做 UPDATE/REPLACE，不清空目标表；只读连接与已有未提交事务都会被拦下。
    /// </summary>
    internal sealed class DbImportDialog : Window
    {
        private const int MaxImportRows = 200_000;
        private const int PreviewRows = 20;
        private const int MaxLogChars = 200_000;
        private const string SkipItem = "（不导入）";

        private readonly DbMysqlSession _session;
        private readonly DbSessionGate _gate;
        private readonly string _database;
        private readonly string _table;

        private readonly TextBlock _lblTarget;
        private readonly TextBlock _lblFile;
        private readonly Button _btnBrowse;
        private readonly CheckBox _chkHeader;
        private readonly CheckBox _chkNull;
        private readonly CheckBox _chkTruncate;
        private readonly StackPanel _mapPanel;
        private readonly TextBox _log;
        private readonly TextBlock _lblStatus;
        private readonly Button _btnStart;
        private readonly Button _btnCancel;
        private readonly Button _btnClose;
        private readonly StringBuilder _logBuffer = new();

        private readonly List<ComboBox> _combos = new();
        private List<string[]> _rows = new();
        private List<DbColumnInfo> _columns = new();
        private string _path = "";
        private CancellationTokenSource? _cts;
        private bool _running;

        private DbImportDialog(DbMysqlSession session, DbSessionGate gate, string database, string table)
        {
            _session = session;
            _gate = gate;
            _database = database;
            _table = table;

            Title = "导入数据";
            Width = 880;
            Height = 620;
            MinWidth = 600;
            MinHeight = 420;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            SetResourceReference(StyleProperty, "TkWindow");
            AppBackground.AttachWindow(this);

            var root = new DockPanel { LastChildFill = true };

            // 底部按钮条
            var bar = new Border
            {
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(14, 8, 14, 8)
            };
            bar.SetResourceReference(Border.BackgroundProperty, "Tk.Chrome");
            bar.SetResourceReference(Border.BorderBrushProperty, "Tk.Divider");
            var barGrid = new Grid();
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _lblStatus = new TextBlock
            {
                Text = "请选择 CSV 或 Excel 文件",
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 12, 0)
            };
            _lblStatus.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblStatus.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblStatus.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            Grid.SetColumn(_lblStatus, 0);
            barGrid.Children.Add(_lblStatus);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            _btnCancel = DialogUi.Btn("取消导入");
            _btnCancel.MinWidth = 88;
            _btnCancel.Margin = new Thickness(0, 0, 8, 0);
            _btnCancel.IsEnabled = false;
            AutomationProperties.SetAutomationId(_btnCancel, "dbImportCancel");
            _btnCancel.Click += (_, _) => { try { _cts?.Cancel(); } catch { } };
            buttons.Children.Add(_btnCancel);

            _btnClose = DialogUi.Btn("关闭");
            _btnClose.MinWidth = 76;
            _btnClose.Margin = new Thickness(0, 0, 8, 0);
            _btnClose.IsCancel = true;
            _btnClose.Click += (_, _) => Close();
            buttons.Children.Add(_btnClose);

            _btnStart = DialogUi.Btn("开始导入", primary: true);
            _btnStart.MinWidth = 96;
            _btnStart.IsDefault = true;
            _btnStart.IsEnabled = false;
            AutomationProperties.SetAutomationId(_btnStart, "dbImportStart");
            _btnStart.Click += (_, _) => _ = RunAsync();
            buttons.Children.Add(_btnStart);

            Grid.SetColumn(buttons, 1);
            barGrid.Children.Add(buttons);
            bar.Child = barGrid;
            DockPanel.SetDock(bar, Dock.Bottom);
            root.Children.Add(bar);

            // 顶部：目标表 + 文件 + 选项
            var top = new Border { Padding = new Thickness(12, 10, 12, 6) };
            var topPanel = new StackPanel { Orientation = Orientation.Vertical };

            _lblTarget = new TextBlock
            {
                Text = TargetText(),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            _lblTarget.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            _lblTarget.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblTarget.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            topPanel.Children.Add(_lblTarget);

            var fileRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 6, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            _lblFile = new TextBlock
            {
                Text = "文件：未选择",
                Width = 620,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "支持 .csv / .xlsx / .xls"
            };
            _lblFile.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblFile.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblFile.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            fileRow.Children.Add(_lblFile);

            _btnBrowse = DialogUi.Btn("选择文件…");
            _btnBrowse.MinWidth = 96;
            AutomationProperties.SetAutomationId(_btnBrowse, "dbImportBrowse");
            _btnBrowse.Click += (_, _) => _ = PickFileAsync();
            fileRow.Children.Add(_btnBrowse);
            topPanel.Children.Add(fileRow);

            var options = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 6, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            _chkHeader = ToolUi.MakeCheckBox("首行为表头");
            _chkHeader.IsChecked = true;
            AutomationProperties.SetAutomationId(_chkHeader, "dbImportHeader");
            _chkHeader.Checked += (_, _) => RebuildMapping();
            _chkHeader.Unchecked += (_, _) => RebuildMapping();
            options.Children.Add(_chkHeader);

            _chkNull = ToolUi.MakeCheckBox("空单元格写入 NULL");
            _chkNull.IsChecked = true;
            _chkNull.Margin = new Thickness(12, 0, 0, 0);
            AutomationProperties.SetAutomationId(_chkNull, "dbImportNull");
            options.Children.Add(_chkNull);

            _chkTruncate = ToolUi.MakeCheckBox("导入前清空目标表（TRUNCATE）");
            _chkTruncate.IsChecked = false;
            _chkTruncate.Margin = new Thickness(12, 0, 0, 0);
            _chkTruncate.ToolTip = "勾选后开始导入前会二次确认；TRUNCATE 是 DDL，MySQL 会隐式提交，执行后无法回滚";
            AutomationProperties.SetAutomationId(_chkTruncate, "dbImportTruncate");
            _chkTruncate.Checked += (_, _) => _lblTarget.Text = TargetText();
            _chkTruncate.Unchecked += (_, _) => _lblTarget.Text = TargetText();
            options.Children.Add(_chkTruncate);
            topPanel.Children.Add(options);

            top.Child = topPanel;
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);

            // 中部：列映射 + 预览/日志
            var center = new Grid { Margin = new Thickness(12, 0, 12, 12) };
            center.RowDefinitions.Add(new RowDefinition { Height = new GridLength(200) });
            center.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            _mapPanel = new StackPanel { Orientation = Orientation.Vertical };
            var mapScroll = new ScrollViewer
            {
                Content = _mapPanel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Margin = new Thickness(0, 0, 0, 8)
            };
            Grid.SetRow(mapScroll, 0);
            center.Children.Add(mapScroll);

            _log = ToolUi.MakeEditor(readOnly: true);
            _log.TextWrapping = TextWrapping.NoWrap;
            _log.SetResourceReference(Control.FontFamilyProperty, "Tk.FontMono");
            _log.SetResourceReference(Control.FontSizeProperty, "Tk.FontSizeMono");
            AutomationProperties.SetAutomationId(_log, "dbImportLog");
            var logHost = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Theme.P.Radius),
                Child = _log
            };
            logHost.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
            logHost.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            Grid.SetRow(logHost, 1);
            center.Children.Add(logHost);

            root.Children.Add(center);
            Content = root;

            Closed += (_, _) => { try { _cts?.Cancel(); } catch { } };
            Loaded += (_, _) => _ = LoadColumnsAsync();
        }

        /// <summary>导入成功写入的行数；取消或失败返回 0。</summary>
        public long InsertedRows { get; private set; }

        private async Task LoadColumnsAsync()
        {
            try
            {
                _columns = await _gate.RunAsync(c => _session.GetColumnsAsync(_database, _table, c),
                    CancellationToken.None);
                if (_columns.Count == 0)
                {
                    SetStatus("读不到目标表的列信息，无法导入", true);
                    return;
                }
                RebuildMapping();
            }
            catch (Exception ex)
            {
                SetStatus("读取表结构失败：" + FirstLine(ex.Message), true);
            }
        }

        private async Task PickFileAsync()
        {
            if (_running) return;
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择要导入的表格文件",
                Filter = "表格文件 (*.csv;*.xlsx;*.xls)|*.csv;*.xlsx;*.xls|所有文件 (*.*)|*.*"
            };
            if (dialog.ShowDialog(this) != true) return;
            await LoadFileAsync(dialog.FileName);
        }

        /// <summary>读取指定文件并重建列映射与预览（选文件与自动化验收共用同一入口）。</summary>
        internal async Task LoadFileAsync(string path)
        {
            if (_running) return;
            _path = path ?? "";
            _lblFile.Text = "文件：" + _path;
            _lblFile.ToolTip = _path;
            SetStatus("正在读取文件…");
            try
            {
                var rows = await Task.Run(() => SimpleTableReader.ReadRows(_path));
                _rows = rows;
                RebuildMapping();
            }
            catch (Exception ex)
            {
                _rows = new List<string[]>();
                _combos.Clear();
                _mapPanel.Children.Clear();
                SetStatus("读取文件失败：" + FirstLine(ex.Message), true);
            }
        }

        /// <summary>按当前表头设置重建「源列 → 目标列」映射行，并刷新预览。</summary>
        private void RebuildMapping()
        {
            _combos.Clear();
            _mapPanel.Children.Clear();
            if (_rows.Count == 0 || _columns.Count == 0)
            {
                UpdateButtons();
                ShowPreview();
                return;
            }

            bool header = _chkHeader.IsChecked == true;
            string[] first = _rows[0];
            int sourceCount = _rows.Take(Math.Min(_rows.Count, 200)).Max(r => r.Length);
            sourceCount = Math.Max(sourceCount, first.Length);

            var title = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            title.Children.Add(MakeCell("源列", 200, muted: true));
            title.Children.Add(MakeCell("导入到", 220, muted: true));
            title.Children.Add(MakeCell("首行示例", 380, muted: true));
            _mapPanel.Children.Add(title);

            for (int i = 0; i < sourceCount; i++)
            {
                string name = header && i < first.Length && first[i].Length > 0 ? first[i] : "列" + (i + 1);
                var row = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Margin = new Thickness(0, 0, 0, 3),
                    VerticalAlignment = VerticalAlignment.Center
                };
                row.Children.Add(MakeCell(name, 200, muted: false));

                var items = new List<string> { SkipItem };
                items.AddRange(_columns.Select(c => c.Name));
                var combo = ToolUi.MakeCombo(220, new Thickness(0, 0, 8, 0), items);
                combo.SelectedIndex = MatchColumnIndex(name, header, i);
                AutomationProperties.SetAutomationId(combo, "dbImportMap" + i);
                _combos.Add(combo);
                row.Children.Add(combo);

                string sample = i < first.Length ? first[i] : "";
                row.Children.Add(MakeCell(sample, 380, muted: true));
                _mapPanel.Children.Add(row);
            }

            int dataRows = DataRowCount;
            if (dataRows > MaxImportRows)
            {
                SetStatus($"数据行 {dataRows.ToString("N0", CultureInfo.InvariantCulture)} 超过上限 " +
                          $"{MaxImportRows.ToString("N0", CultureInfo.InvariantCulture)}，请先拆分文件", true);
            }
            else
            {
                SetStatus(dataRows > 0
                    ? $"共 {dataRows.ToString("N0", CultureInfo.InvariantCulture)} 行待导入，确认映射后点“开始导入”"
                    : "文件里没有数据行", dataRows == 0);
            }
            UpdateButtons();
            ShowPreview();
        }

        /// <summary>列名相同（忽略大小写）就自动选中；没有表头时按位置顺序对应，超出目标列数的源列不导入。</summary>
        private int MatchColumnIndex(string sourceName, bool header, int sourceIndex)
        {
            if (!header) return sourceIndex < _columns.Count ? sourceIndex + 1 : 0;
            for (int i = 0; i < _columns.Count; i++)
                if (string.Equals(_columns[i].Name, sourceName, StringComparison.OrdinalIgnoreCase))
                    return i + 1;
            return 0;
        }

        private static TextBlock MakeCell(string text, double width, bool muted)
        {
            var tb = new TextBlock
            {
                Text = text,
                Width = width,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = text
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, muted ? "Tk.Muted" : "Tk.Text");
            tb.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            tb.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            return tb;
        }

        private void ShowPreview()
        {
            _logBuffer.Clear();
            if (_rows.Count == 0)
            {
                _log.Text = "";
                return;
            }
            bool header = _chkHeader.IsChecked == true;
            int start = header ? 1 : 0;
            _logBuffer.Append("预览前 ").Append(Math.Min(PreviewRows, Math.Max(0, _rows.Count - start)))
                .Append(" 行（按源列顺序，尚未套用映射）：\n");
            for (int r = start; r < _rows.Count && r < start + PreviewRows; r++)
            {
                _logBuffer.Append(r - start + 1).Append(". ");
                _logBuffer.Append(string.Join(" | ", _rows[r]));
                _logBuffer.Append('\n');
            }
            _log.Text = _logBuffer.ToString();
        }

        private void AppendLog(string line)
        {
            _logBuffer.Append(line).Append('\n');
            if (_logBuffer.Length > MaxLogChars)
                _logBuffer.Remove(0, _logBuffer.Length - MaxLogChars / 2);
            _log.Text = _logBuffer.ToString();
            _log.CaretIndex = _log.Text.Length;
            _log.ScrollToEnd();
        }

        private void SetStatus(string text, bool error = false)
        {
            _lblStatus.Text = text;
            ToolUi.SetErrorText(_lblStatus, error);
        }

        /// <summary>当前可导入的数据行数（扣掉可选表头行）。</summary>
        private int DataRowCount => _rows.Count - (_chkHeader.IsChecked == true ? 1 : 0);

        private void UpdateButtons()
        {
            _btnBrowse.IsEnabled = !_running;
            _chkHeader.IsEnabled = !_running;
            _chkNull.IsEnabled = !_running;
            _chkTruncate.IsEnabled = !_running;
            _mapPanel.IsEnabled = !_running;
            _btnCancel.IsEnabled = _running;
            _btnClose.IsEnabled = !_running;
            if (_running)
            {
                _btnStart.IsEnabled = false;
                return;
            }
            // 行数超上限时必须一直禁用：运行结束后不能因为按钮状态被重算就绕过上限
            int dataRows = DataRowCount;
            _btnStart.IsEnabled = _rows.Count > 0 && _columns.Count > 0 && _combos.Count > 0 &&
                                  dataRows > 0 && dataRows <= MaxImportRows;
        }

        private List<(int Source, string Column)> CollectMapping()
        {
            var maps = new List<(int Source, string Column)>();
            for (int i = 0; i < _combos.Count; i++)
            {
                int index = _combos[i].SelectedIndex;
                if (index <= 0) continue;
                maps.Add((i, _columns[index - 1].Name));
            }
            return maps;
        }

        private async Task RunAsync()
        {
            if (_running) return;

            var maps = CollectMapping();
            if (maps.Count == 0)
            {
                SetStatus("至少要有一列映射到目标列", true);
                return;
            }
            var targetColumns = maps.Select(m => m.Column).ToList();
            if (DbImportSql.HasDuplicateTarget(targetColumns))
            {
                SetStatus("同一个目标列被映射了多次，请检查映射", true);
                return;
            }
            if (_session.ReadOnly)
            {
                SetStatus("当前连接为只读连接，禁止导入数据", true);
                return;
            }
            if (_session.HasManualTransaction)
            {
                SetStatus("当前有未提交的手动事务，请先提交或回滚再导入", true);
                return;
            }

            bool header = _chkHeader.IsChecked == true;
            int start = header ? 1 : 0;
            int total = _rows.Count - start;
            if (total <= 0)
            {
                SetStatus("文件里没有数据行", true);
                return;
            }

            // 清空目标表必须先确认：TRUNCATE 是 DDL，MySQL 会隐式提交，进了事务也回滚不了
            bool truncateFirst = _chkTruncate.IsChecked == true;
            string truncateSql = "TRUNCATE TABLE " + DbValueFormatter.QuoteIdentifier(_database) + "." +
                                 DbValueFormatter.QuoteIdentifier(_table);
            if (truncateFirst &&
                !DbDdlDialog.Confirm(this, "清空目标表", truncateSql + ";", "清空并导入",
                    "TRUNCATE 是 DDL，MySQL 会隐式提交，执行后无法回滚。确认后先清空目标表，再导入本次数据。"))
            {
                SetStatus("已取消：未清空目标表，也未导入", false);
                return;
            }

            _running = true;
            UpdateButtons();
            try { _cts?.Dispose(); } catch { }
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;

            _logBuffer.Clear();
            _log.Text = "";
            AppendLog($"开始导入：{_path}");
            AppendLog($"目标：{_database}.{_table}，映射 {maps.Count} 列，数据 {total.ToString("N0", CultureInfo.InvariantCulture)} 行");
            if (truncateFirst) AppendLog("已确认清空目标表（TRUNCATE，不可回滚）");

            string insertHead = DbImportSql.BuildInsertHead(_database, _table, targetColumns);
            var sourceIndexes = maps.Select(m => m.Source).ToList();
            bool emptyAsNull = _chkNull.IsChecked == true;
            long inserted = 0;
            bool truncatedDone = false;
            bool txBegun = false;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                if (truncateFirst)
                {
                    AppendLog("执行：" + truncateSql);
                    await _gate.RunAsync(c => _session.ExecuteSqlAsync(truncateSql, 1, c), ct);
                    truncatedDone = true;
                    AppendLog("目标表已清空");
                }

                await _gate.RunAsync(c => _session.BeginManualTransactionAsync(c), ct);
                txBegun = true;
                try
                {
                    var sb = new StringBuilder();
                    int inStatement = 0;
                    for (int r = start; r < _rows.Count; r++)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (inStatement == 0)
                        {
                            sb.Clear();
                            sb.Append(insertHead);
                        }
                        DbImportSql.AppendRow(sb, _rows[r], sourceIndexes, emptyAsNull, leadingComma: inStatement > 0);
                        inStatement++;

                        bool last = r == _rows.Count - 1;
                        if (inStatement >= DbImportSql.RowsPerStatement ||
                            sb.Length >= DbImportSql.MaxStatementChars || last)
                        {
                            _lblStatus.Text = $"正在导入（已写入 {inserted.ToString("N0", CultureInfo.InvariantCulture)} / " +
                                              $"{total.ToString("N0", CultureInfo.InvariantCulture)} 行）";
                            var exec = await _gate.RunAsync(c => _session.ExecuteSqlAsync(sb.ToString(), 1, c), ct);
                            long affected = exec.Statements
                                .Sum(s => s.Result.HasResultSet ? 0 : Math.Max(0, s.Result.AffectedRows));
                            inserted += affected;
                            inStatement = 0;
                        }
                    }

                    await _gate.RunAsync(c => _session.CommitManualTransactionAsync(c), CancellationToken.None);
                }
                catch
                {
                    try
                    {
                        await _gate.RunAsync(c => _session.RollbackManualTransactionAsync(c), CancellationToken.None);
                    }
                    catch { }
                    throw;
                }

                sw.Stop();
                InsertedRows = inserted;
                SetStatus($"导入完成：写入 {inserted.ToString("N0", CultureInfo.InvariantCulture)} 行，" +
                          $"耗时 {sw.Elapsed.TotalSeconds:0.0} 秒", false);
                AppendLog(_lblStatus.Text);
                AppendLog($"共提交 {total.ToString("N0", CultureInfo.InvariantCulture)} 行记录。");
            }
            catch (OperationCanceledException)
            {
                sw.Stop();
                SetStatus("已取消：" + TruncateNote(truncatedDone) +
                          (txBegun
                              ? $"事务已回滚，此前执行的 {inserted.ToString("N0", CultureInfo.InvariantCulture)} 行未生效。"
                              : "尚未开始写入。"), true);
                AppendLog(_lblStatus.Text);
            }
            catch (Exception ex)
            {
                sw.Stop();
                SetStatus("导入失败：" + TruncateNote(truncatedDone) +
                          (txBegun ? "事务已回滚，未写入任何数据。" : "尚未开始写入。") +
                          FirstLine(ex.Message), true);
                AppendLog(_lblStatus.Text);
            }
            finally
            {
                _running = false;
                UpdateButtons();
            }
        }

        /// <summary>顶部目标说明：随「导入前清空」勾选变化。</summary>
        private string TargetText()
            => _chkTruncate?.IsChecked == true
                ? $"目标表：{_database}.{_table}（先 TRUNCATE 清空，再追加 INSERT）"
                : $"目标表：{_database}.{_table}（仅追加 INSERT，不清空原数据）";

        /// <summary>失败或取消时对「是否已清空」的说明：TRUNCATE 不可回滚，必须讲清楚。</summary>
        private static string TruncateNote(bool truncated)
            => truncated ? "目标表已清空且无法恢复。" : "";

        private static string FirstLine(string? text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int idx = text.IndexOfAny(new[] { '\r', '\n' });
            return idx >= 0 ? text[..idx] : text;
        }

        /// <summary>打开导入窗口并等待结束；返回实际写入的行数（取消或失败为 0）。</summary>
        public static long Show(Window? owner, DbMysqlSession session, DbSessionGate gate, string database, string table)
        {
            var dlg = new DbImportDialog(session, gate, database, table);
            if (owner != null)
            {
                dlg.Owner = owner;
                dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            dlg.ShowDialog();
            return dlg.InsertedRows;
        }
    }
}
