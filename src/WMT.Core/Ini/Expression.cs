using System.Globalization;

namespace WMT.Core.Ini;

public sealed class UnresolvedSymbolException(string name) : Exception($"Unresolved symbol '{name}'")
{
    public string Symbol { get; } = name;
}

/// <summary>
/// Small evaluator for the INI's "{ ... }" expressions (arithmetic, comparison, logic, ?:, a few functions).
/// Anything it cannot evaluate (e.g. getChannelValueByOffset, bitStringValue) throws, and the caller
/// treats that channel as unavailable instead of guessing a value.
/// </summary>
public sealed class Expression
{
    readonly Func<Func<string, double>, double> _eval;
    Expression(Func<Func<string, double>, double> e) => _eval = e;

    public double Evaluate(Func<string, double> resolve) => _eval(resolve);

    public static Expression Parse(string text) => new(new Parser(text).ParseAll());

    sealed class Parser
    {
        readonly List<string> _t = [];
        int _p;

        public Parser(string s)
        {
            int i = 0;
            while (i < s.Length)
            {
                char c = s[i];
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if (char.IsDigit(c) || (c == '.' && i + 1 < s.Length && char.IsDigit(s[i + 1])))
                {
                    int j = i;
                    while (j < s.Length && (char.IsLetterOrDigit(s[j]) || s[j] == '.')) j++;
                    _t.Add(s[i..j]); i = j; continue;
                }
                if (char.IsLetter(c) || c == '_')
                {
                    int j = i;
                    while (j < s.Length && (char.IsLetterOrDigit(s[j]) || s[j] == '_')) j++;
                    _t.Add(s[i..j]); i = j; continue;
                }
                if (i + 1 < s.Length)
                {
                    var two = s.Substring(i, 2);
                    if (two is "||" or "&&" or "==" or "!=" or "<=" or ">=" or "<<" or ">>") { _t.Add(two); i += 2; continue; }
                }
                _t.Add(c.ToString()); i++;
            }
        }

        string? Peek => _p < _t.Count ? _t[_p] : null;
        bool Eat(string s) { if (Peek == s) { _p++; return true; } return false; }

        public Func<Func<string, double>, double> ParseAll()
        {
            var e = Ternary();
            if (_p != _t.Count) throw new FormatException($"Unexpected token '{Peek}'");
            return e;
        }

        Func<Func<string, double>, double> Ternary()
        {
            var c = Or();
            if (!Eat("?")) return c;
            var a = Ternary();
            if (!Eat(":")) throw new FormatException("Expected ':'");
            var b = Ternary();
            return r => c(r) != 0 ? a(r) : b(r);
        }

        Func<Func<string, double>, double> Bin(Func<Func<Func<string, double>, double>> next, Dictionary<string, Func<double, double, double>> ops)
        {
            var l = next();
            while (Peek is { } op && ops.ContainsKey(op))
            {
                _p++;
                var r = next(); var f = ops[op]; var ll = l;
                l = x => f(ll(x), r(x));
            }
            return l;
        }

        static double B(bool b) => b ? 1 : 0;

        // Short-circuit || and && (so `{ a != 0 && b/a > 1 }` behaves, and unresolved right-hand sides are not touched needlessly).
        Func<Func<string, double>, double> Or()
        {
            var l = And();
            while (Eat("||")) { var r = And(); var ll = l; l = x => B(ll(x) != 0 || r(x) != 0); }
            return l;
        }
        Func<Func<string, double>, double> And()
        {
            var l = BitOr();
            while (Eat("&&")) { var r = BitOr(); var ll = l; l = x => B(ll(x) != 0 && r(x) != 0); }
            return l;
        }
        Func<Func<string, double>, double> BitOr() => Bin(BitXor, new() { ["|"] = (a, b) => (long)a | (long)b });
        Func<Func<string, double>, double> BitXor() => Bin(BitAnd, new() { ["^"] = (a, b) => (long)a ^ (long)b });
        Func<Func<string, double>, double> BitAnd() => Bin(Equality, new() { ["&"] = (a, b) => (long)a & (long)b });
        Func<Func<string, double>, double> Equality() => Bin(Relational, new() { ["=="] = (a, b) => B(a == b), ["!="] = (a, b) => B(a != b) });
        Func<Func<string, double>, double> Relational() => Bin(Shift, new()
        {
            ["<"] = (a, b) => B(a < b), [">"] = (a, b) => B(a > b), ["<="] = (a, b) => B(a <= b), [">="] = (a, b) => B(a >= b)
        });
        Func<Func<string, double>, double> Shift() => Bin(Additive, new() { ["<<"] = (a, b) => (long)a << (int)b, [">>"] = (a, b) => (long)a >> (int)b });
        Func<Func<string, double>, double> Additive() => Bin(Multiplicative, new() { ["+"] = (a, b) => a + b, ["-"] = (a, b) => a - b });
        Func<Func<string, double>, double> Multiplicative() => Bin(Unary, new()
        {
            ["*"] = (a, b) => a * b, ["/"] = (a, b) => a / b, ["%"] = (a, b) => a % b
        });

        Func<Func<string, double>, double> Unary()
        {
            if (Eat("-")) { var u = Unary(); return r => -u(r); }
            if (Eat("+")) return Unary();
            if (Eat("!")) { var u = Unary(); return r => B(u(r) == 0); }
            if (Eat("~")) { var u = Unary(); return r => ~(long)u(r); }
            return Primary();
        }

        Func<Func<string, double>, double> Primary()
        {
            var t = Peek ?? throw new FormatException("Unexpected end of expression");
            _p++;
            if (t == "(") { var e = Ternary(); if (!Eat(")")) throw new FormatException("Expected ')'"); return e; }
            if (char.IsDigit(t[0]) || t[0] == '.')
            {
                double v = t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                    ? Convert.ToInt64(t[2..], 16)
                    : double.Parse(t, CultureInfo.InvariantCulture);
                return _ => v;
            }
            if (char.IsLetter(t[0]) || t[0] == '_')
            {
                if (Eat("("))
                {
                    var args = new List<Func<Func<string, double>, double>>();
                    if (!Eat(")"))
                    {
                        do args.Add(Ternary()); while (Eat(","));
                        if (!Eat(")")) throw new FormatException("Expected ')'");
                    }
                    return Call(t, args);
                }
                var name = t;
                return r => r(name);
            }
            throw new FormatException($"Unexpected token '{t}'");
        }

        static Func<Func<string, double>, double> Call(string fn, List<Func<Func<string, double>, double>> a) => fn switch
        {
            "min" when a.Count == 2 => r => Math.Min(a[0](r), a[1](r)),
            "max" when a.Count == 2 => r => Math.Max(a[0](r), a[1](r)),
            "abs" when a.Count == 1 => r => Math.Abs(a[0](r)),
            "sqrt" when a.Count == 1 => r => Math.Sqrt(a[0](r)),
            "round" when a.Count == 1 => r => Math.Round(a[0](r)),
            _ => _ => throw new NotSupportedException($"Function '{fn}' is not supported")
        };
    }
}
