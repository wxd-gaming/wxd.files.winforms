using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace wxd.files.winforms;

/// <summary>
/// 带壁纸底的窗体基类：启用背景图时整窗铺壁纸（各玻璃面板再按自己的
/// 位置取切片+遮罩，拼接保持连续）；未启用时退回主题底色，与普通窗体一致。
/// </summary>
public class WallpaperForm : Form
{
    private bool _firstShowHandled;
    private EventHandler? _onIdleRestore;
    private System.Windows.Forms.Timer? _restoreTimer;

    protected override CreateParams CreateParams
    {
        get
        {
            // WS_EX_COMPOSITED：开窗/布局风暴时子控件先合成再一次性上屏，
            // 逐个面板直绘在壁纸底上会连环闪
            var cp = base.CreateParams;
            cp.ExStyle |= 0x02000000;
            return cp;
        }
    }

    protected override void SetVisibleCore(bool value)
    {
        // 首次显示先以全透明 layered 窗口上屏：布局、异步加载、原生列表主题化与首帧壁纸合成
        // 都在不可见期完成，消息队列排空（首帧已绘制完）后再恢复不透明。
        // 否则首帧是实底+白列头/黑列表的中间态，壁纸随后逐块补齐，用户看到的就是开窗连环闪。
        if (value && !_firstShowHandled && !DesignMode)
        {
            _firstShowHandled = true;
            try
            {
                Opacity = 0d;
                base.SetVisibleCore(true);
                BeginInvoke(new Action(ArmRestoreOpacity));
            }
            catch
            {
                Opacity = 1d;
            }
            return;
        }
        base.SetVisibleCore(value);
    }

    // Application.Idle = 消息队列排空，此刻首帧合成必然已绘制；500ms 定时兜底防止 Idle 提前触发
    private void ArmRestoreOpacity()
    {
        if (IsDisposed || !IsHandleCreated) return;
        _onIdleRestore = (_, _) =>
        {
            Application.Idle -= _onIdleRestore;
            _onIdleRestore = null;
            StopRestoreTimer();
            RestoreOpacity();
        };
        Application.Idle += _onIdleRestore;
        _restoreTimer = new System.Windows.Forms.Timer { Interval = 500 };
        _restoreTimer.Tick += (_, _) =>
        {
            StopRestoreTimer();
            if (_onIdleRestore != null)
            {
                Application.Idle -= _onIdleRestore;
                _onIdleRestore = null;
            }
            RestoreOpacity();
        };
        _restoreTimer.Start();
    }

    // Idle 可能赶在页签条等控件的首轮 WM_PAINT 之前触发：恢复不透明前先强制同步画完
    // 整棵子树，否则屏幕上第一帧就是 comctl32 白条/无字页签这类中间态
    private void RestoreOpacity()
    {
        if (!IsDisposed && IsHandleCreated)
        {
            RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero,
                RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN | RDW_UPDATENOW);
        }
        Opacity = 1d;
    }

    private void StopRestoreTimer()
    {
        if (_restoreTimer == null) return;
        _restoreTimer.Stop();
        _restoreTimer.Dispose();
        _restoreTimer = null;
    }

    private const int WM_SETREDRAW = 0x000B;
    private const uint RDW_INVALIDATE = 0x0001;
    private const uint RDW_ERASE = 0x0004;
    private const uint RDW_ALLCHILDREN = 0x0080;
    private const uint RDW_UPDATENOW = 0x0100;

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);

    /// <summary>
    /// 批量改布局期间冻结整窗重绘，改完一次性同步重绘全部子控件再上屏。
    /// 插页签这类操作会触发多轮 WM_PAINT（页签白底、按钮默认色、comctl32 系统灰各露一帧），
    /// WS_EX_COMPOSITED 只保证单轮内合成，轮与轮之间照样上屏；冻结后只 present 最终态。
    /// </summary>
    protected void RedrawSuspended(Action mutate)
    {
        if (!IsHandleCreated || DesignMode)
        {
            mutate();
            return;
        }
        SendMessage(Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
        try
        {
            mutate();
            // 冻结只挡本窗的 WM_PAINT，子控件照画：趁整窗还没合成上屏，
            // 先把页签/列表/按钮全部同步画进合成面，解冻后那一帧才是完整最终态
            RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero,
                RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN | RDW_UPDATENOW);
        }
        finally
        {
            SendMessage(Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
            RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero,
                RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN | RDW_UPDATENOW);
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (!AppBackground.PaintSlice(this, e.Graphics))
            base.OnPaintBackground(e);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        AppBackground.Changed += OnWallpaperChanged;
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        AppBackground.Changed -= OnWallpaperChanged;
        base.OnHandleDestroyed(e);
    }

    private void OnWallpaperChanged()
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(OnWallpaperChanged)); } catch { }
            return;
        }
        Invalidate(true);
    }
}
