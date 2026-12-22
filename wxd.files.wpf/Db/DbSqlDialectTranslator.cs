using System;
using System.Collections.Generic;
using System.Text;

namespace wxd.files.winforms
{
    /// <summary>SQL 方言（用于方言翻译的源 / 目标数据库类型）。</summary>
    internal enum DbSqlDialect
    {
        MySql,
        MariaDb,
        PostgreSql,
        SqlServer,
        Oracle,
        Sqlite
    }

    internal sealed class DbSqlTranslationResult
    {
        public string Sql { get; init; } = "";
        public List<string> Warnings { get; init; } = new();
    }

    /// <summary>
    /// 确定性 SQL 方言翻译：不调用 AI，按词法 Token 改写常见方言差异，覆盖
    /// MySQL / MariaDB / PostgreSQL / SQL Server / Oracle / SQLite。
    /// 能识别字符串、注释、带引号标识符（反引号 / 双引号 / 方括号）与嵌套括号；
    /// 无法确定语义的写法保留原文并在 Warnings 中列出，交给用户人工核对。
    /// </summary>
    internal static class DbSqlDialectTranslator
    {
        private enum TKind { Word, Number, String, Ident, Comment, Symbol, Group }

        private sealed class Tok
        {
            public TKind Kind;
            /// <summary>Word / Number / Symbol / Comment 的原文；事件规模很小，直接复用字符串。</summary>
            public string Text = "";
            /// <summary>String 的已解码内容；Ident 的已去引号标识符名。</summary>
            public string Value = "";
            /// <summary>Group 的括号内 Token 列表。</summary>
            public List<Tok>? Inner;
        }

        private sealed class Ctx
        {
            public Ctx(DbSqlDialect from, DbSqlDialect to) { From = from; To = to; }
            public DbSqlDialect From { get; }
            public DbSqlDialect To { get; }
            public bool TargetIsMySqlFamily => To is DbSqlDialect.MySql or DbSqlDialect.MariaDb;
            public List<string> Warnings { get; } = new();

            public void Warn(string message)
            {
                if (!Warnings.Contains(message)) Warnings.Add(message);
            }
        }

        public static IReadOnlyList<DbSqlDialect> All { get; } = new[]
        {
            DbSqlDialect.MySql, DbSqlDialect.MariaDb, DbSqlDialect.PostgreSql,
            DbSqlDialect.SqlServer, DbSqlDialect.Oracle, DbSqlDialect.Sqlite
        };

        public static string Label(DbSqlDialect dialect) => dialect switch
        {
            DbSqlDialect.MySql => "MySQL",
            DbSqlDialect.MariaDb => "MariaDB",
            DbSqlDialect.PostgreSql => "PostgreSQL",
            DbSqlDialect.SqlServer => "SQL Server",
            DbSqlDialect.Oracle => "Oracle",
            DbSqlDialect.Sqlite => "SQLite",
            _ => dialect.ToString()
        };

        /// <summary>切换源方言时推荐的默认目标方言。</summary>
        public static DbSqlDialect DefaultTargetFor(DbSqlDialect source)
            => source is DbSqlDialect.MySql or DbSqlDialect.MariaDb ? DbSqlDialect.PostgreSql : DbSqlDialect.MySql;

        public static DbSqlTranslationResult Translate(string sql, DbSqlDialect from, DbSqlDialect to)
        {
            if (string.IsNullOrWhiteSpace(sql))
                return new DbSqlTranslationResult { Sql = sql ?? "" };

            var ctx = new Ctx(from, to);
            var tokens = Tokenize(sql, from);
            var output = new List<Tok>(tokens.Count);
            var stmt = new List<Tok>();
            bool first = true;

            void FlushStatement()
            {
                if (stmt.Count == 0) return;
                if (!first) output.Add(Sym(";"));
                first = false;
                output.AddRange(TransformLevel(stmt, true, ctx));
                stmt = new List<Tok>();
            }

            foreach (Tok t in tokens)
            {
                if (t.Kind == TKind.Symbol && t.Text == ";") FlushStatement();
                else stmt.Add(t);
            }
            if (stmt.Count > 0)
            {
                if (!first) output.Add(Sym(";"));
                output.AddRange(TransformLevel(stmt, true, ctx));
            }

            string rendered = Render(output, to).Trim();
            return new DbSqlTranslationResult { Sql = rendered, Warnings = ctx.Warnings };
        }

        // ==================== 词法分析 ====================

        private static List<Tok> Tokenize(string sql, DbSqlDialect from)
        {
            bool mysqlSource = from is DbSqlDialect.MySql or DbSqlDialect.MariaDb;
            var list = new List<Tok>();
            int i = 0, n = sql.Length;
            while (i < n)
            {
                char c = sql[i];
                if (char.IsWhiteSpace(c)) { i++; continue; }

                // 行注释 --
                if (c == '-' && i + 1 < n && sql[i + 1] == '-' &&
                    (i + 2 >= n || char.IsWhiteSpace(sql[i + 2])))
                {
                    int start = i;
                    while (i < n && sql[i] != '\n' && sql[i] != '\r') i++;
                    list.Add(Comment(sql[start..i]));
                    continue;
                }
                // MySQL 的 # 行注释
                if (c == '#' && mysqlSource)
                {
                    int start = i;
                    while (i < n && sql[i] != '\n' && sql[i] != '\r') i++;
                    list.Add(Comment(sql[start..i]));
                    continue;
                }
                // 块注释
                if (c == '/' && i + 1 < n && sql[i + 1] == '*')
                {
                    int start = i;
                    int end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = end < 0 ? n : end + 2;
                    list.Add(Comment(sql[start..i]));
                    continue;
                }
                // 单引号字符串
                if (c == '\'')
                {
                    list.Add(ReadQuotedString(sql, ref i, mysqlSource, '\''));
                    continue;
                }
                // 双引号：MySQL 里是字符串，其他库里是带引号标识符
                if (c == '"')
                {
                    if (mysqlSource) list.Add(ReadQuotedString(sql, ref i, true, '"'));
                    else list.Add(ReadQuotedIdent(sql, ref i, '"'));
                    continue;
                }
                // 反引号标识符
                if (c == '`')
                {
                    list.Add(ReadQuotedIdent(sql, ref i, '`'));
                    continue;
                }
                // SQL Server 方括号标识符
                if (c == '[' && from == DbSqlDialect.SqlServer)
                {
                    list.Add(ReadBracketIdent(sql, ref i));
                    continue;
                }
                // 变量 @x / @@x
                if (c == '@')
                {
                    int start = i;
                    i++;
                    if (i < n && sql[i] == '@') i++;
                    while (i < n && IsWordChar(sql[i])) i++;
                    list.Add(Word(sql[start..i]));
                    continue;
                }
                // 数字
                if (char.IsDigit(c) || (c == '.' && i + 1 < n && char.IsDigit(sql[i + 1])))
                {
                    int start = i;
                    while (i < n && (char.IsLetterOrDigit(sql[i]) || sql[i] == '.' || sql[i] == '_'))
                    {
                        if ((sql[i] == 'e' || sql[i] == 'E') && i + 1 < n && (sql[i + 1] == '+' || sql[i + 1] == '-'))
                        {
                            i += 2;
                            continue;
                        }
                        i++;
                    }
                    list.Add(Num(sql[start..i]));
                    continue;
                }
                // 单词
                if (IsWordStart(c))
                {
                    int start = i;
                    while (i < n && IsWordChar(sql[i])) i++;
                    list.Add(Word(sql[start..i]));
                    continue;
                }
                // 多字符符号
                if (i + 1 < n)
                {
                    string two = sql.Substring(i, 2);
                    if (two is "<=" or ">=" or "<>" or "!=" or "||" or "::" or ":=" or "&&" or "->")
                    {
                        list.Add(Sym(two));
                        i += 2;
                        continue;
                    }
                }
                list.Add(Sym(c.ToString()));
                i++;
            }
            return list;
        }

        private static bool IsWordStart(char c) => c == '_' || c == '$' || char.IsLetter(c);
        private static bool IsWordChar(char c) => c == '_' || c == '$' || char.IsLetterOrDigit(c);

        private static Tok ReadQuotedString(string sql, ref int i, bool backslashEscape, char quote)
        {
            int n = sql.Length;
            i++;
            var sb = new StringBuilder();
            while (i < n)
            {
                char ch = sql[i];
                if (ch == '\\' && backslashEscape && i + 1 < n)
                {
                    char e = sql[i + 1];
                    sb.Append(e switch
                    {
                        '0' => '\0',
                        'b' => '\b',
                        'n' => '\n',
                        'r' => '\r',
                        't' => '\t',
                        'Z' => '\u001a',
                        _ => e
                    });
                    i += 2;
                    continue;
                }
                if (ch == quote)
                {
                    if (i + 1 < n && sql[i + 1] == quote)
                    {
                        sb.Append(quote);
                        i += 2;
                        continue;
                    }
                    i++;
                    break;
                }
                sb.Append(ch);
                i++;
            }
            return Str(sb.ToString());
        }

        private static Tok ReadQuotedIdent(string sql, ref int i, char quote)
        {
            int n = sql.Length;
            i++;
            var sb = new StringBuilder();
            while (i < n)
            {
                char ch = sql[i];
                if (ch == quote)
                {
                    if (i + 1 < n && sql[i + 1] == quote)
                    {
                        sb.Append(quote);
                        i += 2;
                        continue;
                    }
                    i++;
                    break;
                }
                sb.Append(ch);
                i++;
            }
            return Ident(sb.ToString());
        }

        private static Tok ReadBracketIdent(string sql, ref int i)
        {
            int n = sql.Length;
            i++;
            var sb = new StringBuilder();
            while (i < n)
            {
                char ch = sql[i];
                if (ch == ']')
                {
                    if (i + 1 < n && sql[i + 1] == ']')
                    {
                        sb.Append(']');
                        i += 2;
                        continue;
                    }
                    i++;
                    break;
                }
                sb.Append(ch);
                i++;
            }
            return Ident(sb.ToString());
        }

        private static Tok Word(string s) => new() { Kind = TKind.Word, Text = s };
        private static Tok Num(string s) => new() { Kind = TKind.Number, Text = s };
        private static Tok Sym(string s) => new() { Kind = TKind.Symbol, Text = s };
        private static Tok Str(string v) => new() { Kind = TKind.String, Value = v };
        private static Tok Ident(string v) => new() { Kind = TKind.Ident, Value = v };
        private static Tok Comment(string s) => new() { Kind = TKind.Comment, Text = s };
        private static Tok Grp(List<Tok> inner) => new() { Kind = TKind.Group, Inner = inner };

        private static bool IsWord(Tok t, string word)
            => t.Kind == TKind.Word && string.Equals(t.Text, word, StringComparison.OrdinalIgnoreCase);

        private static bool IsSym(Tok t, string symbol) => t.Kind == TKind.Symbol && t.Text == symbol;

        private static string WordUpper(Tok t) => t.Kind == TKind.Word ? t.Text.ToUpperInvariant() : "";

        private static string WordUpper(List<Tok> tokens, int index)
            => index >= 0 && index < tokens.Count ? WordUpper(tokens[index]) : "";

        private static int FindWord(List<Tok> tokens, string word, int start = 0)
        {
            for (int i = start; i < tokens.Count; i++)
                if (IsWord(tokens[i], word)) return i;
            return -1;
        }

        private static int FindMatchingParen(List<Tok> tokens, int open)
        {
            int depth = 0;
            for (int i = open; i < tokens.Count; i++)
            {
                if (tokens[i].Kind == TKind.Symbol && tokens[i].Text == "(") depth++;
                else if (tokens[i].Kind == TKind.Symbol && tokens[i].Text == ")" && --depth == 0) return i;
            }
            return -1;
        }

        private static List<List<Tok>> SplitArgs(List<Tok> inner)
        {
            var args = new List<List<Tok>>();
            if (inner.Count == 0) return args;
            var cur = new List<Tok>();
            foreach (Tok t in inner)
            {
                if (IsSym(t, ",")) { args.Add(cur); cur = new List<Tok>(); }
                else cur.Add(t);
            }
            args.Add(cur);
            return args;
        }

        private static List<Tok> JoinWith(IReadOnlyList<List<Tok>> items, Tok separator)
        {
            var list = new List<Tok>();
            for (int i = 0; i < items.Count; i++)
            {
                if (i > 0) list.Add(separator);
                list.AddRange(items[i]);
            }
            return list;
        }

        // ==================== 递归转换 ====================

        private static List<Tok> TransformLevel(List<Tok> tokens, bool topLevel, Ctx ctx)
        {
            if (tokens.Count == 0) return tokens;

            // 1. 先把括号收成 Group，并递归处理组内
            var grouped = new List<Tok>(tokens.Count);
            for (int i = 0; i < tokens.Count; i++)
            {
                Tok t = tokens[i];
                if (IsSym(t, "("))
                {
                    int close = FindMatchingParen(tokens, i);
                    if (close > i)
                    {
                        var inner = tokens.GetRange(i + 1, close - i - 1);
                        var transformed = TransformLevel(inner, false, ctx);
                        grouped.Add(Grp(transformed));
                        i = close;
                        continue;
                    }
                }
                grouped.Add(t);
            }

            // 2. 函数级改写
            var afterFunctions = TransformFunctions(grouped, ctx);
            // 3. 通用关键字 / 运算符
            var afterGeneral = TransformGeneralKeywords(afterFunctions, ctx);
            // 4. 分页（LIMIT / TOP / OFFSET ... FETCH）
            var afterPaging = TransformPaging(afterGeneral, ctx);
            // 5. 语句级改写
            if (!topLevel) return afterPaging;
            return TransformStatement(afterPaging, ctx);
        }

        private static List<Tok> TransformFunctions(List<Tok> ts, Ctx ctx)
        {
            var result = new List<Tok>(ts.Count);
            int i = 0;
            while (i < ts.Count)
            {
                Tok t = ts[i];
                string upper = WordUpper(t);

                // 独立的 SYSDATE（Oracle 不带括号）
                if (upper == "SYSDATE" && (i + 1 >= ts.Count || ts[i + 1].Kind != TKind.Group))
                {
                    if (ctx.To != DbSqlDialect.Oracle)
                    {
                        result.AddRange(CurrentTimestampTokens(ctx.To));
                        i++;
                        continue;
                    }
                }
                // 独立的 CURRENT_DATE 在 SQL Server 下改写
                if (upper == "CURRENT_DATE" && (i + 1 >= ts.Count || ts[i + 1].Kind != TKind.Group) &&
                    ctx.To == DbSqlDialect.SqlServer)
                {
                    result.AddRange(CurrentDateTokens(ctx.To));
                    i++;
                    continue;
                }

                if (t.Kind != TKind.Word || i + 1 >= ts.Count || ts[i + 1].Kind != TKind.Group)
                {
                    result.Add(t);
                    i++;
                    continue;
                }

                Tok grp = ts[i + 1];
                List<Tok> inner = grp.Inner ?? new List<Tok>();
                List<List<Tok>> args = inner.Count == 0 ? new List<List<Tok>>() : SplitArgs(inner);
                List<Tok>? repl = null;

                switch (upper)
                {
                    case "IFNULL":
                        if (!ctx.TargetIsMySqlFamily && args.Count == 2)
                            repl = new List<Tok> { Word("COALESCE"), grp };
                        break;
                    case "NVL":
                        if (ctx.To != DbSqlDialect.Oracle && args.Count == 2)
                            repl = new List<Tok> { Word("COALESCE"), grp };
                        break;
                    case "ISNULL":
                        if (ctx.From == DbSqlDialect.SqlServer && ctx.To != DbSqlDialect.SqlServer && args.Count == 2)
                            repl = new List<Tok> { Word("COALESCE"), grp };
                        break;
                    case "IF":
                        if (ctx.From is DbSqlDialect.MySql or DbSqlDialect.MariaDb && !ctx.TargetIsMySqlFamily && args.Count == 3)
                            repl = CaseWhen(args);
                        break;
                    case "IIF":
                        if (ctx.From == DbSqlDialect.SqlServer && ctx.To != DbSqlDialect.SqlServer && args.Count == 3)
                            repl = CaseWhen(args);
                        break;
                    case "NOW":
                    case "GETDATE":
                    case "SYSDATETIME":
                    case "CURRENT_TIMESTAMP":
                        if (args.Count == 0)
                        {
                            if (ctx.To == DbSqlDialect.Oracle) repl = new List<Tok> { Word("SYSDATE") };
                            else if (ctx.To == DbSqlDialect.SqlServer) repl = new List<Tok> { Word("GETDATE"), Grp(new List<Tok>()) };
                            else if (ctx.TargetIsMySqlFamily)
                            {
                                if (upper != "NOW") repl = new List<Tok> { Word("NOW"), Grp(new List<Tok>()) };
                            }
                            else if (upper != "CURRENT_TIMESTAMP") repl = new List<Tok> { Word("CURRENT_TIMESTAMP") };
                        }
                        break;
                    case "CURDATE":
                    case "CURRENT_DATE":
                        if (args.Count == 0 && (ctx.From is DbSqlDialect.MySql or DbSqlDialect.MariaDb))
                        {
                            if (!(ctx.TargetIsMySqlFamily && upper == "CURDATE"))
                                repl = CurrentDateTokens(ctx.To);
                        }
                        break;
                    case "CONCAT":
                        if ((ctx.To == DbSqlDialect.Oracle || ctx.To == DbSqlDialect.Sqlite) && args.Count >= 2)
                        {
                            var joined = new List<Tok>();
                            for (int a = 0; a < args.Count; a++)
                            {
                                if (a > 0) joined.Add(Sym("||"));
                                joined.AddRange(args[a]);
                            }
                            repl = joined;
                        }
                        break;
                    case "GROUP_CONCAT":
                        if (ctx.From is DbSqlDialect.MySql or DbSqlDialect.MariaDb && !ctx.TargetIsMySqlFamily)
                            repl = TranslateGroupConcat(inner, ctx);
                        break;
                    case "DATE_FORMAT":
                        if (ctx.From is DbSqlDialect.MySql or DbSqlDialect.MariaDb && !ctx.TargetIsMySqlFamily &&
                            args.Count == 2 && args[1].Count == 1 && args[1][0].Kind == TKind.String)
                        {
                            repl = TranslateDateFormat(args[0], args[1][0].Value, ctx);
                        }
                        break;
                    case "CAST":
                        if (args.Count == 1)
                        {
                            int asIdx = FindWord(args[0], "AS");
                            if (asIdx >= 0 && asIdx + 1 < args[0].Count)
                            {
                                var typeTokens = args[0].GetRange(asIdx + 1, args[0].Count - asIdx - 1);
                                var mapped = MapTypeSpec(typeTokens, ctx);
                                var newInner = new List<Tok>();
                                newInner.AddRange(args[0].GetRange(0, asIdx + 1));
                                newInner.AddRange(mapped);
                                grp.Inner = newInner;
                                repl = new List<Tok> { t, grp };
                            }
                        }
                        break;
                    case "LENGTH":
                    case "CHAR_LENGTH":
                    case "CHARACTER_LENGTH":
                        if (ctx.To == DbSqlDialect.SqlServer && upper != "LENGTH")
                            repl = new List<Tok> { Word("LEN"), grp };
                        else if (ctx.To == DbSqlDialect.Sqlite && upper != "LENGTH")
                            repl = new List<Tok> { Word("LENGTH"), grp };
                        break;
                    case "SUBSTRING":
                        if (ctx.To == DbSqlDialect.Sqlite)
                            repl = new List<Tok> { Word("SUBSTR"), grp };
                        break;
                    case "SUBSTR":
                        if (ctx.To == DbSqlDialect.SqlServer)
                            repl = new List<Tok> { Word("SUBSTRING"), grp };
                        break;
                    case "RAND":
                        if (ctx.To == DbSqlDialect.PostgreSql || ctx.To == DbSqlDialect.Sqlite)
                            repl = new List<Tok> { Word(ctx.To == DbSqlDialect.Sqlite ? "RANDOM" : "RANDOM"), Grp(new List<Tok>()) };
                        else if (ctx.To == DbSqlDialect.Oracle)
                            repl = new List<Tok> { Word("DBMS_RANDOM"), Sym("."), Word("VALUE") };
                        break;
                }

                if (repl != null)
                {
                    result.AddRange(repl);
                    i += 2;
                    continue;
                }
                result.Add(t);
                i++;
            }
            return result;
        }

        private static List<Tok> CaseWhen(List<List<Tok>> args)
        {
            var list = new List<Tok> { Word("CASE"), Word("WHEN") };
            list.AddRange(args[0]);
            list.Add(Word("THEN"));
            list.AddRange(args[1]);
            list.Add(Word("ELSE"));
            list.AddRange(args[2]);
            list.Add(Word("END"));
            return list;
        }

        private static List<Tok> CurrentTimestampTokens(DbSqlDialect target)
        {
            switch (target)
            {
                case DbSqlDialect.MySql:
                case DbSqlDialect.MariaDb:
                    return new List<Tok> { Word("NOW"), Grp(new List<Tok>()) };
                case DbSqlDialect.SqlServer:
                    return new List<Tok> { Word("GETDATE"), Grp(new List<Tok>()) };
                case DbSqlDialect.Oracle:
                    return new List<Tok> { Word("SYSDATE") };
                default:
                    return new List<Tok> { Word("CURRENT_TIMESTAMP") };
            }
        }

        private static List<Tok> CurrentDateTokens(DbSqlDialect target)
        {
            switch (target)
            {
                case DbSqlDialect.MySql:
                case DbSqlDialect.MariaDb:
                    return new List<Tok> { Word("CURDATE"), Grp(new List<Tok>()) };
                case DbSqlDialect.SqlServer:
                    return new List<Tok>
                    {
                        Word("CAST"), Grp(new List<Tok>
                        {
                            Word("GETDATE"), Grp(new List<Tok>()), Word("AS"), Word("DATE")
                        })
                    };
                case DbSqlDialect.Oracle:
                    return new List<Tok> { Word("TRUNC"), Grp(new List<Tok> { Word("SYSDATE") }) };
                case DbSqlDialect.Sqlite:
                    return new List<Tok> { Word("DATE"), Grp(new List<Tok> { Str("now") }) };
                default:
                    return new List<Tok> { Word("CURRENT_DATE") };
            }
        }

        private static List<Tok>? TranslateGroupConcat(List<Tok> inner, Ctx ctx)
        {
            int p = 0;
            bool distinct = false;
            if (p < inner.Count && IsWord(inner[p], "DISTINCT")) { distinct = true; p++; }
            int orderIdx = -1;
            for (int k = p; k + 1 < inner.Count; k++)
            {
                if (IsWord(inner[k], "ORDER") && IsWord(inner[k + 1], "BY")) { orderIdx = k; break; }
            }
            int sepIdx = FindWord(inner, "SEPARATOR", p);
            int exprEnd = inner.Count;
            if (orderIdx >= 0) exprEnd = Math.Min(exprEnd, orderIdx);
            if (sepIdx >= 0) exprEnd = Math.Min(exprEnd, sepIdx);
            if (exprEnd <= p)
            {
                ctx.Warn("GROUP_CONCAT 缺少表达式，未翻译");
                return null;
            }
            var expr = inner.GetRange(p, exprEnd - p);
            foreach (Tok t in expr)
            {
                if (IsSym(t, ","))
                {
                    ctx.Warn("GROUP_CONCAT 的多表达式写法未自动翻译，请手工拆分");
                    return null;
                }
            }
            Tok sep = sepIdx >= 0 && sepIdx + 1 < inner.Count ? inner[sepIdx + 1] : Str(",");
            var order = new List<Tok>();
            if (orderIdx >= 0)
            {
                int end = sepIdx > orderIdx ? sepIdx : inner.Count;
                order.AddRange(inner.GetRange(orderIdx + 2, end - orderIdx - 2));
            }

            var argInner = new List<Tok>();
            if (distinct) argInner.Add(Word("DISTINCT"));
            argInner.AddRange(expr);
            argInner.Add(Sym(","));
            argInner.Add(sep);

            switch (ctx.To)
            {
                case DbSqlDialect.PostgreSql:
                {
                    if (order.Count > 0)
                    {
                        argInner.Add(Word("ORDER"));
                        argInner.Add(Word("BY"));
                        argInner.AddRange(order);
                    }
                    return new List<Tok> { Word("STRING_AGG"), Grp(argInner) };
                }
                case DbSqlDialect.SqlServer:
                {
                    var call = new List<Tok> { Word("STRING_AGG"), Grp(argInner) };
                    if (order.Count > 0)
                    {
                        call.Add(Word("WITHIN"));
                        call.Add(Word("GROUP"));
                        var orderInner = new List<Tok> { Word("ORDER"), Word("BY") };
                        orderInner.AddRange(order);
                        call.Add(Grp(orderInner));
                    }
                    return call;
                }
                case DbSqlDialect.Oracle:
                {
                    var call = new List<Tok> { Word("LISTAGG"), Grp(argInner) };
                    if (order.Count > 0)
                    {
                        call.Add(Word("WITHIN"));
                        call.Add(Word("GROUP"));
                        var orderInner = new List<Tok> { Word("ORDER"), Word("BY") };
                        orderInner.AddRange(order);
                        call.Add(Grp(orderInner));
                    }
                    return call;
                }
                case DbSqlDialect.Sqlite:
                {
                    if (order.Count > 0)
                        ctx.Warn("SQLite 的 GROUP_CONCAT 不支持 ORDER BY，已移除排序");
                    var sqliteInner = new List<Tok>();
                    if (distinct)
                    {
                        sqliteInner.Add(Word("DISTINCT"));
                        sqliteInner.AddRange(expr);
                        if (sepIdx >= 0)
                            ctx.Warn("SQLite 的 GROUP_CONCAT 不支持 DISTINCT 与自定义分隔符同时使用，已忽略分隔符");
                    }
                    else
                    {
                        sqliteInner.AddRange(expr);
                        sqliteInner.Add(Sym(","));
                        sqliteInner.Add(sep);
                    }
                    return new List<Tok> { Word("GROUP_CONCAT"), Grp(sqliteInner) };
                }
                default:
                    return null;
            }
        }

        private static List<Tok>? TranslateDateFormat(List<Tok> expr, string fmt, Ctx ctx)
        {
            string converted = ConvertFormat(fmt, ctx.To, ctx);
            var fmtTok = Str(converted);
            var arg = new List<Tok>();
            if (ctx.To == DbSqlDialect.Sqlite)
            {
                arg.Add(fmtTok);
                arg.Add(Sym(","));
                arg.AddRange(expr);
            }
            else
            {
                arg.AddRange(expr);
                arg.Add(Sym(","));
                arg.Add(fmtTok);
            }
            return ctx.To switch
            {
                DbSqlDialect.PostgreSql or DbSqlDialect.Oracle => new List<Tok> { Word("TO_CHAR"), Grp(arg) },
                DbSqlDialect.SqlServer => new List<Tok> { Word("FORMAT"), Grp(arg) },
                DbSqlDialect.Sqlite => new List<Tok> { Word("STRFTIME"), Grp(arg) },
                _ => null
            };
        }

        private static string ConvertFormat(string fmt, DbSqlDialect target, Ctx ctx)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < fmt.Length; i++)
            {
                char ch = fmt[i];
                if (ch != '%') { sb.Append(ch); continue; }
                if (i + 1 >= fmt.Length) { sb.Append('%'); break; }
                char code = fmt[++i];
                string? mapped = target switch
                {
                    DbSqlDialect.PostgreSql or DbSqlDialect.Oracle => MapPgFormat(code),
                    DbSqlDialect.SqlServer => MapTsqlFormat(code),
                    DbSqlDialect.Sqlite => MapSqliteFormat(code),
                    _ => code.ToString()
                };
                if (mapped == null)
                {
                    ctx.Warn($"DATE_FORMAT 的格式符 %{code} 未能映射到 {Label(target)}，已原样保留");
                    sb.Append('%').Append(code);
                }
                else sb.Append(mapped);
            }
            return sb.ToString();
        }

        private static string? MapPgFormat(char c) => c switch
        {
            'Y' => "YYYY", 'y' => "YY", 'm' => "MM", 'c' => "FMMM", 'd' => "DD", 'e' => "FMDD",
            'H' => "HH24", 'k' => "FMHH24", 'h' or 'I' => "HH12", 'l' => "FMHH12", 'i' => "MI",
            's' or 'S' => "SS", 'f' => "US", 'p' => "AM", 'T' => "HH24:MI:SS", 'r' => "HH12:MI:SS AM",
            'M' => "FMMonth", 'b' => "Mon", 'W' => "FMDay", 'a' => "Dy", 'j' => "DDD",
            'D' => "Dy", 'w' => "D", '%' => "%", _ => null
        };

        private static string? MapTsqlFormat(char c) => c switch
        {
            'Y' => "yyyy", 'y' => "yy", 'm' => "MM", 'c' => "M", 'd' => "dd", 'e' => "d",
            'H' => "HH", 'k' => "H", 'h' or 'I' => "hh", 'l' => "h", 'i' => "mm",
            's' or 'S' => "ss", 'f' => "fff", 'p' => "tt", 'T' => "HH:mm:ss", 'r' => "hh:mm:ss tt",
            'M' => "MMMM", 'b' => "MMM", 'W' => "dddd", 'a' => "ddd", 'j' => "?",
            'D' => "ddd", 'w' => "ddd", '%' => "%", _ => null
        };

        private static string? MapSqliteFormat(char c) => c switch
        {
            'Y' => "%Y", 'm' => "%m", 'd' => "%d", 'H' => "%H", 'i' => "%M",
            's' or 'S' => "%S", 'f' => "%f", 'j' => "%j", 'T' => "%H:%M:%S",
            'w' => "%w", 'W' => "%w", '%' => "%", _ => null
        };

        private static List<Tok> TransformGeneralKeywords(List<Tok> ts, Ctx ctx)
        {
            var result = new List<Tok>(ts.Count);
            foreach (Tok t in ts)
            {
                if (t.Kind == TKind.Word)
                {
                    string upper = t.Text.ToUpperInvariant();
                    if ((upper == "UNSIGNED" || upper == "ZEROFILL") && !ctx.TargetIsMySqlFamily)
                    {
                        ctx.Warn("已移除 UNSIGNED / ZEROFILL，请按目标库类型确认取值范围约束");
                        continue;
                    }
                    if (upper == "AUTO_INCREMENT" && !ctx.TargetIsMySqlFamily)
                    {
                        switch (ctx.To)
                        {
                            case DbSqlDialect.PostgreSql:
                            case DbSqlDialect.Oracle:
                                result.Add(Word("GENERATED"));
                                result.Add(Word("BY"));
                                result.Add(Word("DEFAULT"));
                                result.Add(Word("AS"));
                                result.Add(Word("IDENTITY"));
                                break;
                            case DbSqlDialect.SqlServer:
                                result.Add(Word("IDENTITY"));
                                result.Add(Grp(new List<Tok> { Num("1"), Sym(","), Num("1") }));
                                break;
                            case DbSqlDialect.Sqlite:
                                ctx.Warn("SQLite 的 AUTOINCREMENT 只能用于 INTEGER PRIMARY KEY 列，请核对列定义");
                                result.Add(Word("AUTOINCREMENT"));
                                break;
                        }
                        continue;
                    }
                }
                if (t.Kind == TKind.Word && (WordUpper(t) == "TRUE" || WordUpper(t) == "FALSE") &&
                    (ctx.To == DbSqlDialect.Oracle || ctx.To == DbSqlDialect.SqlServer))
                {
                    ctx.Warn("布尔字面量 TRUE / FALSE 已按 1 / 0 写出");
                    result.Add(Num(WordUpper(t) == "TRUE" ? "1" : "0"));
                    continue;
                }
                if (t.Kind == TKind.Symbol && t.Text == "||" && ctx.TargetIsMySqlFamily)
                {
                    ctx.Warn("`||` 在 MySQL 默认按逻辑或处理；如需字符串拼接请改为 CONCAT(...)");
                }
                result.Add(t);
            }
            return result;
        }

        // ==================== 分页 ====================

        private static List<Tok> TransformPaging(List<Tok> ts, Ctx ctx)
        {
            int li = FindWord(ts, "LIMIT");
            if (li >= 0)
            {
                int i = li + 1;
                if (!TryReadPagingValue(ts, ref i, out List<Tok> v1))
                {
                    ctx.Warn("LIMIT 后的行数无法解析，未翻译");
                    return ts;
                }
                List<Tok> count = v1;
                List<Tok>? offset = null;
                if (i < ts.Count && IsSym(ts[i], ","))
                {
                    i++;
                    if (!TryReadPagingValue(ts, ref i, out List<Tok> v2))
                    {
                        ctx.Warn("LIMIT 偏移量无法解析，未翻译");
                        return ts;
                    }
                    offset = v1;
                    count = v2;
                }
                else if (i < ts.Count && IsWord(ts[i], "OFFSET"))
                {
                    i++;
                    if (!TryReadPagingValue(ts, ref i, out List<Tok> v2))
                    {
                        ctx.Warn("OFFSET 后的偏移量无法解析，未翻译");
                        return ts;
                    }
                    offset = v2;
                }

                var before = ts.GetRange(0, li);
                var after = ts.GetRange(i, ts.Count - i);
                bool hasOffset = offset != null && !IsZero(offset);

                if (ctx.TargetIsMySqlFamily || ctx.To == DbSqlDialect.PostgreSql || ctx.To == DbSqlDialect.Sqlite)
                {
                    var rebuilt = new List<Tok>(before) { Word("LIMIT") };
                    rebuilt.AddRange(count);
                    if (hasOffset)
                    {
                        rebuilt.Add(Word("OFFSET"));
                        rebuilt.AddRange(offset!);
                    }
                    rebuilt.AddRange(after);
                    return rebuilt;
                }
                if (ctx.To == DbSqlDialect.Oracle)
                {
                    var paging = new List<Tok>();
                    if (hasOffset)
                    {
                        paging.Add(Word("OFFSET"));
                        paging.AddRange(offset!);
                        paging.Add(Word("ROWS"));
                        paging.Add(Word("FETCH"));
                        paging.Add(Word("NEXT"));
                    }
                    else
                    {
                        paging.Add(Word("FETCH"));
                        paging.Add(Word("FIRST"));
                    }
                    paging.AddRange(count);
                    paging.Add(Word("ROWS"));
                    paging.Add(Word("ONLY"));
                    var rebuilt = new List<Tok>(before);
                    rebuilt.AddRange(paging);
                    rebuilt.AddRange(after);
                    return rebuilt;
                }
                // SQL Server
                if (hasOffset)
                {
                    var rebuilt = new List<Tok>(before);
                    if (!HasOrderBy(rebuilt))
                    {
                        rebuilt.Add(Word("ORDER"));
                        rebuilt.Add(Word("BY"));
                        rebuilt.Add(Grp(new List<Tok> { Word("SELECT"), Word("NULL") }));
                        ctx.Warn("SQL Server 使用 OFFSET 需要 ORDER BY，已补充 ORDER BY (SELECT NULL)");
                    }
                    rebuilt.Add(Word("OFFSET"));
                    rebuilt.AddRange(offset!);
                    rebuilt.Add(Word("ROWS"));
                    rebuilt.Add(Word("FETCH"));
                    rebuilt.Add(Word("NEXT"));
                    rebuilt.AddRange(count);
                    rebuilt.Add(Word("ROWS"));
                    rebuilt.Add(Word("ONLY"));
                    rebuilt.AddRange(after);
                    return rebuilt;
                }
                {
                    int verb = FindFirstWord(before, "SELECT", "UPDATE", "DELETE");
                    if (verb < 0)
                    {
                        ctx.Warn("LIMIT 无法转换为 SQL Server：未找到 SELECT / UPDATE / DELETE");
                        before.AddRange(after);
                        return before;
                    }
                    if (IsWord(before[verb], "SELECT") && FindWord(before, "UNION") >= 0)
                        ctx.Warn("包含 UNION 的查询中，LIMIT 已转换为第一个 SELECT 的 TOP，请核对");
                    var rebuilt = new List<Tok>(before);
                    int insertAt = verb + 1;
                    if (insertAt < rebuilt.Count && IsWord(rebuilt[insertAt], "DISTINCT")) insertAt++;
                    rebuilt.InsertRange(insertAt, new Tok[] { Word("TOP"), Grp(new List<Tok>(count)) });
                    rebuilt.AddRange(after);
                    return rebuilt;
                }
            }

            // 反向：SQL Server 的 TOP / OFFSET ... FETCH 或 Oracle 的 FETCH FIRST
            var fromResult = ConvertSourcePaging(ts, ctx);
            return fromResult ?? ts;
        }

        private static List<Tok>? ConvertSourcePaging(List<Tok> ts, Ctx ctx)
        {
            if (ctx.From == DbSqlDialect.SqlServer && ctx.To != DbSqlDialect.SqlServer)
            {
                // TOP n / TOP (n)
                int verb = FindFirstWord(ts, "SELECT", "UPDATE", "DELETE");
                if (verb >= 0)
                {
                    int topIdx = verb + 1;
                    if (topIdx < ts.Count && IsWord(ts[topIdx], "DISTINCT")) topIdx++;
                    if (topIdx < ts.Count && IsWord(ts[topIdx], "TOP"))
                    {
                        int j = topIdx + 1;
                        if (TryReadPagingValue(ts, ref j, out List<Tok> count))
                        {
                            bool percent = j < ts.Count && IsWord(ts[j], "PERCENT");
                            bool ties = j + 1 < ts.Count && IsWord(ts[j], "WITH") && IsWord(ts[j + 1], "TIES");
                            if (percent || ties)
                            {
                                ctx.Warn("TOP ... PERCENT / WITH TIES 未翻译，请手动改写");
                            }
                            else
                            {
                                var list = new List<Tok>(ts);
                                list.RemoveRange(topIdx, j - topIdx);
                                if (ctx.To == DbSqlDialect.Oracle)
                                {
                                    list.Add(Word("FETCH"));
                                    list.Add(Word("FIRST"));
                                    list.AddRange(count);
                                    list.Add(Word("ROWS"));
                                    list.Add(Word("ONLY"));
                                }
                                else
                                {
                                    list.Add(Word("LIMIT"));
                                    list.AddRange(count);
                                }
                                return list;
                            }
                        }
                    }
                }
                // OFFSET m ROWS FETCH NEXT n ROWS ONLY
                if (ctx.To is DbSqlDialect.MySql or DbSqlDialect.MariaDb or DbSqlDialect.PostgreSql or DbSqlDialect.Sqlite)
                {
                    int oi = FindWord(ts, "OFFSET");
                    if (oi >= 0)
                    {
                        int j = oi + 1;
                        if (TryReadPagingValue(ts, ref j, out List<Tok> offsetVal) &&
                            j < ts.Count && (IsWord(ts[j], "ROW") || IsWord(ts[j], "ROWS")))
                        {
                            j++;
                            if (j < ts.Count && IsWord(ts[j], "FETCH"))
                            {
                                int k = j + 1;
                                if (k < ts.Count && (IsWord(ts[k], "FIRST") || IsWord(ts[k], "NEXT"))) k++;
                                if (TryReadPagingValue(ts, ref k, out List<Tok> count) &&
                                    k < ts.Count && (IsWord(ts[k], "ROW") || IsWord(ts[k], "ROWS")))
                                {
                                    k++;
                                    if (k < ts.Count && IsWord(ts[k], "ONLY")) k++;
                                    var list = new List<Tok>(ts);
                                    list.RemoveRange(oi, k - oi);
                                    list.Add(Word("LIMIT"));
                                    list.AddRange(count);
                                    list.Add(Word("OFFSET"));
                                    list.AddRange(offsetVal);
                                    return list;
                                }
                            }
                            else
                            {
                                ctx.Warn("OFFSET ... ROWS 未带 FETCH，未自动转换");
                            }
                        }
                    }
                }
            }

            // Oracle 的 FETCH FIRST / OFFSET ... FETCH 转到 MySQL / PostgreSQL / SQLite
            if (ctx.From == DbSqlDialect.Oracle &&
                (ctx.To is DbSqlDialect.MySql or DbSqlDialect.MariaDb or DbSqlDialect.PostgreSql or DbSqlDialect.Sqlite))
            {
                int fi = FindWord(ts, "FETCH");
                if (fi >= 0 && fi + 1 < ts.Count && (IsWord(ts[fi + 1], "FIRST") || IsWord(ts[fi + 1], "NEXT")))
                {
                    int k = fi + 2;
                    if (TryReadPagingValue(ts, ref k, out List<Tok> count) &&
                        k < ts.Count && (IsWord(ts[k], "ROW") || IsWord(ts[k], "ROWS")))
                    {
                        k++;
                        if (k < ts.Count && IsWord(ts[k], "ONLY")) k++;
                        int removeStart = fi;
                        List<Tok>? offsetVal = null;
                        int oi = FindWord(ts, "OFFSET");
                        if (oi >= 0 && oi < fi)
                        {
                            int oj = oi + 1;
                            if (TryReadPagingValue(ts, ref oj, out List<Tok> ov) &&
                                oj < ts.Count && (IsWord(ts[oj], "ROW") || IsWord(ts[oj], "ROWS")) && oj + 1 == fi)
                            {
                                offsetVal = ov;
                                removeStart = oi;
                            }
                        }
                        var list = new List<Tok>(ts);
                        list.RemoveRange(removeStart, k - removeStart);
                        list.Add(Word("LIMIT"));
                        list.AddRange(count);
                        if (offsetVal != null)
                        {
                            list.Add(Word("OFFSET"));
                            list.AddRange(offsetVal);
                        }
                        return list;
                    }
                }
            }
            return null;
        }

        private static bool TryReadPagingValue(List<Tok> ts, ref int i, out List<Tok> value)
        {
            value = new List<Tok>();
            if (i >= ts.Count) return false;
            Tok t = ts[i];
            if (t.Kind == TKind.Number || t.Kind == TKind.Word)
            {
                value.Add(t);
                i++;
                return true;
            }
            if (t.Kind == TKind.Symbol && (t.Text == "?" || t.Text == ":"))
            {
                value.Add(t);
                i++;
                return true;
            }
            if (t.Kind == TKind.Group && t.Inner != null && t.Inner.Count == 1 &&
                (t.Inner[0].Kind == TKind.Number || t.Inner[0].Kind == TKind.Word))
            {
                value.AddRange(t.Inner);
                i++;
                return true;
            }
            return false;
        }

        private static bool IsZero(List<Tok> value)
            => value.Count == 1 && value[0].Kind == TKind.Number &&
               double.TryParse(value[0].Text, System.Globalization.NumberStyles.Float,
                   System.Globalization.CultureInfo.InvariantCulture, out double d) && d == 0;

        private static bool HasOrderBy(List<Tok> tokens)
        {
            for (int i = 0; i + 1 < tokens.Count; i++)
                if (IsWord(tokens[i], "ORDER") && IsWord(tokens[i + 1], "BY")) return true;
            return false;
        }

        private static int FindFirstWord(List<Tok> tokens, params string[] words)
        {
            for (int i = 0; i < tokens.Count; i++)
            {
                if (tokens[i].Kind != TKind.Word) continue;
                foreach (string word in words)
                    if (IsWord(tokens[i], word)) return i;
            }
            return -1;
        }

        // ==================== 语句级改写 ====================

        private static List<Tok> TransformStatement(List<Tok> tokens, Ctx ctx)
        {
            int f = 0;
            while (f < tokens.Count && tokens[f].Kind == TKind.Comment) f++;
            if (f >= tokens.Count) return tokens;
            var prefix = tokens.GetRange(0, f);
            var body = tokens.GetRange(f, tokens.Count - f);
            string first = WordUpper(body[0]);
            string second = WordUpper(body, 1);

            List<Tok>? replaced = null;
            if (first == "SHOW") replaced = TransformShow(body, ctx);
            else if (first == "USE") replaced = TransformUse(body, ctx);
            else if (first == "CREATE" && (second == "TABLE" || (second == "TEMPORARY" && WordUpper(body, 2) == "TABLE")))
                replaced = TransformCreateTable(body, ctx);
            else if (first == "CREATE" && second == "DATABASE") replaced = TransformCreateDatabase(body, ctx);
            else if (first == "TRUNCATE") replaced = TransformTruncate(body, ctx);
            else if (first == "INSERT") replaced = TransformInsert(body, ctx);
            else if (first == "REPLACE" && second == "INTO") replaced = TransformReplace(body, ctx);
            else if (first == "ALTER" && second == "TABLE") replaced = TransformAlterTable(body, ctx);

            if (replaced == null) return tokens;
            var result = new List<Tok>(prefix);
            result.AddRange(replaced);
            return result;
        }

        private static List<Tok>? TransformShow(List<Tok> body, Ctx ctx)
        {
            if (ctx.TargetIsMySqlFamily || body.Count < 2) return null;
            string what = WordUpper(body, 1);
            if (what == "TABLES")
            {
                if (body.Count > 2) ctx.Warn("SHOW TABLES 的附加条件（FROM / LIKE / WHERE）已忽略，请自行补充过滤条件");
                return ctx.To switch
                {
                    DbSqlDialect.PostgreSql => Tokens(
                        "SELECT tablename FROM pg_tables WHERE schemaname = 'public'"),
                    DbSqlDialect.SqlServer => Tokens("SELECT name FROM sys.tables"),
                    DbSqlDialect.Sqlite => Tokens("SELECT name FROM sqlite_master WHERE type = 'table'"),
                    DbSqlDialect.Oracle => Tokens("SELECT table_name FROM user_tables"),
                    _ => body
                };
            }
            if (what == "DATABASES" || what == "SCHEMAS")
            {
                return ctx.To switch
                {
                    DbSqlDialect.PostgreSql => Tokens("SELECT datname FROM pg_database WHERE datistemplate = false"),
                    DbSqlDialect.SqlServer => Tokens("SELECT name FROM sys.databases"),
                    DbSqlDialect.Sqlite => Tokens("PRAGMA database_list"),
                    DbSqlDialect.Oracle => Unsupported(body, ctx, "Oracle 没有与 SHOW DATABASES 等价的语句"),
                    _ => body
                };
            }
            ctx.Warn("SHOW 语句在 " + Label(ctx.To) + " 中没有等价写法，已保留原文");
            return null;
        }

        private static List<Tok> TransformUse(List<Tok> body, Ctx ctx)
        {
            if (ctx.TargetIsMySqlFamily || ctx.To == DbSqlDialect.SqlServer) return body;
            if (ctx.To == DbSqlDialect.PostgreSql)
            {
                ctx.Warn("PostgreSQL 不能切换数据库，USE 已改写为 SET search_path TO（按 schema 处理）");
                var list = new List<Tok> { Word("SET"), Word("search_path"), Word("TO") };
                list.AddRange(body.GetRange(1, body.Count - 1));
                return list;
            }
            return Unsupported(body, ctx, "USE 在 " + Label(ctx.To) + " 中没有等价语句");
        }

        private static List<Tok> Unsupported(List<Tok> body, Ctx ctx, string reason)
        {
            ctx.Warn(reason + "，已注释为 -- 未翻译");
            string text = "-- 未翻译：" + Render(body, ctx.To);
            return new List<Tok> { Comment(text) };
        }

        /// <summary>把简单文本切成 Token（只用于 SHOW 等固定目标 SQL 的生成）。</summary>
        private static List<Tok> Tokens(string sql) => Tokenize(sql, DbSqlDialect.MySql);

        private static List<Tok>? TransformCreateDatabase(List<Tok> body, Ctx ctx)
        {
            if (ctx.To == DbSqlDialect.Sqlite)
                return Unsupported(body, ctx, "SQLite 不支持 CREATE DATABASE");
            if (ctx.To == DbSqlDialect.Oracle)
            {
                ctx.Warn("Oracle 的 CREATE DATABASE 语法特殊，未自动翻译，请保留原文手工调整");
                return body;
            }
            // CREATE DATABASE [IF NOT EXISTS] name [options]
            int idx = 2;
            if (idx + 2 < body.Count && IsWord(body[idx], "IF") && IsWord(body[idx + 1], "NOT") && IsWord(body[idx + 2], "EXISTS"))
                idx += 3;
            if (idx >= body.Count) return body;
            // 库名可能是 db . x 或带引号，取到第一个选项关键字
            int nameEnd = idx;
            while (nameEnd < body.Count && !IsWord(body[nameEnd], "CHARACTER") && !IsWord(body[nameEnd], "CHARSET") &&
                   !IsWord(body[nameEnd], "COLLATE") && !IsWord(body[nameEnd], "DEFAULT"))
                nameEnd++;
            if (nameEnd < body.Count && !ctx.TargetIsMySqlFamily)
            {
                ctx.Warn("已移除 MySQL 的 CHARACTER SET / COLLATE 库选项");
                return body.GetRange(0, nameEnd);
            }
            return body;
        }

        private static List<Tok> TransformTruncate(List<Tok> body, Ctx ctx)
        {
            if (ctx.To != DbSqlDialect.Sqlite) return body;
            ctx.Warn("SQLite 不支持 TRUNCATE TABLE，已改写为 DELETE FROM（可配合 VACUUM）");
            int idx = 1;
            if (idx < body.Count && IsWord(body[idx], "TABLE")) idx++;
            var list = new List<Tok> { Word("DELETE"), Word("FROM") };
            list.AddRange(body.GetRange(idx, body.Count - idx));
            return list;
        }

        private static List<Tok>? TransformInsert(List<Tok> body, Ctx ctx)
        {
            var tokens = new List<Tok>(body);
            // INSERT IGNORE
            if (tokens.Count > 1 && IsWord(tokens[1], "IGNORE") && !ctx.TargetIsMySqlFamily)
            {
                switch (ctx.To)
                {
                    case DbSqlDialect.PostgreSql:
                        tokens.RemoveAt(1);
                        tokens.Add(Word("ON"));
                        tokens.Add(Word("CONFLICT"));
                        tokens.Add(Word("DO"));
                        tokens.Add(Word("NOTHING"));
                        ctx.Warn("INSERT IGNORE 已改写为 ON CONFLICT DO NOTHING");
                        break;
                    case DbSqlDialect.Sqlite:
                        tokens[1] = Word("OR");
                        tokens.Insert(2, Word("IGNORE"));
                        break;
                    default:
                        tokens.RemoveAt(1);
                        ctx.Warn("INSERT IGNORE 已改为普通 INSERT，冲突处理需自行补充");
                        break;
                }
            }
            // ON DUPLICATE KEY UPDATE
            int dup = FindOnDuplicate(tokens);
            if (dup >= 0 && !ctx.TargetIsMySqlFamily)
            {
                if (ctx.To == DbSqlDialect.Sqlite)
                {
                    tokens.RemoveRange(dup, 4);
                    tokens.InsertRange(dup, new Tok[]
                    {
                        Word("ON"), Word("CONFLICT"), Word("DO"), Word("UPDATE"), Word("SET")
                    });
                    ctx.Warn("ON DUPLICATE KEY UPDATE 已改写为 ON CONFLICT DO UPDATE SET（未指定冲突列，按主键 / 唯一键处理）");
                }
                else
                {
                    ctx.Warn("ON DUPLICATE KEY UPDATE 未自动翻译，请改写为目标库的 ON CONFLICT / MERGE 语法");
                }
            }
            bool changed = dup >= 0 || (body.Count > 1 && IsWord(body[1], "IGNORE"));
            return changed ? tokens : null;
        }

        private static int FindOnDuplicate(List<Tok> tokens)
        {
            for (int i = 0; i + 3 < tokens.Count; i++)
            {
                if (IsWord(tokens[i], "ON") && IsWord(tokens[i + 1], "DUPLICATE") &&
                    IsWord(tokens[i + 2], "KEY") && IsWord(tokens[i + 3], "UPDATE")) return i;
            }
            return -1;
        }

        private static List<Tok>? TransformReplace(List<Tok> body, Ctx ctx)
        {
            if (ctx.TargetIsMySqlFamily) return null;
            if (ctx.To == DbSqlDialect.Sqlite)
            {
                var list = new List<Tok> { Word("INSERT"), Word("OR"), Word("REPLACE") };
                list.AddRange(body.GetRange(1, body.Count - 1));
                return list;
            }
            ctx.Warn("REPLACE INTO 未自动翻译，请改写为目标库的 UPSERT 语法");
            return null;
        }

        private static List<Tok>? TransformAlterTable(List<Tok> body, Ctx ctx)
        {
            if (ctx.TargetIsMySqlFamily) return null;
            bool warnedModify = false, warnedChange = false;
            for (int i = 0; i < body.Count; i++)
            {
                if (IsWord(body[i], "MODIFY") && !warnedModify)
                {
                    ctx.Warn("ALTER TABLE ... MODIFY 未自动翻译，请改为 ALTER COLUMN（各库语法不同）");
                    warnedModify = true;
                }
                else if (IsWord(body[i], "CHANGE") && !warnedChange)
                {
                    ctx.Warn("ALTER TABLE ... CHANGE 未自动翻译，请改为 RENAME COLUMN + ALTER COLUMN");
                    warnedChange = true;
                }
            }
            return null;
        }

        // ==================== CREATE TABLE ====================

        private static List<Tok>? TransformCreateTable(List<Tok> body, Ctx ctx)
        {
            int idx = 1;
            if (idx < body.Count && IsWord(body[idx], "TEMPORARY")) idx++;
            if (idx >= body.Count || !IsWord(body[idx], "TABLE")) return null;
            idx++;
            int groupIdx = -1;
            for (int j = idx; j < body.Count; j++)
                if (body[j].Kind == TKind.Group) { groupIdx = j; break; }
            if (groupIdx < 0) return null;

            var header = body.GetRange(0, idx);
            var tableNameTokens = body.GetRange(idx, groupIdx - idx);
            var columns = body[groupIdx];
            var after = body.GetRange(groupIdx + 1, body.Count - groupIdx - 1);
            var actualName = StripIfNotExists(tableNameTokens);

            var items = columns.Inner?.Count > 0 ? SplitArgs(columns.Inner) : new List<List<Tok>>();
            var newItems = new List<List<Tok>>();
            var extras = new List<List<Tok>>();
            foreach (List<Tok> item in items)
            {
                if (item.Count == 0) continue;
                string first = WordUpper(item, 0);
                string second = WordUpper(item, 1);
                if (first == "KEY" || first == "INDEX")
                {
                    if (!BuildIndexStatement(item, 1, false, actualName, extras, ctx))
                        ctx.Warn("无法解析的 KEY / INDEX 定义已移除：" + Render(item, ctx.To));
                    continue;
                }
                if (first == "UNIQUE" && (second == "KEY" || second == "INDEX"))
                {
                    if (!BuildIndexStatement(item, 2, true, actualName, extras, ctx))
                        ctx.Warn("无法解析的 UNIQUE KEY 定义已移除：" + Render(item, ctx.To));
                    continue;
                }
                if (first == "FULLTEXT" || first == "SPATIAL")
                {
                    ctx.Warn("已移除 FULLTEXT / SPATIAL 索引定义，请按目标库全文索引语法重建");
                    continue;
                }
                if (first is "CONSTRAINT" or "PRIMARY" or "FOREIGN" or "CHECK" or "UNIQUE")
                {
                    newItems.Add(item);
                    continue;
                }
                newItems.Add(TransformColumnItem(item, ctx));
            }

            columns.Inner = JoinWith(newItems, Sym(","));
            var result = new List<Tok>();
            result.AddRange(header);
            result.AddRange(tableNameTokens);
            result.Add(columns);
            if (!ctx.TargetIsMySqlFamily && after.Count > 0)
            {
                bool hasContent = after.Exists(t => t.Kind != TKind.Comment);
                if (hasContent) ctx.Warn("已移除 MySQL 表选项（ENGINE / CHARSET / COLLATE / AUTO_INCREMENT 等）");
            }
            else
            {
                result.AddRange(after);
            }
            foreach (List<Tok> extra in extras)
            {
                result.Add(Sym(";"));
                result.AddRange(extra);
            }
            return result;
        }

        private static List<Tok> StripIfNotExists(List<Tok> tableNameTokens)
        {
            if (tableNameTokens.Count >= 3 && IsWord(tableNameTokens[0], "IF") &&
                IsWord(tableNameTokens[1], "NOT") && IsWord(tableNameTokens[2], "EXISTS"))
                return tableNameTokens.GetRange(3, tableNameTokens.Count - 3);
            return tableNameTokens;
        }

        private static bool BuildIndexStatement(List<Tok> item, int indexAfterKeyword, bool unique,
            List<Tok> tableName, List<List<Tok>> extras, Ctx ctx)
        {
            int i = indexAfterKeyword;
            if (i >= item.Count) return false;
            List<Tok>? nameTokens = null;
            if (item[i].Kind != TKind.Group)
            {
                nameTokens = new List<Tok> { item[i] };
                i++;
            }
            if (i >= item.Count || item[i].Kind != TKind.Group) return false;
            Tok cols = item[i];
            if (nameTokens == null)
            {
                string tablePart = FirstNamePart(tableName);
                string colPart = cols.Inner != null && cols.Inner.Count > 0 ? FirstNamePart(cols.Inner) : "col";
                nameTokens = new List<Tok> { Word("idx_" + SanitizeName(tablePart) + "_" + SanitizeName(colPart)) };
                ctx.Warn($"未命名的 {(unique ? "UNIQUE " : "")}KEY 索引已命名 {nameTokens[0].Text}");
            }
            var stmt = new List<Tok> { Word("CREATE") };
            if (unique) stmt.Add(Word("UNIQUE"));
            stmt.Add(Word("INDEX"));
            stmt.AddRange(nameTokens);
            stmt.Add(Word("ON"));
            stmt.AddRange(tableName);
            stmt.Add(cols);
            extras.Add(stmt);
            return true;
        }

        private static string FirstNamePart(List<Tok> tokens)
        {
            foreach (Tok t in tokens)
            {
                if (t.Kind == TKind.Word) return t.Text;
                if (t.Kind == TKind.Ident) return t.Value;
            }
            return "t";
        }

        private static string SanitizeName(string name)
        {
            var sb = new StringBuilder();
            foreach (char c in name)
                if (char.IsLetterOrDigit(c) || c == '_') sb.Append(c);
            return sb.Length == 0 ? "x" : sb.ToString();
        }

        private static readonly HashSet<string> ColumnOptionKeywords = new(StringComparer.OrdinalIgnoreCase)
        {
            "NOT", "NULL", "DEFAULT", "PRIMARY", "UNIQUE", "AUTO_INCREMENT", "COMMENT", "COLLATE",
            "CHARACTER", "CHARSET", "ON", "REFERENCES", "CHECK", "GENERATED", "IDENTITY", "AUTOINCREMENT",
            "CONSTRAINT", "STORED", "VIRTUAL", "INVISIBLE", "VISIBLE", "SRID", "COLUMN_FORMAT", "STORAGE",
            "VALUES"
        };

        private static List<Tok> TransformColumnItem(List<Tok> item, Ctx ctx)
        {
            if (item.Count < 2) return item;
            int optStart = item.Count;
            for (int j = 1; j < item.Count; j++)
            {
                if (item[j].Kind == TKind.Word && ColumnOptionKeywords.Contains(item[j].Text))
                {
                    optStart = j;
                    break;
                }
            }
            var typeTokens = item.GetRange(1, optStart - 1);
            var options = item.GetRange(optStart, item.Count - optStart);
            var mapped = MapTypeSpec(typeTokens, ctx);
            var kept = TransformColumnOptions(options, ctx);
            if (ctx.TargetIsMySqlFamily) kept = options;
            else if (ctx.To == DbSqlDialect.Sqlite && kept.Exists(t => IsWord(t, "AUTOINCREMENT")))
            {
                // SQLite 自增列要求 INTEGER PRIMARY KEY AUTOINCREMENT 且紧跟类型
                bool nonInteger = mapped.Count == 0 || !IsWord(mapped[0], "INTEGER");
                if (nonInteger)
                {
                    mapped = new List<Tok> { Word("INTEGER") };
                    ctx.Warn("SQLite 的 AUTOINCREMENT 必须是 INTEGER PRIMARY KEY，已把自增列类型改为 INTEGER");
                }
                var rest = new List<Tok>();
                for (int i = 0; i < kept.Count; i++)
                {
                    if (IsWord(kept[i], "AUTOINCREMENT") || IsWord(kept[i], "PRIMARY")) continue;
                    if (IsWord(kept[i], "KEY") && i > 0 && IsWord(kept[i - 1], "PRIMARY")) continue;
                    rest.Add(kept[i]);
                }
                var rebuilt = new List<Tok> { Word("PRIMARY"), Word("KEY"), Word("AUTOINCREMENT") };
                rebuilt.AddRange(rest);
                kept = rebuilt;
            }
            var result = new List<Tok> { item[0] };
            result.AddRange(mapped);
            result.AddRange(kept);
            return result;
        }

        private static List<Tok> TransformColumnOptions(List<Tok> options, Ctx ctx)
        {
            if (ctx.TargetIsMySqlFamily) return options;
            var result = new List<Tok>();
            int i = 0;
            while (i < options.Count)
            {
                Tok t = options[i];
                string upper = WordUpper(t);
                if (upper == "COMMENT" && i + 1 < options.Count && options[i + 1].Kind == TKind.String)
                {
                    ctx.Warn("列注释 COMMENT 已移除，可改用 COMMENT ON COLUMN 单独添加");
                    i += 2;
                    continue;
                }
                if (upper == "CHARACTER" && i + 2 < options.Count &&
                    IsWord(options[i + 1], "SET"))
                {
                    ctx.Warn("列级 CHARACTER SET / CHARSET / COLLATE 已移除");
                    i += 3;
                    continue;
                }
                if ((upper == "CHARSET" || upper == "COLLATE") && i + 1 < options.Count)
                {
                    ctx.Warn("列级 CHARACTER SET / CHARSET / COLLATE 已移除");
                    i += 2;
                    continue;
                }
                if (upper == "ON" && i + 2 < options.Count && IsWord(options[i + 1], "UPDATE") &&
                    WordUpper(options[i + 2]) == "CURRENT_TIMESTAMP")
                {
                    ctx.Warn("ON UPDATE CURRENT_TIMESTAMP 未翻译，请在应用层或触发器维护更新时间");
                    i += 3;
                    if (i < options.Count && options[i].Kind == TKind.Group && options[i].Inner?.Count == 0) i++;
                    continue;
                }
                result.Add(t);
                i++;
            }
            if (ctx.To == DbSqlDialect.SqlServer)
            {
                // T-SQL 习惯把 IDENTITY 写在 NOT NULL / PRIMARY KEY 之前
                for (int k = 0; k + 1 < result.Count; k++)
                {
                    if (IsWord(result[k], "IDENTITY") && result[k + 1].Kind == TKind.Group)
                    {
                        var pair = result.GetRange(k, 2);
                        result.RemoveRange(k, 2);
                        result.InsertRange(0, pair);
                        break;
                    }
                }
            }
            return result;
        }

        private static bool IsSingleOne(List<Tok> rest)
            => rest.Count == 1 && rest[0].Kind == TKind.Group && rest[0].Inner?.Count == 1 &&
               rest[0].Inner[0].Kind == TKind.Number && rest[0].Inner[0].Text == "1";

        private static bool GroupHasComma(Tok group)
            => group.Kind == TKind.Group && group.Inner != null && group.Inner.Exists(t => IsSym(t, ","));

        private static List<Tok> TypeWith(string name, List<Tok> rest)
        {
            var list = new List<Tok> { Word(name) };
            list.AddRange(rest);
            return list;
        }

        private static List<Tok> TypeWithArgs(string name, params string[] args)
        {
            var inner = new List<Tok>();
            for (int i = 0; i < args.Length; i++)
            {
                if (i > 0) inner.Add(Sym(","));
                inner.Add(Num(args[i]));
            }
            return new List<Tok> { Word(name), Grp(inner) };
        }

        /// <summary>列类型 / CAST 目标类型映射。无法识别的类型原样保留。</summary>
        private static List<Tok> MapTypeSpec(List<Tok> typeTokens, Ctx ctx)
        {
            if (typeTokens.Count == 0 || typeTokens[0].Kind != TKind.Word) return typeTokens;
            string name = typeTokens[0].Text.ToUpperInvariant();
            var rest = typeTokens.GetRange(1, typeTokens.Count - 1);
            var to = ctx.To;

            if (to is DbSqlDialect.MySql or DbSqlDialect.MariaDb)
            {
                switch (name)
                {
                    case "BYTEA": return new List<Tok> { Word("LONGBLOB") };
                    case "CLOB": return new List<Tok> { Word("LONGTEXT") };
                    case "NUMBER": return TypeWith("DECIMAL", rest);
                    case "NVARCHAR" when rest.Count == 1 && rest[0].Kind == TKind.Group &&
                                        rest[0].Inner?.Count == 1 && IsWord(rest[0].Inner[0], "MAX"):
                        return new List<Tok> { Word("LONGTEXT") };
                    case "NVARCHAR": return TypeWith("VARCHAR", rest);
                    case "NCHAR": return TypeWith("CHAR", rest);
                    default: return typeTokens;
                }
            }
            if (to == DbSqlDialect.Sqlite)
            {
                if (name is "ENUM" or "SET")
                {
                    ctx.Warn("ENUM / SET 已转为普通字符串类型，取值范围约束请自行处理");
                    return new List<Tok> { Word("TEXT") };
                }
                return typeTokens;
            }

            bool enumType = name is "ENUM" or "SET";
            if (enumType && to != DbSqlDialect.MySql && to != DbSqlDialect.MariaDb)
            {
                ctx.Warn("ENUM / SET 已转为普通字符串类型，取值范围约束请自行处理");
                return to switch
                {
                    DbSqlDialect.Oracle => TypeWithArgs("VARCHAR2", "255"),
                    DbSqlDialect.SqlServer => TypeWithArgs("NVARCHAR", "255"),
                    _ => TypeWithArgs("VARCHAR", "255")
                };
            }

            switch (to)
            {
                case DbSqlDialect.PostgreSql:
                    switch (name)
                    {
                        case "TINYINT":
                            return new List<Tok> { Word(IsSingleOne(rest) ? "BOOLEAN" : "SMALLINT") };
                        case "SMALLINT": return new List<Tok> { Word("SMALLINT") };
                        case "MEDIUMINT": return new List<Tok> { Word("INTEGER") };
                        case "INT":
                        case "INTEGER": return new List<Tok> { Word("INTEGER") };
                        case "BIGINT": return new List<Tok> { Word("BIGINT") };
                        case "YEAR": return new List<Tok> { Word("SMALLINT") };
                        case "DATETIME": return TypeWith("TIMESTAMP", rest);
                        case "TIMESTAMP": return TypeWith("TIMESTAMP", rest);
                        case "DOUBLE": return new List<Tok> { Word("DOUBLE"), Word("PRECISION") };
                        case "FLOAT":
                            if (rest.Count == 1 && GroupHasComma(rest[0]))
                            {
                                ctx.Warn("FLOAT(M,D) 精度参数已移除，PostgreSQL 中按 FLOAT 近似类型处理");
                                return new List<Tok> { Word("FLOAT") };
                            }
                            return typeTokens;
                        case "DECIMAL":
                        case "NUMERIC": return typeTokens;
                        case "NCHAR": return TypeWith("CHAR", rest);
                        case "NVARCHAR": return TypeWith("VARCHAR", rest);
                        case "CHAR":
                        case "VARCHAR": return typeTokens;
                        case "TINYTEXT":
                        case "TEXT":
                        case "MEDIUMTEXT":
                        case "LONGTEXT": return new List<Tok> { Word("TEXT") };
                        case "TINYBLOB":
                        case "BLOB":
                        case "MEDIUMBLOB":
                        case "LONGBLOB": return new List<Tok> { Word("BYTEA") };
                        case "BINARY":
                        case "VARBINARY":
                            ctx.Warn("BINARY / VARBINARY 已转为 BYTEA，长度约束已移除");
                            return new List<Tok> { Word("BYTEA") };
                        case "JSON": return new List<Tok> { Word("JSON") };
                        case "BOOLEAN":
                        case "BOOL": return new List<Tok> { Word("BOOLEAN") };
                        default: return typeTokens;
                    }
                case DbSqlDialect.SqlServer:
                    switch (name)
                    {
                        case "TINYINT":
                        case "SMALLINT":
                        case "INT":
                        case "INTEGER":
                        case "BIGINT": return typeTokens;
                        case "MEDIUMINT": return new List<Tok> { Word("INT") };
                        case "YEAR": return new List<Tok> { Word("SMALLINT") };
                        case "DATETIME":
                        case "TIMESTAMP": return TypeWith("DATETIME2", rest);
                        case "DOUBLE": return new List<Tok> { Word("FLOAT") };
                        case "FLOAT":
                        case "DECIMAL":
                        case "NUMERIC":
                        case "CHAR":
                        case "VARCHAR":
                        case "NCHAR":
                        case "NVARCHAR": return typeTokens;
                        case "TINYTEXT":
                        case "TEXT":
                        case "MEDIUMTEXT":
                        case "LONGTEXT": return TypeWithArgs("NVARCHAR", "MAX");
                        case "TINYBLOB":
                        case "BLOB":
                        case "MEDIUMBLOB":
                        case "LONGBLOB": return TypeWithArgs("VARBINARY", "MAX");
                        case "BINARY":
                        case "VARBINARY": return typeTokens;
                        case "JSON": return TypeWithArgs("NVARCHAR", "MAX");
                        case "BOOLEAN":
                        case "BOOL": return new List<Tok> { Word("BIT") };
                        default: return typeTokens;
                    }
                case DbSqlDialect.Oracle:
                    switch (name)
                    {
                        case "TINYINT":
                            return IsSingleOne(rest) ? TypeWithArgs("NUMBER", "1") : TypeWithArgs("NUMBER", "3");
                        case "SMALLINT": return TypeWithArgs("NUMBER", "5");
                        case "MEDIUMINT": return TypeWithArgs("NUMBER", "7");
                        case "INT":
                        case "INTEGER": return TypeWithArgs("NUMBER", "10");
                        case "BIGINT": return TypeWithArgs("NUMBER", "19");
                        case "YEAR": return TypeWithArgs("NUMBER", "4");
                        case "DATETIME": return TypeWith("TIMESTAMP", rest);
                        case "TIMESTAMP": return TypeWith("TIMESTAMP", rest);
                        case "DOUBLE": return new List<Tok> { Word("DOUBLE"), Word("PRECISION") };
                        case "FLOAT":
                        case "DECIMAL":
                        case "NUMERIC": return typeTokens;
                        case "CHAR": return TypeWith("CHAR", rest);
                        case "VARCHAR": return TypeWith("VARCHAR2", rest);
                        case "NCHAR": return TypeWith("NCHAR", rest);
                        case "NVARCHAR": return TypeWith("NVARCHAR2", rest);
                        case "TINYTEXT":
                        case "TEXT":
                        case "MEDIUMTEXT":
                        case "LONGTEXT": return new List<Tok> { Word("CLOB") };
                        case "TINYBLOB":
                        case "BLOB":
                        case "MEDIUMBLOB":
                        case "LONGBLOB": return new List<Tok> { Word("BLOB") };
                        case "BINARY":
                        case "VARBINARY":
                            return rest.Count > 0 ? TypeWith("RAW", rest) : TypeWithArgs("RAW", "2000");
                        case "JSON": return new List<Tok> { Word("CLOB") };
                        case "BOOLEAN":
                        case "BOOL": return TypeWithArgs("NUMBER", "1");
                        default: return typeTokens;
                    }
                default:
                    return typeTokens;
            }
        }

        // ==================== 输出渲染 ====================

        private sealed class RenderState
        {
            public bool HasPrev;
            public TKind PrevKind;
            public string PrevText = "";
            public bool PrevUnary;
            public bool LineStart = true;
            public StringBuilder Sb = new();
        }

        private static string Render(List<Tok> tokens, DbSqlDialect target)
        {
            var st = new RenderState();
            RenderTokens(tokens, st, target);
            return st.Sb.ToString().Trim();
        }

        private static void AppendRaw(RenderState st, string text)
        {
            st.Sb.Append(text);
            st.LineStart = text.EndsWith("\n", StringComparison.Ordinal);
        }

        private static void RenderTokens(List<Tok> tokens, RenderState st, DbSqlDialect target)
        {
            foreach (Tok t in tokens)
            {
                if (t.Kind == TKind.Group)
                {
                    bool tight = st.HasPrev && st.PrevKind == TKind.Word && BindsTightToParen(st.PrevText);
                    AppendGroupOpen(st, tight);
                    RenderTokens(t.Inner ?? new List<Tok>(), st, target);
                    AppendGroupClose(st);
                    continue;
                }
                if (t.Kind == TKind.Comment)
                {
                    string text = t.Text;
                    // MySQL 的 # 注释在 sql 输出里统一改为 -- 注释
                    if (text.StartsWith("#", StringComparison.Ordinal))
                        text = "-- " + text[1..].TrimStart();
                    bool block = text.StartsWith("/*", StringComparison.Ordinal);
                    if (block)
                    {
                        if (!st.LineStart && st.HasPrev) st.Sb.Append(' ');
                        AppendRaw(st, text);
                    }
                    else
                    {
                        if (!st.LineStart)
                        {
                            st.Sb.Append('\n');
                            st.LineStart = true;
                        }
                        AppendRaw(st, text);
                        st.Sb.Append('\n');
                        st.LineStart = true;
                    }
                    st.HasPrev = false;
                    st.PrevUnary = false;
                    continue;
                }

                string rendered = t.Kind switch
                {
                    TKind.String => EncodeString(t.Value, target),
                    TKind.Ident => QuoteIdent(t.Value, target),
                    _ => t.Text
                };

                if (IsSym(t, ";"))
                {
                    st.Sb.Append(';');
                    st.Sb.Append('\n');
                    st.LineStart = true;
                    st.HasPrev = false;
                    st.PrevUnary = false;
                    continue;
                }

                bool unary = t.Kind == TKind.Symbol && (t.Text == "-" || t.Text == "+") && IsUnaryPosition(st);
                bool needSpace = !st.LineStart && st.HasPrev && NeedsSpace(st, t, unary, out _);
                if (needSpace) st.Sb.Append(' ');
                st.Sb.Append(rendered);
                st.LineStart = false;
                st.HasPrev = true;
                st.PrevKind = t.Kind;
                st.PrevText = t.Text;
                st.PrevUnary = unary;
            }
        }

        private static void AppendGroupOpen(RenderState st, bool tight)
        {
            if (!st.LineStart && st.HasPrev && !tight && !(st.PrevKind == TKind.Symbol && st.PrevText == ".")) st.Sb.Append(' ');
            st.Sb.Append('(');
            st.LineStart = false;
            st.HasPrev = false;
            st.PrevUnary = false;
        }

        private static void AppendGroupClose(RenderState st)
        {
            st.Sb.Append(')');
            st.LineStart = false;
            st.HasPrev = true;
            st.PrevKind = TKind.Symbol;
            st.PrevText = ")";
            st.PrevUnary = false;
        }

        private static bool IsUnaryPosition(RenderState st)
        {
            if (!st.HasPrev) return true;
            if (st.PrevUnary) return false;
            if (st.PrevKind == TKind.Symbol)
                return st.PrevText is "(" or "," or "=" or "<" or ">" or "<=" or ">=" or "<>" or "!=" or "+" or "-" or "*" or "/" or "%" or "||" or ";";
            if (st.PrevKind == TKind.Word)
            {
                string u = st.PrevText.ToUpperInvariant();
                return u is "SELECT" or "WHERE" or "AND" or "OR" or "NOT" or "VALUES" or "SET" or "BY"
                    or "THEN" or "ELSE" or "WHEN" or "CASE" or "DEFAULT" or "LIMIT" or "OFFSET"
                    or "BETWEEN" or "IN" or "IS" or "AS" or "HAVING" or "ON" or "RETURN";
            }
            return false;
        }

        private static bool NeedsSpace(RenderState st, Tok cur, bool unary, out bool tightParen)
        {
            tightParen = false;
            if (unary) return st.HasPrev && !(st.PrevKind == TKind.Symbol && (st.PrevText == "(" || st.PrevText == "," || st.PrevUnary));
            if (st.PrevUnary) return false;
            // 当前符号：前面不留空格的
            if (cur.Kind == TKind.Symbol)
            {
                string s = cur.Text;
                if (s is "," or ")" or ".") return false;
                if (s == ";") return false;
                if (s == "(") return false; // Group 已单独处理，这里防御
                if (s == "::") return true;
                // 二元运算符
                if (s is "=" or "<" or ">" or "<=" or ">=" or "<>" or "!=" or "+" or "-" or "*" or "/" or "%" or "||" or "&" or "|" or "^" or "->")
                    return !(st.PrevKind == TKind.Symbol && st.PrevText == "(");
            }
            // 前一个是这些符号：后面不留空格
            if (st.PrevKind == TKind.Symbol)
            {
                string p = st.PrevText;
                if (p == "(" || p == "." || p == "::") return false;
                if (p == ",") return true;
                return true;
            }
            return true;
        }

        private static string EncodeString(string value, DbSqlDialect target)
        {
            bool mysql = target is DbSqlDialect.MySql or DbSqlDialect.MariaDb;
            var sb = new StringBuilder(value.Length + 2);
            sb.Append('\'');
            foreach (char c in value)
            {
                if (c == '\'') sb.Append("''");
                else if (c == '\\' && mysql) sb.Append("\\\\");
                else if (c == '\0' && mysql) sb.Append("\\0");
                else sb.Append(c);
            }
            sb.Append('\'');
            return sb.ToString();
        }

        private static string QuoteIdent(string name, DbSqlDialect target)
        {
            if (target is DbSqlDialect.MySql or DbSqlDialect.MariaDb)
                return "`" + name.Replace("`", "``") + "`";
            if (target == DbSqlDialect.SqlServer)
                return "[" + name.Replace("]", "]]") + "]";
            return "\"" + name.Replace("\"", "\"\"") + "\"";
        }

        // ==================== 空格与悬挂括号判定 ====================

        private static readonly HashSet<string> KnownFunctions = new(StringComparer.OrdinalIgnoreCase)
        {
            "COUNT", "SUM", "AVG", "MIN", "MAX", "COALESCE", "NULLIF", "CAST", "CONVERT", "IFNULL",
            "NVL", "ISNULL", "IF", "IIF", "NOW", "GETDATE", "SYSDATE", "SYSDATETIME", "CURDATE",
            "CURRENT_DATE", "CURRENT_TIMESTAMP", "CONCAT", "GROUP_CONCAT", "STRING_AGG", "LISTAGG",
            "DATE_FORMAT", "TO_CHAR", "FORMAT", "STRFTIME", "LENGTH", "CHAR_LENGTH", "CHARACTER_LENGTH",
            "LEN", "SUBSTRING", "SUBSTR", "RAND", "RANDOM", "TRIM", "LTRIM", "RTRIM", "UPPER", "LOWER",
            "ABS", "ROUND", "FLOOR", "CEIL", "CEILING", "MOD", "REPLACE", "LEFT", "RIGHT", "LPAD", "RPAD",
            "POSITION", "EXTRACT", "TRUNC", "DATE", "TIME", "TIMESTAMP", "YEAR", "MONTH", "DAY",
            "HOUR", "MINUTE", "SECOND", "GREATEST", "LEAST", "JSON_OBJECT", "JSON_ARRAY", "ARRAY_AGG",
            "ROW_NUMBER", "RANK", "DENSE_RANK", "IDENTITY", "DATE_ADD", "DATE_SUB", "DATEDIFF",
            "STR_TO_DATE", "INSTR", "LOCATE", "CONCAT_WS", "SPLIT_PART", "VALUE", "GEN_RANDOM_UUID",
            "NEWID", "SYS_GUID", "DBMS_RANDOM", "UNIX_TIMESTAMP", "FROM_UNIXTIME", "REGEXP_LIKE"
        };

        private static readonly HashSet<string> Keywords = new(StringComparer.OrdinalIgnoreCase)
        {
            "SELECT", "FROM", "WHERE", "AND", "OR", "NOT", "IN", "EXISTS", "VALUES", "INTO", "JOIN",
            "ON", "AS", "WHEN", "THEN", "ELSE", "CASE", "END", "SET", "USING", "BY", "HAVING", "LIMIT",
            "OFFSET", "UNION", "ALL", "DISTINCT", "TOP", "APPLY", "WITH", "INSERT", "UPDATE", "DELETE",
            "CREATE", "TABLE", "VIEW", "INDEX", "PRIMARY", "FOREIGN", "REFERENCES", "CHECK", "UNIQUE",
            "DEFAULT", "CONSTRAINT", "RETURN", "BEGIN", "IF", "WHILE", "LOOP", "DECLARE", "GROUP",
            "ORDER", "BETWEEN", "LIKE", "IS", "NULL", "TRUE", "FALSE", "ASC", "DESC", "OVER", "PARTITION",
            "ELSEIF", "CALL", "DROP", "ALTER", "TRUNCATE", "GRANT", "REVOKE", "COMMENT", "REPLACE",
            "DATABASE", "DATABASES", "SHOW", "USE", "EXPLAIN", "UNSIGNED", "ZEROFILL", "FULLTEXT",
            "SPATIAL", "KEY", "ENGINE", "CHARSET", "COLLATE", "AUTO_INCREMENT", "AUTOINCREMENT",
            "GENERATED", "IDENTITY", "CASCADE", "RESTRICT", "ADD", "COLUMN", "MODIFY", "CHANGE",
            "FETCH", "FIRST", "NEXT", "ROW", "ROWS", "ONLY", "PERCENT", "TIES", "CONFLICT", "DO",
            "NOTHING", "DUPLICATE", "IGNORE", "TEMPORARY", "TEMP", "IF", "EXISTS", "CURRENT_DATE",
            "CURRENT_TIMESTAMP", "CURRENT_TIME", "INTERVAL", "FOR", "OF", "LOCK", "SHARE", "NOWAIT"
        };

        private static bool BindsTightToParen(string word)
        {
            string upper = word.ToUpperInvariant();
            if (KnownFunctions.Contains(upper)) return true;
            return !Keywords.Contains(upper);
        }
    }
}
