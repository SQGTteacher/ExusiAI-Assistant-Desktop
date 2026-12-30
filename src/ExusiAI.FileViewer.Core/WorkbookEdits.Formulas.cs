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
    private sealed class Expression(string source, Func<string, double?>? reader)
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

        private static InvalidDataException Invalid() => new("请使用同表单元格、四则运算或 SUM、AVERAGE、MIN、MAX、COUNT、IF、ROUND、SUMIF、COUNTIF。");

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
                bool absoluteColumn = match.Value.StartsWith('
        {
            Skip();
            var m = Reference.Match(source, cursor);
            if (!m.Success) return null;
            cursor += m.Length;
            var pos = Parse(m.Value.Replace("$", "").ToUpperInvariant());
            visit?.Invoke(m, pos);
            return pos;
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

        private (long Row, int Column, long Height, int Width) Area()
        {
            var a = Address() ?? throw Invalid();
            var b = Take(':') ? Address() ?? throw Invalid() : a;
            var height = Math.Abs(a.Row - b.Row) + 1;
            var width = Math.Abs(a.Column - b.Column) + 1;
            if (height * width > MaxRangeCells) throw new InvalidDataException("单个引用区域最多 5 万格。");
            return (Math.Min(a.Row, b.Row), Math.Min(a.Column, b.Column), height, width);
        }

        private double Filtered(bool count)
        {
            var criteria = Area();
            if (!Take(',')) throw Invalid();
            string op = "=";
            double threshold;
            if (Take('"'))
            {
                op = Operator();
                Skip();
                var sign = Take('-') ? -1 : 1;
                if (sign == 1) Take('+');
                var number = Number.Match(source, cursor);
                if (!number.Success || !double.TryParse(number.Value, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out threshold) || !double.IsFinite(threshold)) throw Invalid();
                cursor += number.Length;
                threshold *= sign;
                if (!Take('"')) throw Invalid();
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
                try { cell = resolve(new TableCellAddress(criteria.Row + r, criteria.Column + c).ToString()); }
                catch (FormulaError e) when (e.Message is "#DIV/0!" or "#VALUE!" or "#NUM!") { continue; }
                if (cell is not double n || double.IsNaN(n) || !Compare(n, op, threshold)) continue;
                if (count) { total++; continue; }
                var amount = values == criteria ? n : resolve(new TableCellAddress(values.Row + r, values.Column + c).ToString());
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
                    if ((Math.Abs(last.Row - first.Row) + 1) * (Math.Abs(last.Column - first.Column) + 1) > MaxRangeCells)
                        throw new InvalidDataException("单个引用区域最多 5 万格。");
                    if (read != null)
                        for (long r = Math.Min(first.Row, last.Row); r <= Math.Max(first.Row, last.Row); r++)
                        for (int c = Math.Min(first.Column, last.Column); c <= Math.Max(first.Column, last.Column); c++)
                            AddReference(new TableCellAddress(r, c).ToString());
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

    public bool CanEditFormula(string sheet, string address)
    {
        var cell = Get(sheet, address);
        if (guards[sheet] != "" || specialFormulas.Contains((sheet, cell.Address))) return false;
        if (cell.Locked != "公式") return cell.Locked == "";
        try { new Expression(cell.Value[1..], null).Run(); return true; }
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
        new Expression(input[1..], null).Run();
        Apply(sheet, [cell with { Value = input.ToUpperInvariant(), Numeric = false, Locked = "公式" }], true);
    }

    private double Evaluate(string sheet, string address)
    {
        var stack = new HashSet<string>();
        // A full SUMIF reads both areas. Reserve additional reads for the
        // formula itself, its criterion and surrounding scalar expressions.
        int remaining = 2 * MaxRangeCells + 1024;
        double? Read(string key)
        {
            if (--remaining < 0 || stack.Count >= 32) throw new FormulaError("#LIMIT!");
            var id = (sheet, key);
            if (results.TryGetValue(id, out var cached)) return cached;
            var cell = changes.GetValueOrDefault(id) ?? originals.GetValueOrDefault(id);
            if (cell == null) return null;
            if (cell.Locked == "公式")
            {
                if (specialFormulas.Contains(id)) throw new FormulaError("#N/A");
                if (!stack.Add(key)) throw new FormulaError("#CYCLE!");
                try
                {
                    var value = new Expression(cell.Value[1..], Read).Run();
                    results[id] = value;
                    return value;
                }
                finally { stack.Remove(key); }
            }
            if (cell.Value.Length == 0) return null;
            if (cell.Numeric && double.TryParse(cell.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n)) return n;
            if (cell.Locked == "特殊类型") throw new FormulaError("#N/A");
            return double.NaN;
        }
        return Read(address) ?? 0;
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
);
                bool absoluteRow = match.Value.LastIndexOf('
        {
            Skip();
            var m = Reference.Match(source, cursor);
            if (!m.Success) return null;
            cursor += m.Length;
            return Parse(m.Value.Replace("$", "").ToUpperInvariant());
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

        private (long Row, int Column, long Height, int Width) Area()
        {
            var a = Address() ?? throw Invalid();
            var b = Take(':') ? Address() ?? throw Invalid() : a;
            var height = Math.Abs(a.Row - b.Row) + 1;
            var width = Math.Abs(a.Column - b.Column) + 1;
            if (height * width > MaxRangeCells) throw new InvalidDataException("单个引用区域最多 5 万格。");
            return (Math.Min(a.Row, b.Row), Math.Min(a.Column, b.Column), height, width);
        }

        private double Filtered(bool count)
        {
            var criteria = Area();
            if (!Take(',')) throw Invalid();
            string op = "=";
            double threshold;
            if (Take('"'))
            {
                op = Operator();
                Skip();
                var sign = Take('-') ? -1 : 1;
                if (sign == 1) Take('+');
                var number = Number.Match(source, cursor);
                if (!number.Success || !double.TryParse(number.Value, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out threshold) || !double.IsFinite(threshold)) throw Invalid();
                cursor += number.Length;
                threshold *= sign;
                if (!Take('"')) throw Invalid();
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
                try { cell = resolve(new TableCellAddress(criteria.Row + r, criteria.Column + c).ToString()); }
                catch (FormulaError e) when (e.Message is "#DIV/0!" or "#VALUE!" or "#NUM!") { continue; }
                if (cell is not double n || double.IsNaN(n) || !Compare(n, op, threshold)) continue;
                if (count) { total++; continue; }
                var amount = values == criteria ? n : resolve(new TableCellAddress(values.Row + r, values.Column + c).ToString());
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
                    if ((Math.Abs(last.Row - first.Row) + 1) * (Math.Abs(last.Column - first.Column) + 1) > MaxRangeCells)
                        throw new InvalidDataException("单个引用区域最多 5 万格。");
                    if (read != null)
                        for (long r = Math.Min(first.Row, last.Row); r <= Math.Max(first.Row, last.Row); r++)
                        for (int c = Math.Min(first.Column, last.Column); c <= Math.Max(first.Column, last.Column); c++)
                            AddReference(new TableCellAddress(r, c).ToString());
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

    public bool CanEditFormula(string sheet, string address)
    {
        var cell = Get(sheet, address);
        if (guards[sheet] != "" || specialFormulas.Contains((sheet, cell.Address))) return false;
        if (cell.Locked != "公式") return cell.Locked == "";
        try { new Expression(cell.Value[1..], null).Run(); return true; }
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
        new Expression(input[1..], null).Run();
        Apply(sheet, [cell with { Value = input.ToUpperInvariant(), Numeric = false, Locked = "公式" }], true);
    }

    private double Evaluate(string sheet, string address)
    {
        var stack = new HashSet<string>();
        // A full SUMIF reads both areas. Reserve additional reads for the
        // formula itself, its criterion and surrounding scalar expressions.
        int remaining = 2 * MaxRangeCells + 1024;
        double? Read(string key)
        {
            if (--remaining < 0 || stack.Count >= 32) throw new FormulaError("#LIMIT!");
            var id = (sheet, key);
            if (results.TryGetValue(id, out var cached)) return cached;
            var cell = changes.GetValueOrDefault(id) ?? originals.GetValueOrDefault(id);
            if (cell == null) return null;
            if (cell.Locked == "公式")
            {
                if (specialFormulas.Contains(id)) throw new FormulaError("#N/A");
                if (!stack.Add(key)) throw new FormulaError("#CYCLE!");
                try
                {
                    var value = new Expression(cell.Value[1..], Read).Run();
                    results[id] = value;
                    return value;
                }
                finally { stack.Remove(key); }
            }
            if (cell.Value.Length == 0) return null;
            if (cell.Numeric && double.TryParse(cell.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n)) return n;
            if (cell.Locked == "特殊类型") throw new FormulaError("#N/A");
            return double.NaN;
        }
        return Read(address) ?? 0;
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
) > 0;
                long row = pos.Row + (absoluteRow ? 0 : rows);
                int col = pos.Column + (absoluteColumn ? 0 : columns);
                if (row is < 1 or > 1048576 || col is < 1 or > 16384)
                    throw new InvalidDataException("填充后的公式引用超出工作表范围。");
                output.Append(source, copied, match.Index - copied);
                if (absoluteColumn) output.Append('
        {
            Skip();
            var m = Reference.Match(source, cursor);
            if (!m.Success) return null;
            cursor += m.Length;
            return Parse(m.Value.Replace("$", "").ToUpperInvariant());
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

        private (long Row, int Column, long Height, int Width) Area()
        {
            var a = Address() ?? throw Invalid();
            var b = Take(':') ? Address() ?? throw Invalid() : a;
            var height = Math.Abs(a.Row - b.Row) + 1;
            var width = Math.Abs(a.Column - b.Column) + 1;
            if (height * width > MaxRangeCells) throw new InvalidDataException("单个引用区域最多 5 万格。");
            return (Math.Min(a.Row, b.Row), Math.Min(a.Column, b.Column), height, width);
        }

        private double Filtered(bool count)
        {
            var criteria = Area();
            if (!Take(',')) throw Invalid();
            string op = "=";
            double threshold;
            if (Take('"'))
            {
                op = Operator();
                Skip();
                var sign = Take('-') ? -1 : 1;
                if (sign == 1) Take('+');
                var number = Number.Match(source, cursor);
                if (!number.Success || !double.TryParse(number.Value, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out threshold) || !double.IsFinite(threshold)) throw Invalid();
                cursor += number.Length;
                threshold *= sign;
                if (!Take('"')) throw Invalid();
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
                try { cell = resolve(new TableCellAddress(criteria.Row + r, criteria.Column + c).ToString()); }
                catch (FormulaError e) when (e.Message is "#DIV/0!" or "#VALUE!" or "#NUM!") { continue; }
                if (cell is not double n || double.IsNaN(n) || !Compare(n, op, threshold)) continue;
                if (count) { total++; continue; }
                var amount = values == criteria ? n : resolve(new TableCellAddress(values.Row + r, values.Column + c).ToString());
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
                    if ((Math.Abs(last.Row - first.Row) + 1) * (Math.Abs(last.Column - first.Column) + 1) > MaxRangeCells)
                        throw new InvalidDataException("单个引用区域最多 5 万格。");
                    if (read != null)
                        for (long r = Math.Min(first.Row, last.Row); r <= Math.Max(first.Row, last.Row); r++)
                        for (int c = Math.Min(first.Column, last.Column); c <= Math.Max(first.Column, last.Column); c++)
                            AddReference(new TableCellAddress(r, c).ToString());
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

    public bool CanEditFormula(string sheet, string address)
    {
        var cell = Get(sheet, address);
        if (guards[sheet] != "" || specialFormulas.Contains((sheet, cell.Address))) return false;
        if (cell.Locked != "公式") return cell.Locked == "";
        try { new Expression(cell.Value[1..], null).Run(); return true; }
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
        new Expression(input[1..], null).Run();
        Apply(sheet, [cell with { Value = input.ToUpperInvariant(), Numeric = false, Locked = "公式" }], true);
    }

    private double Evaluate(string sheet, string address)
    {
        var stack = new HashSet<string>();
        // A full SUMIF reads both areas. Reserve additional reads for the
        // formula itself, its criterion and surrounding scalar expressions.
        int remaining = 2 * MaxRangeCells + 1024;
        double? Read(string key)
        {
            if (--remaining < 0 || stack.Count >= 32) throw new FormulaError("#LIMIT!");
            var id = (sheet, key);
            if (results.TryGetValue(id, out var cached)) return cached;
            var cell = changes.GetValueOrDefault(id) ?? originals.GetValueOrDefault(id);
            if (cell == null) return null;
            if (cell.Locked == "公式")
            {
                if (specialFormulas.Contains(id)) throw new FormulaError("#N/A");
                if (!stack.Add(key)) throw new FormulaError("#CYCLE!");
                try
                {
                    var value = new Expression(cell.Value[1..], Read).Run();
                    results[id] = value;
                    return value;
                }
                finally { stack.Remove(key); }
            }
            if (cell.Value.Length == 0) return null;
            if (cell.Numeric && double.TryParse(cell.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n)) return n;
            if (cell.Locked == "特殊类型") throw new FormulaError("#N/A");
            return double.NaN;
        }
        return Read(address) ?? 0;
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
);
                output.Append(TableCellAddress.ColumnName(col));
                if (absoluteRow) output.Append('
        {
            Skip();
            var m = Reference.Match(source, cursor);
            if (!m.Success) return null;
            cursor += m.Length;
            return Parse(m.Value.Replace("$", "").ToUpperInvariant());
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

        private (long Row, int Column, long Height, int Width) Area()
        {
            var a = Address() ?? throw Invalid();
            var b = Take(':') ? Address() ?? throw Invalid() : a;
            var height = Math.Abs(a.Row - b.Row) + 1;
            var width = Math.Abs(a.Column - b.Column) + 1;
            if (height * width > MaxRangeCells) throw new InvalidDataException("单个引用区域最多 5 万格。");
            return (Math.Min(a.Row, b.Row), Math.Min(a.Column, b.Column), height, width);
        }

        private double Filtered(bool count)
        {
            var criteria = Area();
            if (!Take(',')) throw Invalid();
            string op = "=";
            double threshold;
            if (Take('"'))
            {
                op = Operator();
                Skip();
                var sign = Take('-') ? -1 : 1;
                if (sign == 1) Take('+');
                var number = Number.Match(source, cursor);
                if (!number.Success || !double.TryParse(number.Value, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out threshold) || !double.IsFinite(threshold)) throw Invalid();
                cursor += number.Length;
                threshold *= sign;
                if (!Take('"')) throw Invalid();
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
                try { cell = resolve(new TableCellAddress(criteria.Row + r, criteria.Column + c).ToString()); }
                catch (FormulaError e) when (e.Message is "#DIV/0!" or "#VALUE!" or "#NUM!") { continue; }
                if (cell is not double n || double.IsNaN(n) || !Compare(n, op, threshold)) continue;
                if (count) { total++; continue; }
                var amount = values == criteria ? n : resolve(new TableCellAddress(values.Row + r, values.Column + c).ToString());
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
                    if ((Math.Abs(last.Row - first.Row) + 1) * (Math.Abs(last.Column - first.Column) + 1) > MaxRangeCells)
                        throw new InvalidDataException("单个引用区域最多 5 万格。");
                    if (read != null)
                        for (long r = Math.Min(first.Row, last.Row); r <= Math.Max(first.Row, last.Row); r++)
                        for (int c = Math.Min(first.Column, last.Column); c <= Math.Max(first.Column, last.Column); c++)
                            AddReference(new TableCellAddress(r, c).ToString());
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

    public bool CanEditFormula(string sheet, string address)
    {
        var cell = Get(sheet, address);
        if (guards[sheet] != "" || specialFormulas.Contains((sheet, cell.Address))) return false;
        if (cell.Locked != "公式") return cell.Locked == "";
        try { new Expression(cell.Value[1..], null).Run(); return true; }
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
        new Expression(input[1..], null).Run();
        Apply(sheet, [cell with { Value = input.ToUpperInvariant(), Numeric = false, Locked = "公式" }], true);
    }

    private double Evaluate(string sheet, string address)
    {
        var stack = new HashSet<string>();
        // A full SUMIF reads both areas. Reserve additional reads for the
        // formula itself, its criterion and surrounding scalar expressions.
        int remaining = 2 * MaxRangeCells + 1024;
        double? Read(string key)
        {
            if (--remaining < 0 || stack.Count >= 32) throw new FormulaError("#LIMIT!");
            var id = (sheet, key);
            if (results.TryGetValue(id, out var cached)) return cached;
            var cell = changes.GetValueOrDefault(id) ?? originals.GetValueOrDefault(id);
            if (cell == null) return null;
            if (cell.Locked == "公式")
            {
                if (specialFormulas.Contains(id)) throw new FormulaError("#N/A");
                if (!stack.Add(key)) throw new FormulaError("#CYCLE!");
                try
                {
                    var value = new Expression(cell.Value[1..], Read).Run();
                    results[id] = value;
                    return value;
                }
                finally { stack.Remove(key); }
            }
            if (cell.Value.Length == 0) return null;
            if (cell.Numeric && double.TryParse(cell.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n)) return n;
            if (cell.Locked == "特殊类型") throw new FormulaError("#N/A");
            return double.NaN;
        }
        return Read(address) ?? 0;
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
);
                output.Append(row.ToString(CultureInfo.InvariantCulture));
                copied = match.Index + match.Length;
            };
            Run();
            var result = output.Append(source, copied, source.Length - copied).ToString();
            new Expression(result, null).Run();
            return "=" + result;
        }

        private TableCellAddress? Address()
        {
            Skip();
            var m = Reference.Match(source, cursor);
            if (!m.Success) return null;
            cursor += m.Length;
            return Parse(m.Value.Replace("$", "").ToUpperInvariant());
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

        private (long Row, int Column, long Height, int Width) Area()
        {
            var a = Address() ?? throw Invalid();
            var b = Take(':') ? Address() ?? throw Invalid() : a;
            var height = Math.Abs(a.Row - b.Row) + 1;
            var width = Math.Abs(a.Column - b.Column) + 1;
            if (height * width > MaxRangeCells) throw new InvalidDataException("单个引用区域最多 5 万格。");
            return (Math.Min(a.Row, b.Row), Math.Min(a.Column, b.Column), height, width);
        }

        private double Filtered(bool count)
        {
            var criteria = Area();
            if (!Take(',')) throw Invalid();
            string op = "=";
            double threshold;
            if (Take('"'))
            {
                op = Operator();
                Skip();
                var sign = Take('-') ? -1 : 1;
                if (sign == 1) Take('+');
                var number = Number.Match(source, cursor);
                if (!number.Success || !double.TryParse(number.Value, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out threshold) || !double.IsFinite(threshold)) throw Invalid();
                cursor += number.Length;
                threshold *= sign;
                if (!Take('"')) throw Invalid();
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
                try { cell = resolve(new TableCellAddress(criteria.Row + r, criteria.Column + c).ToString()); }
                catch (FormulaError e) when (e.Message is "#DIV/0!" or "#VALUE!" or "#NUM!") { continue; }
                if (cell is not double n || double.IsNaN(n) || !Compare(n, op, threshold)) continue;
                if (count) { total++; continue; }
                var amount = values == criteria ? n : resolve(new TableCellAddress(values.Row + r, values.Column + c).ToString());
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
                    if ((Math.Abs(last.Row - first.Row) + 1) * (Math.Abs(last.Column - first.Column) + 1) > MaxRangeCells)
                        throw new InvalidDataException("单个引用区域最多 5 万格。");
                    if (read != null)
                        for (long r = Math.Min(first.Row, last.Row); r <= Math.Max(first.Row, last.Row); r++)
                        for (int c = Math.Min(first.Column, last.Column); c <= Math.Max(first.Column, last.Column); c++)
                            AddReference(new TableCellAddress(r, c).ToString());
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

    public bool CanEditFormula(string sheet, string address)
    {
        var cell = Get(sheet, address);
        if (guards[sheet] != "" || specialFormulas.Contains((sheet, cell.Address))) return false;
        if (cell.Locked != "公式") return cell.Locked == "";
        try { new Expression(cell.Value[1..], null).Run(); return true; }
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
        new Expression(input[1..], null).Run();
        Apply(sheet, [cell with { Value = input.ToUpperInvariant(), Numeric = false, Locked = "公式" }], true);
    }

    private double Evaluate(string sheet, string address)
    {
        var stack = new HashSet<string>();
        // A full SUMIF reads both areas. Reserve additional reads for the
        // formula itself, its criterion and surrounding scalar expressions.
        int remaining = 2 * MaxRangeCells + 1024;
        double? Read(string key)
        {
            if (--remaining < 0 || stack.Count >= 32) throw new FormulaError("#LIMIT!");
            var id = (sheet, key);
            if (results.TryGetValue(id, out var cached)) return cached;
            var cell = changes.GetValueOrDefault(id) ?? originals.GetValueOrDefault(id);
            if (cell == null) return null;
            if (cell.Locked == "公式")
            {
                if (specialFormulas.Contains(id)) throw new FormulaError("#N/A");
                if (!stack.Add(key)) throw new FormulaError("#CYCLE!");
                try
                {
                    var value = new Expression(cell.Value[1..], Read).Run();
                    results[id] = value;
                    return value;
                }
                finally { stack.Remove(key); }
            }
            if (cell.Value.Length == 0) return null;
            if (cell.Numeric && double.TryParse(cell.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n)) return n;
            if (cell.Locked == "特殊类型") throw new FormulaError("#N/A");
            return double.NaN;
        }
        return Read(address) ?? 0;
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
