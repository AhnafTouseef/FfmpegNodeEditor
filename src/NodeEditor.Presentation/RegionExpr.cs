using System.Globalization;

namespace NodeEditor.Presentation;

/// <summary>
/// Works out the small formulas FFmpeg accepts in position and size fields, such as <c>iw/4</c> or <c>(iw-200)/2</c>, for the rectangle picker.
/// It knows numbers, + - * / and brackets, the picture's own size (<c>iw</c>, <c>ih</c>, <c>in_w</c>, <c>in_h</c>), <c>PI</c> and min, max, round, floor, ceil, trunc and abs.
/// Anything else (a variable that only exists inside FFmpeg, say) is "not known", and the picker then leaves that field alone.
/// </summary>
public static class RegionExpr
{
    /// <summary>The value of the text, or null when it is empty or uses something this does not know.</summary>
    public static double? TryEval(string? text, double iw, double ih)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var p = new Parser(text.Trim(), iw, ih);
        try
        {
            var v = p.Sum();
            p.End();
            return double.IsFinite(v) ? v : null;
        }
        catch (FormatException) { return null; }
    }

    /// <summary>True when the text is just a number (no formula): the picker can then write over it without losing anything.</summary>
    public static bool IsPlainNumber(string? text) =>
        double.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out _);

    private sealed class Parser
    {
        private readonly string _s; private int _i; private readonly double _iw, _ih;
        public Parser(string s, double iw, double ih) { _s = s; _iw = iw; _ih = ih; }

        private void Skip() { while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++; }
        public void End() { Skip(); if (_i < _s.Length) throw new FormatException(); }

        public double Sum()
        {
            var v = Product();
            while (true)
            {
                Skip();
                if (_i < _s.Length && _s[_i] == '+') { _i++; v += Product(); }
                else if (_i < _s.Length && _s[_i] == '-') { _i++; v -= Product(); }
                else return v;
            }
        }

        private double Product()
        {
            var v = Unary();
            while (true)
            {
                Skip();
                if (_i < _s.Length && _s[_i] == '*') { _i++; v *= Unary(); }
                else if (_i < _s.Length && _s[_i] == '/') { _i++; var d = Unary(); if (d == 0) throw new FormatException(); v /= d; }
                else return v;
            }
        }

        private double Unary()
        {
            Skip();
            if (_i < _s.Length && _s[_i] == '-') { _i++; return -Unary(); }
            if (_i < _s.Length && _s[_i] == '+') { _i++; return Unary(); }
            return Atom();
        }

        private double Atom()
        {
            Skip();
            if (_i >= _s.Length) throw new FormatException();
            if (_s[_i] == '(') { _i++; var v = Sum(); Skip(); if (_i >= _s.Length || _s[_i] != ')') throw new FormatException(); _i++; return v; }
            if (char.IsDigit(_s[_i]) || _s[_i] == '.')
            {
                var start = _i;
                while (_i < _s.Length && (char.IsDigit(_s[_i]) || _s[_i] == '.')) _i++;
                return double.TryParse(_s[start.._i], NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : throw new FormatException();
            }
            if (char.IsLetter(_s[_i]) || _s[_i] == '_')
            {
                var start = _i;
                while (_i < _s.Length && (char.IsLetterOrDigit(_s[_i]) || _s[_i] == '_')) _i++;
                var name = _s[start.._i];
                Skip();
                if (_i < _s.Length && _s[_i] == '(')
                {
                    _i++;
                    var args = new List<double>();
                    Skip();
                    if (_i < _s.Length && _s[_i] == ')') _i++;
                    else
                    {
                        while (true)
                        {
                            args.Add(Sum()); Skip();
                            if (_i < _s.Length && _s[_i] == ',') { _i++; continue; }
                            if (_i < _s.Length && _s[_i] == ')') { _i++; break; }
                            throw new FormatException();
                        }
                    }
                    return name switch
                    {
                        "min" when args.Count == 2 => Math.Min(args[0], args[1]),
                        "max" when args.Count == 2 => Math.Max(args[0], args[1]),
                        "round" when args.Count == 1 => Math.Round(args[0], MidpointRounding.AwayFromZero),
                        "floor" when args.Count == 1 => Math.Floor(args[0]),
                        "ceil" when args.Count == 1 => Math.Ceiling(args[0]),
                        "trunc" when args.Count == 1 => Math.Truncate(args[0]),
                        "abs" when args.Count == 1 => Math.Abs(args[0]),
                        _ => throw new FormatException(),
                    };
                }
                return name switch
                {
                    "iw" or "in_w" => _iw, "ih" or "in_h" => _ih, "PI" => Math.PI,
                    _ => throw new FormatException(),
                };
            }
            throw new FormatException();
        }
    }
}
