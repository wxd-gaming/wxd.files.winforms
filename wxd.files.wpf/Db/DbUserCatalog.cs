using System;
using System.Collections.Generic;
using System.Text;

namespace wxd.files.winforms
{
    /// <summary>一条 MySQL 账号：用户名 + 主机。</summary>
    internal sealed class DbUserInfo
    {
        public string User { get; set; } = "";
        public string Host { get; set; } = "";
        public string Account => User + "@" + Host;
    }

    /// <summary>权限作用范围：全局（*.*）/ 指定库（db.*）/ 指定表（db.table）。</summary>
    internal enum DbPrivilegeScope
    {
        Global,
        Database,
        Table
    }

    /// <summary>
    /// 用户与权限管理的纯逻辑：账号列表、授权查询、建/删用户、改密、GRANT/REVOKE 生成与输入校验。
    /// 账号名、主机、密码与标识符都在这里转义；权限只接受白名单里的名字，UI 不拼 SQL。
    /// </summary>
    internal static class DbUserCatalog
    {
        public const string ListUsersSql = "SELECT User, Host FROM mysql.user ORDER BY User, Host;";

        /// <summary>授权界面提供的常用权限（顺序即显示顺序）。</summary>
        public static readonly string[] Privileges =
        {
            "SELECT", "INSERT", "UPDATE", "DELETE",
            "CREATE", "DROP", "ALTER", "INDEX", "REFERENCES",
            "CREATE VIEW", "SHOW VIEW", "TRIGGER",
            "CREATE ROUTINE", "ALTER ROUTINE", "EXECUTE",
            "CREATE TEMPORARY TABLES", "LOCK TABLES", "EVENT",
            "CREATE USER", "PROCESS", "SHOW DATABASES"
        };

        public const string AllPrivileges = "ALL PRIVILEGES";

        private static readonly HashSet<string> PrivilegeSet = BuildPrivilegeSet();

        private static HashSet<string> BuildPrivilegeSet()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { AllPrivileges };
            foreach (string p in Privileges) set.Add(p);
            return set;
        }

        public static List<DbUserInfo> ParseUsers(DbQueryResult? result)
        {
            var list = new List<DbUserInfo>();
            if (result == null) return list;
            foreach (object?[] row in result.Rows)
            {
                if (row.Length < 2) continue;
                string user = DbValueFormatter.IsNull(row[0]) ? "" : DbValueFormatter.Format(row[0]);
                string host = DbValueFormatter.IsNull(row[1]) ? "" : DbValueFormatter.Format(row[1]);
                if (user.Length == 0) continue;
                list.Add(new DbUserInfo { User = user, Host = host });
            }
            return list;
        }

        public static string ShowGrantsSql(string user, string host)
            => "SHOW GRANTS FOR " + QuoteAccount(user, host) + ";";

        /// <summary>把 SHOW GRANTS 结果按行拼成多行文本；每行取第一列。</summary>
        public static string GrantsText(DbQueryResult? result)
        {
            if (result == null || result.Rows.Count == 0) return "";
            var sb = new StringBuilder();
            foreach (object?[] row in result.Rows)
            {
                if (row.Length == 0 || DbValueFormatter.IsNull(row[0])) continue;
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(DbValueFormatter.Format(row[0]));
            }
            return sb.ToString();
        }

        /// <summary>校验用户名与主机；返回 false 时给出可直接展示的错误。</summary>
        public static bool ValidateAccount(string? user, string? host, out string error)
        {
            error = "";
            string u = (user ?? "").Trim();
            string h = (host ?? "").Trim();
            if (u.Length == 0) { error = "请填写用户名"; return false; }
            if (u.Length > 32) { error = "用户名最长 32 个字符"; return false; }
            if (h.Length == 0) { error = "请填写主机（例如 % 或 localhost）"; return false; }
            if (h.Length > 255) { error = "主机最长 255 个字符"; return false; }
            if (u.IndexOf('\0') >= 0 || h.IndexOf('\0') >= 0) { error = "用户名或主机包含非法字符"; return false; }
            return true;
        }

        public static bool ValidatePassword(string? password, out string error)
        {
            error = "";
            string p = password ?? "";
            if (p.Length == 0) { error = "请填写密码"; return false; }
            if (p.Length > 256) { error = "密码过长（最多 256 个字符）"; return false; }
            if (p.IndexOf('\0') >= 0) { error = "密码包含非法字符"; return false; }
            return true;
        }

        /// <summary>账号字面量：'user'@'host'，引号与反斜杠已转义。</summary>
        public static string QuoteAccount(string user, string host)
            => "'" + DbValueFormatter.EscapeSqlString((user ?? "").Trim()) + "'@'" +
               DbValueFormatter.EscapeSqlString((host ?? "").Trim()) + "'";

        public static string CreateUserSql(string user, string host, string password)
            => "CREATE USER " + QuoteAccount(user, host) + " IDENTIFIED BY '" +
               DbValueFormatter.EscapeSqlString(password ?? "") + "'";

        public static string DropUserSql(string user, string host)
            => "DROP USER " + QuoteAccount(user, host);

        public static string ChangePasswordSql(string user, string host, string password)
            => "ALTER USER " + QuoteAccount(user, host) + " IDENTIFIED BY '" +
               DbValueFormatter.EscapeSqlString(password ?? "") + "'";

        /// <summary>校验作用范围：指定库要求库名非空，指定表要求库名与表名都非空。</summary>
        public static bool ValidateScope(DbPrivilegeScope scope, string? database, string? table, out string error)
        {
            error = "";
            string db = (database ?? "").Trim();
            string tbl = (table ?? "").Trim();
            if (scope != DbPrivilegeScope.Global && db.Length == 0)
            {
                error = "请选择数据库";
                return false;
            }
            if (scope == DbPrivilegeScope.Table && tbl.Length == 0)
            {
                error = "请填写表名";
                return false;
            }
            if (scope == DbPrivilegeScope.Table && tbl.IndexOfAny(new[] { '.', '`' }) >= 0)
            {
                error = "表名不能包含 . 或反引号；跨库表请分别授权";
                return false;
            }
            return true;
        }

        /// <summary>作用范围 SQL：*.* / `db`.* / `db`.`table`。</summary>
        public static string ScopeSql(DbPrivilegeScope scope, string? database, string? table)
        {
            string db = (database ?? "").Trim();
            string tbl = (table ?? "").Trim();
            return scope switch
            {
                DbPrivilegeScope.Database => DbValueFormatter.QuoteIdentifier(db) + ".*",
                DbPrivilegeScope.Table => DbValueFormatter.QuoteIdentifier(db) + "." + DbValueFormatter.QuoteIdentifier(tbl),
                _ => "*.*"
            };
        }

        public static string ScopeLabel(DbPrivilegeScope scope, string? database, string? table)
        {
            string db = (database ?? "").Trim();
            string tbl = (table ?? "").Trim();
            return scope switch
            {
                DbPrivilegeScope.Database => "库 " + db,
                DbPrivilegeScope.Table => "表 " + db + "." + tbl,
                _ => "全局"
            };
        }

        /// <summary>
        /// 规范化权限清单：必须在白名单内（忽略大小写）、去重并保持标准写法；
        /// 选了 ALL PRIVILEGES 时只保留它。返回 false 时给出错误。
        /// </summary>
        public static bool NormalizePrivileges(IEnumerable<string>? raw, out List<string> normalized, out string error)
        {
            normalized = new List<string>();
            error = "";
            if (raw == null) { error = "请至少选择一项权限"; return false; }
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string item in raw)
            {
                string name = (item ?? "").Trim();
                if (name.Length == 0) continue;
                if (!PrivilegeSet.Contains(name))
                {
                    error = "不支持的权限：" + name;
                    return false;
                }
                if (string.Equals(name, AllPrivileges, StringComparison.OrdinalIgnoreCase))
                {
                    normalized.Clear();
                    normalized.Add(AllPrivileges);
                    return true;
                }
                string canonical = CanonicalPrivilege(name);
                if (seen.Add(canonical)) normalized.Add(canonical);
            }
            if (normalized.Count == 0)
            {
                error = "请至少选择一项权限";
                return false;
            }
            return true;
        }

        private static string CanonicalPrivilege(string name)
        {
            foreach (string p in Privileges)
                if (string.Equals(p, name, StringComparison.OrdinalIgnoreCase)) return p;
            return name.ToUpperInvariant();
        }

        /// <summary>生成 GRANT 语句；权限与范围先校验，非法输入抛 ArgumentException。</summary>
        public static string GrantSql(string user, string host, IEnumerable<string> privileges,
            DbPrivilegeScope scope, string? database, string? table, bool withGrantOption)
        {
            string list = PrivilegeList(privileges);
            if (!ValidateScope(scope, database, table, out string error))
                throw new ArgumentException(error);
            string scopeSql = ScopeSql(scope, database, table);
            string sql = "GRANT " + list + " ON " + scopeSql + " TO " + QuoteAccount(user, host);
            if (withGrantOption) sql += " WITH GRANT OPTION";
            return sql;
        }

        public static string RevokeSql(string user, string host, IEnumerable<string> privileges,
            DbPrivilegeScope scope, string? database, string? table)
        {
            string list = PrivilegeList(privileges);
            if (!ValidateScope(scope, database, table, out string error))
                throw new ArgumentException(error);
            return "REVOKE " + list + " ON " + ScopeSql(scope, database, table) + " FROM " + QuoteAccount(user, host);
        }

        private static string PrivilegeList(IEnumerable<string>? privileges)
        {
            if (!NormalizePrivileges(privileges, out List<string> normalized, out string error))
                throw new ArgumentException(error);
            return string.Join(", ", normalized);
        }

        /// <summary>用户列表过滤：按 用户名@主机 子串匹配（忽略大小写）。</summary>
        public static List<DbUserInfo> Filter(IReadOnlyList<DbUserInfo> items, string? keyword)
        {
            string text = (keyword ?? "").Trim();
            if (text.Length == 0)
            {
                var all = new List<DbUserInfo>(items.Count);
                all.AddRange(items);
                return all;
            }
            var result = new List<DbUserInfo>();
            foreach (DbUserInfo item in items)
            {
                if (item.Account.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0) result.Add(item);
            }
            return result;
        }
    }
}
