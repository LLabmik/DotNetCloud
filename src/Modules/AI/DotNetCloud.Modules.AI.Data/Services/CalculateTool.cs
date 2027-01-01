using System.Globalization;
using System.Text.Json;
using DotNetCloud.Modules.AI.Services;

namespace DotNetCloud.Modules.AI.Data.Services;

/// <summary>
/// <c>calculate(expression)</c>: exact decimal arithmetic. The model has no arithmetic unit, so
/// every multi-number sum or decimal calculation is delegated here and the model only reports the
/// returned number.
/// </summary>
public sealed class CalculateTool : IAiTool
{
    /// <summary>The tool's registered name.</summary>
    public const string ToolName = "calculate";

    /// <inheritdoc />
    public string Name => ToolName;

    /// <inheritdoc />
    public string Description =>
        "Evaluates an arithmetic expression with exact decimal maths. ALWAYS use this for arithmetic " +
        "with more than two numbers or any decimals. Never add more than a couple of numbers yourself. " +
        "Supports + - * /, parentheses, numeric literals, and the functions sum(...), avg(...), " +
        "min(...), max(...) and round(x, n). Use it for any sum, difference, product, ratio or total.";

    /// <inheritdoc />
    public string ParametersJsonSchema => """
        {
          "type": "object",
          "properties": {
            "expression": {
              "type": "string",
              "description": "The arithmetic expression to evaluate, e.g. sum(1234.50, 88.20) or round(2.345 * 4, 2)."
            }
          },
          "required": ["expression"],
          "additionalProperties": false
        }
        """;

    /// <inheritdoc />
    public Task<bool> IsAvailableAsync(AiToolRequestContext context, CancellationToken cancellationToken = default)
        => Task.FromResult(true);

    /// <inheritdoc />
    public Task<AiToolResult> ExecuteAsync(Guid userId, JsonElement args, CancellationToken ct)
    {
        if (!args.TryGetProperty("expression", out var expressionElement)
            || expressionElement.ValueKind != JsonValueKind.String)
        {
            return Task.FromResult(AiToolResult.Error("INVALID_ARGUMENTS", "The 'expression' string argument is required."));
        }

        try
        {
            var value = DecimalExpressionEvaluator.Evaluate(expressionElement.GetString(), ct);
            // Normalize away trailing zeros so 1234.50 is reported as 1234.5 and 391.0 as 391.
            var normalized = decimal.Parse(value.ToString("G29", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            var content = JsonSerializer.Serialize(new { value = normalized });
            return Task.FromResult(new AiToolResult { Content = content });
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (FormatException ex)
        {
            return Task.FromResult(AiToolResult.Error("INVALID_EXPRESSION", ex.Message));
        }
        catch (OverflowException)
        {
            return Task.FromResult(AiToolResult.Error("OVERFLOW", "The result is outside the supported decimal range."));
        }
    }
}
