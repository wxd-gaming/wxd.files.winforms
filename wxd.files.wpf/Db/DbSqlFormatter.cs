using System;
using System.Collections.Generic;
using System.Text;

namespace wxd.files.winforms
{
    /// <summary>
    /// 轻量词法 SQL 格式化：关键字大写、子句换行缩进、括号与逗号间距统一。
    /// 只重排空白与关键字大小写，字符串、注释、反引号标识符与数字原样保留，不改变语义。
    /// </summary>
    internal static class DbSqlFormatter
    {
        private enum TokKind { Word, Number, String, Identifier, Comment, Punct }

        private readonly struct Tok
        {
            public Tok(TokKind kind, string text) { Kind = kind; Text = text; }
            public TokKind Kind { get; }
            public string Text { get; }
        }

        /// <summary>会另起一行的子句关键字。</summary>
        private static readonly HashSet<string> ClauseKeywords = new(StringComparer.OrdinalIgnoreCase)
        {
            "SELECT", "FROM", "WHERE", "GROUP", "ORDER", "HAVING", "LIMIT", "OFFSET",
            "UNION", "EXCEPT", "INTERSECT", "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "CROSS",
            "NATURAL", "STRAIGHT_JOIN", "ON", "USING", "VALUES", "SET",
            "INSERT", "REPLACE", "UPDATE", "DELETE", "CREATE", "ALTER", "DROP", "TRUNCATE",
            "RENAME", "WITH", "AND", "OR"
        };

        /// <summary>既是子句又常当函数用的关键字：后面紧跟左括号就按函数处理，不换行。</summary>
        private static readonly HashSet<string> FunctionLikeKeywords = new(StringComparer.OrdinalIgnoreCase)
        {
            "LEFT", "RIGHT", "IF", "REPLACE"
        };

        private static readonly HashSet<string> Keywords = new(StringComparer.OrdinalIgnoreCase)
        {
            "ADD", "ALL", "ALTER", "AND", "AS", "ASC", "AUTO_INCREMENT", "BEFORE", "BETWEEN", "BIGINT",
            "BINARY", "BLOB", "BOOLEAN", "BOTH", "BY", "CASE", "CHANGE", "CHAR", "CHARACTER", "CHARSET",
            "CHECK", "COLLATE", "COLUMN", "COMMENT", "COMMIT", "CONSTRAINT", "CONVERT", "CREATE", "CROSS",
            "CURRENT_DATE", "CURRENT_TIME", "CURRENT_TIMESTAMP", "DATABASE", "DATABASES", "DATE", "DATETIME",
            "DECIMAL", "DEFAULT", "DELAYED", "DELETE", "DESC", "DESCRIBE", "DISTINCT", "DIV", "DOUBLE", "DROP",
            "DUPLICATE", "ELSE", "END", "ENGINE", "ENUM", "ESCAPE", "EXCEPT", "EXISTS", "EXPLAIN", "FALSE",
            "FLOAT", "FLUSH", "FOR", "FOREIGN", "FROM", "FULL", "FULLTEXT", "FUNCTION", "GRANT", "GROUP",
            "HAVING", "IF", "IGNORE", "IN", "INDEX", "INNER", "INSERT", "INT", "INTEGER", "INTERSECT",
            "INTERVAL", "INTO", "IS", "JOIN", "KEY", "KEYS", "KILL", "LIKE", "LIMIT", "LOCK", "LONGTEXT",
            "MATCH", "MEDIUMINT", "MODIFY", "NATURAL", "NOT", "NULL", "NUMERIC", "OFFSET", "ON", "OPTIMIZE",
            "OPTION", "OR", "ORDER", "OUTER", "PRIMARY", "PROCEDURE", "PROCESSLIST", "REFERENCES", "REGEXP",
            "RENAME", "REPEATABLE", "REPLACE", "RESTRICT", "REVOKE", "RIGHT", "ROLLBACK", "ROW", "ROWS",
            "SELECT", "SET", "SHOW", "SMALLINT", "START", "STATUS", "STRAIGHT_JOIN", "TABLE", "TABLES",
            "TEXT", "THEN", "TIME", "TIMESTAMP", "TINYINT", "TO", "TRANSACTION", "TRIGGER", "TRUE",
            "TRUNCATE", "UNION", "UNIQUE", "UNLOCK", "UNSIGNED", "UPDATE", "USE", "USING", "VALUES",
            "VARBINARY", "VARCHAR", "VIEW", "WHEN", "WHERE", "WHILE", "WITH", "XOR", "ZEROFILL"
        };

        /// <summary>格式化整段 SQL；输入为空时原样返回。</summary>
        public static string Format(string sql)
        {
            if (string.IsNullOrWhiteSpace(sql)) return sql ?? "";
            var tokens = Tokenize(sql);
            if (tokens.Count == 0) return sql;

            var sb = new StringBuilder(sql.Length + 32);
            bool atLineStart = true;
            bool blankLinePending = false;
            int depth = 0;
            Tok? prev = null;
            Tok? prevPrev = null;

            for (int i = 0; i < tokens.Count; i++)
            {
                var t = tokens[i];
                if (t.Kind == TokKind.Punct && t.Text == ")") depth = Math.Max(0, depth - 1);

                bool isKeyword = t.Kind == TokKind.Word && Keywords.Contains(t.Text);
                string text = isKeyword ? t.Text.ToUpperInvariant() : t.Text;
                string upper = t.Kind == TokKind.Word ? text.ToUpperInvariant() : "";

                bool newlineBefore = false;
                int indent = depth * 2;
                if (t.Kind == TokKind.Word && ClauseKeywords.Contains(upper))
                {
                    bool functionUsage = FunctionLikeKeywords.Contains(upper) && NextIsOpenParen(tokens, i);
                    if (!functionUsage) newlineBefore = true;
                    if (upper == "AND" || upper == "OR") indent += 2;
                }
                if (t.Kind == TokKind.Comment) newlineBefore = true;

                if (newlineBefore && sb.Length > 0 && !atLineStart)
                {
                    sb.Append('\n');
                    atLineStart = true;
                }
                if (atLineStart)
                {
                    if (blankLinePending && sb.Length > 0) sb.Append('\n');
                    blankLinePending = false;
                    sb.Append(' ', indent);
                    atLineStart = false;
                }
                else if (NeedsSpace(prev, prevPrev, t))
                {
                    sb.Append(' ');
                }

                sb.Append(text);

                if (t.Kind == TokKind.Punct)
                {
                    if (t.Text == "(") depth++;
                    else if (t.Text == ";")
                    {
                        sb.Append('\n');
                        atLineStart = true;
                        blankLinePending = true;
                    }
                }
                else if (t.Kind == TokKind.Comment)
                {
                    // 行注释必须独占一行，否则会把后面的代码注释掉
                    sb.Append('\n');
                    atLineStart = true;
                }

                prevPrev = prev;
                prev = t;
            }

            return sb.ToString().TrimEnd();
        }

        private static bool NextIsOpenParen(List<Tok> tokens, int index)
            => index + 1 < tokens.Count && tokens[index + 1].Kind == TokKind.Punct && tokens[index + 1].Text == "(";

        private static bool NeedsSpace(Tok? prev, Tok? prevPrev, Tok cur)
        {
            if (prev == null) return false;
            var p = prev.Value;

            if (cur.Kind == TokKind.Punct)
            {
                if (cur.Text == "," || cur.Text == ")" || cur.Text == ";" || cur.Text == ".") return false;
                if (cur.Text == "(")
                {
                    // 函数调用与分组紧贴左括号；关键字后面的括号留一个空格
                    if (p.Kind == TokKind.Identifier) return false;
                    if (p.Kind == TokKind.Word && !Keywords.Contains(p.Text)) return false;
                    return true;
                }
                // 紧跟左括号或点号的运算符不加空格（count(*) / t.* / (-1)）
                if (p.Kind == TokKind.Punct && (p.Text == "(" || p.Text == ".")) return false;
                // 两个运算符之间必须留空，避免拼出 -- 或 /* 这类改变语义的新记号
                return true;
            }

            if (p.Kind == TokKind.Punct)
            {
                if (p.Text == "(" || p.Text == "." || p.Text == ":") return false;
                // 一元正负号紧贴操作数：前面是运算符、左括号、逗号或关键字时才算一元
                if ((p.Text == "-" || p.Text == "+") && IsUnaryContext(prevPrev)) return false;
                return true;
            }

            return true;
        }

        private static bool IsUnaryContext(Tok? prevPrev)
        {
            if (prevPrev == null) return true;
            var pp = prevPrev.Value;
            if (pp.Kind == TokKind.Punct) return pp.Text != ")";
            if (pp.Kind == TokKind.Word) return Keywords.Contains(pp.Text);
            return false;
        }

        private static List<Tok> Tokenize(string sql)
        {
            var list = new List<Tok>();
            int n = sql.Length;
            int i = 0;
            while (i < n)
            {
                char c = sql[i];
                if (char.IsWhiteSpace(c)) { i++; continue; }

                if ((c == '-' && i + 1 < n && sql[i + 1] == '-') || c == '#')
                {
                    int end = i;
                    while (end < n && sql[end] != '\n') end++;
                    list.Add(new Tok(TokKind.Comment, sql[i..end]));
                    i = end;
                    continue;
                }

                if (c == '/' && i + 1 < n && sql[i + 1] == '*')
                {
                    int close = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    int end = close < 0 ? n : close + 2;
                    list.Add(new Tok(TokKind.Comment, sql[i..end]));
                    i = end;
                    continue;
                }

                if (c == '\'' || c == '"')
                {
                    int j = i + 1;
                    while (j < n)
                    {
                        if (sql[j] == '\\' && j + 1 < n) { j += 2; continue; }
                        if (sql[j] == c)
                        {
                            if (j + 1 < n && sql[j + 1] == c) { j += 2; continue; }
                            j++;
                            break;
                        }
                        j++;
                    }
                    if (j > n) j = n;
                    list.Add(new Tok(TokKind.String, sql[i..j]));
                    i = j;
                    continue;
                }

                if (c == '`')
                {
                    int close = sql.IndexOf('`', i + 1);
                    int end = close < 0 ? n : close + 1;
                    list.Add(new Tok(TokKind.Identifier, sql[i..end]));
                    i = end;
                    continue;
                }

                if (char.IsDigit(c))
                {
                    int j = i;
                    while (j < n)
                    {
                        char ch = sql[j];
                        if (char.IsLetterOrDigit(ch) || ch == '.') { j++; continue; }
                        // 科学计数法的指数符号：1e-5 不能拆成 1e、-、5
                        if ((ch == '+' || ch == '-') && j > i && (sql[j - 1] == 'e' || sql[j - 1] == 'E') &&
                            j + 1 < n && char.IsDigit(sql[j + 1]))
                        {
                            j += 2;
                            continue;
                        }
                        break;
                    }
                    list.Add(new Tok(TokKind.Number, sql[i..j]));
                    i = j;
                    continue;
                }

                if (char.IsLetter(c) || c == '_' || c == '$' || c == '@')
                {
                    int j = i;
                    while (j < n && (char.IsLetterOrDigit(sql[j]) || sql[j] == '_' || sql[j] == '$' || sql[j] == '@')) j++;
                    list.Add(new Tok(TokKind.Word, sql[i..j]));
                    i = j;
                    continue;
                }

                if (i + 2 < n)
                {
                    string three = sql.Substring(i, 3);
                    if (three == "<=>" || three == "->>")
                    {
                        list.Add(new Tok(TokKind.Punct, three));
                        i += 3;
                        continue;
                    }
                }
                if (i + 1 < n)
                {
                    string two = sql.Substring(i, 2);
                    if (two == "<=" || two == ">=" || two == "<>" || two == "!=" || two == "||" ||
                        two == "&&" || two == ":=" || two == "->")
                    {
                        list.Add(new Tok(TokKind.Punct, two));
                        i += 2;
                        continue;
                    }
                }

                list.Add(new Tok(TokKind.Punct, c.ToString()));
                i++;
            }
            return list;
        }
    }
}
