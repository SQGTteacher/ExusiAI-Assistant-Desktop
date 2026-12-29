using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ExusiAI.FileViewer.Core;

public sealed partial class WorkbookEdits
{
    private readonly HashSet<(string, string)> specialFormulas = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string, string), double> results = new();

    private sealed class FormulaError(string message) : Exception(message) { }

    // Parse once without reading any cells before accepting an edit. Evaluation
    // errors (including cycles) must not hide invalid syntax later in the input.
    private sealed class Expression(string source, Func<string, double?>? read)
    {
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

        private static InvalidDataException Invalid() => new("请使用同表单元格、四则运算或 SUM、AVERAGE、MIN、MAX、COUNT。");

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
                if (name is not ("SUM" or "AVERAGE" or "COUNT" or "MIN" or "MAX") || !Take('(')) throw Invalid();
                value = Aggregate(name);
            }
            depth--;
            return Check(sign * value);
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
                    if ((Math.Abs(last.Row - first.Row) + 1) * (Math.Abs(last.Column - first.Column) + 1) > 50000)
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
        int remaining = 100000;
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
