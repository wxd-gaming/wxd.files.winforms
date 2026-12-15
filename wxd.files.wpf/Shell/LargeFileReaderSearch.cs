using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using wxd.files.winforms;

namespace wxd.files.wpf
{
    public partial class LargeFileReaderControl
    {
        private bool _refreshingHistory;

        // ==================== 搜索锚点与缓存 ====================

        private long GetCurrentLine()
        {
            try
            {
                int visible = Math.Max(1, _lstContent.ViewportHeight / Math.Max(1, _lstContent.RowHeight));
                long firstSelected = -1;
                foreach (var s in _lstContent.SelectedIndices)
                    if (firstSelected < 0 || s < firstSelected) firstSelected = s;
                return ResolveSearchAnchor(_lstContent.TopIndex, visible, firstSelected);
            }
            catch { return 0; }
        }

        internal static long ResolveSearchAnchor(long topLine, int visibleRows, long firstSelected)
        {
            if (visibleRows < 1) visibleRows = 1;
            if (topLine < 0) topLine = 0;
            if (firstSelected >= topLine && firstSelected < topLine + visibleRows) return firstSelected;
            return topLine + visibleRows / 2;
        }

        internal static bool IsAutoJumpNear(long matchLine, long anchorLine)
            => Math.Abs(matchLine - anchorLine) <= AutoJumpProximityLines;

        private string CurrentSearchKey()
            => $"{(_cboSearch.Text ?? "").Trim()}|{_chkCaseSensitive.IsChecked == true}|{_chkRegex.IsChecked == true}";

        private void PutRecentSearch(string key, SearchResultSet results)
        {
            var node = _recentSearches.First;
            while (node != null)
            {
                if (node.Value.Key == key)
                {
                    _recentSearchesBytes -= results.EstimatedBytes;
                    _recentSearches.Remove(node);
                    break;
                }
                node = node.Next;
            }
            _recentSearches.AddLast(new KeyValuePair<string, SearchResultSet>(key, results));
            _recentSearchesBytes += results.EstimatedBytes;
            while (_recentSearches.Count > MaxRecentSearchesCount || _recentSearchesBytes > MaxRecentSearchesBytes)
            {
                if (_recentSearches.Count == 0) break;
                var oldest = _recentSearches.First!;
                _recentSearchesBytes -= oldest.Value.Value.EstimatedBytes;
                _recentSearches.RemoveFirst();
            }
        }

        private SearchResultSet? TryGetRecentSearch(string key)
        {
            foreach (var kv in _recentSearches)
                if (kv.Key == key) return kv.Value;
            return null;
        }

        private static Func<string, bool> BuildLineMatcher(string keyword, bool caseSensitive, bool useRegex)
        {
            if (useRegex)
            {
                var opts = caseSensitive ? System.Text.RegularExpressions.RegexOptions.None
                                         : System.Text.RegularExpressions.RegexOptions.IgnoreCase;
                var regex = new System.Text.RegularExpressions.Regex(keyword, opts);
                return line => regex.IsMatch(line);
            }
            StringComparison cmp = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            return line => line.Contains(keyword, cmp);
        }

        private static string BuildSearchingText(long count, long doneUnits, long totalUnits, long scannedLines, long totalLines)
        {
            if (totalUnits > 1) return $"搜索中... {count:N0} 个匹配 ({doneUnits}/{totalUnits}块)";
            int pct = totalLines > 0 ? (int)((scannedLines + 1L) * 100 / totalLines) : 0;
            return $"搜索中... {count:N0} 个 ({pct}%)";
        }

        private void QueueSearchProgress(SearchResultSet results, string currentKey,
            long doneUnits, long totalUnits, long scannedLines, long totalLines)
        {
            if (Interlocked.CompareExchange(ref _searchProgressQueued, 1, 0) != 0) return;
            long snapshotDone = doneUnits, snapshotTotal = totalUnits;
            long snapshotScanned = scannedLines, snapshotLines = totalLines;
            PostUi(() =>
            {
                _searchProgressQueued = 0;
                if (_lastSearch != currentKey) return;
                _lblSearchPos.Text = BuildSearchingText(results.Count, snapshotDone, snapshotTotal, snapshotScanned, snapshotLines);
            });
        }

        private void TryAutoJump(SearchResultSet results, string currentKey, long curLine)
        {
            if (_hasuserNavigated || results.Count == 0 || curLine < 0) return;
            long idx = results.IndexOfClosest(curLine);
            if (idx < 0) return;
            if (!IsAutoJumpNear(results[idx], curLine)) return;
            if (Interlocked.CompareExchange(ref _autoJumpTried, 1, 0) != 0) return;
            PostUi(() =>
            {
                if (_lastSearch != currentKey || _hasuserNavigated) return;
                if (idx >= results.Count) return;
                NavigateTo(results, idx);
            });
        }

        // ==================== 搜索入口/历史 ====================

        private async void OnSearch()
        {
            await EnsureSearchReadyAsync();
        }

        private async Task<bool> EnsureSearchReadyAsync()
        {
            string keyword = (_cboSearch.Text ?? "").Trim();
            if (string.IsNullOrEmpty(keyword))
            {
                _lblSearchPos.Text = "";
                return false;
            }
            if (_lineOffsets == null)
            {
                _lblSearchPos.Text = "请等待索引完成";
                return false;
            }

            bool caseSensitive = _chkCaseSensitive.IsChecked == true;
            bool useRegex = _chkRegex.IsChecked == true;
            string currentKey = $"{keyword}|{caseSensitive}|{useRegex}";

            if (currentKey == _lastSearch)
            {
                if (_searchCts != null && !_searchCts.IsCancellationRequested)
                {
                    var r = TryGetRecentSearch(currentKey);
                    return r != null && r.Count > 0;
                }
                return true;
            }

            var recent = TryGetRecentSearch(currentKey);
            if (recent != null && recent.IsSealed)
            {
                _searchCts = null;
                _lastSearch = currentKey;
                _searchCurrentIndex = -1;
                _lastNavigatedMatchLine = -1;
                _hasuserNavigated = false;
                if (recent.Count > 0)
                    NavigateTo(recent, recent.IndexOfClosest(GetCurrentLine()));
                else
                    _lblSearchPos.Text = "搜索完成，0 个匹配（缓存）";
                return true;
            }

            var cached = await FileCacheStore.TryGetSearchResultAsync(_filePath!, currentKey);
            if (CurrentSearchKey() != currentKey) return false;
            if (cached != null)
            {
                _searchCts = null;
                _lastSearch = currentKey;
                _searchCurrentIndex = -1;
                _lastNavigatedMatchLine = -1;
                _hasuserNavigated = false;
                PutRecentSearch(currentKey, cached);
                if (cached.Count > 0)
                    NavigateTo(cached, cached.IndexOfClosest(GetCurrentLine()));
                else
                    _lblSearchPos.Text = "搜索完成，0 个匹配（缓存）";
                return true;
            }

            _searchCts?.Cancel();
            _searchCts = new CancellationTokenSource();
            var token = _searchCts.Token;
            _lastSearch = currentKey;
            _lblSearchPos.Text = "搜索中...";
            _searchCurrentIndex = -1;
            _lastNavigatedMatchLine = -1;
            _hasuserNavigated = false;
            _autoJumpTried = 0;
            Volatile.Write(ref _searchProgressQueued, 0);
            var container = new SearchResultSet();
            PutRecentSearch(currentKey, container);
            SearchHistoryStore.Add(keyword, caseSensitive, useRegex);
            RefreshSearchHistory();
            long curLine = GetCurrentLine();
            string? path = _filePath;
            _ = Task.Run(() => DoSearch(keyword, caseSensitive, useRegex, token, curLine, container, path));
            return false;
        }

        private void RefreshSearchHistory()
        {
            if (_cboSearch == null) return;
            _refreshingHistory = true;
            try
            {
                var history = SearchHistoryStore.GetHistory();
                string current = _cboSearch.Text ?? "";
                _cboSearch.ItemsSource = history;
                _cboSearch.Text = current;
            }
            finally { _refreshingHistory = false; }
        }

        private void OnSearchHistorySelected(object sender, SelectionChangedEventArgs e)
        {
            if (_refreshingHistory) return;
            if (_cboSearch.SelectedItem is SearchHistoryItem item)
            {
                _chkCaseSensitive.IsChecked = item.CaseSensitive;
                _chkRegex.IsChecked = item.UseRegex;
                OnSearch();
            }
        }

        private void OnClearCache()
        {
            if (string.IsNullOrEmpty(_filePath))
            {
                Alert.Show(OwnerWindow, "当前未打开文件", "提示");
                return;
            }
            FileCacheStore.ClearFile(_filePath);
            _searchCurrentIndex = -1;
            _lastNavigatedMatchLine = -1;
            _lastSearch = "";
            _recentSearches.Clear();
            _recentSearchesBytes = 0;
            _lblSearchPos.Text = "";
            RefreshCacheSizeStatus();
            Alert.Show(OwnerWindow, "已清理当前文件的搜索缓存", "提示");
        }

        // ==================== 后台搜索 ====================

        private void DoSearch(string keyword, bool caseSensitive, bool useRegex, CancellationToken token,
            long curLine, SearchResultSet results, string? path)
        {
            try
            {
                Func<string, bool> matcher = BuildLineMatcher(keyword, caseSensitive, useRegex);
                var offsets = _lineOffsets;
                if (offsets == null || string.IsNullOrEmpty(path)) return;
                long total = offsets.Length;
                string currentKey = $"{keyword}|{caseSensitive}|{useRegex}";

                if (total > ParallelSearchLineThreshold)
                {
                    var lineBounds = ComputeLineBoundsForBlocks();
                    int totalBlocks = lineBounds.Length;
                    int completedCount = 0;
                    var options = new ParallelOptions { MaxDegreeOfParallelism = MAX_PARALLEL, CancellationToken = token };
                    try
                    {
                        Parallel.For(0, totalBlocks, options, block =>
                        {
                            var (startLine, endLine) = lineBounds[block];
                            var local = new List<long>();
                            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                                FileShare.ReadWrite, 65536, FileOptions.RandomAccess);
                            for (long i = startLine; i <= endLine; i++)
                            {
                                if (token.IsCancellationRequested) return;
                                string line = ReadLineWithStream(fs, i);
                                if (!string.IsNullOrEmpty(line) && matcher(line)) local.Add(i);
                            }
                            if (token.IsCancellationRequested) return;
                            results.Publish(block, local.ToArray());
                            int done = Interlocked.Increment(ref completedCount);
                            QueueSearchProgress(results, currentKey, done, totalBlocks, 0, 0);
                            TryAutoJump(results, currentKey, curLine);
                        });
                    }
                    catch (OperationCanceledException) { return; }
                    if (token.IsCancellationRequested) return;
                    results.Seal();
                    PostUi(() =>
                    {
                        if (_lastSearch != currentKey) return;
                        OnSearchComplete(keyword, caseSensitive, useRegex, results, path);
                    });
                }
                else
                {
                    bool cancelled = ScanLinesSequential(results, currentKey, matcher, token, curLine, autoJump: true);
                    if (cancelled) return;
                    PostUi(() =>
                    {
                        if (_lastSearch != currentKey) return;
                        OnSearchComplete(keyword, caseSensitive, useRegex, results, path);
                    });
                }
            }
            catch { }
            finally { ReleaseSearchCts(token); }
        }

        private bool ScanLinesSequential(SearchResultSet results, string currentKey,
            Func<string, bool> matcher, CancellationToken token, long curLine, bool autoJump)
        {
            var offsets = _lineOffsets;
            if (offsets == null) return true;
            long total = offsets.Length;
            var local = new List<long>();
            for (long i = 0; i < total; i++)
            {
                if (token.IsCancellationRequested) break;
                string line = ReadLine(i);
                if (!string.IsNullOrEmpty(line) && matcher(line))
                {
                    local.Add(i);
                    if (local.Count >= SearchSegmentLines)
                    {
                        results.AppendSegment(local.ToArray());
                        local.Clear();
                    }
                }
                if ((i & 1023) == 1023)
                {
                    QueueSearchProgress(results, currentKey, 1, 1, i, total);
                    if (autoJump) TryAutoJump(results, currentKey, curLine);
                }
            }
            if (local.Count > 0) results.AppendSegment(local.ToArray());
            if (token.IsCancellationRequested) return true;
            results.Seal();
            return false;
        }

        private void ReleaseSearchCts(CancellationToken token)
        {
            if (_searchCts != null && _searchCts.Token == token)
            {
                var cts = _searchCts;
                _searchCts = null;
                try { cts.Dispose(); } catch { }
            }
        }

        private void OnSearchComplete(string keyword, bool caseSensitive, bool useRegex, SearchResultSet results, string path)
        {
            string currentKey = $"{keyword}|{caseSensitive}|{useRegex}";
            if (_lastSearch != currentKey) return;
            _ = FileCacheStore.PutSearchResultAsync(path, currentKey, results);
            if (results.Count > 0)
            {
                if (!_hasuserNavigated)
                    NavigateTo(results, results.IndexOfClosest(GetCurrentLine()));
                else
                    _lblSearchPos.Text = $"搜索完成，共 {results.Count:N0} 个匹配";
            }
            else
            {
                _searchCurrentIndex = -1;
                _lastNavigatedMatchLine = -1;
                _lblSearchPos.Text = "搜索完成，0 个匹配";
            }
        }

        private (long startLine, long endLine)[] ComputeLineBoundsForBlocks()
        {
            var bounds = ComputeBlockBoundaries();
            var lineBounds = new (long startLine, long endLine)[_blockCount];
            long[] off = _lineOffsets!;
            long totalLines = off.Length;
            for (int i = 0; i < _blockCount; i++)
            {
                long blockStart = bounds[i].start;
                long blockEnd = bounds[i].end;
                long startLine = LowerBound(off, blockStart);
                long endLine = LowerBound(off, blockEnd) - 1;
                if (endLine >= totalLines) endLine = totalLines - 1;
                if (endLine < startLine) endLine = startLine - 1;
                lineBounds[i] = (startLine, endLine);
            }
            if (_blockCount > 0)
            {
                lineBounds[0] = (0, lineBounds[0].endLine);
                lineBounds[_blockCount - 1] = (lineBounds[_blockCount - 1].startLine, totalLines - 1);
            }
            return lineBounds;
        }

        private static long LowerBound(long[] arr, long target)
        {
            long lo = 0, hi = arr.Length;
            while (lo < hi)
            {
                long mid = (lo + hi) / 2;
                if (arr[mid] < target) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        // ==================== 导航 ====================

        private void NavigateTo(SearchResultSet results, long index)
        {
            _searchCurrentIndex = index;
            long line = results[index];
            _lstContent.SelectRow(line);
            _lstContent.Focus();
            _lastNavigatedMatchLine = line;
            _lblSearchPos.Text = $"搜索：第{index + 1:N0}/{results.Count:N0}个";
            RefreshCurLineLabel();
        }

        private bool UserHasMovedAway()
        {
            if (_lastNavigatedMatchLine < 0) return true;
            long sel = -1;
            if (_lstContent.SelectedIndices.Count > 0)
                sel = new List<long>(_lstContent.SelectedIndices)[0];
            if (sel != _lastNavigatedMatchLine) return true;
            int top = _lstContent.TopIndex;
            int visibleRows = Math.Max(1, _lstContent.ViewportHeight / Math.Max(1, _lstContent.RowHeight));
            return Math.Abs((long)top - _lastNavigatedMatchLine) > visibleRows;
        }

        private SearchResultSet? CurrentSearchResults()
        {
            string currentKey = CurrentSearchKey();
            if (string.IsNullOrEmpty((_cboSearch.Text ?? "").Trim()) || currentKey != _lastSearch) return null;
            var set = TryGetRecentSearch(currentKey);
            if (set == null || set.Count == 0) return null;
            return set;
        }

        private async Task<(bool ready, SearchResultSet? results)> PrepareNavigationAsync()
        {
            bool ready = await EnsureSearchReadyAsync();
            var results = CurrentSearchResults();
            if (!ready && results == null)
            {
                if (_searchCts != null && !_searchCts.IsCancellationRequested)
                    _lblSearchPos.Text = "搜索中，请稍候...";
                return (false, null);
            }
            if (results == null || results.Count == 0)
            {
                Alert.Show(OwnerWindow, "无匹配项", "提示");
                return (false, null);
            }
            return (true, results);
        }

        private async void OnSearchPrev()
        {
            var (ok, results) = await PrepareNavigationAsync();
            if (!ok || results == null) return;
            _hasuserNavigated = true;
            if (UserHasMovedAway())
            {
                long curLine = GetCurrentLine();
                long idx2 = results.IndexOfNearest(curLine);
                if (results[idx2] >= curLine) idx2--;
                if (idx2 < 0)
                {
                    Alert.Show(OwnerWindow, "已到顶部，没有更多匹配项", "提示");
                    return;
                }
                NavigateTo(results, idx2);
            }
            else
            {
                if (_searchCurrentIndex <= 0)
                {
                    Alert.Show(OwnerWindow, "已到顶部，没有更多匹配项", "提示");
                    return;
                }
                NavigateTo(results, _searchCurrentIndex - 1);
            }
        }

        private async void OnSearchNext()
        {
            var (ok, results) = await PrepareNavigationAsync();
            if (!ok || results == null) return;
            _hasuserNavigated = true;
            if (UserHasMovedAway())
            {
                long curLine = GetCurrentLine();
                long idx2 = results.IndexOfNearest(curLine);
                if (results[idx2] <= curLine) idx2++;
                if (idx2 >= results.Count)
                {
                    Alert.Show(OwnerWindow, "已到底部，没有更多匹配项", "提示");
                    return;
                }
                NavigateTo(results, idx2);
            }
            else
            {
                if (_searchCurrentIndex >= results.Count - 1)
                {
                    Alert.Show(OwnerWindow, "已到底部，没有更多匹配项", "提示");
                    return;
                }
                NavigateTo(results, _searchCurrentIndex + 1);
            }
        }

        private async void OnSearchFirst()
        {
            var (ok, results) = await PrepareNavigationAsync();
            if (!ok || results == null) return;
            _hasuserNavigated = true;
            NavigateTo(results, 0);
        }

        private async void OnSearchLast()
        {
            var (ok, results) = await PrepareNavigationAsync();
            if (!ok || results == null) return;
            _hasuserNavigated = true;
            NavigateTo(results, results.Count - 1);
        }

        // ==================== 导出 / 反向导出 ====================

        private void OnExport()
        {
            string? sourcePath = _filePath;
            if (string.IsNullOrEmpty(sourcePath)) { Alert.Show(OwnerWindow, "请先打开文件", "提示"); return; }
            string keyword = (_cboSearch.Text ?? "").Trim();
            if (string.IsNullOrEmpty(keyword)) { Alert.Show(OwnerWindow, "请先输入搜索关键词", "提示"); return; }
            if (_lineOffsets == null) { Alert.Show(OwnerWindow, "请等待索引完成", "提示"); return; }
            string currentKey = CurrentSearchKey();
            if (currentKey != _lastSearch) { StartSearchForExport(keyword, false); return; }
            var results = TryGetRecentSearch(currentKey);
            if (results != null && !results.IsSealed)
            {
                Alert.Show(OwnerWindow, "搜索尚未完成，请等待搜索完成后再导出", "提示");
                return;
            }
            if (results == null || results.Count == 0) { StartSearchForExport(keyword, false); return; }
            DoExport(results);
        }

        private void StartSearchForExport(string keyword, bool reverse)
        {
            _searchCts?.Cancel();
            _searchCts = new CancellationTokenSource();
            var token = _searchCts.Token;
            bool caseSensitive = _chkCaseSensitive.IsChecked == true;
            bool useRegex = _chkRegex.IsChecked == true;
            string currentKey = $"{keyword}|{caseSensitive}|{useRegex}";
            _lastSearch = currentKey;
            _lblSearchPos.Text = "搜索中...";
            _searchCurrentIndex = -1;
            _lastNavigatedMatchLine = -1;
            _autoJumpTried = 0;
            Volatile.Write(ref _searchProgressQueued, 0);
            var container = new SearchResultSet();
            PutRecentSearch(currentKey, container);
            Status($"正在搜索 \"{keyword}\"...");
            string? path = _filePath;
            if (reverse)
                _ = Task.Run(() => DoSearchAndReverseExport(keyword, caseSensitive, useRegex, token, container, path));
            else
                _ = Task.Run(() => DoSearchAndExport(keyword, caseSensitive, useRegex, token, container, path));
        }

        private void OnReverseExport()
        {
            string? sourcePath = _filePath;
            if (string.IsNullOrEmpty(sourcePath)) { Alert.Show(OwnerWindow, "请先打开文件", "提示"); return; }
            string keyword = (_cboSearch.Text ?? "").Trim();
            if (string.IsNullOrEmpty(keyword)) { Alert.Show(OwnerWindow, "请先输入搜索关键词", "提示"); return; }
            if (_lineOffsets == null) { Alert.Show(OwnerWindow, "请等待索引完成", "提示"); return; }
            string currentKey = CurrentSearchKey();
            if (currentKey != _lastSearch) { StartSearchForExport(keyword, true); return; }
            var results = TryGetRecentSearch(currentKey);
            if (results != null && !results.IsSealed)
            {
                Alert.Show(OwnerWindow, "搜索尚未完成，请等待搜索完成后再反向导出", "提示");
                return;
            }
            if (results == null || results.Count == 0) { StartSearchForExport(keyword, true); return; }
            DoReverseExport(results);
        }

        private void DoSearchAndReverseExport(string keyword, bool caseSensitive, bool useRegex, CancellationToken token,
            SearchResultSet results, string? path)
        {
            try
            {
                string currentKey = $"{keyword}|{caseSensitive}|{useRegex}";
                Func<string, bool> matcher = BuildLineMatcher(keyword, caseSensitive, useRegex);
                if (ScanLinesSequential(results, currentKey, matcher, token, curLine: -1, autoJump: false)) return;
                PostUi(() =>
                {
                    if (_lastSearch != currentKey) return;
                    if (!string.IsNullOrEmpty(path))
                        _ = FileCacheStore.PutSearchResultAsync(path, currentKey, results);
                    if (results.Count > 0)
                    {
                        NavigateTo(results, results.IndexOfClosest(GetCurrentLine()));
                        Status("");
                        DoReverseExport(results);
                    }
                    else
                    {
                        _searchCurrentIndex = -1;
                        _lastNavigatedMatchLine = -1;
                        _lblSearchPos.Text = "未找到匹配，无法反向导出";
                        Status("未找到匹配行");
                    }
                });
            }
            catch { }
            finally { ReleaseSearchCts(token); }
        }

        private void DoSearchAndExport(string keyword, bool caseSensitive, bool useRegex, CancellationToken token,
            SearchResultSet results, string? path)
        {
            try
            {
                string currentKey = $"{keyword}|{caseSensitive}|{useRegex}";
                Func<string, bool> matcher = BuildLineMatcher(keyword, caseSensitive, useRegex);
                if (ScanLinesSequential(results, currentKey, matcher, token, curLine: -1, autoJump: false)) return;
                PostUi(() =>
                {
                    if (_lastSearch != currentKey) return;
                    if (!string.IsNullOrEmpty(path))
                        _ = FileCacheStore.PutSearchResultAsync(path, currentKey, results);
                    if (results.Count > 0)
                    {
                        NavigateTo(results, results.IndexOfClosest(GetCurrentLine()));
                        DoExport(results);
                    }
                    else
                    {
                        _searchCurrentIndex = -1;
                        _lastNavigatedMatchLine = -1;
                        _lblSearchPos.Text = "未找到匹配，无法导出";
                        Status("未找到匹配行");
                    }
                });
            }
            catch { }
            finally { ReleaseSearchCts(token); }
        }

        private void ReportExportProgress(string verb, long done, long total, Stopwatch sw, ref long lastMs)
        {
            long now = sw.ElapsedMilliseconds;
            if (now - lastMs < 250) return;
            lastMs = now;
            long pct = total > 0 ? done * 100 / total : 0;
            PostUi(() => Status($"{verb} {done:N0}/{total:N0} 行 ({pct}%)"));
        }

        private void ReleaseExport(CancellationToken token)
        {
            Interlocked.Exchange(ref _exportRunning, 0);
            if (_exportCts != null && _exportCts.Token == token)
            {
                var c = _exportCts;
                _exportCts = null;
                try { c.Dispose(); } catch { }
            }
            PostUi(() =>
            {
                if (Volatile.Read(ref _exportRunning) == 0)
                {
                    _btnCancelExport.Visibility = Visibility.Collapsed;
                    LayoutToolbar();
                }
            });
        }

        private void ShowCancelExport()
        {
            _btnCancelExport.IsEnabled = true;
            _btnCancelExport.Visibility = Visibility.Visible;
            LayoutToolbar();
        }

        private void OnCancelExport()
        {
            _btnCancelExport.IsEnabled = false;
            try { _exportCts?.Cancel(); } catch { }
        }

        private void DoReverseExport(SearchResultSet results)
        {
            string? sourcePath = _filePath;
            if (results.Count == 0 || string.IsNullOrEmpty(sourcePath)) return;
            var segments = results.SnapshotSegments();
            var lineOffsets = _lineOffsets!;
            long fileLength = _fileLength;
            string exportSource = sourcePath;
            if (Interlocked.CompareExchange(ref _exportRunning, 1, 0) != 0)
            {
                Alert.Show(OwnerWindow, "当前有导出正在运行，请稍后重试", "提示");
                return;
            }
            _exportCts = new CancellationTokenSource();
            var exportToken = _exportCts.Token;
            string dir = Path.GetDirectoryName(sourcePath)!;
            string fileName = Path.GetFileName(sourcePath);
            string sourceExt = Path.GetExtension(sourcePath);
            string filterPart = SanitizeFileName(_lastSearch.Split('|')[0], 50);
            string timestamp = DateTime.Now.ToString("yyyyMMddHHmmssfff");

            ShowCancelExport();
            Status("正在准备反向导出...");

            _ = Task.Run(() =>
            {
                long totalLines = lineOffsets.Length;
                long excludedCount = results.Count;
                long exportCount = totalLines - excludedCount;
                string safeFileName = !string.IsNullOrEmpty(filterPart)
                    ? $"{SanitizeFileName(fileName, 200)}.{filterPart}_排除.{timestamp}{sourceExt}"
                    : $"{SanitizeFileName(fileName, 200)}_排除.{timestamp}{sourceExt}";
                string outName = safeFileName;
                string outPath = Path.Combine(dir, outName);
                PostUi(() => Status($"正在反向导出 {exportCount} 行到 {outName}..."));

                StreamWriter? sw = null;
                FileStream? fs = null;
                long exported = 0;
                bool cancelled = false;
                bool done = false;
                var progSw = Stopwatch.StartNew();
                long lastProgMs = 0;

                int segIdx = 0, segOff = -1;
                long NextMatch()
                {
                    segOff++;
                    while (segIdx < segments.Length)
                    {
                        if (segOff < segments[segIdx].Length) return segments[segIdx][segOff];
                        segIdx++;
                        segOff = 0;
                    }
                    return long.MaxValue;
                }
                long matchLine = NextMatch();
                try
                {
                    fs = new FileStream(exportSource, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, FileOptions.RandomAccess);
                    sw = new StreamWriter(outPath, false, Encoding.UTF8);
                    for (long lineIdx = 0; lineIdx < totalLines; lineIdx++)
                    {
                        if (exportToken.IsCancellationRequested) { cancelled = true; break; }
                        if (matchLine == lineIdx)
                        {
                            do { matchLine = NextMatch(); } while (matchLine == lineIdx);
                            continue;
                        }
                        string? lineText = ReadLineForExport(fs, lineOffsets, fileLength, lineIdx);
                        if (lineText == null) throw new EndOfStreamException($"源文件第 {lineIdx + 1} 行读取失败");
                        sw.WriteLine(lineText);
                        exported++;
                        if ((exported & 0xFFFF) == 0)
                            ReportExportProgress("反向导出中", exported, exportCount, progSw, ref lastProgMs);
                    }
                    sw.Flush();
                    if (cancelled)
                    {
                        PostUi(() => Status("反向导出已取消"));
                        return;
                    }
                    done = true;
                    PostUi(() =>
                    {
                        Status($"已反向导出 {exported} 行 -> {outName}");
                        string msg = "反向导出完成！" + Environment.NewLine + Environment.NewLine +
                                     "文件: " + outName + Environment.NewLine +
                                     "路径: " + dir + Environment.NewLine +
                                     "总行数: " + totalLines.ToString("N0") + Environment.NewLine +
                                     "排除行: " + excludedCount.ToString("N0") + Environment.NewLine +
                                     "导出行: " + exported.ToString("N0");
                        Alert.Show(OwnerWindow, msg, "导出成功");
                        try { FileExported?.Invoke(this, EventArgs.Empty); } catch { }
                    });
                }
                catch (Exception ex)
                {
                    PostUi(() =>
                    {
                        Alert.ShowError(OwnerWindow, $"反向导出失败: {ex.Message}", "错误");
                        Status("反向导出失败");
                    });
                }
                finally
                {
                    try { sw?.Dispose(); } catch { }
                    try { fs?.Dispose(); } catch { }
                    if (!done) { try { File.Delete(outPath); } catch { } }
                    ReleaseExport(exportToken);
                }
            });
        }

        private void DoExport(SearchResultSet results)
        {
            string? sourcePath = _filePath;
            if (results.Count == 0 || string.IsNullOrEmpty(sourcePath)) return;
            int contextLines = ContextLines;
            var segments = results.SnapshotSegments();
            var lineOffsets = _lineOffsets!;
            long fileLength = _fileLength;
            string exportSource = sourcePath;
            if (Interlocked.CompareExchange(ref _exportRunning, 1, 0) != 0)
            {
                Alert.Show(OwnerWindow, "当前有导出正在运行，请稍后重试", "提示");
                return;
            }
            _exportCts = new CancellationTokenSource();
            var exportToken = _exportCts.Token;
            string dir = Path.GetDirectoryName(sourcePath)!;
            string fileName = Path.GetFileName(sourcePath);
            string sourceExt = Path.GetExtension(sourcePath);
            string filterPart = SanitizeFileName(_lastSearch.Split('|')[0], 50);
            string timestamp = DateTime.Now.ToString("yyyyMMddHHmmssfff");

            ShowCancelExport();
            Status("正在准备导出...");

            _ = Task.Run(() =>
            {
                var mergedRanges = new List<(long Start, long End)>();
                long lastStart = 0, lastEnd = -1;
                long lastLine = lineOffsets.Length - 1;
                foreach (var seg in segments)
                {
                    foreach (long lineIdx in seg)
                    {
                        long start = lineIdx > contextLines ? lineIdx - contextLines : 0;
                        long end = Math.Min(lastLine, lineIdx + contextLines);
                        if (lastEnd >= 0 && start <= lastEnd + 1)
                        {
                            if (end > lastEnd) lastEnd = end;
                        }
                        else
                        {
                            if (lastEnd >= 0) mergedRanges.Add((lastStart, lastEnd));
                            lastStart = start;
                            lastEnd = end;
                        }
                    }
                }
                if (lastEnd >= 0) mergedRanges.Add((lastStart, lastEnd));

                long totalLines = 0;
                foreach (var (s, e) in mergedRanges) totalLines += (e - s + 1);

                string safeFileName = !string.IsNullOrEmpty(filterPart)
                    ? $"{SanitizeFileName(fileName, 200)}.{filterPart}.{timestamp}{sourceExt}"
                    : $"{SanitizeFileName(fileName, 200)}.{timestamp}{sourceExt}";
                string outName = safeFileName;
                string outPath = Path.Combine(dir, outName);
                PostUi(() => Status($"正在导出 {totalLines} 行到 {outName}..."));

                StreamWriter? sw = null;
                FileStream? fs = null;
                bool cancelled = false;
                bool done = false;
                long exported = 0;
                var progSw = Stopwatch.StartNew();
                long lastProgMs = 0;
                try
                {
                    fs = new FileStream(exportSource, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, FileOptions.RandomAccess);
                    sw = new StreamWriter(outPath, false, Encoding.UTF8);
                    foreach (var (start, end) in mergedRanges)
                    {
                        for (long lineIdx = start; lineIdx <= end; lineIdx++)
                        {
                            if (exportToken.IsCancellationRequested) { cancelled = true; break; }
                            string? lineText = ReadLineForExport(fs, lineOffsets, fileLength, lineIdx);
                            if (lineText == null) throw new EndOfStreamException($"源文件第 {lineIdx + 1} 行读取失败");
                            sw.WriteLine(lineText);
                            exported++;
                            if ((exported & 0xFFFF) == 0)
                                ReportExportProgress("导出中", exported, totalLines, progSw, ref lastProgMs);
                        }
                        if (cancelled) break;
                    }
                    sw.Flush();
                    if (cancelled)
                    {
                        PostUi(() => Status("导出已取消"));
                        return;
                    }
                    done = true;
                    PostUi(() =>
                    {
                        Status($"已导出 {totalLines} 行 -> {outName}");
                        Alert.Show(OwnerWindow,
                            "导出完成！" + GlobalConst.NewLine + GlobalConst.NewLine +
                            $"文件: {outName}" + GlobalConst.NewLine +
                            $"路径: {dir}" + GlobalConst.NewLine +
                            $"行数: {totalLines:N0}" + GlobalConst.NewLine +
                            $"匹配行: {results.Count:N0}" + GlobalConst.NewLine +
                            $"上下行数: {contextLines}",
                            "导出成功");
                        try { FileExported?.Invoke(this, EventArgs.Empty); } catch { }
                    });
                }
                catch (Exception ex)
                {
                    PostUi(() =>
                    {
                        Alert.ShowError(OwnerWindow, $"导出失败: {ex.Message}", "错误");
                        Status("导出失败");
                    });
                }
                finally
                {
                    try { sw?.Dispose(); } catch { }
                    try { fs?.Dispose(); } catch { }
                    if (!done) { try { File.Delete(outPath); } catch { } }
                    ReleaseExport(exportToken);
                }
            });
        }

        private static string SanitizeFileName(string name, int maxLength = 255)
        {
            if (string.IsNullOrEmpty(name)) return "";
            var invalidChars = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(name.Length);
            foreach (char c in name)
            {
                if (!invalidChars.Contains(c) && !char.IsControl(c)) sb.Append(c);
                else sb.Append('_');
            }
            string result = sb.ToString().TrimStart(' ', '.').TrimEnd(' ', '.');
            if (string.IsNullOrEmpty(result)) return "_";
            if (result.Length > maxLength) result = result.Substring(0, maxLength).TrimEnd(' ', '.');
            return result;
        }

        // ==================== 超大文件切割 ====================

        private void CheckAndPromptSplit(long totalLines)
        {
            if (_lineOffsets == null || string.IsNullOrEmpty(_filePath)) return;
            string filePath = _filePath;
            var offsets = _lineOffsets;
            long fileLength = _fileLength;
            string baseName = Path.GetFileNameWithoutExtension(filePath);
            string ext = Path.GetExtension(filePath);
            int fileCount = FileSplitter.GetFileCount(totalLines, SPLIT_LINES_PER_FILE);

            string text = $"文件 {Path.GetFileName(filePath)} 总行数 {totalLines:N0}，\n" +
                          $"超过显示上限，将按照每 {SPLIT_LINES_PER_FILE:N0} 行一个文件进行切割。\n\n" +
                          $"切割后文件示例：\n" +
                          $"  {baseName}-0{ext}\n" +
                          $"  {baseName}-1{ext}\n" +
                          $"  ...\n\n" +
                          $"共切割为 {fileCount} 个文件，是否继续？";
            if (Alert.ShowConfirm(OwnerWindow, text, "文件切割") != MessageBoxResult.Yes) return;

            int headerLineCount = 0;
            string extLower = Path.GetExtension(filePath).ToLowerInvariant();
            if (extLower is ".csv" or ".tsv")
            {
                var keepHeader = Alert.ShowConfirm(OwnerWindow,
                    "是否在每个分片文件顶部保留首行作为表头？\n\n" +
                    "选择“确定”保留（推荐），选择“取消”不保留。",
                    "文件切割");
                if (keepHeader == MessageBoxResult.Yes) headerLineCount = 1;
            }

            Status("正在切割文件...");
            _lblFileLines.Text = "行数：切割中...";

            Task.Run(() =>
            {
                try
                {
                    var splitFiles = FileSplitter.Split(
                        filePath, offsets, fileLength, SPLIT_LINES_PER_FILE,
                        (current, total, percent) =>
                        {
                            PostUi(() =>
                            {
                                Status($"正在切割文件... ({current}/{total}, {percent}%)");
                                _lblFileLines.Text = $"行数：切割中 {percent}%";
                            });
                        },
                        headerLineCount);
                    PostUi(() =>
                    {
                        Status($"切割完成，共生成 {splitFiles.Count} 个文件");
                        _lblFileLines.Text = "行数：已切割";
                        Alert.Show(OwnerWindow,
                            "文件切割完成！\n\n" +
                            $"原始文件：{Path.GetFileName(filePath)}\n" +
                            $"总行数：{totalLines:N0}\n" +
                            $"切割文件数：{splitFiles.Count}\n\n" +
                            "请分别打开切割后的文件进行查看。",
                            "切割完成");
                    });
                }
                catch (Exception ex)
                {
                    PostUi(() =>
                    {
                        Status("文件切割失败");
                        _lblFileLines.Text = "行数：切割失败";
                        Alert.ShowError(OwnerWindow, $"文件切割失败：{ex.Message}", "错误");
                    });
                }
            });
        }
    }
}
