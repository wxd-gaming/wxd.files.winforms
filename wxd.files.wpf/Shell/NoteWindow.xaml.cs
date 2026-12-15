using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    /// <summary>
    /// 笔记主窗体（非模态、单例）：左列表（标题+更新时间）+ 新建/删除/搜索，右侧标题 + RichTextBox 富文本。
    /// 对齐 WinForms NoteForm：1500ms 防抖自动保存、切换/新建/删除/关闭前 FlushSave、Ctrl+S 立即保存。
    /// </summary>
    public partial class NoteWindow : Window
    {
        private sealed class NoteRowVm : INotifyPropertyChanged
        {
            public NoteItem Note { get; }
            public NoteRowVm(NoteItem note) => Note = note;
            public string TitleText => string.IsNullOrEmpty(Note.Title) ? "(无标题)" : Note.Title;
            public string TimeText => Note.UpdatedAt.ToString("yyyy-MM-dd HH:mm:ss");
            public void RaiseTitle() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TitleText)));
            public void RaiseTime() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TimeText)));
            public event PropertyChangedEventHandler? PropertyChanged;
        }

        private List<NoteItem> _allNotes = new();
        private List<NoteItem> _filtered = new();
        private string? _currentId;
        private readonly DispatcherTimer _debounceTimer;
        private readonly DispatcherTimer _statusClearTimer;
        private bool _dirty;
        private bool _suppressContentEvents;
        private bool _suppressListSelection;
        private string _pendingTitle = "";
        private string _pendingRtf = "";
        private string _pendingPlain = "";

        public NoteWindow()
        {
            InitializeComponent();
            AppBackground.AttachWindow(this);
            _debounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            _debounceTimer.Tick += OnDebounceTick;
            _statusClearTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(3000) };
            _statusClearTimer.Tick += (_, _) => { _statusClearTimer.Stop(); lblStatus.Text = ""; };

            PreviewKeyDown += OnWindowPreviewKeyDown;
            DataObject.AddPastingHandler(rtbContent, OnContentPasting);
            Theme.Changed += OnThemeChanged;
            card.IsKeyboardFocusWithinChanged += (_, _) => UpdateCardBorder();
            Closing += (_, _) =>
            {
                _debounceTimer.Stop();
                FlushSave();
            };
            Closed += (_, _) =>
            {
                Theme.Changed -= OnThemeChanged;
                _debounceTimer.Stop();
                _statusClearTimer.Stop();
            };

            UpdateMetrics();
            UpdateCardBorder();
            UpdateTitlePlaceholder();
            UpdateSearchPlaceholder();
            LoadNotes();
        }

        private void UpdateMetrics()
        {
            // WinForms ThemeMetrics.BarHeight = RowH + RowPad*2（RowPad=8）
            double barH = Theme.P.ButtonHeight + 16;
            leftToolBar.Height = barH;
            searchRow.Height = barH;
            statusBar.Height = Theme.P.RowHeight;
        }

        private void OnThemeChanged()
        {
            UpdateMetrics();
            UpdateCardBorder();
            RecolorContentText();
        }

        private void UpdateCardBorder()
        {
            bool focused = card.IsKeyboardFocusWithin;
            card.SetResourceReference(Border.BorderBrushProperty, focused ? "Tk.Accent" : "Tk.Border");
            card.BorderThickness = new Thickness(focused ? 2 : 1);
        }

        private void UpdateTitlePlaceholder()
        {
            titlePlaceholder.Visibility = string.IsNullOrEmpty(txtTitle.Text) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateSearchPlaceholder()
        {
            searchPlaceholder.Visibility = string.IsNullOrEmpty(txtSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
        }

        // ==================== 数据加载 ====================

        private void LoadNotes()
        {
            _allNotes = NoteStore.GetAll();
            ApplyFilter();
            UpdateCount();

            if (_filtered.Count > 0)
            {
                _currentId = _filtered[0].Id;
                LoadNoteToEditor(_filtered[0]);
                SelectRowById(_currentId);
            }
        }

        private void ApplyFilter()
        {
            FlushSave();

            string kw = (txtSearch.Text ?? "").Trim();
            if (string.IsNullOrEmpty(kw))
            {
                _filtered = new List<NoteItem>(_allNotes);
            }
            else
            {
                _filtered = _allNotes.Where(n =>
                    (n.Title ?? "").IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    (n.PlainText ?? "").IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0
                ).ToList();
            }

            var rows = _filtered.Select(n => new NoteRowVm(n)).ToList();
            NoteRowVm? selectedRow = null;
            _suppressListSelection = true;
            try
            {
                listNotes.ItemsSource = rows;
                if (_currentId != null)
                    selectedRow = rows.FirstOrDefault(r => r.Note.Id == _currentId);
                listNotes.SelectedItem = selectedRow;
            }
            finally { _suppressListSelection = false; }

            if (selectedRow != null) ScrollRowIntoView(selectedRow);
            UpdateCount();
        }

        private void ScrollRowIntoView(NoteRowVm row)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try { listNotes.ScrollIntoView(row); } catch { }
            }), DispatcherPriority.Loaded);
        }

        private void SelectRowById(string? id)
        {
            if (id == null) return;
            var row = listNotes.Items.OfType<NoteRowVm>().FirstOrDefault(r => r.Note.Id == id);
            if (row == null) return;
            _suppressListSelection = true;
            try { listNotes.SelectedItem = row; }
            finally { _suppressListSelection = false; }
            ScrollRowIntoView(row);
        }

        private NoteRowVm? FindRowById(string? id)
        {
            if (id == null) return null;
            foreach (var r in listNotes.Items.OfType<NoteRowVm>())
                if (r.Note.Id == id) return r;
            return null;
        }

        private void UpdateCount()
        {
            lblCount.Text = $"共 {_filtered.Count} / {_allNotes.Count} 条笔记";
        }

        private void OnListSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressListSelection) return;
            if (listNotes.SelectedItem is not NoteRowVm row) return;
            FlushSave();
            _currentId = row.Note.Id;
            LoadNoteToEditor(row.Note);
        }

        // ==================== RichTextBox RTF 读写 ====================

        private static string GetPlainText(RichTextBox rtb)
        {
            var range = new TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd);
            string text = range.Text ?? "";
            // WPF FlowDocument 末尾会带段落换行，WinForms RichTextBox.Text 不带
            if (text.EndsWith("\r\n", StringComparison.Ordinal)) text = text[..^2];
            return text;
        }

        private static string GetRtf(RichTextBox rtb)
        {
            if (GetPlainText(rtb).Length == 0) return "";
            var range = new TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd);
            using var ms = new MemoryStream();
            range.Save(ms, DataFormats.Rtf);
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        private static void SetPlainText(RichTextBox rtb, string text)
        {
            rtb.Document.Blocks.Clear();
            var range = new TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd);
            range.Text = text ?? "";
        }

        private static void LoadRtf(RichTextBox rtb, string rtf)
        {
            rtb.Document.Blocks.Clear();
            var range = new TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd);
            using var ms = new MemoryStream(Encoding.UTF8.GetBytes(rtf));
            range.Load(ms, DataFormats.Rtf);
        }

        /// <summary>笔记存的是 RTF，里面钉着保存时的字色；读回/换肤时统一刷成当前主题正文色。</summary>
        private void RecolorContentText()
        {
            bool old = _suppressContentEvents;
            _suppressContentEvents = true;
            try
            {
                if (GetPlainText(rtbContent).Length == 0) return;
                var brush = new SolidColorBrush(Theme.P.Text);
                brush.Freeze();
                var all = new TextRange(rtbContent.Document.ContentStart, rtbContent.Document.ContentEnd);
                all.ApplyPropertyValue(TextElement.ForegroundProperty, brush);
            }
            catch { }
            finally { _suppressContentEvents = old; }
        }

        private void LoadNoteToEditor(NoteItem note)
        {
            _suppressContentEvents = true;
            try
            {
                txtTitle.Text = note.Title ?? "";
                UpdateTitlePlaceholder();
                if (!string.IsNullOrEmpty(note.RtfContent))
                {
                    try
                    {
                        LoadRtf(rtbContent, note.RtfContent);
                        RecolorContentText();
                    }
                    catch
                    {
                        try { SetPlainText(rtbContent, note.PlainText); }
                        catch { try { rtbContent.Document.Blocks.Clear(); } catch { } }
                    }
                }
                else
                {
                    SetPlainText(rtbContent, "");
                }
                _pendingTitle = note.Title ?? "";
                _pendingRtf = GetRtf(rtbContent);
                _pendingPlain = GetPlainText(rtbContent);
                _dirty = false;
                _debounceTimer.Stop();
                _statusClearTimer.Stop();
                lblStatus.Text = "";
            }
            finally { _suppressContentEvents = false; }
        }

        // ==================== 事件：新建 / 删除 / 搜索 ====================

        private void OnNewClick(object sender, RoutedEventArgs e)
        {
            FlushSave();
            var note = NoteStore.Add();
            _allNotes.Insert(0, note);
            _currentId = null;
            txtSearch.Text = "";
            UpdateSearchPlaceholder();
            ApplyFilter();
            _currentId = note.Id;
            LoadNoteToEditor(note);
            SelectRowById(_currentId);
            txtTitle.Focus();
            txtTitle.SelectAll();
        }

        private void OnDeleteClick(object sender, RoutedEventArgs e)
        {
            if (_currentId == null) return;
            var note = _allNotes.FirstOrDefault(n => n.Id == _currentId);
            if (note == null) return;

            string title = string.IsNullOrEmpty(note.Title) ? "(无标题)" : note.Title;
            if (Alert.ShowConfirm(this, $"确定删除笔记「{title}」吗？此操作不可恢复。", "删除确认") != MessageBoxResult.Yes)
                return;

            NoteStore.Delete(_currentId);
            _allNotes.RemoveAll(n => n.Id == _currentId);
            _currentId = null;
            _dirty = false;
            _debounceTimer.Stop();
            _suppressContentEvents = true;
            try
            {
                txtTitle.Text = "";
                SetPlainText(rtbContent, "");
                _pendingTitle = _pendingRtf = _pendingPlain = "";
                UpdateTitlePlaceholder();
            }
            finally { _suppressContentEvents = false; }
            ApplyFilter();
            if (_filtered.Count > 0)
            {
                var first = _filtered[0];
                _currentId = first.Id;
                LoadNoteToEditor(first);
                SelectRowById(_currentId);
            }
        }

        private void OnSearchClick(object sender, RoutedEventArgs e) => ApplyFilter();

        private void OnSearchKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            ApplyFilter();
            e.Handled = true;
        }

        private void OnSearchTextChanged(object sender, TextChangedEventArgs e) => UpdateSearchPlaceholder();

        // ==================== 事件：标题 / 正文变更与防抖保存 ====================

        private void OnTitleKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            rtbContent.Focus();
            e.Handled = true;
        }

        private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.S)
            {
                FlushSave();
                lblStatus.Text = "已保存 ✓";
                e.Handled = true;
            }
        }

        private void OnTitleChanged(object sender, TextChangedEventArgs e)
        {
            UpdateTitlePlaceholder();
            if (_suppressContentEvents || _currentId == null) return;
            _pendingTitle = txtTitle.Text;
            _dirty = true;
            _debounceTimer.Stop();
            _debounceTimer.Start();
            _statusClearTimer.Stop();
            lblStatus.Text = "编辑中...";
            var row = FindRowById(_currentId);
            if (row != null)
            {
                row.Note.Title = _pendingTitle;
                row.RaiseTitle();
            }
        }

        /// <summary>支持 Ctrl+V 粘贴截图：WPF 默认粘贴不处理纯位图，这里插入 InlineUIContainer（RTF 保存内嵌 PNG）。</summary>
        private void OnContentPasting(object sender, DataObjectPastingEventArgs e)
        {
            if (!e.DataObject.GetDataPresent(DataFormats.Bitmap)) return;
            BitmapSource? bitmap = null;
            try { bitmap = e.DataObject.GetData(DataFormats.Bitmap) as BitmapSource; } catch { }
            if (bitmap == null)
            {
                try { bitmap = Clipboard.GetImage(); } catch { }
            }
            if (bitmap == null) return;
            e.CancelCommand();
            try
            {
                var image = new Image
                {
                    Source = bitmap,
                    Width = Math.Max(1, bitmap.PixelWidth),
                    Height = Math.Max(1, bitmap.PixelHeight),
                    Stretch = Stretch.None
                };
                var container = new InlineUIContainer(image, rtbContent.CaretPosition);
                rtbContent.CaretPosition = container.ContentEnd;
                rtbContent.Focus();
            }
            catch { }
        }

        private void OnContentChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressContentEvents || _currentId == null) return;
            try
            {
                _pendingRtf = GetRtf(rtbContent);
                _pendingPlain = GetPlainText(rtbContent);
            }
            catch { return; }
            _dirty = true;
            _debounceTimer.Stop();
            _debounceTimer.Start();
            _statusClearTimer.Stop();
            lblStatus.Text = "编辑中...";
        }

        private void OnDebounceTick(object? sender, EventArgs e)
        {
            _debounceTimer.Stop();
            FlushSave();
            lblStatus.Text = "已自动保存 ✓";
            _statusClearTimer.Stop();
            _statusClearTimer.Start();
        }

        private void FlushSave()
        {
            if (!_dirty || _currentId == null) return;
            string title = _pendingTitle;
            string rtf = _pendingRtf;
            string plain = _pendingPlain;
            NoteStore.Update(_currentId, title, rtf, plain);

            var n = _allNotes.FirstOrDefault(x => x.Id == _currentId);
            if (n != null)
            {
                n.Title = title;
                n.RtfContent = rtf;
                n.PlainText = plain;
                n.UpdatedAt = DateTime.Now;
                _allNotes.Remove(n);
                _allNotes.Insert(0, n);
            }
            _dirty = false;
        }
    }
}
