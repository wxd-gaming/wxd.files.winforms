using System;

namespace wxd.files.wpf
{
    /// <summary>更新记录展示窗体，显示最近 N 次 Release 的更新日志（对齐 WinForms ChangelogForm）。</summary>
    internal sealed class ChangelogWindow : HelpWindow
    {
        public ChangelogWindow() : base("更新记录", "正在获取更新记录...")
        {
        }

        protected override async void OnWindowLoaded()
        {
            base.OnWindowLoaded();

            string text;
            try
            {
                var notes = await UpdateHelper.GetRecentReleaseNotesAsync(5);
                text = string.IsNullOrWhiteSpace(notes) ? "暂无更新记录。" : notes;
            }
            catch
            {
                text = "获取更新记录失败，请检查网络连接后重试。";
            }

            if (!IsLoaded) return;
            SetContent(text);
            ScrollToTop();
        }
    }
}
