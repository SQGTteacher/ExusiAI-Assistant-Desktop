using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ExusiAI.FileViewer.Core;

public sealed partial class WorkbookEdits
{
    private const int MaxRangeCells = 50000;
    private readonly HashSet<(string, string)> specialFormulas = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string, string), double> results = new();

    private sealed class FormulaError(string message) : Exception(message) { }

    // Parse once without reading any cells before accepting an edit. Evaluation
    // errors (including cycles) must not hide invalid syntax later in the input.
    private string ResolveSheet(string name) => sheets.Keys.FirstOrDefault(s => string.Equals(s, name, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidDataException($"工作表不存在或不可见：{name}");

    private sealed class Expression(string source, Func<string, double?>? reader, Func<string, string?>? textAt = null, Func<string, string>? resolveSheet = null)
    {
        private Func<string, double?>? read = reader;
        private int cursor;
        private int depth;
        private static readonly Regex Reference = new(@"\G\$?[A-Za-z]{1,3}\$?[1-9][0-9]{0,6}", RegexOptions.CultureInvariant);
        private static readonly Regex Number = new(@"\G(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[Ee][+-]?[0-9]+)?", RegexOptions.CultureInvariant);

        private void Skip()
        {
            while (cursor < source.Length && source[cursor] == ' ') cursor++;
        }

        private bool Take(char ch)
        {
            Skip();
            if (cursor >= source.Length || source[cursor] != ch) return false;
            cursor++;
            return true;
        }

        private static InvalidDataException Invalid() => new("请使用同表单元格、四则运算或 SUM、AVERAGE、MIN、MAX、COUNT、IF、IFERROR、ROUND、SUMIF、COUNTIF。");

        public double Run()
        {
            if (source.Length is 0 or > 8192) throw Invalid();
            var result = Sum();
            Skip();
            if (cursor != source.Length) throw Invalid();
            return result;
        }

        private double Check(double value) => read == null ? 1 :
            double.IsFinite(value) ? value : throw new FormulaError("#NUM!");

        private double Sum()
        {
            var value = Product();
            while (true)
            {
                if (Take('+')) value = Check(value + Product());
                else if (Take('-')) value = Check(value - Product());
                else return value;
            }
        }

        private double Product()
        {
            var value = Atom();
            while (true)
            {
                if (Take('*')) value = Check(value * Atom());
                else if (Take('/'))
                {
                    var divisor = Atom();
                    if (read != null && divisor == 0) throw new FormulaError("#DIV/0!");
                    value = Check(value / divisor);
                }
                else return value;
            }
        }

        private Action<Match, TableCellAddress>? visit;

        public string Translate(long rows, int columns)
        {
            var output = new System.Text.StringBuilder();
            int copied = 0;
            visit = (match, pos) =>
            {
                // Aggregate parsing may look ahead and then parse the same reference again.
                if (match.Index < copied) return;
                bool absoluteColumn = match.Value.StartsWith('$');
                bool absoluteRow = match.Value.LastIndexOf('$') > 0;
                long row = pos.Row + (absoluteRow ? 0 : rows);
                int col = pos.Column + (absoluteColumn ? 0 : columns);
                if (row is < 1 or > 1048576 || col is < 1 or > 16384)
                    throw new InvalidDataException("填充后的公式引用超出工作表范围。");
                output.Append(source, copied, match.Index - copied);
                if (absoluteColumn) output.Append('$');
                output.Append(TableCellAddress.ColumnName(col));
                if (absoluteRow) output.Append('$');
                output.Append(row.ToString(CultureInfo.InvariantCulture));
                copied = match.Index + match.Length;
            };
            Run();
            var result = output.Append(source, copied, source.Length - copied).ToString();
            new Expression(result, null, resolveSheet: resolveSheet).Run();
            return "=" + result;
        }

        private readonly record struct Location(string Prefix, long Row, int Column)
        {
            public override string ToString() => Prefix + new TableCellAddress(Row, Column).ToString();
        }

        private static readonly Regex SheetName = new(@"\G(?:'((?:[^'\[\]]|'')+)'|([\p{L}_][\p{L}\p{N}_.]*))!", RegexOptions.CultureInvariant);

        // Scan incomplete drafts too. Sheet names, quoted criteria and exponents
        // can look like references but must never acquire dollar signs.
        public static (string Text, int Start, int Length)? Cycle(string text, int start, int length)
        {
            if (!text.StartsWith('=') || start < 1 || length < 0 || start > text.Length - length) return null;
            int i = 1;
            while (i <= start && i < text.Length)
            {
                if (text[i] is '"' or '\'')
                {
                    char quote = text[i++];
                    while (i < text.Length)
                    {
                        if (text[i++] != quote) continue;
                        if (i == text.Length || text[i] != quote) break;
                        i++;
                    }
                    continue;
                }
                var sheet = SheetName.Match(text, i);
                if (sheet.Success) { i += sheet.Length; continue; }
                var number = Number.Match(text, i);
                if (number.Success) { i += number.Length; continue; }
                var match = Reference.Match(text, i);
                if (!match.Success) { i++; continue; }
                int begin = i;
                i += match.Length;
                static bool NameChar(char ch) => char.IsLetterOrDigit(ch) || ch is '_' or '.' or '$';
                if (NameChar(text[begin - 1]) || (i < text.Length && (NameChar(text[i]) || text[i] is '!' or '('))) continue;
                if (start < begin || start + length > i) continue;
                if (!TableCellAddress.TryParse(match.Value.Replace("$", "").ToUpperInvariant(), out var pos) ||
                    pos.Row > 1048576 || pos.Column > 16384) return null;
                bool col = match.Value.StartsWith('$');
                bool row = match.Value.LastIndexOf('$') > 0;
                // A1 → $A$1 → A$1 → $A1 → A1
                var replacement = (!col ? "$" : "") + TableCellAddress.ColumnName(pos.Column)
                    + (col == row ? "$" : "") + pos.Row.ToString(CultureInfo.InvariantCulture);
                return (text[..begin] + replacement + text[i..], begin, replacement.Length);
            }
            return null;
        }

        private Location? Address()
        {
            Skip();
            string prefix = "";
            var sheet = SheetName.Match(source, cursor);
            if (sheet.Success)
            {
                var name = sheet.Groups[1].Success ? sheet.Groups[1].Value.Replace("''", "'") : sheet.Groups[2].Value;
                prefix = (resolveSheet?.Invoke(name) ?? name) + "!";
                cursor += sheet.Length;
            }
            var m = Reference.Match(source, cursor);
            if (sheet.Success && !m.Success) throw Invalid();
            if (!m.Success) return null;
            cursor += m.Length;
            var pos = Parse(m.Value.Replace("$", "").ToUpperInvariant());
            visit?.Invoke(m, pos);
            return new Location(prefix, pos.Row, pos.Column);
        }

        private double Atom()
        {
            if (++depth > 32) throw Invalid();
            if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
                throw new FormulaError("#LIMIT!");
            var sign = 1;
            while (Take('+') || Take('-')) if (source[cursor - 1] == '-') sign = -sign;
            double value;
            if (Take('('))
            {
                value = Sum();
                if (!Take(')')) throw Invalid();
            }
            else if (Address() is { } address)
            {
                var n = read?.Invoke(address.ToString());
                value = n ?? 0;
                if (double.IsNaN(value)) throw new FormulaError("#VALUE!");
            }
            else if (Number.Match(source, cursor) is { Success: true } m)
            {
                cursor += m.Length;
                if (!double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
                    !double.IsFinite(value)) throw Invalid();
            }
            else
            {
                var start = cursor;
                while (cursor < source.Length && char.IsAsciiLetter(source[cursor])) cursor++;
                var name = source[start..cursor].ToUpperInvariant();
                if (!Take('(')) throw Invalid();
                value = name switch
                {
                    "IF" => Conditional(),
                    "IFERROR" => IfError(),
                    "ROUND" => RoundNumber(),
                    "COUNTIF" or "SUMIF" => Filtered(name == "COUNTIF"),
                    "SUM" or "AVERAGE" or "COUNT" or "MIN" or "MAX" => Aggregate(name),
                    _ => throw Invalid()
                };
            }
            depth--;
            return Check(sign * value);
        }

        private string Operator()
        {
            Skip();
            foreach (var op in new[] { "<=", ">=", "<>", "=", "<", ">" })
            {
                if (!source.AsSpan(cursor).StartsWith(op, StringComparison.Ordinal)) continue;
                cursor += op.Length;
                return op;
            }
            return "";
        }

        private static bool Compare(double left, string op, double right) => op switch
        {
            "<" => left < right,
            ">" => left > right,
            "<=" => left <= right,
            ">=" => left >= right,
            "<>" => left != right,
            _ => left == right
        };

        private double IfError()
        {
            // Find the argument boundary before evaluating. A thrown error can leave
            // the cursor inside a nested function, well before its closing comma.
            var active = read;
            int start = cursor;
            read = null;
            try { Sum(); }
            finally { read = active; }
            int end = cursor;
            double value = 0;
            bool failed = false;
            if (active != null)
            {
                cursor = start;
                int savedDepth = depth;
                try { value = Sum(); }
                catch (FormulaError error) when (error.Message is "#DIV/0!" or "#VALUE!" or "#NUM!")
                {
                    failed = true;
                }
                finally { cursor = end; depth = savedDepth; }
            }
            if (!Take(',')) throw Invalid();
            if (!failed) read = null;
            try
            {
                var fallback = Sum();
                if (!Take(')')) throw Invalid();
                return failed ? fallback : value;
            }
            finally { read = active; }
        }

        private double Conditional()
        {
            var left = Sum();
            var op = Operator();
            bool test = op.Length == 0 ? left != 0 : Compare(left, op, Sum());
            double Branch(bool selected)
            {
                if (!Take(',')) throw Invalid();
                var previous = read;
                // Still parse the inactive branch, without resolving references or evaluating errors.
                if (!selected) read = null;
                try { return Sum(); }
                finally { read = previous; }
            }
            var yes = Branch(test);
            var no = Branch(!test);
            if (!Take(')')) throw Invalid();
            return test ? yes : no;
        }

        private double RoundNumber()
        {
            var value = Sum();
            if (!Take(',')) throw Invalid();
            var places = Math.Truncate(Sum());
            if (!Take(')')) throw Invalid();
            if (read == null || value == 0) return value;

            // Round a decimal mantissa to avoid binary midpoint errors and overflowing powers of ten.
            var culture = CultureInfo.InvariantCulture;
            // Use the shortest round-trip representation so both decimal midpoints
            // and all significant digits used by downstream expressions survive.
            var parts = Math.Abs(value).ToString("R", culture).Split('E');
            int exponent = parts.Length == 2 ? int.Parse(parts[1], culture) : 0;
            int point = parts[0].IndexOf('.');
            var raw = parts[0].Replace(".", "");
            var significant = raw.TrimStart('0');
            exponent += (point < 0 ? raw.Length : point) - (raw.Length - significant.Length) - 1;
            var digits = places + exponent;
            if (digits >= significant.Length - 1) return value;
            if (digits < -1) return 0;
            var mantissa = Math.Sign(value) * decimal.Parse(significant.Insert(1, "."), culture);
            var rounded = digits < 0
                ? Math.Round(mantissa / 10, MidpointRounding.AwayFromZero) * 10
                : Math.Round(mantissa, (int)digits, MidpointRounding.AwayFromZero);
            return Check(double.Parse(rounded.ToString(culture) + "E" + exponent.ToString(culture), NumberStyles.Float, culture));
        }

        private (string Prefix, long Row, int Column, long Height, int Width) Area()
        {
            var a = Address() ?? throw Invalid();
            var b = Take(':') ? Address() ?? throw Invalid() : a;
            if (b.Prefix != "" && b.Prefix != a.Prefix) throw Invalid();
            var height = Math.Abs(a.Row - b.Row) + 1;
            var width = Math.Abs(a.Column - b.Column) + 1;
            if (height * width > MaxRangeCells) throw new InvalidDataException("单个引用区域最多 5 万格。");
            return (a.Prefix, Math.Min(a.Row, b.Row), Math.Min(a.Column, b.Column), height, width);
        }

        private string QuotedCriterion()
        {
            var text = new System.Text.StringBuilder();
            while (cursor < source.Length)
            {
                var ch = source[cursor++];
                if (ch == '"')
                {
                    if (cursor == source.Length || source[cursor] != '"') return text.ToString();
                    cursor++;
                }
                text.Append(ch);
                if (text.Length > 255) throw Invalid();
            }
            throw Invalid();
        }

        private static bool Matches(string text, string pattern)
        {
            int i = 0, p = 0, star = -1, retry = 0;
            while (i < text.Length)
            {
                if (p < pattern.Length && pattern[p] == '*')
                {
                    star = ++p;
                    retry = i;
                    continue;
                }
                bool escaped = p + 1 < pattern.Length && pattern[p] == '~' && pattern[p + 1] is '*' or '?' or '~';
                int token = escaped ? p + 1 : p;
                if (token < pattern.Length && ((!escaped && pattern[token] == '?') ||
                    char.ToUpperInvariant(pattern[token]) == char.ToUpperInvariant(text[i])))
                {
                    i++;
                    p = token + 1;
                }
                else if (star >= 0)
                {
                    p = star;
                    i = ++retry;
                }
                else return false;
            }
            while (p < pattern.Length && pattern[p] == '*') p++;
            return p == pattern.Length;
        }

        private double Filtered(bool count)
        {
            var criteria = Area();
            if (!Take(',')) throw Invalid();
            string op = "=";
            double threshold;
            string? pattern = null;
            if (Take('"'))
            {
                var literal = QuotedCriterion();
                foreach (var prefix in new[] { "<=", ">=", "<>", "=", "<", ">" })
                {
                    if (!literal.StartsWith(prefix, StringComparison.Ordinal)) continue;
                    op = prefix;
                    literal = literal[prefix.Length..];
                    break;
                }
                if (!double.TryParse(literal, NumberStyles.Float, CultureInfo.InvariantCulture, out threshold) ||
                    !double.IsFinite(threshold))
                {
                    if (op is not ("=" or "<>")) throw Invalid();
                    pattern = literal;
                }
            }
            else threshold = Sum();

            var values = !count && Take(',') ? Area() : criteria;
            if (!Take(')') || values.Height != criteria.Height || values.Width != criteria.Width)
                throw new InvalidDataException("请检查参数数量，条件区域和求和区域须同形。");
            var resolve = read;
            if (resolve == null) return 1;
            double total = 0;
            for (long r = 0; r < criteria.Height; r++)
            for (int c = 0; c < criteria.Width; c++)
            {
                double? cell;
                var key = criteria.Prefix + new TableCellAddress(criteria.Row + r, criteria.Column + c).ToString();
                try { cell = resolve(key); }
                catch (FormulaError e) when (e.Message is "#DIV/0!" or "#VALUE!" or "#NUM!") { continue; }
                if (pattern != null)
                {
                    bool equal = cell == null ? pattern.Length == 0 :
                        double.IsNaN(cell.Value) && textAt?.Invoke(key) is string text && Matches(text, pattern);
                    if (equal == (op == "<>")) continue;
                }
                else if (cell is not double n || double.IsNaN(n) || !Compare(n, op, threshold)) continue;
                if (count) { total++; continue; }
                var amount = values == criteria ? cell : resolve(values.Prefix + new TableCellAddress(values.Row + r, values.Column + c).ToString());
                if (amount is double v && !double.IsNaN(v)) total = Check(total + v);
            }
            return total;
        }

        private double Aggregate(string name)
        {
            double total = 0;
            int count = 0, arguments = 0;
            void AddReference(string key)
            {
                try { Add(read?.Invoke(key)); }
                catch (FormulaError e) when (name == "COUNT" && e.Message is "#DIV/0!" or "#VALUE!" or "#NUM!") { }
            }
            void Add(double? n)
            {
                if (n == null || double.IsNaN(n.Value)) return;
                total = name switch
                {
                    "MIN" => count == 0 ? n.Value : Math.Min(total, n.Value),
                    "MAX" => count == 0 ? n.Value : Math.Max(total, n.Value),
                    "COUNT" => 0,
                    _ => Check(total + n.Value)
                };
                count++;
            }
            do
            {
                if (++arguments > 255) throw Invalid();
                var saved = cursor;
                var a = Address();
                if (a is { } first && Take(':'))
                {
                    var last = Address() ?? throw Invalid();
                    if (last.Prefix != "" && last.Prefix != first.Prefix) throw Invalid();
                    if ((Math.Abs(last.Row - first.Row) + 1) * (Math.Abs(last.Column - first.Column) + 1) > MaxRangeCells)
                        throw new InvalidDataException("单个引用区域最多 5 万格。");
                    if (read != null)
                        for (long r = Math.Min(first.Row, last.Row); r <= Math.Max(first.Row, last.Row); r++)
                        for (int c = Math.Min(first.Column, last.Column); c <= Math.Max(first.Column, last.Column); c++)
                            AddReference(first.Prefix + new TableCellAddress(r, c).ToString());
                }
                else if (a is { } single && cursor < source.Length && source[cursor] is ',' or ')')
                    AddReference(single.ToString());
                else
                {
                    cursor = saved;
                    Add(Sum());
                }
            } while (Take(','));
            if (!Take(')')) throw Invalid();
            if (read == null) return 1;
            return name switch
            {
                "COUNT" => count,
                "AVERAGE" => count == 0 ? throw new FormulaError("#DIV/0!") : total / count,
                _ => total
            };
        }
    }

    public static (string Text, int Start, int Length)? CycleReference(string text, int start, int length) =>
        Expression.Cycle(text, start, length);

    public bool CanEditFormula(string sheet, string address)
    {
        var cell = Get(sheet, address);
        if (guards[sheet] != "" || specialFormulas.Contains((sheet, cell.Address))) return false;
        if (cell.Locked != "公式") return cell.Locked == "";
        try { new Expression(cell.Value[1..], null, resolveSheet: ResolveSheet).Run(); return true; }
        catch (InvalidDataException) { return false; }
        catch (FormulaError) { return false; }
    }

    public void SetFormula(string sheet, string address, string input)
    {
        var cell = Get(sheet, address);
        if (!CanEditFormula(sheet, address)) throw new InvalidOperationException("只读或暂不支持的公式。");
        if (input == "" && cell.Locked == "公式")
        {
            Apply(sheet, [cell with { Value = "", Numeric = false, Locked = "" }], true);
            return;
        }
        if (!input.StartsWith('=')) throw new InvalidDataException("公式须以 = 开头。");
        System.Xml.XmlConvert.VerifyXmlChars(input);
        new Expression(input[1..], null, resolveSheet: ResolveSheet).Run();
        var segments = input.Split('"');
        if (!input.Contains('!'))
            for (int i = 0; i < segments.Length; i += 2) segments[i] = segments[i].ToUpperInvariant();
        Apply(sheet, [cell with { Value = string.Join("\"", segments), Numeric = false, Locked = "公式" }], true);
    }

    private double Evaluate(string sheet, string address, Func<int, bool>? spend = null)
    {
        var stack = new HashSet<(string, string)>();
        static (string Sheet, string Address) Target(string owner, string key)
        {
            int at = key.LastIndexOf('!');
            return at < 0 ? (owner, key) : (key[..at], key[(at + 1)..]);
        }
        // A full SUMIF reads both areas. Reserve additional reads for the
        // formula itself, its criterion and surrounding scalar expressions.
        int remaining = 2 * MaxRangeCells + 1024;
        double? Read(string owner, string key)
        {
            if (spend?.Invoke(1) == false || --remaining < 0 || stack.Count >= 32) throw new FormulaError("#LIMIT!");
            var id = Target(owner, key);
            if (results.TryGetValue(id, out var cached)) return cached;
            var cell = changes.GetValueOrDefault(id) ?? originals.GetValueOrDefault(id);
            if (cell == null) return null;
            if (cell.Locked == "公式")
            {
                if (spend?.Invoke(cell.Value.Length) == false) throw new FormulaError("#LIMIT!");
                if (specialFormulas.Contains(id)) throw new FormulaError("#N/A");
                if (!stack.Add(id)) throw new FormulaError("#CYCLE!");
                try
                {
                    var value = new Expression(cell.Value[1..], k => Read(id.Sheet, k), k =>
                    {
                        var target = Target(id.Sheet, k);
                        return (changes.GetValueOrDefault(target) ?? originals.GetValueOrDefault(target))?.Value;
                    }, ResolveSheet).Run();
                    results[id] = value;
                    return value;
                }
                finally { stack.Remove(id); }
            }
            if (cell.Value.Length == 0) return null;
            if (cell.Numeric && double.TryParse(cell.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n)) return n;
            if (cell.Locked == "特殊类型") throw new FormulaError("#N/A");
            return double.NaN;
        }
        return Read(sheet, address) ?? 0;
    }

    public string Display(string sheet, string address)
    {
        var cell = Get(sheet, address);
        if (cell.Locked != "公式" || !CanEditFormula(sheet, address)) return cell.Value;
        try { return Evaluate(sheet, cell.Address).ToString("G15", CultureInfo.InvariantCulture); }
        catch (FormulaError error) { return error.Message; }
        catch (InvalidDataException) { return "#N/A"; }
    }

    private void RefreshFormulaValues(string sheet, Dictionary<string, XElement> map)
    {
        foreach (var node in map.Values.Where(n => n.Element(Ns + "f") != null))
        {
            var address = (string)node.Attribute("r")!;
            if (!CanEditFormula(sheet, address)) continue;
            var result = Display(sheet, address);
            node.Elements(Ns + "v").Remove();
            node.Attribute("t")?.Remove();
            if (!result.StartsWith('#'))
                node.Element(Ns + "f")!.AddAfterSelf(new XElement(Ns + "v", result));
            else if (result is "#DIV/0!" or "#NUM!" or "#VALUE!")
            {
                node.SetAttributeValue("t", "e");
                node.Element(Ns + "f")!.AddAfterSelf(new XElement(Ns + "v", result));
            }
        }
    }
}
