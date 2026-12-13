using System.Reflection;

// 顶层语句生成的 Main 不带 STAThread，WinForms 里碰 OLE 的控件会直接抛异常，先把自己搬到 STA 线程
if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
{
    var sta = new Thread(() => Run(args));
    sta.SetApartmentState(ApartmentState.STA);
    sta.Start();
    sta.Join();
    return;
}
Run(args);

static void Run(string[] args)
{
    var binDir = Environment.GetEnvironmentVariable("THEMELAB_BIN")
                 ?? @"D:\work\wxd.files.winforms\wxd.files.winforms\bin\Debug\net10.0-windows7.0";
    var asm = Assembly.LoadFrom(Path.Combine(binDir, "wxd.files.winforms.dll"));

    int skin = args.Length > 0 ? int.Parse(args[0]) : 0;
    bool dark = args.Length < 2 || args[1] != "0";
    string file = args.Length > 2 ? args[2] : @"D:\策划配置\cfg_monster.csv";

    var theme = asm.GetType("wxd.files.winforms.Theme")!;
    var skinEnum = asm.GetType("wxd.files.winforms.UiSkin")!;
    theme.GetMethod("Set")!.Invoke(null, new object[] { Enum.GetValues(skinEnum).GetValue(skin), dark });

    // THEMELAB_WALLPAPER=图片路径：启用背景图（base64 缓存写到 gridshot 自己的 .wxd-work），
    // 壁纸铺开的窗口必须带这张图跑才能验玻璃切片；THEMELAB_WALLPAPER_LAYOUT 可覆盖铺放方式（默认 2=拉伸）
    // Initialize 无条件调用（与生产一致）：不带 THEMELAB_WALLPAPER 也要读持久化设置，
    // 才能验证「关闭重启后重新启用」这类状态
    var bg = asm.GetType("wxd.files.winforms.AppBackground")!;
    bg.GetMethod("Initialize")!.Invoke(null, null);
    var wallPath = Environment.GetEnvironmentVariable("THEMELAB_WALLPAPER");
    if (!string.IsNullOrEmpty(wallPath) && File.Exists(wallPath))
    {
        var err = bg.GetMethod("TrySetImage")!.Invoke(null, new object[] { wallPath });
        var layoutEnum = asm.GetType("wxd.files.winforms.WallpaperLayout")!;
        int layoutIndex = int.TryParse(Environment.GetEnvironmentVariable("THEMELAB_WALLPAPER_LAYOUT"), out var li) ? li : 2;
        bg.GetMethod("SetLayout")!.Invoke(null, new object[] { Enum.ToObject(layoutEnum, layoutIndex) });
        bg.GetMethod("SetOpacity")!.Invoke(null, new object[] { 70 });
        File.WriteAllText(@"D:\work\wxd.files.winforms\tools\restyle-shots\wall-ok.txt",
            "wall=" + (err ?? "ok") + " layout=" + layoutIndex + " base=" + AppContext.BaseDirectory);
    }

    if (args.Length > 3 && args[3] == "settings")
    {
        // 设置对话框：args[4] = 初始页签（0 界面 / 1 背景图）；THEMELAB_FONT 可预置界面字号
        var formType = asm.GetType("wxd.files.winforms.SettingsForm")!;
        if (int.TryParse(Environment.GetEnvironmentVariable("THEMELAB_FONT"), out var fontSize))
            theme.GetMethod("SetFontSize")!.Invoke(null, new object[] { fontSize });
        var dlg = (Form)Activator.CreateInstance(formType, true)!;
        int tab = args.Length > 4 ? int.Parse(args[4]) : 0;
        if (tab != 0)
            dlg.Shown += (_, _) => formType.GetMethod("SwitchTab", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(dlg, new object[] { tab });
        Application.Run(dlg);
        return;
    }

    if (args.Length > 3 && args[3] == "compare")
    {
        var formType = asm.GetType("wxd.files.winforms.TextCompareForm")!;
        var dlg = (Form)Activator.CreateInstance(formType, true)!;
        Application.Run(dlg);
        return;
    }


    var optionsType = asm.GetType("wxd.files.winforms.TableBrowserOptions")!;
    var controlType = asm.GetType("wxd.files.winforms.TableBrowserControl")!;

    Application.SetHighDpiMode(HighDpiMode.SystemAware);
    Application.EnableVisualStyles();
    Application.SetCompatibleTextRenderingDefault(false);

    // 运行库到底给了哪些明暗 API：Theme.ApplyNativeMode 靠反射猜枚举名，猜错就等于没调
    if (args.Length > 3 && args[3] == "colormode")
    {
        var sb = new System.Text.StringBuilder();
        var appType = typeof(Application);
        sb.AppendLine("SetColorMode=" + (appType.GetMethod("SetColorMode")?.ToString() ?? "<none>"));
        var cmMode = appType.Assembly.GetType("System.Windows.Forms.SystemColorMode");
        sb.AppendLine("SystemColorMode=" + (cmMode == null ? "<none>" : string.Join(",", Enum.GetNames(cmMode))));
        sb.AppendLine("Form.ColorMode=" + (typeof(Form).GetProperty("ColorMode")?.ToString() ?? "<none>"));
        sb.AppendLine("Application.ColorMode=" + (appType.GetProperty("ColorMode")?.ToString() ?? "<none>"));
        sb.AppendLine("ColorModeChanged event=" + (appType.GetEvent("ColorModeChanged")?.ToString() ?? "<none>"));
        File.WriteAllText(@"D:\work\wxd.files.winforms\tools\restyle-shots\colormode.txt", sb.ToString());
        return;
    }

    if (args.Length > 3 && args[3] == "toolbox")
    {
        var formType = asm.GetType("wxd.files.winforms.ToolboxForm")!;
        var logPath = @"D:\work\wxd.files.winforms\tools\restyle-shots\toolbox-error.txt";
        try
        {
            var toolbox = (Form)Activator.CreateInstance(formType, true)!;
            int tab = args.Length > 4 ? int.Parse(args[4]) : 0;
            bool fill = args.Length > 5 && args[5] == "fill";
            bool actions = args.Length > 6 && args[6] == "actions";

            toolbox.Shown += (_, _) =>
            {
                try
                {
                    var tabs = (TabControl)formType
                        .GetField("_tabs", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .GetValue(toolbox)!;
                    tabs.SelectedIndex = Math.Clamp(tab, 0, tabs.TabPages.Count - 1);
                    if (fill) FillToolbox(tabs, tab);
                    if (actions) RunToolboxActions(tabs, tab, logPath);
                }
                catch (Exception ex)
                {
                    File.WriteAllText(logPath, "Shown: " + ex);
                }
            };

            Application.ThreadException += (_, e) => File.WriteAllText(logPath, "Thread: " + e.Exception);

            // GRIDSHOT_FLIP=1：起来后翻一次明暗，验 Cron 网格在皮肤字号变化后有没有重新量宽
            if (Environment.GetEnvironmentVariable("GRIDSHOT_FLIP") == "1")
            {
                toolbox.Shown += (_, _) =>
                {
                    var timer = new System.Windows.Forms.Timer { Interval = 2500 };
                    timer.Tick += (_, _) =>
                    {
                        timer.Stop();
                        timer.Dispose();
                        theme.GetMethod("Set")!.Invoke(null,
                            new object[] { Enum.GetValues(skinEnum).GetValue(skin), !dark });
                    };
                    timer.Start();
                };
            }

            Application.Run(toolbox);
        }
        catch (Exception ex)
        {
            File.WriteAllText(logPath, "Ctor/Run: " + ex);
        }
        return;
    }

    if (args.Length > 3 && args[3] == "main")
    {
        var settings = asm.GetType("wxd.files.winforms.CsvSettings")!;
        settings.GetProperty("ThemeMode")!.SetValue(null, dark ? 0 : 1);
        settings.GetProperty("ThemeSkin")!.SetValue(null, skin);

        var mainType = asm.GetType("wxd.files.winforms.Form1")!;
        var main = (Form)Activator.CreateInstance(mainType, true)!;

        if (args.Length > 4 && args[4] == "smoke")
            SmokeTest(mainType, main, args.Length > 5 ? args[5] : @"D:\work\wxd.files.winforms\tools\restyle-shots\smoke.txt");

        if (args.Length > 4 && args[4] == "bargeom")
        {
            bool hold = Array.IndexOf(args, "hold") >= 0;
            BarGeom(mainType, main,
                args.Length > 5 && args[5] != "hold" ? args[5]
                    : @"D:\work\wxd.files.winforms\tools\restyle-shots\bar-geom.txt",
                hold);
        }

        if (args.Length > 4 && args[4].StartsWith("switch"))
        {
            // 起来后隔 2.5s 在同一个实例里翻一次明暗，用来抓"运行时切主题后没刷新的控件"
            // "switchrec" 再多做一步：把可编辑下拉框的窗口句柄重建，看箭头块颜色会不会跟着新主题走
            // "switchrec"/"switchcm" 再多做一步：先按 args[5] 指定的枚举名重设原生明暗，再重建可编辑下拉框句柄，
            // 看箭头块颜色会不会跟着新主题走（args[5] 缺省试 Light）
            bool recreate = args[4] is "switchrec" or "switchcm";
            main.Shown += (s, e) =>
            {
                var timer = new System.Windows.Forms.Timer { Interval = 2500 };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    var modeType = mainType.GetNestedType("ThemeMode", BindingFlags.NonPublic)!;
                    var modes = Enum.GetValues(modeType);
                    mainType.GetField("_currentTheme", BindingFlags.Instance | BindingFlags.NonPublic)!
                          .SetValue(main, dark ? modes.GetValue(1) : modes.GetValue(0));
                    mainType.GetMethod("ApplyTheme", BindingFlags.Instance | BindingFlags.NonPublic)!
                          .Invoke(main, Array.Empty<object>());
                    if (recreate)
                    {
                        var log = "";
                        try
                        {
                            var cm = typeof(Application).GetProperty("ColorMode");
                            var setMode = typeof(Application).GetMethod("SetColorMode");
                            var cmType = typeof(Application).Assembly.GetType("System.Windows.Forms.SystemColorMode");
                            string want = args.Length > 5 ? args[5] : "Light";
                            log += $"enumVals={string.Join('/', Enum.GetNames(cmType!))} before={cm?.GetValue(null)} want={want}";
                            try
                            {
                                setMode!.Invoke(null, new object[] { Enum.Parse(cmType!, want) });
                                log += $" set=ok after={cm?.GetValue(null)}";
                            }
                            catch (Exception se)
                            {
                                log += $" setEX={se.InnerException?.GetType().Name ?? se.GetType().Name}:{se.InnerException?.Message ?? se.Message}";
                            }
                            // 原生件的颜色可能只在建句柄时定死，所以分两种：重建句柄 vs 不重建，看哪种能刷新
                            int n = 0;
                            bool noRec = Array.IndexOf(args, "norec") >= 0;
                            if (!noRec)
                                foreach (var c in Walk(main))
                            {
                                if (c is not System.Windows.Forms.ComboBox cbo) continue;
                                if (cbo.DropDownStyle != System.Windows.Forms.ComboBoxStyle.DropDown) continue;
                                cbo.GetType().GetMethod("RecreateHandle", BindingFlags.Instance | BindingFlags.NonPublic)!
                                  .Invoke(cbo, Array.Empty<object>());
                                n++;
                            }
                            log += $" recreated={n}";
                            // 表头同样是原生件：分别试"只让表头失效重绘"和"重建 ListView 句柄"两种代价
                            string lvAction = Array.IndexOf(args, "lvrec") >= 0 ? "rec"
                                            : Array.IndexOf(args, "lvinv") >= 0 ? "inv"
                                            : Array.IndexOf(args, "lvtheme") >= 0 ? "theme" : "";
                            // lvtheme- 表示传 null（回到经典主题），lvthemeXxx 表示传 "Xxx"
                            string themeName = "Explorer";
                            foreach (var a in args)
                            {
                                if (!a.StartsWith("lvtheme")) continue;
                                lvAction = "theme";
                                themeName = a == "lvtheme-" ? null : a.Substring("lvtheme".Length);
                            }
                            if (lvAction != "")
                            {
                                int k = 0;
                                foreach (var c in Walk(main))
                                {
                                    if (c is not System.Windows.Forms.ListView lv) continue;
                                    if (!lv.IsHandleCreated) continue;
                                    if (lvAction == "rec")
                                        lv.GetType().GetMethod("RecreateHandle", BindingFlags.Instance | BindingFlags.NonPublic)!
                                          .Invoke(lv, Array.Empty<object>());
                                    else
                                    {
                                        IntPtr hdr = Native.SendMessage(lv.Handle, Native.LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
                                        if (hdr != IntPtr.Zero)
                                        {
                                            if (lvAction == "theme")
                                                Native.SetWindowTheme(hdr, themeName, null);
                                            Native.InvalidateRect(hdr, IntPtr.Zero, true);
                                            Native.UpdateWindow(hdr);
                                        }
                                    }
                                    k++;
                                }
                                log += $" lv[{lvAction}]={k}";
                            }
                            log += $" final={cm?.GetValue(null)}";
                        }
                        catch (Exception ex)
                        {
                            log += "EX:" + ex.GetType().Name + " " + ex.Message;
                        }
                        File.WriteAllText(@"D:\work\wxd.files.winforms\tools\restyle-shots\recreate-count.txt", log.ToString());
                    }
                };
                timer.Start();
            };
        }

        if (args.Length > 4 && args[4] == "traytest")
        {
            main.Shown += (_, _) =>
            {
                var log = "";
                try
                {
                    var iconField = mainType.GetField("_trayIcon", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    var menuField = mainType.GetField("_trayMenu", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    var icon = iconField.GetValue(main) as System.Windows.Forms.NotifyIcon;
                    var menu = menuField.GetValue(main) as System.Windows.Forms.ContextMenuStrip;
                    log += "icon=" + (icon != null) + " visible=" + icon?.Visible
                         + " menu=" + string.Join("|", menu?.Items.Cast<System.Windows.Forms.ToolStripItem>()
                               .Select(i => i.Text) ?? Array.Empty<string>()) + "\n";

                    main.Close();
                    log += "afterClose disposed=" + main.IsDisposed + " visible=" + main.Visible
                         + " iconVisible=" + icon?.Visible + "\n";

                    mainType.GetMethod("ShowMainWindow", BindingFlags.Instance | BindingFlags.NonPublic)!
                            .Invoke(main, null);
                    log += "afterShow disposed=" + main.IsDisposed + " visible=" + main.Visible + "\n";

                    mainType.GetMethod("ExitFromTray", BindingFlags.Instance | BindingFlags.NonPublic)!
                            .Invoke(main, null);
                    log += "afterExit disposed=" + main.IsDisposed + " visible=" + main.Visible + "\n";
                }
                catch (Exception ex)
                {
                    log += "EX:" + ex.GetType().Name + " " + ex.Message;
                }
                File.WriteAllText(@"D:\work\wxd.files.winforms\tools\restyle-shots\traytest.txt", log);
            };
            Application.Run(main);
            return;
        }

        Application.Run(main);
        return;
    }

    if (args.Length > 3 && args[3] == "reader")
    {
        var readerType = asm.GetType("wxd.files.winforms.CsvReaderForm")!;
        var reader = (Form)Activator.CreateInstance(readerType, new object[] { file, -1 })!;
        if (args.Length > 4)
        {
            var fileType = asm.GetType("wxd.files.winforms.CsvReaderForm+FileType")!;
            var openFile = readerType.GetMethod("OpenFile", BindingFlags.Instance | BindingFlags.NonPublic)!;
            reader.Shown += (s, e) =>
            {
                // args[4..] 可以传多个文件，一次开多个页签才能看到页签之间的缝
                for (int i = 4; i < args.Length; i++)
                {
                    if (!args[i].EndsWith(".csv") && !args[i].EndsWith(".xlsx")) continue;
                    openFile.Invoke(reader, new object[] { args[i], Enum.GetValues(fileType).GetValue(0) });
                }

                // 构造时传入的是文件路径，左侧目录树不会自动扫描；这里补上真实使用时的加载入口
                var dirField = readerType.GetField("_currentDir", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var parent = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(args[4])) ?? "";
                dirField.SetValue(reader, parent);
                readerType.GetMethod("LoadFilesAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                      .Invoke(reader, Array.Empty<object>());
            };
        }
        // args 里带 "switch"：表格里开了大表后隔 2.5s 运行时翻一次明暗，
        // TableBrowserControl 的配色大半是构造时一次性写进 DataGridViewCellStyle/BackColor 的局部值，
        // 只有这条路能证明 ThemeRecolor + Theme.Changed 订阅真的把它们平移过来了
        if (Array.IndexOf(args, "switch") >= 0)
        {
            reader.Shown += (s, e) =>
            {
                var t = new System.Windows.Forms.Timer { Interval = 2500 };
                t.Tick += (_, _) =>
                {
                    t.Stop();
                    theme.GetMethod("Set")!.Invoke(null, new object[] { Enum.GetValues(skinEnum).GetValue(skin), !dark });
                };
                t.Start();
            };
        }
        // 看门狗：100ms 的定时器只在 UI 线程空闲时才触发，两次心跳之间的大间隔就是「界面没响应」的实测时长
        var wdSb = new System.Text.StringBuilder();
        if (Array.IndexOf(args, "watchdog") >= 0)
        {
            reader.Shown += (s, e) =>
            {
                long start = Environment.TickCount64, last = 0;
                int ticks = 0;
                var wd = new System.Windows.Forms.Timer { Interval = 100 };
                wd.Tick += (_, _) =>
                {
                    long now = Environment.TickCount64;
                    if (last != 0 && now - last > 700)
                        wdSb.AppendLine($"UI 冻结 {now - last}ms @+{now - start}ms（第 {ticks} 次心跳）");
                    last = now; ticks++;
                };
                wd.Start();
            };
        }
        // args[5] == "rowmap"：加载完大表后用反射核对「显示行 ↔ 源文件物理行号」映射，
        // 行号口径是策划最依赖的东西，改成控件自己记账后必须拿数字证明没跑偏
        if (args.Length > 5 && args[5] == "rowmap")
        {
            reader.Shown += (s, e) =>
            {
                var t = new System.Windows.Forms.Timer { Interval = Array.IndexOf(args, "quick") >= 0 ? 6000 : 15000 };
                t.Tick += (_, _) =>
                {
                    t.Stop();
                    var outPath = args.Length > 6 ? args[6]
                        : @"D:\work\wxd.files.winforms\tools\restyle-shots\rowmap.txt";
                    string filterText = args.Length > 7 && args[7] != "quick" ? args[7] : "S0270D";
                    long[] navLines = args.Length > 8
                        ? args[8].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(long.Parse).ToArray()
                        : new long[] { 1, 60000, 119999 };
                    var sb = new System.Text.StringBuilder();
                    try
                    {
                        foreach (var c in Walk(reader))
                        {
                            var ct = c.GetType();
                            if (ct.Name != "TableBrowserControl") continue;
                            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                            var map = ct.GetField("_rowTags", flags)!.GetValue(c) as Array;
                            var dgv = ct.GetField("_dataGrid", flags)!.GetValue(c) as DataGridView;
                            var fileData = ct.GetField("_fileData", flags)!.GetValue(c);
                            var rowsObj = fileData!.GetType().GetProperty("Rows")!.GetValue(fileData)!;
                            int dataRows = (int)rowsObj.GetType().GetProperty("Count")!.GetValue(rowsObj)!;
                            sb.AppendLine($"rowTags={map?.Length} gridRows={dgv?.Rows.Count} fileDataRows={dataRows}");

                            var getLine = ct.GetMethod("GetDisplayLineNumber", flags)!;
                            var findLine = ct.GetMethod("FindDisplayRowByLineNumber", flags)!;
                            var getOrig = ct.GetMethod("GetOriginalRowIndexFromDisplay", flags)!;
                            var findOrig = ct.GetMethod("FindDisplayRowByOrigIndex", flags)!;
                            int n = map?.Length ?? 1;
                            int[] samples = { 0, 1, 2, 3, 4, Math.Min(99, n - 1), n / 2, n - 2, n - 1 };
                            foreach (int i in samples.Distinct().Where(x => x >= 0))
                            {
                                object? line = getLine.Invoke(c, new object[] { i });
                                object? orig = getOrig.Invoke(c, new object[] { i });
                                object? backLine = line is int l
                                    ? findLine.Invoke(c, new object[] { (long)l }) : null;
                                object? backOrig = orig is int o
                                    ? findOrig.Invoke(c, new object[] { o }) : null;
                                sb.AppendLine($"display[{i,7}] line={line,-8} orig={orig,-8} " +
                                              $"roundTrip(line)={backLine,-8} roundTrip(orig)={backOrig}");
                            }

                            // 过滤态：高级过滤只留命中 filterText 的那几行，看映射是否跟着 VisibleRowIndices 走
                            var txt = ct.GetField("_txtAdvancedFilter", flags)!.GetValue(c) as TextBox;
                            var sw = System.Diagnostics.Stopwatch.StartNew();
                            long last = 0;
                            string Elapsed(string tag)
                            {
                                long now = sw.ElapsedMilliseconds;
                                string s2 = $"{tag} {now - last}ms";
                                last = now;
                                return s2;
                            }
                            txt!.Text = filterText;
                            ct.GetMethod("ApplyFilters", flags)!.Invoke(c, Array.Empty<object>());
                            sb.AppendLine($"高级过滤 \"{filterText}\" {Elapsed("用时")}");
                            object? fLine = getLine.Invoke(c, new object[] { 0 });
                            sb.AppendLine($"filtered rows={dgv?.Rows.Count} display[0] line={fLine} " +
                                          $"roundTrip={findLine.Invoke(c, new object[] { Convert.ToInt64(fLine ?? 0) })}");
                            for (int i = 1; i < Math.Min(dgv!.Rows.Count, 6); i++)
                                sb.AppendLine($"   filtered display[{i}] line={getLine.Invoke(c, new object[] { i })}");
                            txt.Text = "";
                            ct.GetMethod("ApplyFilters", flags)!.Invoke(c, Array.Empty<object>());
                            sb.AppendLine(Elapsed("还原全量"));

                            var nav = ct.GetMethod("NavigateToPhysicalLine",
                                flags | BindingFlags.Public)!;
                            foreach (long line in navLines)
                            {
                                object? ok = nav.Invoke(c, new object[] { line });
                                int cur = dgv!.CurrentRow?.Index ?? -1;
                                sb.AppendLine($"NavigateToPhysicalLine({line}) = {ok} {Elapsed("跳转")} " +
                                              $"current[{cur}] line={getLine.Invoke(c, new object[] { cur })}");
                            }
                            int fv = dgv!.FirstDisplayedScrollingRowIndex;
                            sb.AppendLine($"after-nav firstVisible={fv} itsLine={getLine.Invoke(c, new object[] { fv })} " +
                                          $"currentCellLine={getLine.Invoke(c, new object[] { dgv.CurrentRow?.Index ?? fv })}");

                            // 标记行 + 行编辑：这两条路径以前读 DataGridViewRow.Tag，现在都走行映射
                            string Dump(string fieldName)
                            {
                                var v = ct.GetField(fieldName, flags)!.GetValue(c) as System.Collections.IEnumerable;
                                return v == null ? "<null>" : string.Join(",", v.Cast<object>());
                            }
                            long firstMatched = Convert.ToInt64(fLine ?? 0);
                            int markRow = Convert.ToInt32(findLine.Invoke(c, new object[] { firstMatched }));
                            ct.GetMethod("ReplaceRowSelection", flags)!.Invoke(c, new object[] { markRow });
                            sb.AppendLine($"ReplaceRowSelection({markRow}) line={firstMatched} " +
                                          $"marked=[{Dump("_markedLineNumbers")}] selected=[{Dump("_selectedRows")}]");
                            txt.Text = filterText;
                            ct.GetMethod("ApplyFilters", flags)!.Invoke(c, Array.Empty<object>());
                            sb.AppendLine($"过滤后 marked=[{Dump("_markedLineNumbers")}] selected=[{Dump("_selectedRows")}]");
                            txt.Text = "";
                            ct.GetMethod("ApplyFilters", flags)!.Invoke(c, Array.Empty<object>());
                            sb.AppendLine($"还原后 marked=[{Dump("_markedLineNumbers")}] selected=[{Dump("_selectedRows")}]");

                            ct.GetMethod("EnterRowEditMode", flags)!.Invoke(c, new object[] { markRow, -1 });
                            sb.AppendLine($"EnterRowEditMode({markRow}) editingRow={ct.GetField("_editingRowIndex", flags)!.GetValue(c)} " +
                                          $"editingOrig={ct.GetField("_editingRowOrigIndex", flags)!.GetValue(c)} " +
                                          $"expectOrig={getOrig.Invoke(c, new object[] { markRow })}");
                            ct.GetMethod("ExitRowEditMode", flags)!.Invoke(c, new object[] { false });
                            sb.AppendLine($"ExitRowEditMode(false) editingRow={ct.GetField("_editingRowIndex", flags)!.GetValue(c)} " +
                                          $"selected=[{Dump("_selectedRows")}]");
                            break;
                        }
                    }
                    catch (Exception ex)
                    {
                        sb.AppendLine("EX " + ex);
                    }
                    sb.AppendLine("---- 加载期 UI 心跳（空=没有超过 700ms 的停顿） ----");
                    sb.Append(wdSb);
                    System.IO.File.WriteAllText(outPath, sb.ToString());
                };
                t.Start();
            };
        }
        Application.Run(reader);
        return;
    }

    if (args.Length > 3 && args[3] == "logs")
    {
        // 日志分析窗口：args[2] 当目录用，args[4..] 是启动后打开成标签页的文件（可多个，
        // 只看得到页签之间的缝；非路径参数如 switch/detail/geom 会被跳过）
        var viewerType = asm.GetType("wxd.files.winforms.LargeFileViewer")!;
        var viewer = (Form)Activator.CreateInstance(viewerType, new object[] { file })!;
        if (args.Length > 4)
        {
            var openFiles = args.Skip(4).Where(System.IO.Path.IsPathRooted).ToArray();
            viewer.Shown += (s, e) =>
            {
                var timer = new System.Windows.Forms.Timer { Interval = 1200 };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    var openFile = viewerType.GetMethod("OpenFile", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    foreach (string f in openFiles) openFile.Invoke(viewer, new object[] { f });
                };
                timer.Start();
            };
        }
        // args[5] == "switch"：起来后隔 2.5s 翻一次明暗，看独立窗口（日志分析 + 里面的阅读器）会不会跟着主题事件重取令牌
        if (args.Length > 5 && args[5] == "switch")
        {
            viewer.Shown += (s, e) =>
            {
                var t = new System.Windows.Forms.Timer { Interval = 2500 };
                t.Tick += (_, _) =>
                {
                    t.Stop();
                    theme.GetMethod("Set")!.Invoke(null, new object[] { Enum.GetValues(skinEnum).GetValue(skin), !dark });
                };
                t.Start();
            };
        }
        // args[5] == "detail"：打开文件后再隔一会儿双击第 1 行，把行详情弹窗顶出来供截图
        // "detailraw" 再多走一步：点弹窗里的「原始」段，验分段切换的联动
        if (args.Length > 5 && (args[5] == "detail" || args[5] == "detailraw"))
        {
            viewer.Shown += (s, e) =>
            {
                var t = new System.Windows.Forms.Timer { Interval = 2200 };
                t.Tick += (_, _) =>
                {
                    t.Stop();
                    foreach (var c in Walk(viewer))
                    {
                        if (c.GetType().Name != "LargeFileReaderControl") continue;
                        // OnDoubleClick 有事件重载和行号重载两个同名方法，按参数挑行号那个
                        var mi = c.GetType().GetMethods(BindingFlags.Instance | BindingFlags.NonPublic)
                            .First(m => m.Name == "OnDoubleClick"
                                     && m.GetParameters().Length == 1
                                     && m.GetParameters()[0].ParameterType == typeof(long));
                        mi.Invoke(c, new object[] { 0L });
                        break;
                    }
                    if (args[5] != "detailraw") return;
                    var t2 = new System.Windows.Forms.Timer { Interval = 3000 };
                    t2.Tick += (_, _) =>
                    {
                        t2.Stop();
                        // 弹窗是 Show() 出来的独立窗体，只能从 OpenForms 里按标题找
                        var pop = Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.Text.StartsWith("行 "));
                        var seg = pop == null ? null : Walk(pop).FirstOrDefault(c => c.GetType().Name == "ThemeSegmented");
                        if (seg == null) return;
                        // 合成鼠标点击在没到前台的窗口上打不准，直接走控件自己的鼠标路径
                        var pt = new System.Drawing.Point(seg.Width - 30, seg.Height / 2);
                        var me = new MouseEventArgs(MouseButtons.Left, 1, pt.X, pt.Y, 0);
                        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                        typeof(Control).GetMethod("OnMouseDown", flags)!.Invoke(seg, new object[] { me });
                        typeof(Control).GetMethod("OnMouseUp", flags)!.Invoke(seg, new object[] { me });
                    };
                    t2.Start();
                };
                t.Start();
            };
        }
        // args[5] == "geom"：把窗口压窄/压矮后导出工具区与状态栏的实际矩形，
        // 像素截图只能看个大概，折叠后状态栏有没有被挤掉要用数字说话
        if (args.Length > 5 && args[5] == "geom")
        {
            viewer.Shown += (s, e) =>
            {
                var t = new System.Windows.Forms.Timer { Interval = 1800 };
                // 先落一个占位文件，用来区分“Shown 没触发”和“tick 里出异常”
                System.IO.File.WriteAllText(args.Length > 6 ? args[6]
                    : @"D:\work\wxd.files.winforms\tools\restyle-shots\geom.txt", "pending\n");
                t.Tick += (_, _) =>
                {
                    t.Stop();
                    var sb = new System.Text.StringBuilder();
                    try
                    {
                        // 最大化状态下改 Size 是空操作，先落回普通窗口再量
                        viewer.WindowState = FormWindowState.Normal;
                        foreach (var size in new[] { new System.Drawing.Size(1000, 900), new System.Drawing.Size(1600, 900),
                                                     new System.Drawing.Size(1000, 900), new System.Drawing.Size(1000, 560),
                                                     new System.Drawing.Size(1600, 1200) })
                        {
                            viewer.Size = size;
                            // 同一 tick 里改完尺寸立刻量，布局还没走完，读到的是旧矩形；先跑几轮消息泵
                            for (int pump = 0; pump < 40; pump++)
                            {
                                Application.DoEvents();
                                System.Threading.Thread.Sleep(20);
                            }
                            viewer.Update();
                            foreach (var c in Walk(viewer))
                            {
                                if (c.GetType().Name != "LargeFileReaderControl") continue;
                                c.Update();
                                sb.AppendLine($"-- size={size.Width}x{size.Height} client={viewer.ClientSize.Width}x{viewer.ClientSize.Height}");
                                foreach (var name in new[] { "_toolPanel", "_toolDivider", "_statusBar", "_lstContent" })
                                {
                                    var f = c.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
                                    var cc = f?.GetValue(c) as Control;
                                    sb.AppendLine($"   {name} = {cc?.Bounds}");
                                }
                                sb.AppendLine($"   reader={c.Bounds} parent={c.Parent?.GetType().Name}:{c.Parent?.Bounds}");
                                var tp = c.GetType().GetField("_toolPanel", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(c) as Control;
                                var sbr = c.GetType().GetField("_statusBar", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(c) as Control;
                                if (tp != null && sbr != null)
                                    sb.AppendLine($"   overlap={tp.Bottom - sbr.Top} dock={tp.Dock}");
                                break;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        sb.AppendLine("EX " + ex);
                    }
                    System.IO.File.WriteAllText(args.Length > 6 ? args[6]
                        : @"D:\work\wxd.files.winforms\tools\restyle-shots\geom.txt", sb.ToString());
                    viewer.Close();
                };
                t.Start();
            };
        }
        Application.Run(viewer);
        return;
    }

    if (args.Length > 3 && args[3] == "dlg")
    {
        // 单独把某个对话框顶出来截图：args[4] = alert|err|confirm3|celledit|colmgr
        string which = args.Length > 4 ? args[4] : "alert";
        var owner = new Form
        {
            Text = "dlg-owner",
            ClientSize = new Size(760, 460),
            StartPosition = FormStartPosition.CenterScreen
        };
        owner.FormClosed += (_, _) => Application.Exit();
        owner.Shown += (s, e) =>
        {
            var t = new System.Windows.Forms.Timer { Interval = 400 };
            t.Tick += (_, _) =>
            {
                t.Stop();
                try { ShowDialog(asm, owner, which); }
                catch (Exception ex)
                {
                    System.IO.File.WriteAllText(
                        @"D:\work\wxd.files.winforms\tools\restyle-shots\dlg-err.txt", ex.ToString());
                }
            };
            t.Start();
        };
        Application.Run(owner);
        return;
    }

    var options = Activator.CreateInstance(optionsType, new object[] { file })!;
    var ctor = controlType.GetConstructor(new[] { optionsType })
                 ?? throw new MissingMethodException("TableBrowserControl(TableBrowserOptions)");
    var control = (Control)ctor.Invoke(new[] { options });

    var form = new Form
    {
        Text = $"gridshot skin={skin} dark={dark}",
        StartPosition = FormStartPosition.CenterScreen,
        WindowState = FormWindowState.Maximized,
        BackColor = Color.White
    };
    control.Dock = DockStyle.Fill;
    form.Controls.Add(control);
    Application.Run(form);
}

/// <summary>列选择类对话框共用的假表头表：3 行冻结（字段名 / 说明 / 类型）+ 2 行数据</summary>
static System.Data.DataTable FakeTable()
{
    var table = new System.Data.DataTable();
    string[] heads = { "字段名", "说明", "类型", "默认值", "范围", "示例", "备注", "索引" };
    string[] labels = { "id", "name", "level", "atk", "def", "speed", "desc", "icon" };
    for (int c = 0; c < heads.Length; c++) table.Columns.Add(labels[c], typeof(string));
    table.Rows.Add(heads);
    table.Rows.Add("主键", "名称", "等级", "攻击", "防御", "速度", "描述", "图标");
    table.Rows.Add("int", "string", "int", "int", "int", "float", "string", "string");
    table.Rows.Add("1001", "野猪王", "12", "88", "40", "1.5", "森林里的头目", "monster_1001");
    table.Rows.Add("1002", "岩蜥", "18", "120", "96", "0.9", "峡谷刷怪", "monster_1002");
    return table;
}

static List<(string display, string fullPath)> FakeEntries() => new()
{
    ("cfg_monster.csv", @"D:\策划配置\cfg_monster.csv"),
    ("cfg_item.csv", @"D:\策划配置\cfg_item.csv"),
    ("cfg_drop.xlsx", @"D:\策划配置\cfg_drop.xlsx"),
};

/// <summary>
/// 单独把某个对话框顶出来截图。gridshot 对产品程序集没有编译期引用，只能反射调静态入口。
/// 这些都是模态弹窗，调用会阻塞在这里直到用户关掉——抓完图直接 taskkill 即可。
/// </summary>
static void ShowDialog(Assembly asm, Form owner, string which)
{
    var alertForm = asm.GetType("wxd.files.winforms.AlertForm")!;
    var alertType = asm.GetType("wxd.files.winforms.AlertType")!;
    object Info = Enum.GetValues(alertType).GetValue(0)!;
    object Warn = Enum.GetValues(alertType).GetValue(1)!;

    switch (which)
    {
        case "alert":
            alertForm.GetMethod("Show", new[] { typeof(IWin32Window), typeof(string), typeof(string),
                alertType, typeof(bool), typeof(Exception) })!
                .Invoke(null, new object?[] { owner,
                    "已找到 128 处匹配，是否全部替换？\n替换后原内容不再保留。", "提示", Info, false, null });
            break;

        case "err":
            alertForm.GetMethod("ShowError", new[] { typeof(IWin32Window), typeof(string), typeof(string), typeof(Exception) })!
                .Invoke(null, new object?[] { owner,
                    "读取 D:\\策划配置\\cfg_monster.csv 失败：文件正由另一个进程占用。", "错误", null });
            break;

        case "confirm3":
            alertForm.GetMethod("ShowConfirmThreeButton", new[] { typeof(IWin32Window), typeof(string), typeof(string),
                typeof(string), typeof(string), typeof(string), alertType })!
                .Invoke(null, new object?[] { owner,
                    "当前表格有未保存的修改。", "保存更改", "保存", "放弃", "继续编辑", Warn });
            break;

        case "celledit":
        {
            var t = asm.GetType("wxd.files.winforms.CellEditDialog")!;
            using var dlg = (Form)Activator.CreateInstance(t, new object?[] {
                "第一行内容\n第二行内容\t带制表符", 4, 3, "cfg_monster.csv", "desc",
                null, false, "", false, null })!;
            dlg.ShowDialog(owner);
            break;
        }

        case "jump":
        {
            var t = asm.GetType("wxd.files.winforms.LineNumberJumpDialog")!;
            using var dlg = (Form)Activator.CreateInstance(t, new object?[] { 120000, 4321L })!;
            dlg.ShowDialog(owner);
            break;
        }

        case "colmgr":
        {
            var t = asm.GetType("wxd.files.winforms.ColumnManagerDialog")!;
            var checks = new bool[8];
            Array.Fill(checks, true);
            using var dlg = (Form)Activator.CreateInstance(t, new object?[] {
                FakeTable(), checks, 3, 0, @"D:\策划配置", @"D:\策划配置\cfg_monster.csv",
                FakeEntries(), null, 0, 2 })!;
            dlg.ShowDialog(owner);
            break;
        }

        case "tcolsel":
        {
            var t = asm.GetType("wxd.files.winforms.TargetColumnSelectDialog")!;
            using var dlg = (Form)Activator.CreateInstance(t, new object?[] {
                FakeTable(), 3, 2, 0, "选择目标关联列" })!;
            dlg.ShowDialog(owner);
            break;
        }

        case "linksel":
        {
            var t = asm.GetType("wxd.files.winforms.LinkTableSelectorDialog")!;
            using var dlg = (Form)Activator.CreateInstance(t, new object[] { FakeEntries() })!;
            dlg.ShowDialog(owner);
            break;
        }

        case "cmdmgr":
        {
            var t = asm.GetType("wxd.files.winforms.CustomCommandManagerForm")!;
            using var dlg = (Form)Activator.CreateInstance(t)!;
            dlg.ShowDialog(owner);
            break;
        }

        case "tmpl":
        case "tmpls":
        {
            var t = asm.GetType("wxd.files.winforms.LinkTemplateDialog")!;
            bool selectMode = which == "tmpls";
            using var dlg = (Form)Activator.CreateInstance(t, new object?[] {
                selectMode, FakeEntries(), 3, 0, @"D:\策划配置" })!;
            dlg.ShowDialog(owner);
            break;
        }

        case "linksetup":
        {
            var t = asm.GetType("wxd.files.winforms.ColumnLinkSetupDialog")!;
            var cfgType = asm.GetType("wxd.files.winforms.ColumnLinkConfig")!;
            var cfg = Activator.CreateInstance(cfgType)!;
            cfgType.GetProperty("ValueExtractionEnabled")!.SetValue(cfg, true);
            cfgType.GetProperty("DisplayColumnHeaders")!.SetValue(cfg, "道具#数量#权重");
            using var dlg = (Form)Activator.CreateInstance(t, new object?[] {
                FakeEntries(), "cfg_monster.csv", 6, @"D:\策划配置", 3, cfg, 0 })!;
            dlg.ShowDialog(owner);
            break;
        }

        case "dupdetail":
        {
            // 只截图，owner 传 null：双击跳转才会用到它
            var t = asm.GetType("wxd.files.winforms.DuplicateDetailForm")!;
            var grpType = asm.GetType("wxd.files.winforms.TableBrowserControl+DuplicateGroup")!;
            var data = asm.GetType("wxd.files.winforms.FileTableData")!;
            var rowType = asm.GetType("wxd.files.winforms.TableRow")!;

            var fileData = Activator.CreateInstance(data)!;
            var rows = (System.Collections.IList)data.GetProperty("Rows")!.GetValue(fileData)!;
            for (int i = 1; i <= 30; i++)
            {
                var row = Activator.CreateInstance(rowType)!;
                // DisplayLineNumber 是只读的派生值，行号口径来自物理起始行
                rowType.GetProperty("PhysicalStartLine")!.SetValue(row, i);
                rows.Add(row);
            }

            var groups = (System.Collections.IList)Activator.CreateInstance(
                typeof(List<>).MakeGenericType(grpType))!;
            string[] vals = { "4002#1", "3001#2", "100#5" };
            for (int g = 0; g < vals.Length; g++)
            {
                var grp = Activator.CreateInstance(grpType)!;
                grpType.GetProperty("Value")!.SetValue(grp, vals[g]);
                int n = 4 - g;
                grpType.GetProperty("Count")!.SetValue(grp, n);
                var idxs = (System.Collections.IList)grpType.GetProperty("RowIndices")!.GetValue(grp)!;
                for (int k = 0; k < n; k++) idxs.Add(g * 5 + k);
                groups.Add(grp);
            }

            using var dlg = (Form)Activator.CreateInstance(t, new object?[] { groups, fileData, null })!;
            dlg.ShowDialog(owner);
            break;
        }

        case "help":
        {
            var t = asm.GetType("wxd.files.winforms.HelpForm")!;
            string body = "◆ 工具栏操作\n\n" +
                "  · 【设置】—— 展开/收起设置面板\n" +
                "    ├ 窗格数量：1~10 个窗格自由设置\n" +
                "    ├ 布局方式：横向、纵向、纵横交错流式三种模式\n" +
                "    └ 主题切换：皮肤与深浅色\n\n" +
                "◆ 键盘快捷键\n\n" +
                "  · F2 —— 重命名当前选中的文件/文件夹\n" +
                "  · F5 —— 刷新当前窗格的文件列表\n" +
                "  · Delete —— 删除选中的文件/文件夹\n" +
                "  · Ctrl+A —— 全选当前窗格中的所有文件";
            using var dlg = (Form)Activator.CreateInstance(t, new object?[] { "使用说明 - 测试", body })!;
            dlg.ShowDialog(owner);
            break;
        }

        case "update":
        {
            var t = asm.GetType("wxd.files.winforms.UpdateForm")!;
            using var dlg = (Form)Activator.CreateInstance(t)!;
            dlg.ShowDialog(owner);
            break;
        }

        case "updn":
        {
            var t = asm.GetType("wxd.files.winforms.UpdateNotifyForm")!;
            var resType = asm.GetType("wxd.files.winforms.CheckResult")!;
            var res = Activator.CreateInstance(resType)!;
            resType.GetProperty("HasUpdate")!.SetValue(res, true);
            resType.GetProperty("CurrentVersion")!.SetValue(res, "1.4.0");
            resType.GetProperty("RemoteVersion")!.SetValue(res, "1.4.2");
            resType.GetProperty("RemoteMd5")!.SetValue(res, "0123456789ABCDEF");
            resType.GetProperty("ReleaseNotes")!.SetValue(res,
                "v1.4.2\n  · 修复冻结列在重新绑定后丢失\n  · 表格管理器支持整行选中\n\n" +
                "v1.4.1\n  · 新增两套皮肤\n  · 深色模式下补齐对话框配色");
            using var dlg = (Form)Activator.CreateInstance(t, new object?[] { res })!;
            dlg.ShowDialog(owner);
            break;
        }

        case "pbar":
        {
            // ThemeProgressBar 是 internal，只能反射造；四种状态摆一屏，静态图也能看出色块
            var t = asm.GetType("wxd.files.winforms.ThemeProgressBar")!;
            using var dlg = new Form { Text = "进度条自检", ClientSize = new Size(520, 200),
                StartPosition = FormStartPosition.CenterParent, ShowIcon = false };
            int y = 20;
            foreach (var v in new[] { 0, 45, 100 })
            {
                var pb = (Control)Activator.CreateInstance(t)!;
                pb.SetBounds(20, y, 460, 20);
                t.GetProperty("Value")!.SetValue(pb, v);
                dlg.Controls.Add(pb);
                y += 34;
            }
            var mq = (Control)Activator.CreateInstance(t)!;
            mq.SetBounds(20, y, 460, 20);
            t.GetProperty("Marquee")!.SetValue(mq, true);
            dlg.Controls.Add(mq);
            dlg.ShowDialog(owner);
            break;
        }

        case "note":
        {
            // 只读地打开笔记窗体：NoteStore.GetAll 不写盘，截图不会污染用户数据
            var t = asm.GetType("wxd.files.winforms.NoteForm")!;
            using var dlg = (Form)Activator.CreateInstance(t)!;
            // GRIDSHOT_FLIP=1：开窗后运行时切一次深浅色，验「已经打开的笔记」会不会把正文颜色留在旧主题上
            if (Environment.GetEnvironmentVariable("GRIDSHOT_FLIP") == "1")
            {
                var themeT = asm.GetType("wxd.files.winforms.Theme")!;
                var skinE = asm.GetType("wxd.files.winforms.UiSkin")!;
                dlg.Shown += (_, _) =>
                {
                    var tmr = new System.Windows.Forms.Timer { Interval = 2500 };
                    tmr.Tick += (_, _) =>
                    {
                        tmr.Stop(); tmr.Dispose();
                        bool curDark = (bool)themeT.GetProperty("Dark")!.GetValue(null)!;
                        int curSkin = (int)themeT.GetProperty("Skin")!.GetValue(null)!;
                        themeT.GetMethod("Set")!.Invoke(null,
                            new object[] { Enum.GetValues(skinE).GetValue(curSkin), !curDark });
                    };
                    tmr.Start();
                };
            }
            dlg.ShowDialog(owner);
            break;
        }

        case "noteitem":
        {
            // 列表项单独摆三种状态：普通 / 悬停 / 选中
            var itemType = asm.GetType("wxd.files.winforms.NoteItem")!;
            var ctrlType = asm.GetType("wxd.files.winforms.NoteListItemControl")!;
            using var dlg = new Form { Text = "笔记列表项", ClientSize = new Size(420, 170),
                StartPosition = FormStartPosition.CenterParent, ShowIcon = false };
            for (int i = 0; i < 3; i++)
            {
                var note = Activator.CreateInstance(itemType)!;
                itemType.GetProperty("Title")!.SetValue(note, i == 2 ? "(无标题)" : $"配置表冻结行的坑{i + 1}");
                itemType.GetProperty("UpdatedAt")!.SetValue(note, new DateTime(2026, 11, 8, 13, 5, 30 + i));
                var c = (Control)Activator.CreateInstance(ctrlType, new object?[] { note })!;
                dlg.Controls.Add(c);
                if (i == 1) c.GetType().GetMethod("SetSelected")!.Invoke(c, new object[] { true });
            }
            dlg.ShowDialog(owner);
            break;
        }

        case "conflict":
        {
            // 冲突解决是 UserControl，宿主进普通窗体；两份 FakeTable 各造一处新增/修改
            var t = asm.GetType("wxd.files.winforms.ConflictResolveControl")!;
            var vcsType = asm.GetType("wxd.files.winforms.VcsType")!;
            var remote = FakeTable();
            var local = FakeTable();
            remote.Rows.Add("1003", "岩蜥王", "25", "200", "150", "0.7", "只有远程有的新增行", "monster_1003");
            local.Rows.Add("1004", "霜狼", "9", "60", "30", "2.2", "只有本地有的新增行", "monster_1004");
            remote.Rows[3]["atk"] = "120";
            local.Rows[4]["def"] = "88";

            var ctor = t.GetConstructors().First(c => c.GetParameters().Length == 12);
            var ctl = (Control)ctor.Invoke(new object?[] {
                @"D:\策划配置\cfg_monster.csv", Enum.GetValues(vcsType).GetValue(2),
                remote, local, 3, 1, @"D:\策划配置", 0, 2, null, null, null })!;

            using var dlg = new Form { Text = "冲突解决自检", ClientSize = new Size(1300, 860),
                StartPosition = FormStartPosition.CenterParent, ShowIcon = false };
            ctl.Dock = DockStyle.Fill;
            dlg.Controls.Add(ctl);
            var load = (Task)t.GetMethod("LoadComparisonAsync")!.Invoke(ctl, Array.Empty<object>())!;
            int deadline = Environment.TickCount + 15000;
            while (!load.IsCompleted && Environment.TickCount < deadline)
                Application.DoEvents();
            dlg.ShowDialog(owner);
            break;
        }

        case "vcmp":
        {
            var t = asm.GetType("wxd.files.winforms.VersionCompareForm")!;
            var vcsType = asm.GetType("wxd.files.winforms.VcsType")!;
            var ctor = t.GetConstructors().First(c => c.GetParameters().Length == 9);
            using var dlg = (Form)ctor.Invoke(new object?[] {
                @"D:\策划配置\cfg_monster.csv", Enum.GetValues(vcsType).GetValue(2),
                3, 1, @"D:\策划配置", null, 0, -1, null })!;
            dlg.ShowDialog(owner);
            break;
        }

        default:
            throw new ArgumentException("unknown dialog: " + which);
    }
}

/// <summary>顶栏自检：导出每个子控件的尺寸/上边距/相对顶栏的纵坐标，
/// 用来判断动态命令按钮和固定按钮是否在同一基线（rebuilt=1 表示模拟"命令管理"关闭后的重建路径）
static void BarGeom(Type mainType, Form main, string log, bool hold)
{
    var flags = BindingFlags.Instance | BindingFlags.NonPublic;
    var report = new List<string>();

    void Dump(string stage)
    {
        var flow = (Control)mainType.GetField("_flowPanel", flags)!.GetValue(main)!;
        var bar = (Control)mainType.GetField("_pnlTopBar", flags)!.GetValue(main)!;
        report.Add($"[{stage}] barH={bar.Height} flow={flow.ClientSize.Width}x{flow.ClientSize.Height}");
        foreach (Control c in flow.Controls)
            report.Add($"  {c.GetType().Name,-14} {c.Text,-10} bounds=({c.Left},{c.Top},{c.Width}x{c.Height}) " +
                       $"margin=({c.Margin.Left},{c.Margin.Top},{c.Margin.Right},{c.Margin.Bottom}) " +
                       $"absTop={c.Top - flow.Top}");

        // 右侧区顺带导出屏幕坐标，方便用真实鼠标点「命令管理」复现关闭后的状态
        var right = (Control)mainType.GetField("_pnlTopRight", flags)!.GetValue(main)!;
        foreach (Control c in right.Controls)
        {
            var r = c.RectangleToScreen(c.Bounds);
            report.Add($"  R {c.Text,-10} screen=({r.Left + r.Width / 2},{r.Top + r.Height / 2}) size={r.Width}x{r.Height}");
        }
    }

    main.Shown += (s, e) =>
    {
        try
        {
            Dump("startup");
            mainType.GetMethod("RebuildCmdActionButtons", flags)!.Invoke(main, Array.Empty<object>());
            Dump("rebuild-only");
            // hold=true 停在"命令管理关闭后"的状态，让截图抓到真实像素
            if (!hold)
                mainType.GetMethod("LayoutTopBar", flags)!.Invoke(main, Array.Empty<object>());
            Dump("rebuild+layout");
        }
        catch (Exception ex)
        {
            report.Add("EX:" + (ex.InnerException ?? ex).GetType().Name + " " + (ex.InnerException ?? ex).Message);
        }
        File.WriteAllLines(log, report);
    };
}

/// <summary>顶栏分段菜单自检：开菜单、点项、看勾选是否跟着走</summary>
static void SmokeTest(Type mainType, Form main, string log)
{
    var flags = BindingFlags.Instance | BindingFlags.NonPublic;
    var report = new List<string>();

    void Fire(int seg) => mainType.GetMethod("OnSegmentClicked", flags)!
        .Invoke(main, new object[] { seg });
    ContextMenuStrip Menu(string field) =>
        (ContextMenuStrip)mainType.GetField(field, flags)!.GetValue(main)!;
    void ClickItem(ContextMenuStrip menu, string text) =>
        menu.Items.OfType<ToolStripMenuItem>().First(i => i.Text == text).PerformClick();
    int Panes() => ((Array)mainType.GetField("_panels", flags)!.GetValue(main)!).Length;
    string Checks(ContextMenuStrip m) => string.Join("|",
        m.Items.OfType<ToolStripMenuItem>().Where(i => i.Checked).Select(i => i.Text));
    string Tags(ContextMenuStrip m) => string.Join(";",
        m.Items.OfType<ToolStripMenuItem>().Select(i => $"{i.Text}={i.Tag}"));

    main.Shown += (s, e) =>
    {
        try
        {
            foreach (int seg in new[] { 0, 1, 2 })
            {
                Fire(seg);
                report.Add($"seg{seg} visible=" + (seg switch
                {
                    0 => Menu("_menuPane"),
                    1 => Menu("_menuLayout"),
                    _ => Menu("_menuTheme")
                }).Visible);
            }
            Menu("_menuPane").Close();
            Menu("_menuLayout").Close();
            Menu("_menuTheme").Close();

            report.Add("start panes=" + Panes() + " paneChecks=" + Checks(Menu("_menuPane"))
                + " layoutChecks=" + Checks(Menu("_menuLayout")) + " themeChecks=" + Checks(Menu("_menuTheme")));
            report.Add("paneTags=" + Tags(Menu("_menuPane")));

            ClickItem(Menu("_menuPane"), "3 个窗格");
            report.Add("afterPane panes=" + Panes() + " checks=" + Checks(Menu("_menuPane")));

            ClickItem(Menu("_menuLayout"), "横向布局");
            report.Add("afterLayout checks=" + Checks(Menu("_menuLayout")));

            ClickItem(Menu("_menuTheme"), "深色");
            report.Add("afterTheme checks=" + Checks(Menu("_menuTheme")));

            ClickItem(Menu("_menuPane"), "显示隐藏文件");
            report.Add("afterHidden checks=" + Checks(Menu("_menuPane")));
        }
        catch (Exception ex)
        {
            report.Add("FAIL " + ex);
        }
        finally
        {
            File.WriteAllLines(log, report);
            main.Close();
        }
    };
}

// 给工具箱各页签塞一份样例内容，方便截图时看到真实排版
static void FillToolbox(TabControl tabs, int tab)
{
    if (tab < 0 || tab >= tabs.TabPages.Count) return;
    var page = tabs.TabPages[tab];
    if (page.Controls.Count == 0) return;
    var panel = page.Controls[0];
    var type = panel.GetType();

    object? Field(string name) =>
        type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(panel);
    TextBox? Editor(string name) => Field(name) as TextBox;
    TextBox? FieldEdit(string name)
    {
        var holder = Field(name);
        return holder?.GetType().GetProperty("Edit")?.GetValue(holder, null) as TextBox;
    }

    switch (tab)
    {
        case 0: // JSON
            if (Editor("_txtSource") is { } src)
                src.Text = """
{
  "monsterId": 10001,
  "name": "史莱姆",
  "hp": 120,
  "skills": ["撞击", "分裂"],
  "drop": { "itemId": 2001, "rate": 0.35 }
}
""";
            break;

        case 1: // YAML
            if (Editor("_editor") is { } yaml)
                yaml.Text = "name: 史莱姆\r\nlevel: 12\r\nboss: true\r\nskills:\r\n  - 撞击\r\n  - 分裂\r\n";
            break;

        case 2: // 时间戳
            if (FieldEdit("_secInput") is { } secInput) secInput.Text = "1700000000";
            if (FieldEdit("_msInput") is { } msInput) msInput.Text = "1700000000123";
            if (FieldEdit("_nsInput") is { } nsInput) nsInput.Text = "1700000000123456789";

            var timeUnitType = type.Assembly.GetType("wxd.files.winforms.TimeUnit");
            var convertTimestamp = type.GetMethod("ConvertTimestamp", BindingFlags.Instance | BindingFlags.NonPublic);
            if (timeUnitType != null && convertTimestamp != null)
            {
                foreach (var (unit, inputName, resultName) in new[]
                {
                    ("Seconds", "_secInput", "_secResult"),
                    ("Milliseconds", "_msInput", "_msResult"),
                    ("Nanoseconds", "_nsInput", "_nsResult")
                })
                {
                    convertTimestamp.Invoke(panel, new object?[]
                    {
                        Enum.Parse(timeUnitType, unit), Field(inputName), Field(resultName)
                    });
                }
            }

            if (Field("_year") is ComboBox yearCombo) yearCombo.SelectedItem = 2026;
            if (Field("_month") is ComboBox monthCombo) monthCombo.SelectedIndex = 10;
            if (Field("_day") is ComboBox dayCombo) dayCombo.SelectedIndex = 20;
            if (Field("_hour") is ComboBox hourCombo) hourCombo.SelectedIndex = 20;
            if (Field("_minute") is ComboBox minuteCombo) minuteCombo.SelectedIndex = 15;
            if (Field("_second") is ComboBox secondCombo) secondCombo.SelectedIndex = 32;
            if (Field("_dateUnit") is ComboBox dateUnitCombo) dateUnitCombo.SelectedIndex = 1;
            type.GetMethod("ConvertDate", BindingFlags.Instance | BindingFlags.NonPublic)?
                .Invoke(panel, new object[] { true });
            break;

        case 3: // 编码
            if (Editor("_input") is { } encIn) encIn.Text = "史莱姆 <tag> & a b";
            if (Editor("_output") is { } encOut) encOut.Text = "Unicode 转义 / UTF-8 Hex / Base64 / URL / HTML / 哈希的输出会显示在这里";
            break;

        case 5: // Cron
            string? dialect = Environment.GetEnvironmentVariable("THEMELAB_CRON_DIALECT");
            if (dialect == "standard" && Field("_dialect") is ComboBox standardCombo)
                standardCombo.SelectedIndex = 0;
            else if (dialect == "spring" && Field("_dialect") is ComboBox springCombo)
                springCombo.SelectedIndex = 2;
            if (FieldEdit("_field") is { } cronInput)
                cronInput.Text = dialect switch
                {
                    "standard" => "*/5 9-18 * * 1-5",
                    "spring" => "0 0/5 9-18 * * MON-FRI",
                    _ => "0 0/5 9-18 ? * MON-FRI"
                };
            // THEMELAB_CRON_TAB=日 + THEMELAB_CRON_MODE=list：直接停在指定模式的某个字段页签上截图
            string? cronTab = Environment.GetEnvironmentVariable("THEMELAB_CRON_TAB");
            if (cronTab != null && Field("_builder") is { } cronBuilder)
            {
                var bt = cronBuilder.GetType();
                var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var visible = (int[])bt.GetMethod("VisibleFields", flags)!.Invoke(cronBuilder, Array.Empty<object>())!;
                string[] names = { "秒", "分", "时", "日", "月", "周", "年" };
                int index = Array.FindIndex(visible, f => names[f] == cronTab);
                if (index >= 0)
                {
                    bt.GetMethod("OnTabClicked", flags)!.Invoke(cronBuilder, new object[] { index });
                    if (Environment.GetEnvironmentVariable("THEMELAB_CRON_MODE") == "list")
                        bt.GetMethod("SetMode", flags)!.Invoke(cronBuilder, new object[] { 3 });
                }
            }
            break;

        case 4: // HTTP
            // THEMELAB_HTTP_METHOD = GET|POST|PUT|DELETE（默认 POST）
            if (Field("_method") is ComboBox httpMethod)
            {
                string? httpMethodName = Environment.GetEnvironmentVariable("THEMELAB_HTTP_METHOD") ?? "POST";
                int methodIndex = httpMethod.Items.IndexOf(httpMethodName);
                httpMethod.SelectedIndex = methodIndex >= 0 ? methodIndex : 1;
            }
            // Body 单选：THEMELAB_HTTP_CT = none|json|urlencoded|multipart（默认 multipart）。
            // 主程序是反射加载的，ThemeRadioButton 类型编译期不可见，走 Array + 反射
            if (Field("_bodyType") is Array httpBodyType && httpBodyType.Length >= 4)
            {
                int ctIndex = Environment.GetEnvironmentVariable("THEMELAB_HTTP_CT") switch
                {
                    "none" => 0,
                    "json" => 1,
                    "urlencoded" => 2,
                    _ => 3,
                };
                var target = httpBodyType.GetValue(ctIndex);
                target?.GetType().GetProperty("Checked")!.SetValue(target, true);
            }
            if (Field("_encoding") is ComboBox httpEncoding)
            {
                string? httpEnc = Environment.GetEnvironmentVariable("THEMELAB_HTTP_ENC");
                int encIndex = httpEncoding.Items.IndexOf(httpEnc ?? "UTF-8");
                if (encIndex >= 0) httpEncoding.SelectedIndex = encIndex;
            }
            if (FieldEdit("_url") is { } httpUrl)
                httpUrl.Text = "https://httpbin.org/" + (Environment.GetEnvironmentVariable("THEMELAB_HTTP_METHOD") is "GET" or "DELETE" ? "get" : "post");
            if (FieldEdit("_count") is { } httpCount)
                httpCount.Text = Environment.GetEnvironmentVariable("THEMELAB_HTTP_COUNT") ?? "5";
            if (FieldEdit("_threads") is { } httpThreads) httpThreads.Text = "2";
            // 单一参数网格：POST/PUT 时是请求体，GET/DELETE 时拼到 URL
            if (Field("_params") is DataGridView httpParams)
            {
                httpParams.Rows.Add("name", "史莱姆");
                httpParams.Rows.Add("level", "99");
            }
            if (Field("_headers") is DataGridView httpHeaders)
                httpHeaders.Rows.Add("X-Game", "wxd");
            if (Field("_inputTabs") is TabControl httpInputTabs && httpInputTabs.TabPages.Count > 0)
            {
                string? itab = Environment.GetEnvironmentVariable("THEMELAB_HTTP_ITAB");
                httpInputTabs.SelectedIndex = itab != null
                    ? Math.Clamp(int.Parse(itab), 0, httpInputTabs.TabPages.Count - 1)
                    : 0;
            }
            break;
    }
}

// 页签按钮冒烟：点一个已知按钮后把结果字段写进日志，确认事件接线正确
static void RunToolboxActions(TabControl tabs, int tab, string logPath)
{
    if (tab < 0 || tab >= tabs.TabPages.Count) return;
    var page = tabs.TabPages[tab];
    if (page.Controls.Count == 0) return;
    var panel = page.Controls[0];
    var type = panel.GetType();
    object? Field(string name) =>
        type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(panel);
    string? EditorText(string name) => (Field(name) as TextBox)?.Text;
    TextBox? FieldEdit(string name)
    {
        var holder = Field(name);
        return holder?.GetType().GetProperty("Edit")?.GetValue(holder, null) as TextBox;
    }
    bool Click(string text)
    {
        foreach (var c in Walk(panel))
        {
            if (c is System.Windows.Forms.Button b && b.Text == text)
            {
                b.PerformClick();
                return true;
            }
        }
        return false;
    }

    string? result = null;
    string action = "";
    switch (tab)
    {
        case 0:
            action = "格式化";
            Click(action);
            result = EditorText("_txtSource");
            break;
        case 1:
            action = "YAML → JSON";
            Click(action);
            result = EditorText("_editor");
            break;
        case 2:
        {
            action = "填入当前 + 分栏转换";
            Click("填入当前");
            var convertButtons = Walk(panel).OfType<Button>().Where(b => b.Text == "转换").ToList();
            if (convertButtons.Count >= 4)
            {
                foreach (var button in convertButtons)
                    button.PerformClick();
            }
            result = "buttons=" + convertButtons.Count
                + "\n秒结果=" + FieldEdit("_secResult")?.Text
                + "\n毫秒结果=" + FieldEdit("_msResult")?.Text
                + "\n纳秒结果=" + FieldEdit("_nsResult")?.Text
                + "\n时间结果=" + FieldEdit("_dateResult")?.Text
                + "\n报告=" + EditorText("_output");
            break;
        }
        case 3:
            action = "Base64 编码";
            Click(action);
            string b64 = EditorText("_output") ?? "";
            Click("MD5");
            string md5 = EditorText("_output") ?? "";
            string inputBefore = EditorText("_input") ?? "";
            Click("⇄");
            string inputAfter = EditorText("_input") ?? "";
            string outputAfter = EditorText("_output") ?? "";
            result = "base64=" + b64 + "\nmd5=" + md5
                + "\nswap_ok=" + (inputAfter == md5 && outputAfter == inputBefore)
                + "\ninput_after=" + inputAfter;
            break;
        case 4:
            // DROPDOWN=1：点开键单元格的下拉候选并保持住，供截屏验证（不联网、不写保存文件）
            // DROPDOWN=2：只 BeginEdit 不手动下拉，等 2 秒后读 DroppedDown——验证进编辑自动展开有没有生效
            if (Environment.GetEnvironmentVariable("THEMELAB_HTTP_DROPDOWN") is "1" or "2")
            {
                action = "(dropdown)";
                if (Field("_headers") is DataGridView dropGrid && dropGrid.Rows.Count > 0)
                {
                    // DROPDOWN=2/3 模拟用户路径：2 = 空的新行键单元格（用户截图的场景），3 = 已有值的首行
                    int probeRow = Environment.GetEnvironmentVariable("THEMELAB_HTTP_DROPDOWN") == "3"
                        ? 0
                        : dropGrid.Rows.GetLastRow(DataGridViewElementStates.Visible);
                    dropGrid.CurrentCell = dropGrid.Rows[probeRow].Cells[0];
                    bool began = dropGrid.BeginEdit(false);
                    Application.DoEvents();
                    if (dropGrid.EditingControl is ComboBox dropCombo)
                    {
                        if (Environment.GetEnvironmentVariable("THEMELAB_HTTP_DROPDOWN") == "1")
                        {
                            dropCombo.DroppedDown = true;
                            Application.DoEvents();
                        }
                        else
                        {
                            for (int i = 0; i < 20 && !dropCombo.DroppedDown; i++)
                            {
                                Thread.Sleep(100);
                                Application.DoEvents();
                            }
                        }
                        result = "dropdown_opened=" + (dropCombo.DroppedDown ? 1 : 0)
                            + " items=" + dropCombo.Items.Count
                            + " focused=" + dropCombo.Focused
                            + " probeRow=" + probeRow
                            + " text=" + dropCombo.Text;
                    }
                    else
                    {
                        result = "dropdown_opened=0"
                            + " began=" + began
                            + " probeRow=" + probeRow
                            + " rows=" + dropGrid.Rows.Count
                            + " ctl=" + (dropGrid.EditingControl?.GetType().Name ?? "null")
                            + " cellType=" + dropGrid.Rows[probeRow].Cells[0].GetType().Name;
                    }
                }
                else
                {
                    result = "dropdown_opened=0";
                }
                break;
            }
            if (Environment.GetEnvironmentVariable("THEMELAB_HTTP_SEND") == "1")
            {
                action = "发送";
                var statusLabel = (Label)type.GetField("Status", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(panel)!;
                bool clickedSend = Click("发送");
                string final = statusLabel.Text;
                // 异步完成时状态会离开“请求中/压测中”；最多等 50 秒
                for (int i = 0; i < 100 && (final.Contains("请求中") || final.Contains("压测中")); i++)
                {
                    Thread.Sleep(500);
                    Application.DoEvents();
                    final = statusLabel.Text;
                }
                result = "clickedSend=" + clickedSend + "\nstatus=" + final + "\nresp=" + EditorText("_respBody")
                    + "\nreqBody=" + EditorText("_reqBody")
                    + "\nreqLine=" + EditorText("_reqLine");
                // 详情三页并进 _inputTabs：0 参数 / 1 请求头 / 2 响应 / 3 请求 / 4 响应头，TAB 偏移 +2
                string? detailTab = Environment.GetEnvironmentVariable("THEMELAB_HTTP_TAB");
                if (detailTab != null && Field("_inputTabs") is TabControl detail)
                {
                    detail.SelectedIndex = Math.Clamp(int.Parse(detailTab) + 2, 0, detail.TabPages.Count - 1);
                    result += $"\ndetail_tab={detail.SelectedIndex}";
                }
                break;
            }
            action = "(no send)"; // HTTP 页不真发请求，避免 harness 依赖外网
            string bodyType = "";
            if (Field("_bodyType") is Array httpBodyType && httpBodyType.Length >= 4)
            {
                for (int i = 0; i < httpBodyType.Length; i++)
                {
                    var radio = httpBodyType.GetValue(i);
                    if (radio != null && (bool)radio.GetType().GetProperty("Checked")!.GetValue(radio)!)
                        bodyType = (string)radio.GetType().GetProperty("Text")!.GetValue(radio)!;
                }
            }
            result = "method=" + (Field("_method") as ComboBox)?.Text
                + " bodyType=" + bodyType
                + " url=" + (FieldEdit("_url")?.Text ?? "")
                + " count=" + (FieldEdit("_count")?.Text ?? "")
                + " threads=" + (FieldEdit("_threads")?.Text ?? "");

            // 保存→清空→选中自动加载 往返，验证已保存请求功能（不联网）
            if (Field("_savedList") is ListBox savedList && Field("_saveName") is TextBox saveName
                && FieldEdit("_url") is { } rtUrl
                && Field("_params") is DataGridView rtParams
                && Field("_headers") is DataGridView rtHeaders)
            {
                saveName.Text = "harness-往返";
                bool saveClicked = Click("保存");
                rtUrl.Text = "";
                rtParams.Rows.Clear();
                rtHeaders.Rows.Clear();
                savedList.SelectedIndex = -1; // 保存后本来就停在 0，直接再设 0 不触发选中事件
                savedList.SelectedIndex = 0;  // 选中即自动加载
                int paramRows = rtParams.Rows.Cast<DataGridViewRow>().Count(r => !r.IsNewRow);
                int headerRows = rtHeaders.Rows.Cast<DataGridViewRow>().Count(r => !r.IsNewRow);
                bool keepSaved = Environment.GetEnvironmentVariable("THEMELAB_HTTP_KEEP") == "1";
                bool deleteClicked = !keepSaved && Click("删除"); // 默认清理 harness 沙箱里的保存文件；KEEP=1 留着供截图
                result += $"\nsave_clicked={saveClicked} load_url={rtUrl.Text} load_params={paramRows} "
                    + $"load_headers={headerRows} delete_clicked={deleteClicked}";
            }
            break;
        case 5:
        {
            if (Environment.GetEnvironmentVariable("THEMELAB_CRON_ACTION") == "reference")
            {
                action = "语法参考";
                result = "clicked=" + Click(action) + "\n" + EditorText("_output");
                break;
            }

            action = "(builder drive)";
            var split = Field("_split") as SplitContainer;
            var builder = Field("_builder") as Control;
            var border = Field("_border") as Control;
            var output = Field("_output") as TextBox;
            if (split == null || builder == null || output == null)
            {
                result = "split/builder/output missing";
                break;
            }

            var bt = builder.GetType();
            object? BField(string name) => bt.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(builder);
            object? BCall(string name, params object?[] args) =>
                bt.GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(builder, args);
            string Expr() => bt.GetProperty("Expression")?.GetValue(builder)?.ToString() ?? "?";
            string DialectName() => bt.GetProperty("Dialect")?.GetValue(builder)?.ToString() ?? "?";
            string InputText()
            {
                var holder = Field("_field");
                return holder?.GetType().GetProperty("Edit")?.GetValue(holder, null) is TextBox edit ? edit.Text : "";
            }
            var options = BField("_options") as FlowLayoutPanel;
            var fieldGrids = BField("_fieldGrids") as Dictionary<int, FlowLayoutPanel>;
            List<Control> OptionFields() =>
                options?.Controls.OfType<Control>().Where(c => c.GetType().Name == "ThemeField").ToList() ?? new();
            TextBox? EditOf(Control field) => Walk(field).OfType<TextBox>().FirstOrDefault();
            void SetOptionField(int index, string text)
            {
                var field = OptionFields().ElementAtOrDefault(index);
                if (field != null) EditOf(field)!.Text = text;
            }
            void SetOptionCombo(int index, int selected)
            {
                var combos = options?.Controls.OfType<ComboBox>().ToList() ?? new();
                if (index < combos.Count) combos[index].SelectedIndex = selected;
            }
            FlowLayoutPanel? ActiveGrid()
            {
                int active = (int)(BField("_activeField") ?? -1);
                return fieldGrids != null && fieldGrids.TryGetValue(active, out var found) ? found : null;
            }
            void ClickGridValue(int value)
            {
                var grid = ActiveGrid();
                if (grid == null) return;
                foreach (CheckBox check in grid.Controls.OfType<CheckBox>())
                {
                    if (check.Tag is int v && v == value)
                    {
                        check.Checked = !check.Checked;
                        return;
                    }
                }
            }

            if (Environment.GetEnvironmentVariable("THEMELAB_CRON_ACTION") == "tabstress")
            {
                var stressDialect = Field("_dialect") as ComboBox;
                if (stressDialect == null)
                {
                    result = "dialect combo missing";
                    break;
                }
                stressDialect.SelectedIndex = 2; // Spring：日/周不互斥，六个页签都能停在列表模式

                var fields = (int[])(BCall("VisibleFields") ?? Array.Empty<int>());
                var sets = BField("_selected") as System.Collections.Generic.HashSet<int>[];
                if (sets == null)
                {
                    result = "selected sets missing";
                    break;
                }
                foreach (var set in sets) set.Clear();

                var picks = new Dictionary<int, int>
                {
                    [0] = 7, [1] = 13, [2] = 21, [3] = 17, [4] = 9, [5] = 3, [6] = 2033
                };
                for (int i = 0; i < fields.Length; i++)
                {
                    BCall("OnTabClicked", i);
                    BCall("SetMode", 3);
                    ClickGridValue(picks[fields[i]]);
                }

                const int rounds = 240;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                for (int n = 0; n < rounds; n++)
                    BCall("OnTabClicked", n % fields.Length);
                watch.Stop();

                var flags = BindingFlags.Static | BindingFlags.NonPublic;
                var valuesOf = bt.GetMethod("ValuesOf", flags)!;
                var valueLabel = bt.GetMethod("ValueLabel", flags)!;
                IEnumerable<int> ValuesOfField(int field) =>
                    ((System.Collections.IEnumerable)valuesOf.Invoke(null, new object[] { field })!).Cast<int>();

                var report = new List<string>
                {
                    $"tabstress rounds={rounds} totalMs={watch.ElapsedMilliseconds} avgMs={watch.Elapsed.TotalMilliseconds / rounds:F2}",
                };
                bool allOk = true;
                foreach (int field in fields)
                {
                    BCall("OnTabClicked", Array.IndexOf(fields, field));
                    var activeGrid = ActiveGrid();
                    var visibleChecks = activeGrid!.Controls.OfType<CheckBox>().Where(c => c.Visible).ToList();
                    var expectedValues = ValuesOfField(field).ToList();
                    var expectedLabels = expectedValues
                        .Select(v => (string)valueLabel.Invoke(null, new object[] { field, v })!).ToList();
                    var actualLabels = visibleChecks.Select(c => c.Text).ToList();
                    var actualChecked = visibleChecks
                        .Where(c => c.Checked && c.Tag is int)
                        .Select(c => (int)c.Tag!)
                        .OrderBy(v => v)
                        .ToList();
                    bool labelsOk = visibleChecks.Count == expectedValues.Count
                                    && actualLabels.SequenceEqual(expectedLabels);
                    bool stateOk = actualChecked.SequenceEqual(new[] { picks[field] })
                                   && sets[field].SetEquals(new[] { picks[field] });
                    allOk &= labelsOk && stateOk;
                    report.Add($"field={field} checks={visibleChecks.Count}/{expectedValues.Count} "
                               + $"labels={labelsOk} state={stateOk}");
                }

                int expectedTotal = fields.Sum(f => ValuesOfField(f).Count());
                int totalChecks = fieldGrids?.Values.Sum(g => g.Controls.OfType<CheckBox>().Count()) ?? -1;
                bool gridsOk = fieldGrids != null && fieldGrids.Count == fields.Length && totalChecks == expectedTotal;
                allOk &= gridsOk;
                report.Add($"grids={fieldGrids?.Count ?? -1} checks={totalChecks}/{expectedTotal} stable={gridsOk}");

                void Timed(string name, int count, Action act)
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    for (int i = 0; i < count; i++) act();
                    sw.Stop();
                    report.Add($"{name} count={count} totalMs={sw.ElapsedMilliseconds} "
                               + $"avgMs={sw.Elapsed.TotalMilliseconds / count:F2}");
                }

                var activeFieldInfo = bt.GetField("_activeField", BindingFlags.Instance | BindingFlags.NonPublic)!;
                BCall("OnTabClicked", 0);
                Timed("refresh-mode", 100, () => BCall("RefreshModeRadios"));
                Timed("refresh-options", 100, () => BCall("RefreshOptions"));
                Timed("refresh-grid-same", 100, () => BCall("RefreshGrid"));
                int alternate = 0;
                int[] gridFieldCycle = { 0, 2, 3, 4, 5, 1 };
                Timed("refresh-grid", 100, () =>
                {
                    activeFieldInfo.SetValue(builder, gridFieldCycle[alternate++ % gridFieldCycle.Length]);
                    BCall("RefreshGrid");
                });
                Timed("scroll-reset", 1000, () => ActiveGrid()!.AutoScrollPosition = Point.Empty);

                activeFieldInfo.SetValue(builder, -1);
                BCall("OnTabClicked", 1);
                ClickGridValue(0);
                ClickGridValue(1);
                var minuteGrid = ActiveGrid()!;
                var minuteChecks = minuteGrid.Controls.OfType<CheckBox>().Where(c => c.Visible && c.Checked)
                    .Select(c => (int)c.Tag!).OrderBy(v => v).ToList();
                report.Add($"final=minute checked={string.Join(",", minuteChecks)} expr={Expr()} allOk={allOk}");
                result = string.Join("\n", report);
                break;
            }

            if (Environment.GetEnvironmentVariable("THEMELAB_CRON_ACTION") == "selectall")
            {
                var names = new[] { "秒", "分", "时", "日", "月", "周", "年" };
                var visibleFields = (int[])(BCall("VisibleFields") ?? Array.Empty<int>());
                int dayIndex = Array.FindIndex(visibleFields, f => names[f] == "日");
                BCall("OnTabClicked", dayIndex);
                BCall("SetMode", 3);

                bool clickedAll = Click("全选");
                var dayChecks = ActiveGrid()?.Controls.OfType<CheckBox>().ToList() ?? new List<CheckBox>();
                string allExpr = Expr();
                bool allChecked = dayChecks.Count > 0 && dayChecks.All(c => c.Checked);
                bool clickedNone = Click("取消全选");
                string noneExpr = Expr();
                bool noneChecked = dayChecks.Count > 0 && dayChecks.All(c => !c.Checked);

                result = $"allClicked={clickedAll} checks={dayChecks.Count} allChecked={allChecked} expr={allExpr}\n"
                       + $"noneClicked={clickedNone} noneChecked={noneChecked} expr={noneExpr}";
                break;
            }

            if (Environment.GetEnvironmentVariable("THEMELAB_CRON_ACTION") == "quartzday")
            {
                var names = new[] { "秒", "分", "时", "日", "月", "周", "年" };
                var vf = (int[])(BCall("VisibleFields") ?? Array.Empty<int>());
                int domIdx = Array.FindIndex(vf, f => names[f] == "日");
                int dowIdx = Array.FindIndex(vf, f => names[f] == "周");
                var sets = BField("_selected") as System.Collections.Generic.HashSet<int>[];
                string defaultExpr = Expr();

                BCall("OnTabClicked", domIdx);
                ClickGridValue(15);
                string domExpr = Expr();
                bool domBefore = sets![3].Contains(15);

                BCall("OnTabClicked", dowIdx);
                ClickGridValue(1);
                bool domCleared = sets[3].Count == 0;
                string dowExpr = Expr();
                result = $"default={defaultExpr}\ndom={domExpr} domBefore={domBefore}\n"
                       + $"dow={dowExpr} domCleared={domCleared}";
                break;
            }

            if (Environment.GetEnvironmentVariable("THEMELAB_CRON_ACTION") == "example")
            {
                var exampleDialect = Field("_dialect") as ComboBox;
                if (exampleDialect == null)
                {
                    result = "dialect combo missing";
                    break;
                }

                var names = new[] { "秒", "分", "时", "日", "月", "周", "年" };
                var report = new List<string>();
                bool allOk = true;
                foreach (int dialectIndex in new[] { 1, 0, 2 })
                {
                    exampleDialect.SelectedIndex = dialectIndex;
                    string dialect = DialectName();
                    string previous = "";
                    var seen = new HashSet<string>();
                    for (int i = 0; i < 6; i++)
                    {
                        bool clicked = Click("示例");
                        string input = InputText();
                        string expr = Expr();
                        int active = (int)(BField("_activeField") ?? -1);
                        string activeName = active >= 0 && active < names.Length ? names[active] : "?";
                        var modes = (int[])BField("_modes")!;
                        var selectedSets = BField("_selected") as System.Collections.Generic.HashSet<int>[];
                        string state = string.Join(" ", Enumerable.Range(0, 7)
                            .Select(f => $"{names[f]}:{modes[f]}{(selectedSets != null && modes[f] == 3 ? "[" + selectedSets[f].Count + "]" : "")}"));
                        bool parseOk = output!.Text.Contains("接下来 10 次") && !output.Text.StartsWith("解析失败");
                        bool synced = input.Trim() == expr && expr.Length > 0;
                        bool changed = input != previous;
                        allOk &= clicked && parseOk && synced && changed;
                        seen.Add(expr);
                        previous = input;
                        report.Add($"dialect={dialect} clicked={clicked} synced={synced} parse={parseOk} changed={changed} "
                                   + $"active={activeName} expr={expr} | {state}");
                    }
                    report.Add($"dialect={dialect} distinct={seen.Count}/6");
                    allOk &= seen.Count >= 2;
                }
                report.Add("allOk=" + allOk);
                result = string.Join("\n", report);
                break;
            }

            var lines = new List<string>
            {
                $"dims split={split.Bounds} dist={split.SplitterDistance} p1={split.Panel1.Bounds} p2={split.Panel2.Bounds} "
                + $"builder={builder.Bounds} border={border?.Bounds} output={output.Bounds} client={output.ClientSize} "
                + $"pos0={output.GetPositionFromCharIndex(0)} len={output.TextLength} font={output.Font.Name}/{output.Font.SizeInPoints}"
            };
            void Step(string name) =>
                lines.Add($"{name}: expr={Expr()} dialect={DialectName()} input={InputText()}");

            Step("default");
            BCall("OnTabClicked", 1);
            BCall("SetMode", 1);
            SetOptionField(0, "10");
            SetOptionField(1, "20");
            Step("minute-range");
            BCall("SetMode", 2);
            SetOptionField(0, "0");
            SetOptionField(1, "5");
            Step("minute-step");
            BCall("OnTabClicked", 0);
            BCall("SetMode", 3);
            ClickGridValue(0);
            ClickGridValue(10);
            Step("second-grid");
            BCall("OnTabClicked", 3);
            BCall("SetMode", 4);
            SetOptionCombo(0, 1);
            SetOptionField(0, "2");
            Step("dom-L2");
            BCall("OnTabClicked", 5);
            BCall("SetMode", 4);
            SetOptionCombo(0, 4);
            SetOptionCombo(1, 1);
            SetOptionField(0, "3");
            Step("dow-fri#3");
            BCall("OnTabClicked", 3);
            BCall("SetMode", 1);
            SetOptionField(0, "15");
            SetOptionField(1, "20");
            Step("dom-range-auto-q");
            BCall("OnTabClicked", 6);
            BCall("SetMode", 1);
            SetOptionField(0, "2027");
            SetOptionField(1, "2030");
            Step("year-range");

            var dialectCombo = Field("_dialect") as ComboBox;
            if (dialectCombo == null)
            {
                result = "dialect combo missing";
                break;
            }
            dialectCombo.SelectedIndex = 0;
            Step("switch-standard");
            dialectCombo.SelectedIndex = 2;
            Step("switch-spring");
            BCall("OnTabClicked", 5);
            BCall("SetMode", 4);
            SetOptionCombo(0, 4);
            SetOptionCombo(1, 1);
            SetOptionField(0, "3");
            Step("spring-dow#3");

            string[] fieldNames = { "秒", "分", "时", "日", "月", "周", "年" };
            var visible = (int[])(BCall("VisibleFields") ?? Array.Empty<int>());
            lines.Add("tabs=" + string.Join("/", visible.Select(i => fieldNames[i])));
            result = string.Join("\n", lines);
            break;
        }
    }
    File.AppendAllText(logPath, $"actions tab={tab} click={action}\n{result}\n----\n");
}

// 递归遍历控件树（含 DockContent 之类嵌套容器）
static IEnumerable<Control> Walk(Control root)
{
    foreach (Control c in root.Controls)
    {
        yield return c;
        foreach (var child in Walk(c))
            yield return child;
    }
}

static class Native
{
    public const int LVM_GETHEADER = 0x100D;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern bool InvalidateRect(IntPtr h, IntPtr rect, bool erase);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern bool UpdateWindow(IntPtr h);

    [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    public static extern int SetWindowTheme(IntPtr h, string? subAppName, string? subColorSet);
}
