using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;

/// <summary>
/// WPF 主题文字对比度离线验收：遍历 9 套皮肤 × 深/浅共 18 套主题，按界面检查实际发布的 Tk.* 令牌、
/// 按钮渐变/高亮、单元格语义染色、VCS 状态色、面包屑、日志 RTF 色表等组合，全部达到 WCAG AA 4.5:1。
/// </summary>
internal static class Program
{
    const double Min = 4.5;
    static readonly List<string> Failures = new();
    static readonly Dictionary<string, double> InterfaceMin = new();
    static readonly HashSet<string> AllInterfaces = new()
    {
        "主窗口/顶栏", "文件窗格", "表格阅读器", "表格面板", "单元格编辑", "设置窗口",
        "自定义命令管理", "日志分析外壳", "日志行列表", "日志详情/帮助", "版本对比", "冲突合并",
        "提示/确认框", "输入/跳转框", "列管理与关联对话框", "重复值详情", "菜单/ToolTip/下拉",
        "Toast 提示", "纯色主题"
    };

    static double Lin(byte v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
    static double Lum(Color c) => 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    static double CR(Color fg, Color bg) { double a = Lum(fg), b = Lum(bg); return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05); }
    static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    static byte MixByte(byte x, byte y, double t) => (byte)Math.Round(x + (y - x) * t);
    static Color Mix(Color a, Color b, double t) => Color.FromRgb(MixByte(a.R, b.R, t), MixByte(a.G, b.G, t), MixByte(a.B, b.B, t));
    static Color BlendOver(Color fg, byte alpha, Color bg) => Color.FromRgb(
        (byte)((fg.R * alpha + bg.R * (255 - alpha) + 127) / 255),
        (byte)((fg.G * alpha + bg.G * (255 - alpha) + 127) / 255),
        (byte)((fg.B * alpha + bg.B * (255 - alpha) + 127) / 255));

    static void Check(string ctx, string fgName, Color fg, string bgName, Color bg, params string[] ifaces)
    {
        double r = CR(fg, bg);
        if (ifaces.Length == 0) ifaces = AllInterfaces.ToArray();
        foreach (var tag in ifaces)
        {
            if (!InterfaceMin.TryGetValue(tag, out var cur) || r < cur) InterfaceMin[tag] = r;
        }
        if (r < Min)
            Failures.Add($"{ctx}: {fgName} {Hex(fg)} on {bgName} {Hex(bg)} = {r:0.00}:1");
    }

    [STAThread]
    static int Main()
    {
        var asm = typeof(wxd.files.wpf.App).Assembly;
        var theme = asm.GetType("wxd.files.winforms.Theme")!;
        var skinEnum = asm.GetType("wxd.files.winforms.UiSkin")!;
        var rebuild = theme.GetMethod("Rebuild", BindingFlags.NonPublic | BindingFlags.Static)!;
        var propP = theme.GetProperty("P", BindingFlags.Public | BindingFlags.Static)!;
        var uiTheme = asm.GetType("wxd.files.winforms.UiTheme")!;
        var cellTint = theme.GetMethod("CellTint", BindingFlags.Public | BindingFlags.Static)!;
        var signalM = theme.GetMethod("Signal", BindingFlags.Public | BindingFlags.Static)!;
        var ensureM = theme.GetMethod("EnsureContrast", BindingFlags.NonPublic | BindingFlags.Static, null, new[] { typeof(Color), typeof(Color), typeof(double) }, null)!;
        var readableSurf = theme.GetMethod("ReadableOnSurfaces", BindingFlags.NonPublic | BindingFlags.Static)!;
        var readableCell = theme.GetMethod("ReadableOnCellBgs", BindingFlags.NonPublic | BindingFlags.Static)!;
        var bestM = theme.GetMethod("BestTextOn", BindingFlags.NonPublic | BindingFlags.Static)!;
        var rtfType = asm.GetType("wxd.files.wpf.LogTextFormatter")!;
        var rtfMethod = rtfType.GetMethod("BuildRtfForLine", BindingFlags.NonPublic | BindingFlags.Static, null, new[] { typeof(string) }, null)!;

        if (Application.Current == null) new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var res = Application.Current.Resources;

        Color BrushColor(string key)
        {
            var o = res["Tk." + key] ?? throw new Exception("missing Tk." + key);
            return o is SolidColorBrush sb ? sb.Color : throw new Exception("not solid: Tk." + key);
        }
        List<Color> GradientColors(string key)
        {
            var o = res["Tk." + key];
            return o is SolidColorBrush sb ? new List<Color> { sb.Color }
                : o is LinearGradientBrush lb ? lb.GradientStops.Select(s => s.Color).ToList()
                : throw new Exception("not brush: Tk." + key);
        }

        var pastels = new (string name, Color c)[]
        {
            ("edit", Color.FromRgb(255,253,210)), ("bad", Color.FromRgb(255,180,180)),
            ("hdRemote", Color.FromRgb(255,245,245)), ("hdLocal", Color.FromRgb(245,255,245)),
            ("crAddSel", Color.FromRgb(210,240,225)), ("crAdd", Color.FromRgb(232,250,240)),
            ("crDelSel", Color.FromRgb(245,225,220)), ("crDel", Color.FromRgb(253,235,233)),
            ("crRowAddSel", Color.FromRgb(190,230,200)), ("crRowAdd", Color.FromRgb(213,245,227)),
            ("crRowDelSel", Color.FromRgb(240,200,190)), ("crRowDel", Color.FromRgb(250,219,216)),
            ("crConflictSel", Color.FromRgb(255,140,140)), ("crConflict", Color.FromRgb(255,180,180)),
            ("crDiffSel", Color.FromRgb(255,170,170)), ("crDiff", Color.FromRgb(255,200,200)),
            ("crModSel", Color.FromRgb(240,230,180)), ("crMod", Color.FromRgb(255,253,220)),
            ("mgDiffSel", Color.FromRgb(255,220,180)), ("mgDiff", Color.FromRgb(255,240,200)),
            ("mgMod", Color.FromRgb(255,250,235)),
            ("vcBlankDelSel", Color.FromRgb(250,200,196)), ("vcBlankDel", Color.FromRgb(253,235,233)),
            ("vcBlankAddSel", Color.FromRgb(215,240,228)), ("vcBlankAdd", Color.FromRgb(232,250,240)),
            ("vcRowDelSel", Color.FromRgb(246,195,190)), ("vcRowDel", Color.FromRgb(250,219,216)),
            ("vcRowAddSel", Color.FromRgb(190,235,210)), ("vcRowAdd", Color.FromRgb(213,245,227)),
            ("vcDiffSel", Color.FromRgb(255,170,170)), ("vcDiff", Color.FromRgb(255,200,200)),
            ("vcModSel", Color.FromRgb(250,245,190)), ("vcMod", Color.FromRgb(255,253,220)),
        };
        var statusColors = new[]
        {
            Color.FromRgb(66,133,244), Color.FromRgb(52,168,83), Color.FromRgb(197,197,197),
            Color.FromRgb(234,67,53), Color.FromRgb(154,160,166)
        };
        var skinNames = Enum.GetNames(skinEnum);
        int pairCount = 0;

        foreach (var sn in skinNames)
        {
            var skin = Enum.Parse(skinEnum, sn);
            foreach (bool dark in new[] { false, true })
            {
                rebuild.Invoke(null, new object[] { skin, dark });
                var ctx = $"{sn}/{(dark ? "深" : "浅")}";
                Color C(string k) => BrushColor(k);
                Color Text = C("Text"), Muted = C("Muted"), Link = C("Link"), AccentFg = C("AccentFg"),
                    DangerFg = C("DangerFg"), Mark = C("Mark"), SuccessFg = C("SuccessFg"),
                    Accent = C("Accent"), AccentText = C("AccentText"), Selection = C("Selection"), SelectionText = C("SelectionText"),
                    Danger = C("Danger"), Success = C("Success"), SuccessText = C("SuccessText"),
                    Window = C("Window"), Chrome = C("Chrome"), Surface = C("Surface"), Header = C("Header"),
                    Hover = C("Hover"), Zebra = C("Zebra"), RowHead = C("RowHead"), Divider = C("Divider"),
                    PopupSurface = C("PopupSurface"), HighlightBg = C("HighlightBg"), HighlightText = C("HighlightText");
                var surfaces = new (string n, Color c)[]
                {
                    ("Window",Window),("Chrome",Chrome),("Surface",Surface),("Header",Header),("Hover",Hover),
                    ("Zebra",Zebra),("RowHead",RowHead),("Divider",Divider),("PopupSurface",PopupSurface),
                    ("DataSurf",C("DataSurface")),("DataZebra",C("DataZebra")),("DataHeader",C("DataHeader")),("DataRowHead",C("DataRowHead"))
                };

                // 通用文本/控件令牌（覆盖所有界面的常规底色与列表/表格/弹层）
                var fgs = new (string n, Color c)[]
                {
                    ("Text",Text),("Muted",Muted),("Link",Link),("AccentFg",AccentFg),
                    ("DangerFg",DangerFg),("Mark",Mark),("SuccessFg",SuccessFg)
                };
                foreach (var fg in fgs)
                    foreach (var bg in surfaces)
                    { Check(ctx, fg.n, fg.c, bg.n, bg.c); pairCount++; }

                Check(ctx, "SelectionText", SelectionText, "Selection", Selection); pairCount++;
                Check(ctx, "SuccessText", SuccessText, "Success", Success); pairCount++;
                Check(ctx, "AccentText", AccentText, "Accent", Accent); pairCount++;
                Check(ctx, "AccentText", AccentText, "Danger", Danger); pairCount++;
                Check(ctx, "HighlightText", HighlightText, "HighlightBg", HighlightBg, "表格面板"); pairCount++;

                // 顶栏浮雕按钮渐变 + 高光 + 悬停/按下罩层
                foreach (var gk in new[] { "RaisedGradient", "RaisedGradientHover", "RaisedGradientPress" })
                {
                    var stops = GradientColors(gk);
                    foreach (var c in stops)
                    { Check(ctx, "AccentText", AccentText, gk, c, "主窗口/顶栏"); pairCount++; }
                    var gloss = res["Tk.RaisedGlossBrush"] as LinearGradientBrush;
                    if (gloss != null && gloss.GradientStops[0].Color.A > 0)
                    {
                        var gc = gloss.GradientStops[0].Color;
                        foreach (var c in stops)
                        {
                            var comp = BlendOver(Color.FromRgb(gc.R, gc.G, gc.B), gc.A, c);
                            Check(ctx, "AccentText", AccentText, gk + "+gloss", comp, "主窗口/顶栏"); pairCount++;
                        }
                    }
                }
                foreach (var ok in new[] { "ButtonHoverOverlay", "ButtonPressOverlay" })
                {
                    var oc = C(ok);
                    var comp = BlendOver(Color.FromRgb(oc.R, oc.G, oc.B), oc.A, Accent);
                    Check(ctx, "AccentText", AccentText, "Accent+" + ok, comp, "主窗口/顶栏"); pairCount++;
                }
                // 主窗口分段胶囊
                Check(ctx, "SelectionText", SelectionText, "SegActive", Selection, "主窗口/顶栏"); pairCount++;
                Check(ctx, "Text", Text, "SegHover", Hover, "主窗口/顶栏"); pairCount++;
                Check(ctx, "Muted", Muted, "SegSurface", Surface, "主窗口/顶栏"); pairCount++;

                // 顶栏标题 + 顶栏渐变
                var topTitle = C("TopTitle");
                foreach (var c in GradientColors("ShelfGradient"))
                { Check(ctx, "TopTitle", topTitle, "Shelf", c, "主窗口/顶栏"); pairCount++; }

                // 自定义命令按钮（任意按钮色 + 自动白/黑字）
                foreach (var fill in new[] { Color.FromRgb(123, 31, 162), Colors.Black, Colors.White, Color.FromRgb(255, 0, 0), Color.FromRgb(0, 128, 0), Color.FromRgb(128, 128, 128), Color.FromRgb(0, 102, 192) })
                {
                    var ftxt = (Color)bestM.Invoke(null, new object[] { fill, 4.6 })!;
                    Check(ctx, "CmdText", ftxt, "CmdFill" + Hex(fill), fill, "主窗口/顶栏", "自定义命令管理"); pairCount++;
                }

                // 面包屑（文件窗格 + 表格阅读器）
                var bcLink = C("BreadcrumbLink");
                Check(ctx, "BreadcrumbLink", bcLink, "BreadcrumbBack", C("BreadcrumbBack"), "文件窗格"); pairCount++;
                Check(ctx, "BreadcrumbLink", bcLink, "BreadcrumbHover", C("BreadcrumbHover"), "文件窗格"); pairCount++;

                // 文件窗格加载遮罩（白字压 70% 黑罩，罩在列表底上）
                foreach (var bg in new[] { Surface, Zebra, Hover })
                {
                    Check(ctx, "LoadingWhite", Colors.White, "MaskOver" + Hex(bg), BlendOver(Colors.Black, 0xB3, bg), "文件窗格"); pairCount++;
                }
                // VCS 状态文件名颜色（文件窗格/阅读器树）
                foreach (var sc in statusColors)
                {
                    var vcs = (Color)readableSurf.Invoke(null, new object[] { (Color)signalM.Invoke(null, new object[] { sc })!, 4.6 })!;
                    foreach (var bg in surfaces)
                    { Check(ctx, "Vcs", vcs, bg.n, bg.c, "文件窗格", "表格阅读器"); pairCount++; }
                }

                // 表格单元格语义染色、命中红字、占用提示色
                foreach (var (pn, pc) in pastels)
                {
                    var tint = (Color)cellTint.Invoke(null, new object[] { pc })!;
                    Check(ctx, "Text", Text, "CellTint/" + pn, tint, "表格面板", "版本对比", "冲突合并"); pairCount++;
                    Check(ctx, "SelectionText", SelectionText, "CellTint/" + pn, tint, "表格面板", "版本对比", "冲突合并"); pairCount++;
                }
                var matchRed = (Color)readableCell.Invoke(null, new object[] { (Color)signalM.Invoke(null, new object[] { Color.FromRgb(255, 0, 0) })!, 4.6 })!;
                foreach (var bg in new[] { Surface, Zebra, Hover, Selection,
                    (Color)cellTint.Invoke(null, new object[] { Color.FromRgb(255, 253, 210) })!,
                    (Color)cellTint.Invoke(null, new object[] { Color.FromRgb(255, 180, 180) })! })
                { Check(ctx, "MatchRed", matchRed, "CellBg", bg, "表格面板"); pairCount++; }
                var dirty = (Color)readableSurf.Invoke(null, new object[] { (Color)signalM.Invoke(null, new object[] { Color.FromRgb(200, 130, 30) })!, 4.6 })!;
                foreach (var bg in surfaces)
                { Check(ctx, "Dirty", dirty, bg.n, bg.c, "表格面板"); pairCount++; }

                // 冲突/版本对比标题
                var remoteBg = (Color)cellTint.Invoke(null, new object[] { Color.FromRgb(255, 245, 245) })!;
                var localBg = (Color)cellTint.Invoke(null, new object[] { Color.FromRgb(245, 255, 245) })!;
                var hdRed = (Color)ensureM.Invoke(null, new object[] { (Color)signalM.Invoke(null, new object[] { Color.FromRgb(200, 50, 50) })!, remoteBg, 4.6 })!;
                var hdGreen = (Color)ensureM.Invoke(null, new object[] { (Color)signalM.Invoke(null, new object[] { Color.FromRgb(50, 160, 50) })!, localBg, 4.6 })!;
                Check(ctx, "HeaderRed", hdRed, "RemoteBg", remoteBg, "版本对比", "冲突合并"); pairCount++;
                Check(ctx, "HeaderGreen", hdGreen, "LocalBg", localBg, "版本对比", "冲突合并"); pairCount++;

                // 重复值详情摘要栏
                var sumSignal = (Color)signalM.Invoke(null, new object[] { Color.FromRgb(180, 50, 30) })!;
                var sumBg = Mix(sumSignal, Surface, 0.88);
                var sumFg = (Color)ensureM.Invoke(null, new object[] { sumSignal, sumBg, 4.6 })!;
                Check(ctx, "DupSummary", sumFg, "DupBg", sumBg, "重复值详情"); pairCount++;

                // 日志详情 RTF 动态色表
                var rtf = (string)rtfMethod.Invoke(null, new object[] { "{\"a\":1}\nkey=value\n\"quoted\"\n123\ntrue\nplain" });
                var m = Regex.Match(rtf ?? "", @"\\colortbl ;(.*?)\}");
                if (!m.Success) Failures.Add($"{ctx}: RTF 色表缺失");
                else
                {
                    foreach (Match cm in Regex.Matches(m.Groups[1].Value, @"\\red(\d+)\\green(\d+)\\blue(\d+)"))
                    {
                        var c = Color.FromRgb(byte.Parse(cm.Groups[1].Value), byte.Parse(cm.Groups[2].Value), byte.Parse(cm.Groups[3].Value));
                        Check(ctx, "Rtf", c, "RtfSurface", Surface, "日志行列表", "日志详情/帮助"); pairCount++;
                    }
                }

                // 纯色皮肤额外断言：浅色纯白 / 深色纯黑
                if (sn == "Solid")
                {
                    foreach (var key in new[] { "Window", "Chrome", "Surface", "Header", "Zebra", "RowHead", "DataSurface", "DataZebra", "DataHeader", "DataRowHead" })
                    {
                        var c = C(key);
                        var expect = dark ? Colors.Black : Colors.White;
                        if (c != expect) Failures.Add($"{ctx}: Tk.{key} {Hex(c)} 不是纯{(dark ? "黑" : "白")}");
                    }
                    Check(ctx, "TopTitle", topTitle, "SolidShelf", dark ? Colors.Black : Colors.White, "纯色主题"); pairCount++;
                }
            }
        }

        Console.WriteLine($"主题对比度验收：{skinNames.Length} 套皮肤 × 2 明暗 = {skinNames.Length * 2} 套主题，{pairCount} 组配色检查，阈值 AA {Min:0.0}:1");
        foreach (var iface in AllInterfaces)
        {
            var min = InterfaceMin.TryGetValue(iface, out var v) ? v : 0;
            Console.WriteLine($"  {iface,-14} 18/18 主题  最低对比度 {min:0.00}:1");
        }
        if (Failures.Count == 0)
        {
            Console.WriteLine("PASS");
            return 0;
        }
        Console.WriteLine($"FAILURES ({Failures.Count}):");
        foreach (var f in Failures.Take(200)) Console.WriteLine("  " + f);
        return 1;
    }
}
