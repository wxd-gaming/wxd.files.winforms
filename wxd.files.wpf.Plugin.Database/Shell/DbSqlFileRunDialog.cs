using System;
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
    /// 执行 SQL 文件：流式拆批（分号 / DELIMITER / GO），逐批在当前连接上执行，
    /// 支持失败停止或继续、可取消；日志带每批实际执行的 SQL 预览与文件行号，失败时便于直接复制排查。
    /// </summary>
    internal sealed class DbSqlFileRunDialog : Window
    {
        private const int MaxLogChars = 400_000;
        /// <summary>成功批次的 SQL 预览长度：够认出是哪条语句，不让日志被长 INSERT 撑爆。</summary>
        private const int SqlPreviewOk = 200;
        /// <summary>失败批次的 SQL 预览长度：失败要能直接复制去排查，给得更长。</summary>
        private const int SqlPreviewFail = 800;

        private readonly DbSession _session;
        private readonly DbSessionGate _gate;
        private readonly string _path;
        private readonly string _initialDatabase;
        private readonly string? _restoreTarget;
        private readonly CheckBox _chkStopOnError;
        private readonly Button _btnStart;
        private readonly Button _btnCancel;
        private readonly Button _btnClose;
        private readonly TextBlock _lblProgress;
        private readonly TextBox _log;
        private readonly StringBuilder _logBuffer = new();
        private CancellationTokenSource? _cts;
        private bool _running;

        private DbSqlFileRunDialog(DbSession session, DbSessionGate gate, string path, string database,
            string? restoreTarget = null)
        {
            _session = session;
            _gate = gate;
            _path = path;
            _initialDatabase = database ?? "";
            _restoreTarget = restoreTarget;

            Title = restoreTarget != null ? "恢复备份" : "执行 SQL 文件";
            Width = 820;
            Height = 560;
            MinWidth = 560;
            MinHeight = 360;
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

            _lblProgress = new TextBlock
            {
                Text = "就绪",
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 12, 0)
            };
            _lblProgress.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Muted");
            _lblProgress.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            _lblProgress.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            Grid.SetColumn(_lblProgress, 0);
            barGrid.Children.Add(_lblProgress);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            _btnCancel = DialogUi.Btn("取消执行");
            _btnCancel.MinWidth = 88;
            _btnCancel.Margin = new Thickness(0, 0, 8, 0);
            _btnCancel.IsEnabled = false;
            AutomationProperties.SetAutomationId(_btnCancel, "dbSqlFileCancel");
            _btnCancel.Click += (_, _) => { try { _cts?.Cancel(); } catch { } };
            buttons.Children.Add(_btnCancel);

            _btnClose = DialogUi.Btn("关闭");
            _btnClose.MinWidth = 76;
            _btnClose.Margin = new Thickness(0, 0, 8, 0);
            _btnClose.IsCancel = true;
            _btnClose.Click += (_, _) => Close();
            buttons.Children.Add(_btnClose);

            _btnStart = DialogUi.Btn("开始执行", primary: true);
            _btnStart.MinWidth = 96;
            _btnStart.IsDefault = true;
            AutomationProperties.SetAutomationId(_btnStart, "dbSqlFileStart");
            _btnStart.Click += (_, _) => _ = RunAsync();
            buttons.Children.Add(_btnStart);

            Grid.SetColumn(buttons, 1);
            barGrid.Children.Add(buttons);
            bar.Child = barGrid;
            DockPanel.SetDock(bar, Dock.Bottom);
            root.Children.Add(bar);

            // 顶部：文件与选项
            var top = new Border { Padding = new Thickness(12, 10, 12, 6) };
            var topPanel = new StackPanel { Orientation = Orientation.Vertical };
            var file = new TextBlock
            {
                Text = $"文件：{path}",
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = path
            };
            file.SetResourceReference(TextBlock.ForegroundProperty, "Tk.Text");
            file.SetResourceReference(TextBlock.FontFamilyProperty, "Tk.Font");
            file.SetResourceReference(TextBlock.FontSizeProperty, "Tk.FontSize");
            topPanel.Children.Add(file);

            var options = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 6, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            _chkStopOnError = ToolUi.MakeCheckBox("失败后停止");
            _chkStopOnError.IsChecked = true;
            AutomationProperties.SetAutomationId(_chkStopOnError, "dbSqlFileStopOnError");
            options.Children.Add(_chkStopOnError);
            var hint = ToolUi.MakeHint(
                restoreTarget != null
                    ? $"恢复目标库：{restoreTarget}（脚本中的 USE 会改写到目标库，带库名限定的写入也落到目标库）；按分号拆批，支持 DELIMITER 与 GO。脚本里的 DROP … IF EXISTS 会覆盖同名对象，MySQL 的 DDL 会隐式提交。"
                    : $"当前库：{database}。按分号拆批，支持 DELIMITER 与 GO；MySQL 的 DDL 会隐式提交，不提供整体事务。",
                new Thickness(12, 0, 0, 0));
            options.Children.Add(hint);
            topPanel.Children.Add(options);
            top.Child = topPanel;
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);

            // 中部：日志
            _log = ToolUi.MakeEditor(readOnly: true);
            _log.TextWrapping = TextWrapping.NoWrap;
            _log.SetResourceReference(Control.FontFamilyProperty, "Tk.FontMono");
            _log.SetResourceReference(Control.FontSizeProperty, "Tk.FontSizeMono");
            AutomationProperties.SetAutomationId(_log, "dbSqlFileLog");
            var logHost = new Border
            {
                Margin = new Thickness(12, 0, 12, 12),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Theme.P.Radius),
                Child = _log
            };
            logHost.SetResourceReference(Border.BackgroundProperty, "Tk.Surface");
            logHost.SetResourceReference(Border.BorderBrushProperty, "Tk.Border");
            root.Children.Add(logHost);

            Content = root;
            Closed += (_, _) => { try { _cts?.Cancel(); } catch { } };
            Loaded += (_, _) => { try { _btnStart.Focus(); } catch { } };
        }

        private void AppendLog(string line)
        {
            _logBuffer.Append(line).Append('\n');
            if (_logBuffer.Length > MaxLogChars)
            {
                // 脚本很大时只保留后半段日志，避免把内存吃满
                _logBuffer.Remove(0, _logBuffer.Length - MaxLogChars / 2);
            }
            _log.Text = _logBuffer.ToString();
            _log.CaretIndex = _log.Text.Length;
            _log.ScrollToEnd();
        }

        private void UpdateButtons()
        {
            _btnStart.IsEnabled = !_running;
            _btnCancel.IsEnabled = _running;
            _chkStopOnError.IsEnabled = !_running;
        }

        private async Task RunAsync()
        {
            if (_running) return;
            _running = true;
            UpdateButtons();
            try { _cts?.Dispose(); } catch { }
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;

            int ok = 0, failed = 0;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            AppendLog("开始执行：" + _path);
            try
            {
                if (_restoreTarget != null)
                {
                    await _gate.RunAsync(c => _session.ExecuteRawAsync(
                        DbBackupCatalog.UseSql(_restoreTarget), 1, c), ct);
                    AppendLog("恢复目标库：" + _restoreTarget + "（脚本中的 USE 已改写到目标库）");
                }

                foreach (var batch in DbSqlScriptReader.ReadBatches(_path))
                {
                    ct.ThrowIfCancellationRequested();
                    _lblProgress.Text = $"正在执行第 {batch.Line} 行起的语句（成功 {ok}，失败 {failed}）";
                    // 恢复模式下 USE / 带库名限定的写入会被改写，日志要显示真正送进数据库的那条
                    string sql = batch.Sql;
                    try
                    {
                        if (_restoreTarget != null)
                        {
                            if (DbBackupCatalog.TryRewriteUse(sql, _restoreTarget, out string rewritten))
                                sql = rewritten;
                            else if (DbBackupCatalog.TryRewriteQualifiedInsert(sql, out string unqualified))
                                sql = unqualified;
                        }
                        var exec = await _gate.RunAsync(c => _session.ExecuteRawAsync(sql, 1, c), ct);
                        long affected = exec.Statements
                            .Sum(s => s.Result.HasResultSet ? 0 : Math.Max(0, s.Result.AffectedRows));
                        ok++;
                        AppendLog($"行 {batch.Line} · 成功 · 影响 {affected.ToString("N0", CultureInfo.InvariantCulture)} 行 · " +
                                  $"{exec.Elapsed.TotalMilliseconds:0} ms · {SqlPreview(sql, SqlPreviewOk)}");
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        AppendLog($"行 {batch.Line} · 失败：{FirstLine(ex.Message)}");
                        AppendLog("    " + SqlPreview(sql, SqlPreviewFail));
                        if (_chkStopOnError.IsChecked == true)
                        {
                            AppendLog("已按“失败后停止”中止后续语句");
                            break;
                        }
                    }
                }

                sw.Stop();
                _lblProgress.Text = $"结束：成功 {ok}，失败 {failed}，耗时 {sw.Elapsed.TotalSeconds:0.0} 秒";
                AppendLog(_lblProgress.Text);
            }
            catch (OperationCanceledException)
            {
                sw.Stop();
                _lblProgress.Text = $"已取消：成功 {ok}，失败 {failed}";
                AppendLog(_lblProgress.Text);
            }
            catch (Exception ex)
            {
                sw.Stop();
                _lblProgress.Text = "执行中断：" + FirstLine(ex.Message);
                AppendLog(_lblProgress.Text);
            }
            finally
            {
                _running = false;
                UpdateButtons();
                // 恢复流程临时切到目标库；结束时切回打开窗口前的当前库，保持主窗口状态一致
                if (_restoreTarget != null && _initialDatabase.Length > 0)
                {
                    try
                    {
                        await _gate.RunAsync(c => _session.ExecuteRawAsync(
                            DbBackupCatalog.UseSql(_initialDatabase), 1, c), CancellationToken.None);
                    }
                    catch { }
                }
            }
        }

        private static string FirstLine(string? text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int idx = text.IndexOfAny(new[] { '\r', '\n' });
            return idx >= 0 ? text[..idx] : text;
        }

        /// <summary>
        /// 把一条 SQL 压成单行预览：语句之间的换行与连续空白折成一个空格，超长截断并标注总长。
        /// 字符串/反引号字面量内部原样保留（其中的换行显示为 ⏎），否则日志里的 SQL 贴回去
        /// 就不是真正执行的那条了——用户要的就是"实际执行的 SQL"。
        /// </summary>
        private static string SqlPreview(string? sql, int maxChars)
        {
            if (string.IsNullOrWhiteSpace(sql)) return "（空语句）";

            var sb = new StringBuilder(Math.Min(sql.Length, maxChars + 16));
            bool pendingSpace = false;
            bool truncated = false;
            char quote = '\0';   // 当前所在字面量的引号，'\0' = 不在字面量里

            for (int i = 0; i < sql.Length; i++)
            {
                char c = sql[i];
                bool inLiteral = quote != '\0';

                if (!inLiteral && char.IsWhiteSpace(c))
                {
                    if (sb.Length > 0) pendingSpace = true;
                    continue;
                }
                if (sb.Length >= maxChars) { truncated = true; break; }
                if (pendingSpace) { sb.Append(' '); pendingSpace = false; }

                if (inLiteral)
                {
                    // 字面量内：换行不能直接吞掉，否则单行日志会谎报语句内容
                    sb.Append(c == '\n' || c == '\r' ? '⏎' : c);
                    if (c == '\\' && quote == '\'' && i + 1 < sql.Length) { sb.Append(sql[++i]); continue; }
                    if (c == quote)
                    {
                        // 连续两个引号是转义后的引号本身，不是结束
                        if (i + 1 < sql.Length && sql[i + 1] == quote) { sb.Append(sql[++i]); continue; }
                        quote = '\0';
                    }
                    continue;
                }

                if (c == '\'' || c == '"' || c == '`') { quote = c; sb.Append(c); continue; }
                sb.Append(c);
            }

            if (truncated)
            {
                sb.Append(" …（共 ").Append(sql.Length.ToString("N0", CultureInfo.InvariantCulture))
                  .Append(" 字符）");
            }
            return sb.ToString();
        }

        /// <summary>打开执行窗口并等待结束；owner 为空时居中屏幕。restoreTarget 非空时按恢复模式执行（USE 改写到目标库）。</summary>
        public static void Show(Window? owner, DbSession session, DbSessionGate gate, string path, string database,
            string? restoreTarget = null)
        {
            var dlg = new DbSqlFileRunDialog(session, gate, path, database, restoreTarget);
            if (owner != null)
            {
                dlg.Owner = owner;
                dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            dlg.ShowDialog();
        }
    }
}
