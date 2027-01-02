using System;
using System.Collections.Generic;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Orbit;

/// <summary>Lightweight single-pass syntax highlighter for Orbit's quick preview.</summary>
public static class CodeHighlighter
{
    static readonly HashSet<string> SupportedExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".py", ".js", ".mjs", ".cjs", ".ts", ".tsx", ".jsx", ".json", ".jsonc",
        ".xml", ".xaml", ".axaml", ".html", ".htm", ".css", ".scss", ".sass", ".less",
        ".sh", ".bash", ".zsh", ".fish", ".rs", ".go", ".java", ".kt", ".c", ".cc", ".cpp", ".h", ".hpp",
        ".sql", ".yaml", ".yml", ".toml", ".ini", ".cfg", ".conf", ".lua", ".php", ".rb", ".swift", ".dart", ".nix", ".md", ".markdown"
    };

    static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "async", "await", "base", "bool", "break", "byte", "case", "catch", "char", "class",
        "const", "continue", "def", "default", "do", "double", "elif", "else", "enum", "export", "extends",
        "false", "finally", "float", "fn", "for", "foreach", "from", "func", "function", "get", "global", "goto",
        "if", "impl", "import", "in", "int", "interface", "internal", "is", "lambda", "let", "local", "long",
        "match", "mut", "namespace", "new", "nil", "none", "None", "null", "object", "override", "package",
        "pass", "private", "protected", "pub", "public", "readonly", "record", "ref", "return", "sealed",
        "select", "self", "set", "short", "static", "string", "struct", "switch", "then", "this", "throw",
        "true", "True", "False", "try", "type", "typeof", "uint", "ulong", "use", "using", "val", "var",
        "virtual", "void", "where", "while", "with", "yield", "fi", "done", "esac", "echo", "export",
        "SELECT", "FROM", "WHERE", "INSERT", "UPDATE", "DELETE", "JOIN", "CREATE", "TABLE", "GROUP", "ORDER", "BY"
    };

    public static bool Supports(string ext) => !string.IsNullOrEmpty(ext) && SupportedExts.Contains(ext);

    public static (InlineCollection Inlines, string LineNumbers) Build(string text, string ext, bool dark)
    {
        var inlines = new InlineCollection();
        var kw = new SolidColorBrush(Color.Parse(dark ? "#C084FC" : "#7C3AED"));
        var str = new SolidColorBrush(Color.Parse(dark ? "#A6E3A1" : "#15803D"));
        var com = new SolidColorBrush(Color.Parse(dark ? "#6C7A96" : "#64748B"));
        var num = new SolidColorBrush(Color.Parse(dark ? "#F59E0B" : "#B45309"));
        var tag = new SolidColorBrush(Color.Parse(dark ? "#38BDF8" : "#0284C7"));
        var normal = new SolidColorBrush(Color.Parse(dark ? "#E6ECFF" : "#151B2E"));

        bool hashComment = ext is ".py" or ".sh" or ".bash" or ".zsh" or ".fish" or ".yaml" or ".yml" or ".toml" or ".ini" or ".cfg" or ".conf" or ".nix" or ".rb";
        bool sqlComment = ext is ".sql" or ".lua";
        bool markup = ext is ".xml" or ".xaml" or ".axaml" or ".html" or ".htm";
        bool markdown = ext is ".md" or ".markdown";

        int i = 0, len = text.Length;
        int plainStart = 0;

        void Flush(int end)
        {
            if (end > plainStart)
                inlines.Add(new Run(text[plainStart..end]) { Foreground = normal });
        }

        void Emit(int start, int end, IBrush brush)
        {
            Flush(start);
            inlines.Add(new Run(text[start..end]) { Foreground = brush });
            plainStart = end;
        }

        while (i < len)
        {
            char c = text[i];

            // Markdown headings
            if (markdown && c == '#' && (i == 0 || text[i - 1] == '\n'))
            {
                int e = text.IndexOf('\n', i); if (e < 0) e = len;
                Emit(i, e, tag);
                i = e;
                continue;
            }

            // XML / HTML comments
            if (markup && c == '<' && i + 3 < len && text[i + 1] == '!' && text[i + 2] == '-' && text[i + 3] == '-')
            {
                int e = text.IndexOf("-->", i + 4, StringComparison.Ordinal);
                e = e < 0 ? len : e + 3;
                Emit(i, e, com);
                i = e;
                continue;
            }

            // // or /* comments
            if (!markup && c == '/' && i + 1 < len)
            {
                if (text[i + 1] == '/')
                {
                    int e = text.IndexOf('\n', i); if (e < 0) e = len;
                    Emit(i, e, com);
                    i = e;
                    continue;
                }
                if (text[i + 1] == '*')
                {
                    int e = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    e = e < 0 ? len : e + 2;
                    Emit(i, e, com);
                    i = e;
                    continue;
                }
            }

            // # comments
            if (hashComment && c == '#')
            {
                int e = text.IndexOf('\n', i); if (e < 0) e = len;
                Emit(i, e, com);
                i = e;
                continue;
            }

            // -- comments
            if (sqlComment && c == '-' && i + 1 < len && text[i + 1] == '-')
            {
                int e = text.IndexOf('\n', i); if (e < 0) e = len;
                Emit(i, e, com);
                i = e;
                continue;
            }

            // Strings
            if (c is '"' or '\'' or '`')
            {
                int start = i++;
                while (i < len)
                {
                    if (text[i] == '\\' && i + 1 < len) { i += 2; continue; }
                    if (text[i] == c) { i++; break; }
                    if (c != '`' && text[i] == '\n') break;
                    i++;
                }
                Emit(start, i, str);
                continue;
            }

            // Markup tags
            if (markup && c == '<')
            {
                int start = i++;
                if (i < len && text[i] == '/') i++;
                while (i < len && (char.IsLetterOrDigit(text[i]) || text[i] is ':' or '_' or '-' or '.')) i++;
                if (i > start + 1) { Emit(start, i, tag); continue; }
                continue;
            }

            // Numbers
            if (char.IsDigit(c) && (i == 0 || !char.IsLetterOrDigit(text[i - 1]) && text[i - 1] != '_'))
            {
                int start = i++;
                while (i < len && (char.IsLetterOrDigit(text[i]) || text[i] is '.' or '_')) i++;
                Emit(start, i, num);
                continue;
            }

            // Identifiers / keywords
            if (char.IsLetter(c) || c == '_')
            {
                int start = i++;
                while (i < len && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
                var word = text[start..i];
                if (Keywords.Contains(word))
                    Emit(start, i, kw);
                continue;
            }

            i++;
        }
        Flush(len);

        int lineCount = 1;
        for (int k = 0; k < len; k++) if (text[k] == '\n') lineCount++;
        var nums = new System.Text.StringBuilder(lineCount * 5);
        for (int ln = 1; ln <= lineCount; ln++)
        {
            if (ln > 1) nums.Append('\n');
            nums.Append(ln);
        }
        return (inlines, nums.ToString());
    }
}
