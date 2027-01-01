using System.Globalization;

namespace DotNetCloud.Modules.AI.Data.Services.Tools;

/// <summary>
/// Evaluates arithmetic expressions with exact <see cref="decimal"/> maths.
/// </summary>
/// <remarks>
/// Supported: numeric literals, <c>+ - * /</c>, parentheses, unary signs and the functions
/// <c>sum(...)</c>, <c>avg(...)</c>, <c>min(...)</c>, <c>max(...)</c> and <c>round(x[, n])</c>.
/// No variables, no I/O and no reflection: the parser only walks the expression text.
/// Length, nesting depth, operation count and elapsed time are all capped so a hostile
/// expression cannot hang the executor.
/// </remarks>
public static class DecimalExpressionEvaluator
{
    /// <summary>Maximum length of an expression, in characters.</summary>
    public const int MaxLength = 4_000;

    /// <summary>Maximum nesting depth (parentheses and nested calls).</summary>
    public const int MaxDepth = 32;

    /// <summary>Maximum number of operations before evaluation is aborted.</summary>
    public const int MaxOperations = 20_000;

    /// <summary>Maximum wall-clock time one evaluation may take.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Evaluates <paramref name="expression"/> and returns the exact decimal result.
    /// </summary>
    /// <exception cref="FormatException">The expression is empty, malformed or out of bounds.</exception>
    public static decimal Evaluate(string? expression, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(expression))
        {
            throw new FormatException("The expression is empty.");
        }

        if (expression.Length > MaxLength)
        {
            throw new FormatException($"The expression is longer than {MaxLength} characters.");
        }

        var parser = new Parser(expression, cancellationToken);
        var value = parser.ParseExpression();
        parser.ExpectEnd();
        return value;
    }

    private sealed class Parser
    {
        private readonly string _text;
        private readonly CancellationToken _cancellationToken;
        private readonly long _startTicks;
        private int _pos;
        private int _depth;
        private int _operations;

        public Parser(string text, CancellationToken cancellationToken)
        {
            _text = text;
            _cancellationToken = cancellationToken;
            _startTicks = Environment.TickCount64;
        }

        public decimal ParseExpression()
        {
            CheckBudget();
            var value = ParseTerm();
            while (true)
            {
                SkipWhitespace();
                if (!TryPeek(out var c) || (c != '+' && c != '-'))
                {
                    return value;
                }

                _pos++;
                var right = ParseTerm();
                value = c == '+' ? value + right : value - right;
            }
        }

        public void ExpectEnd()
        {
            SkipWhitespace();
            if (_pos != _text.Length)
            {
                throw new FormatException($"Unexpected character '{_text[_pos]}' at position {_pos + 1}.");
            }
        }

        private decimal ParseTerm()
        {
            var value = ParseUnary();
            while (true)
            {
                SkipWhitespace();
                if (!TryPeek(out var c) || (c != '*' && c != '/'))
                {
                    return value;
                }

                _pos++;
                var right = ParseUnary();
                if (c == '*')
                {
                    value *= right;
                }
                else
                {
                    if (right == 0m)
                    {
                        throw new FormatException("Division by zero.");
                    }

                    value /= right;
                }
            }
        }

        private decimal ParseUnary()
        {
            SkipWhitespace();
            if (TryPeek(out var c) && (c == '+' || c == '-'))
            {
                _pos++;
                var operand = ParseUnary();
                return c == '-' ? -operand : operand;
            }

            return ParsePrimary();
        }

        private decimal ParsePrimary()
        {
            CheckBudget();
            SkipWhitespace();

            if (!TryPeek(out var c))
            {
                throw new FormatException("The expression ends unexpectedly.");
            }

            if (c == '(')
            {
                _pos++;
                EnterDepth();
                var value = ParseExpression();
                Expect(')');
                _depth--;
                return value;
            }

            if (char.IsDigit(c) || c == '.')
            {
                return ParseNumber();
            }

            if (char.IsLetter(c) || c == '_')
            {
                return ParseFunctionCall();
            }

            throw new FormatException($"Unexpected character '{c}' at position {_pos + 1}.");
        }

        private decimal ParseNumber()
        {
            var start = _pos;
            while (_pos < _text.Length && (char.IsDigit(_text[_pos]) || _text[_pos] == '.'))
            {
                _pos++;
            }

            var token = _text[start.._pos];
            if (!decimal.TryParse(token, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
            {
                throw new FormatException($"'{token}' is not a valid number.");
            }

            return value;
        }

        private decimal ParseFunctionCall()
        {
            var start = _pos;
            while (_pos < _text.Length && (char.IsLetterOrDigit(_text[_pos]) || _text[_pos] == '_'))
            {
                _pos++;
            }

            var name = _text[start.._pos].ToLowerInvariant();
            if (!IsSupportedFunction(name))
            {
                throw new FormatException($"Unknown function '{name}'.");
            }

            SkipWhitespace();
            Expect('(');
            EnterDepth();

            var arguments = new List<decimal>(2);
            SkipWhitespace();
            if (TryPeek(out var next) && next == ')')
            {
                _pos++;
                _depth--;
                throw new FormatException($"Function '{name}' needs at least one argument.");
            }

            while (true)
            {
                arguments.Add(ParseExpression());
                SkipWhitespace();
                if (TryPeek(out var separator) && separator == ',')
                {
                    _pos++;
                    continue;
                }

                break;
            }

            Expect(')');
            _depth--;

            return Apply(name, arguments);
        }

        private static bool IsSupportedFunction(string name) =>
            name is "sum" or "avg" or "min" or "max" or "round";

        private static decimal Apply(string name, List<decimal> arguments)
        {
            switch (name)
            {
                case "sum":
                    return Sum(arguments);

                case "avg":
                    return Sum(arguments) / arguments.Count;

                case "min":
                    var min = arguments[0];
                    for (var i = 1; i < arguments.Count; i++)
                    {
                        min = Math.Min(min, arguments[i]);
                    }

                    return min;

                case "max":
                    var max = arguments[0];
                    for (var i = 1; i < arguments.Count; i++)
                    {
                        max = Math.Max(max, arguments[i]);
                    }

                    return max;

                case "round":
                    if (arguments.Count == 1)
                    {
                        return Math.Round(arguments[0], 0, MidpointRounding.AwayFromZero);
                    }

                    if (arguments.Count == 2)
                    {
                        if (arguments[1] != decimal.Truncate(arguments[1])
                            || arguments[1] < 0m
                            || arguments[1] > 28m)
                        {
                            throw new FormatException("round(x, n) needs a whole number of digits between 0 and 28.");
                        }

                        return Math.Round(arguments[0], (int)arguments[1], MidpointRounding.AwayFromZero);
                    }

                    throw new FormatException("round expects one or two arguments.");

                default:
                    throw new FormatException($"Unknown function '{name}'.");
            }
        }

        private static decimal Sum(List<decimal> arguments)
        {
            var total = 0m;
            foreach (var argument in arguments)
            {
                total += argument;
            }

            return total;
        }

        private void Expect(char expected)
        {
            SkipWhitespace();
            if (!TryPeek(out var c) || c != expected)
            {
                throw new FormatException($"Expected '{expected}' at position {_pos + 1}.");
            }

            _pos++;
        }

        private void EnterDepth()
        {
            _depth++;
            if (_depth > MaxDepth)
            {
                throw new FormatException($"The expression is nested deeper than {MaxDepth} levels.");
            }
        }

        private void SkipWhitespace()
        {
            while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos]))
            {
                _pos++;
            }
        }

        private bool TryPeek(out char c)
        {
            if (_pos < _text.Length)
            {
                c = _text[_pos];
                return true;
            }

            c = default;
            return false;
        }

        private void CheckBudget()
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (++_operations > MaxOperations)
            {
                throw new FormatException("The expression is too complex to evaluate.");
            }

            if (Environment.TickCount64 - _startTicks > (long)Timeout.TotalMilliseconds)
            {
                throw new FormatException("The expression took too long to evaluate.");
            }
        }
    }
}
