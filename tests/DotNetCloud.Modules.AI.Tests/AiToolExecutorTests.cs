using System.Text.Json;
using DotNetCloud.Core.AI;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Modules.AI.Data.Services;
using DotNetCloud.Modules.AI.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Modules.AI.Tests;

/// <summary>
/// Tests for <see cref="AiToolRegistry"/> and <see cref="AiToolExecutor"/>: argument validation,
/// unknown-tool errors, trimming and auditing.
/// </summary>
[TestClass]
public class AiToolExecutorTests
{
    private static readonly Guid UserId = Guid.CreateVersion7();

    private static AiToolRequestContext Context => new() { UserId = UserId };

    private static (AiToolExecutor Executor, Mock<IAuditLogger> Audit, Mock<IAiSettingsProvider> Settings) CreateExecutor(
        int maxTokens = 1_500, params IAiTool[] tools)
    {
        var all = new List<IAiTool> { new CalculateTool() };
        all.AddRange(tools);

        var registry = new AiToolRegistry(all);
        var settings = new Mock<IAiSettingsProvider>();
        settings.Setup(s => s.GetToolResultMaxTokensAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(maxTokens);
        var audit = new Mock<IAuditLogger>();
        audit.Setup(a => a.LogAsync(It.IsAny<AuditEntry>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var executor = new AiToolExecutor(registry, settings.Object, audit.Object, NullLogger<AiToolExecutor>.Instance);
        return (executor, audit, settings);
    }

    [TestMethod]
    public async Task ExecuteAsync_ValidCall_RunsToolAndReturnsToolMessage()
    {
        var (executor, audit, _) = CreateExecutor();

        var outcome = await executor.ExecuteAsync(Context, [new LlmToolCall("call-1", "calculate", "{\"expression\":\"17*23\"}")]);

        Assert.IsFalse(outcome.HadError);
        Assert.AreEqual(1, outcome.Messages.Count);
        Assert.AreEqual("tool", outcome.Messages[0].Role);
        Assert.AreEqual("call-1", outcome.Messages[0].ToolCallId);
        Assert.AreEqual("calculate", outcome.Messages[0].ToolName);
        Assert.AreEqual("{\"value\":391}", outcome.Messages[0].Content);
        audit.Verify(a => a.LogAsync(It.IsAny<AuditEntry>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task ExecuteAsync_UnknownTool_ReturnsErrorResultAndAudits()
    {
        var (executor, audit, _) = CreateExecutor();

        var outcome = await executor.ExecuteAsync(Context, [new LlmToolCall("call-1", "does_not_exist", "{}")]);

        Assert.IsTrue(outcome.HadError);
        StringAssert.Contains(outcome.Messages[0].Content, "UNKNOWN_TOOL");
        Assert.AreEqual("does_not_exist", outcome.Messages[0].ToolName);
        audit.Verify(a => a.LogAsync(It.IsAny<AuditEntry>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task ExecuteAsync_InvalidJsonArguments_ReturnsInvalidArgumentsError()
    {
        var (executor, _, _) = CreateExecutor();

        var outcome = await executor.ExecuteAsync(Context, [new LlmToolCall("call-1", "calculate", "not json")]);

        Assert.IsTrue(outcome.HadError);
        StringAssert.Contains(outcome.Messages[0].Content, "INVALID_ARGUMENTS");
    }

    [TestMethod]
    public async Task ExecuteAsync_MissingRequiredArgument_ReturnsInvalidArgumentsError()
    {
        var (executor, _, _) = CreateExecutor();

        var outcome = await executor.ExecuteAsync(Context, [new LlmToolCall("call-1", "calculate", "{}")]);

        Assert.IsTrue(outcome.HadError);
        StringAssert.Contains(outcome.Messages[0].Content, "required argument");
    }

    [TestMethod]
    public async Task ExecuteAsync_ToolError_IsReportedNotSwallowed()
    {
        var (executor, _, _) = CreateExecutor();

        var outcome = await executor.ExecuteAsync(Context, [new LlmToolCall("call-1", "calculate", "{\"expression\":\"1/0\"}")]);

        Assert.IsTrue(outcome.HadError);
        StringAssert.Contains(outcome.Messages[0].Content, "INVALID_EXPRESSION");
    }

    [TestMethod]
    public async Task ExecuteAsync_ResultAboveCap_IsTrimmedWithHandle()
    {
        var bigTool = new BigOutputTool();
        var (executor, _, _) = CreateExecutor(maxTokens: 50, bigTool);

        var outcome = await executor.ExecuteAsync(Context, [new LlmToolCall("call-1", "big", "{}")]);

        Assert.IsFalse(outcome.HadError);
        StringAssert.Contains(outcome.Messages[0].Content, "truncated");
        Assert.IsTrue(AiTokenEstimator.EstimateTokens(outcome.Messages[0].Content) <= 120);
    }

    [TestMethod]
    public async Task ExecuteAsync_MoreCallsThanPerMessageCap_ExecutesCapAndAnswersTheRestWithErrors()
    {
        var (executor, _, _) = CreateExecutor();
        var calls = Enumerable.Range(0, AiToolExecutor.MaxCallsPerMessage + 3)
            .Select(i => new LlmToolCall($"call-{i}", "calculate", "{\"expression\":\"1+1\"}"))
            .ToList();

        var outcome = await executor.ExecuteAsync(Context, calls);

        Assert.IsTrue(outcome.HadError);
        Assert.AreEqual(calls.Count, outcome.Messages.Count);
        for (var i = 0; i < AiToolExecutor.MaxCallsPerMessage; i++)
        {
            Assert.AreEqual("{\"value\":2}", outcome.Messages[i].Content);
            Assert.AreEqual(calls[i].Id, outcome.Messages[i].ToolCallId);
        }

        for (var i = AiToolExecutor.MaxCallsPerMessage; i < calls.Count; i++)
        {
            StringAssert.Contains(outcome.Messages[i].Content, "TOO_MANY_TOOL_CALLS");
            Assert.AreEqual(calls[i].Id, outcome.Messages[i].ToolCallId);
        }
    }

    [TestMethod]
    public async Task Registry_UnavailableTool_IsNotOfferedAndNotResolvable()
    {
        var unavailable = new UnavailableTool();
        var registry = new AiToolRegistry([new CalculateTool(), unavailable]);

        var available = await registry.GetAvailableAsync(Context);
        var found = await registry.FindAsync(Context, "unavailable");

        Assert.AreEqual(1, available.Count);
        Assert.AreEqual("calculate", available[0].Name);
        Assert.IsNull(found);
    }

    private sealed class BigOutputTool : IAiTool
    {
        public string Name => "big";
        public string Description => "Returns a large payload.";
        public string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{}}";
        public Task<bool> IsAvailableAsync(AiToolRequestContext context, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<AiToolResult> ExecuteAsync(Guid userId, JsonElement args, CancellationToken ct) =>
            Task.FromResult(new AiToolResult { Content = new string('x', 5_000) });
    }

    private sealed class UnavailableTool : IAiTool
    {
        public string Name => "unavailable";
        public string Description => "Never available.";
        public string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{}}";
        public Task<bool> IsAvailableAsync(AiToolRequestContext context, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<AiToolResult> ExecuteAsync(Guid userId, JsonElement args, CancellationToken ct) =>
            Task.FromResult(new AiToolResult { Content = "{}" });
    }
}
