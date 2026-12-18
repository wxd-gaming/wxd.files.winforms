using System;
using System.Collections.Generic;
using System.Text;

namespace wxd.files.winforms
{
    /// <summary>
    /// SQL 脚本拆分：按分号拆语句，跳过字符串/反引号/注释中的分号；供 SQL 编辑器多语句执行使用。
    /// 这是轻量词法拆分，不做完整 SQL 语法分析。
    /// </summary>
    internal static class SqlScriptSplitter
    {
        public static List<string> Split(string? sql)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(sql)) return result;

            var current = new StringBuilder();
            int i = 0;
            int n = sql.Length;
            while (i < n)
            {
                char c = sql[i];
                char next = i + 1 < n ? sql[i + 1] : '\0';

                // 单引号字符串：支持 '' 与 \' 转义
                if (c == '\'')
                {
                    current.Append(c);
                    i++;
                    while (i < n)
                    {
                        char s = sql[i];
                        current.Append(s);
                        if (s == '\\' && i + 1 < n)
                        {
                            current.Append(sql[i + 1]);
                            i += 2;
                            continue;
                        }
                        if (s == '\'')
                        {
                            if (i + 1 < n && sql[i + 1] == '\'')
                            {
                                current.Append(sql[i + 1]);
                                i += 2;
                                continue;
                            }
                            i++;
                            break;
                        }
                        i++;
                    }
                    continue;
                }

                // 双引号标识符/字符串
                if (c == '"')
                {
                    current.Append(c);
                    i++;
                    while (i < n)
                    {
                        char s = sql[i];
                        current.Append(s);
                        if (s == '"')
                        {
                            if (i + 1 < n && sql[i + 1] == '"')
                            {
                                current.Append(sql[i + 1]);
                                i += 2;
                                continue;
                            }
                            i++;
                            break;
                        }
                        i++;
                    }
                    continue;
                }

                // 反引号标识符（内部用 `` 转义）
                if (c == '`')
                {
                    current.Append(c);
                    i++;
                    while (i < n)
                    {
                        char s = sql[i];
                        current.Append(s);
                        if (s == '`')
                        {
                            if (i + 1 < n && sql[i + 1] == '`')
                            {
                                current.Append(sql[i + 1]);
                                i += 2;
                                continue;
                            }
                            i++;
                            break;
                        }
                        i++;
                    }
                    continue;
                }

                // 行注释：-- 或 #
                if ((c == '-' && next == '-') || c == '#')
                {
                    while (i < n && sql[i] != '\n' && sql[i] != '\r')
                    {
                        current.Append(sql[i]);
                        i++;
                    }
                    continue;
                }

                // 块注释：/* ... */
                if (c == '/' && next == '*')
                {
                    current.Append("/*");
                    i += 2;
                    while (i < n)
                    {
                        if (sql[i] == '*' && i + 1 < n && sql[i + 1] == '/')
                        {
                            current.Append("*/");
                            i += 2;
                            break;
                        }
                        current.Append(sql[i]);
                        i++;
                    }
                    continue;
                }

                // 分号：语句结束
                if (c == ';')
                {
                    string piece = current.ToString().Trim();
                    if (piece.Length > 0) result.Add(piece);
                    current.Clear();
                    i++;
                    continue;
                }

                current.Append(c);
                i++;
            }

            string tail = current.ToString().Trim();
            if (tail.Length > 0) result.Add(tail);
            return result;
        }
    }
}
