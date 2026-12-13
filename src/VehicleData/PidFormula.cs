using System.Globalization;

namespace VehicleData;

/// <summary>
/// Evaluates the decode formula of a PID (for example "(256*A+B)/4") for the raw data bytes of a response.
/// A restricted arithmetic evaluator: numbers, the byte names A to D, + - * /, unary minus and parentheses. Nothing
/// else is accepted and no code is ever executed from data (the loader applies the same character whitelist).
/// Returns false instead of throwing for any problem: bad syntax, a byte that the response does not have,
/// division by zero, too deep nesting or a non-finite result.
/// </summary>
public static class PidFormula
{
    private const int MaxDepth = 32;

    /// <param name="data">Raw data bytes after the service and PID echo; A = data[0], B = data[1], C = data[2], D = data[3].</param>
    public static bool TryEvaluate(string? formula, byte[]? data, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(formula) || data is null || data.Length is 0 or > 4)
        {
            return false;
        }

        var parser = new Parser(formula, data);
        if (!parser.TryParseExpression(0, out var result) || !parser.AtEnd)
        {
            return false;
        }

        if (double.IsNaN(result) || double.IsInfinity(result))
        {
            return false;
        }

        value = result;
        return true;
    }

    private sealed class Parser
    {
        private readonly string _text;
        private readonly byte[] _data;
        private int _position;

        public Parser(string text, byte[] data)
        {
            _text = text;
            _data = data;
        }

        public bool AtEnd
        {
            get
            {
                SkipSpaces();
                return _position >= _text.Length;
            }
        }

        // expression = term { ("+" | "-") term }
        public bool TryParseExpression(int depth, out double value)
        {
            value = 0;
            if (depth > MaxDepth || !TryParseTerm(depth, out var left))
            {
                return false;
            }

            while (true)
            {
                SkipSpaces();
                if (_position >= _text.Length || (_text[_position] != '+' && _text[_position] != '-'))
                {
                    break;
                }

                var op = _text[_position++];
                if (!TryParseTerm(depth, out var right))
                {
                    return false;
                }

                left = op == '+' ? left + right : left - right;
            }

            value = left;
            return true;
        }

        // term = factor { ("*" | "/") factor }
        private bool TryParseTerm(int depth, out double value)
        {
            value = 0;
            if (!TryParseFactor(depth, out var left))
            {
                return false;
            }

            while (true)
            {
                SkipSpaces();
                if (_position >= _text.Length || (_text[_position] != '*' && _text[_position] != '/'))
                {
                    break;
                }

                var op = _text[_position++];
                if (!TryParseFactor(depth, out var right))
                {
                    return false;
                }

                if (op == '/' && right == 0)
                {
                    return false;
                }

                left = op == '*' ? left * right : left / right;
            }

            value = left;
            return true;
        }

        // factor = number | A..D | "(" expression ")" | ("-" | "+") factor
        private bool TryParseFactor(int depth, out double value)
        {
            value = 0;
            if (depth > MaxDepth)
            {
                return false;
            }

            SkipSpaces();
            if (_position >= _text.Length)
            {
                return false;
            }

            var c = _text[_position];
            if (c is '-' or '+')
            {
                _position++;
                if (!TryParseFactor(depth + 1, out var inner))
                {
                    return false;
                }

                value = c == '-' ? -inner : inner;
                return true;
            }

            if (c == '(')
            {
                _position++;
                if (!TryParseExpression(depth + 1, out var inner))
                {
                    return false;
                }

                SkipSpaces();
                if (_position >= _text.Length || _text[_position] != ')')
                {
                    return false;
                }

                _position++;
                value = inner;
                return true;
            }

            if (c is >= 'A' and <= 'D')
            {
                var index = c - 'A';
                if (index >= _data.Length)
                {
                    return false;
                }

                _position++;
                value = _data[index];
                return true;
            }

            if (char.IsAsciiDigit(c) || c == '.')
            {
                var start = _position;
                while (_position < _text.Length && (char.IsAsciiDigit(_text[_position]) || _text[_position] == '.'))
                {
                    _position++;
                }

                return double.TryParse(
                    _text.AsSpan(start, _position - start), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
            }

            return false;
        }

        private void SkipSpaces()
        {
            while (_position < _text.Length && _text[_position] == ' ')
            {
                _position++;
            }
        }
    }
}
