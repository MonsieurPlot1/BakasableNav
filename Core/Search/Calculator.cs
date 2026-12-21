using System.Globalization;
using System.Text.RegularExpressions;

namespace BakasableNav;

/// <summary>
/// Petite calculatrice de la barre d'adresse : « 125*4 », « (3,5 + 2) x 10 », « 20% de 50 », « 80 + 10% ».
/// Tout ce qui n'est pas clairement un calcul (mots, dates, numéros de téléphone) est refusé :
/// ça reste une recherche normale.
/// </summary>
public static partial class Calculator
{
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    public static bool TryEvaluate(string input, out double value)
    {
        value = 0;
        var text = input.Trim().TrimStart('=').TrimEnd('=', ' ').TrimStart();
        if (text.Length is 0 or > 200 || DateLike().IsMatch(text)) return false;

        text = ThousandsSpace().Replace(text, "");   // 12 000 → 12000
        text = PercentOf().Replace(text, "%*");      // 20% de 50 → 20%*50
        text = text.Replace(',', '.').Replace('×', '*').Replace('x', '*').Replace('X', '*')
                   .Replace('÷', '/').Replace('−', '-');

        var parser = new Parser(text);
        if (!parser.TryParse(out value)) return false;

        // 0,1 + 0,2 doit faire 0,3 (et pas 0,30000000000000004).
        value = double.Parse(value.ToString("G15", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        if (value == 0) value = 0; // jamais « -0 »
        return true;
    }

    /// <summary>Résultat à lire : « 1 234,5 ».</summary>
    public static string Display(double value) => Format(value, "#,##0.##########");

    /// <summary>Résultat à copier ou à réutiliser dans un calcul : « 1234,5 ».</summary>
    public static string Plain(double value) => Format(value, "0.##########");

    private static string Format(double value, string format)
    {
        var size = Math.Abs(value);
        bool extreme = size >= 1e15 || (size > 0 && size < 1e-9);
        return value.ToString(extreme ? "G6" : format, French);
    }

    // 21/12/2026, 21-12-26, 2026-12-21, 06-12-34-56-78, 2024-2025 (années), 4-4-2 (tactique de foot)
    [GeneratedRegex(@"^(\d{1,2}([-/])\d{1,2}\2(\d{2}|\d{4})|\d{4}([-/])\d{1,2}\4\d{1,2}|0\d([-/]\d{2}){4}|(19|20)\d\d[-/](19|20)\d\d|\d(-\d){2,3})$")]
    private static partial Regex DateLike();

    [GeneratedRegex(@"(?<=\d)[ \u00A0\u202F](?=\d{3}(\D|$))")]
    private static partial Regex ThousandsSpace();

    [GeneratedRegex(@"%\s*(de|d'|of)\s*(?=[\d(])", RegexOptions.IgnoreCase)]
    private static partial Regex PercentOf();

    private sealed class Parser(string text)
    {
        private int _pos;
        private int _operations; // un nombre tout seul n'est pas un calcul

        public bool TryParse(out double value)
        {
            value = 0;
            if (!Sum(out var result) || Peek() != '\0' || _operations == 0 || !double.IsFinite(result)) return false;
            value = result;
            return true;
        }

        private char Peek()
        {
            while (_pos < text.Length && char.IsWhiteSpace(text[_pos])) _pos++;
            return _pos < text.Length ? text[_pos] : '\0';
        }

        private bool Sum(out double value)
        {
            if (!Product(out value, out _)) return false;
            while (Peek() is '+' or '-')
            {
                int sign = text[_pos++] == '+' ? 1 : -1;
                if (!Product(out var right, out bool percent)) return false;
                _operations++;
                // « 80 + 10% » : 10 % de 80, comme sur une calculatrice.
                value += sign * (percent ? value * right : right);
            }
            return true;
        }

        private bool Product(out double value, out bool percent)
        {
            if (!Signed(out value, out percent)) return false;
            while (Peek() is '*' or '/' or '(')
            {
                char op = text[_pos];
                if (op != '(') _pos++; // « 2(3+4) » : multiplication sans signe
                if (!Signed(out var right, out _)) return false;
                _operations++;
                percent = false;
                value = op == '/' ? value / right : value * right;
            }
            return true;
        }

        private bool Signed(out double value, out bool percent)
        {
            if (Peek() is '-' or '+')
            {
                int sign = text[_pos++] == '-' ? -1 : 1;
                if (!Signed(out value, out percent)) return false;
                value *= sign;
                return true;
            }
            return Power(out value, out percent);
        }

        private bool Power(out double value, out bool percent)
        {
            if (!Atom(out value)) { percent = false; return false; }
            percent = false;
            while (Peek() == '%') { _pos++; value /= 100; percent = true; }
            if (Peek() != '^') return true;
            _pos++;
            if (!Signed(out var exponent, out _)) return false;
            _operations++;
            percent = false;
            value = Math.Pow(value, exponent);
            return true;
        }

        private bool Atom(out double value)
        {
            value = 0;
            if (Peek() == '(')
            {
                _pos++;
                if (!Sum(out value) || Peek() != ')') return false;
                _pos++;
                return true;
            }
            int start = _pos;
            while (_pos < text.Length && (char.IsAsciiDigit(text[_pos]) || text[_pos] == '.')) _pos++;
            return _pos > start && double.TryParse(text.AsSpan(start, _pos - start),
                NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
        }
    }
}
