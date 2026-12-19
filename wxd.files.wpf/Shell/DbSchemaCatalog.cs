using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace wxd.files.wpf
{
    internal sealed class DbSchemaTable
    {
        public string Name { get; init; } = "";
        public bool IsView { get; init; }
    }

    internal sealed class DbSchemaColumn
    {
        public string Name { get; init; } = "";
        public string Type { get; init; } = "";
        public bool IsPrimaryKey { get; init; }
    }

    /// <summary>
    /// SQL 补全用的元数据缓存：库名直接取宿主，表名与列名按需惰性拉取（排队走会话闸门）。
    /// 列表对象原地填充，拉完在 UI 线程触发 Updated，已展开的补全框能立刻补上后到的项。
    /// </summary>
    internal sealed class DbSchemaCatalog
    {
        private readonly IDbWorkspaceHost _host;
        private readonly Dictionary<string, List<DbSchemaTable>> _tables = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<DbSchemaColumn>> _columns = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _warmingTables = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _warmingColumns = new(StringComparer.OrdinalIgnoreCase);
        private int _generation;
        private bool _disposed;

        public event Action? Updated;

        public DbSchemaCatalog(IDbWorkspaceHost host) => _host = host;

        public IReadOnlyList<string> Databases() => _host.Databases;

        public bool IsDatabase(string name)
            => !string.IsNullOrEmpty(name) && _host.Databases.Any(d => string.Equals(d, name, StringComparison.OrdinalIgnoreCase));

        public IReadOnlyList<DbSchemaTable> Tables(string database)
        {
            if (string.IsNullOrEmpty(database)) return Array.Empty<DbSchemaTable>();
            if (!_tables.TryGetValue(database, out var list))
            {
                list = new List<DbSchemaTable>();
                _tables[database] = list;
                WarmTables(database, list);
            }
            return list;
        }

        public IReadOnlyList<DbSchemaColumn> Columns(string database, string table)
        {
            if (string.IsNullOrEmpty(database) || string.IsNullOrEmpty(table)) return Array.Empty<DbSchemaColumn>();
            string key = database + "\t" + table;
            if (!_columns.TryGetValue(key, out var list))
            {
                list = new List<DbSchemaColumn>();
                _columns[key] = list;
                WarmColumns(database, table, list);
            }
            return list;
        }

        /// <summary>换连接或换库后清空，旧结果按代次丢弃。</summary>
        public void Invalidate()
        {
            _generation++;
            _tables.Clear();
            _columns.Clear();
            _warmingTables.Clear();
            _warmingColumns.Clear();
        }

        private void WarmTables(string database, List<DbSchemaTable> target)
        {
            var session = _host.Session;
            if (_disposed || session == null || !_warmingTables.Add(database)) return;
            int gen = _generation;
            _ = FillAsync(async ct =>
            {
                var rows = await _host.Gate.RunAsync(c => session.GetTablesAsync(database, c), ct);
                if (!Alive(gen)) return;
                target.Clear();
                target.AddRange(rows.Where(t => t.Name.Length > 0)
                    .Select(t => new DbSchemaTable { Name = t.Name, IsView = t.IsView }));
                Raise();
            }, () => _warmingTables.Remove(database));
        }

        private void WarmColumns(string database, string table, List<DbSchemaColumn> target)
        {
            var session = _host.Session;
            if (_disposed || session == null) return;
            string key = database + "\t" + table;
            if (!_warmingColumns.Add(key)) return;
            int gen = _generation;
            _ = FillAsync(async ct =>
            {
                var rows = await _host.Gate.RunAsync(c => session.GetColumnsAsync(database, table, c), ct);
                if (!Alive(gen)) return;
                target.Clear();
                target.AddRange(rows.Where(c => c.Name.Length > 0)
                    .Select(c => new DbSchemaColumn
                    {
                        Name = c.Name,
                        Type = c.ColumnType,
                        IsPrimaryKey = c.IsPrimaryKey
                    }));
                Raise();
            }, () => _warmingColumns.Remove(key));
        }

        private async Task FillAsync(Func<CancellationToken, Task> work, Action done)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await work(cts.Token);
            }
            catch
            {
                // 补全属于锦上添花，元数据拉不到就少几个候选，不打扰用户
            }
            finally
            {
                done();
            }
        }

        private bool Alive(int generation) => !_disposed && generation == _generation;

        private void Raise()
        {
            if (_disposed) return;
            Updated?.Invoke();
        }

        public void Dispose()
        {
            _disposed = true;
            Updated = null;
        }
    }
}
