using System.Text.Json;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Modules.AI.Data.Services.Tools;
using DotNetCloud.Modules.AI.Services;

namespace DotNetCloud.Modules.AI.Tests;

/// <summary>
/// Tests for <see cref="CalculateTool"/> and <see cref="DecimalExpressionEvaluator"/>.
/// </summary>
[TestClass]
public class CalculateToolTests
{
    private static readonly AiToolExecutionContext Context = new()
    {
        Caller = new CallerContext(Guid.CreateVersion7(), ["user"], CallerType.User),
        ConversationId = Guid.CreateVersion7()
    };

    private static async Task<AiToolResult> RunAsync(string expression)
    {
        var tool = new CalculateTool();
        using var args = JsonDocument.Parse(JsonSerializer.Serialize(new { expression }));
        return await tool.ExecuteAsync(Context, args.RootElement.Clone());
    }

    [TestMethod]
    public async Task Calculate_Multiplication_ReturnsExactProduct()
    {
        var result = await RunAsync("17*23");

        Assert.IsFalse(result.IsError);
        Assert.AreEqual("{\"value\":391}", result.Content);
    }

    [TestMethod]
    public async Task Calculate_SumFunction_AddsDecimalsExactly()
    {
        var result = await RunAsync("sum(1234.50, 88.20)");

        Assert.IsFalse(result.IsError);
        using var json = JsonDocument.Parse(result.Content);
        Assert.AreEqual(1322.7m, json.RootElement.GetProperty("value").GetDecimal());
    }

    [TestMethod]
    public async Task Calculate_DecimalLiteral_IsExact()
    {
        var result = await RunAsync("0.1 + 0.2");

        Assert.IsFalse(result.IsError);
        Assert.AreEqual("{\"value\":0.3}", result.Content);
    }

    [TestMethod]
    public async Task Calculate_RoundFunction_RoundsAwayFromZero()
    {
        var result = await RunAsync("round(2.345, 2)");

        Assert.IsFalse(result.IsError);
        Assert.AreEqual("{\"value\":2.35}", result.Content);
    }

    [TestMethod]
    public async Task Calculate_AvgMinMax_ReturnExpectedValues()
    {
        var avg = await RunAsync("avg(2, 4, 6)");
        var min = await RunAsync("min(5, 3, 9)");
        var max = await RunAsync("max(5, 3, 9)");

        Assert.AreEqual("{\"value\":4}", avg.Content);
        Assert.AreEqual("{\"value\":3}", min.Content);
        Assert.AreEqual("{\"value\":9}", max.Content);
    }

    [TestMethod]
    public async Task Calculate_InvalidExpression_ReturnsErrorResultWithoutThrowing()
    {
        var result = await RunAsync("17 * * 23");

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "INVALID_EXPRESSION");
    }

    [TestMethod]
    public async Task Calculate_DivisionByZero_ReturnsErrorResult()
    {
        var result = await RunAsync("1 / 0");

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "Division by zero");
    }

    [TestMethod]
    public async Task Calculate_ExpressionLongerThanCap_ReturnsErrorResult()
    {
        var expression = "1+" + string.Join('+', Enumerable.Repeat("1", 2_100));

        var result = await RunAsync(expression);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "INVALID_EXPRESSION");
    }

    [TestMethod]
    public async Task Calculate_NestingDeeperThanCap_ReturnsErrorResult()
    {
        var expression = new string('(', 40) + "1" + new string(')', 40);

        var result = await RunAsync(expression);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "INVALID_EXPRESSION");
    }

    [TestMethod]
    public async Task Calculate_UnknownFunction_ReturnsErrorResult()
    {
        var result = await RunAsync("eval(1+1)");

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "Unknown function");
    }

    [TestMethod]
    public void Calculate_IsAlwaysAvailable_AndDescriptionSaysWhenToUseIt()
    {
        IAiTool tool = new CalculateTool();

        Assert.IsTrue(tool.IsAvailable(Context));
        Assert.AreEqual("calculate", tool.Definition.Name);
        StringAssert.Contains(tool.Definition.Description, "ALWAYS use this");
    }
}
