using System.Text.Json;
using System.Text.RegularExpressions;
using DotNetCloud.Core.AI;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Modules.AI.Data.Services;
using DotNetCloud.Modules.AI.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Modules.AI.Tests;

/// <summary>
/// Tests for <see cref="AiToolExecutor"/> caps, result trimming and context propagation.
/// </summary>
[TestClass]
public class AiToolExecutorTests
{
    private Mock<IAiSettingsProvider> _settingsMock;
    private CallerContext _caller;
    private AiToolExecutionContext _context;

    [TestInitialize]
    public void Setup()
    {
        _settingsMock = new Mock<IAiSettingsProvider>();
        _settingsMock
            .Setup(s => s.GetToolResultMaxTokensAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(200);
        _caller = new CallerContext(Guid.CreateVersion7(), ["user"], CallerType.User);
        _context = new AiToolExecutionContext
        {
            Caller = _caller,
            ConversationId = Guid.CreateVersion7()
        };
    }

    [TestMethod]
    public void GetToolDefinitions_CapsToolCountAtMaxSchemaTools()
    {
        var tools = Enumerable.Range(0, AiToolDefaults.MaxSchemaTools + 2)
            .Select(i => new FakeAiTool
            {
                Definition = new LlmToolDefinition
                {
                    Name = $"tool{i}",
                    Description = "test tool",
                    ParametersJson = """{"type":"object","properties":{}}"""
                }
            })
            .ToArray();
        var executor = CreateExecutor(tools);

        var definitions = executor.GetToolDefinitions(_context);

        Assert.HasCount(AiToolDefaults.MaxSchemaTools, definitions);
        Assert.AreEqual("tool0", definitions[0].Name);
        Assert.AreEqual($"tool{AiToolDefaults.MaxSchemaTools - 1}", definitions[^1].Name);
    }

    [TestMethod]
    public void GetToolDefinitions_SkipsDefinitionOverSchemaTokenBudget()
    {
        var huge = new FakeAiTool
        {
            Definition = new LlmToolDefinition
            {
                Name = "huge",
                Description = new string('x', 12_000),
                ParametersJson = """{"type":"object","properties":{}}"""
            }
        };
        var small = new FakeAiTool
        {
            Definition = new LlmToolDefinition
            {
                Name = "small",
                Description = "small tool",
                ParametersJson = """{"type":"object","properties":{}}"""
            }
        };
        var executor = CreateExecutor(huge, small);

        var definitions = executor.GetToolDefinitions(_context);

        Assert.HasCount(1, definitions);
        Assert.AreEqual("small", definitions[0].Name);
    }

    [TestMethod]
    public void GetToolDefinitions_FiltersUnavailableTools()
    {
        var available = new FakeAiTool
        {
            Definition = new LlmToolDefinition { Name = "available", Description = "ok" }
        };
        var unavailable = new FakeAiTool
        {
            Definition = new LlmToolDefinition { Name = "hidden", Description = "no" },
            Available = false
        };
        var executor = CreateExecutor(available, unavailable);

        var definitions = executor.GetToolDefinitions(_context);

        Assert.HasCount(1, definitions);
        Assert.AreEqual("available", definitions[0].Name);
    }

    [TestMethod]
    public async Task ExecuteAsync_LargeResult_TruncatesToBudgetAndAddsOffsetHint()
    {
        var tool = new FakeAiTool
        {
            Definition = new LlmToolDefinition { Name = "files.read" },
            Handler = (_, _, _) => Task.FromResult(new AiToolResult
            {
                Content = new string('a', 5_000),
                StartOffset = 100,
                ContinueOffset = 5_100,
                ContinueParameter = "offset"
            })
        };
        var executor = CreateExecutor(tool);

        var result = await executor.ExecuteAsync(
            new LlmToolCall { Id = "call-1", Name = "files.read", ArgumentsJson = "{}" },
            _context);

        Assert.IsFalse(result.IsError);
        Assert.IsTrue(result.Truncated);
        Assert.IsTrue(result.OriginalTokens > 200);
        Assert.IsTrue(AiTokenEstimator.EstimateTokens(result.Content) <= 200);
        StringAssert.Contains(result.Content, "tokens remaining");
        StringAssert.Contains(result.Content, "call again with offset=");

        var match = Regex.Match(result.Content, @"offset=(\d+)");
        Assert.IsTrue(match.Success);
        var nextOffset = int.Parse(match.Groups[1].Value);
        Assert.IsTrue(nextOffset > 100 && nextOffset < 5_100);
    }

    [TestMethod]
    public async Task ExecuteAsync_EmojiAtTruncationBoundary_TerminatesWithoutSplittingSurrogate()
    {
        var tool = new FakeAiTool
        {
            Definition = new LlmToolDefinition { Name = "files.read" },
            Handler = (_, _, _) => Task.FromResult(new AiToolResult
            {
                Content = new string('a', 40) + "😀" + new string('b', 5_000),
                StartOffset = 0,
                ContinueOffset = 5_042,
                ContinueParameter = "offset"
            })
        };
        var executor = CreateExecutor(tool);

        var result = await executor.ExecuteAsync(
            new LlmToolCall { Id = "call-1", Name = "files.read", ArgumentsJson = "{}" },
            _context);

        Assert.IsTrue(result.Truncated);
        Assert.IsTrue(AiTokenEstimator.EstimateTokens(result.Content) <= 200);
        Assert.IsFalse(HasUnpairedSurrogate(result.Content));
    }

    [TestMethod]
    public async Task ExecuteAsync_SmallResult_IsNotTruncated()
    {
        var tool = new FakeAiTool
        {
            Definition = new LlmToolDefinition { Name = "small" },
            Handler = (_, _, _) => Task.FromResult(new AiToolResult { Content = "ok" })
        };
        var executor = CreateExecutor(tool);

        var result = await executor.ExecuteAsync(
            new LlmToolCall { Id = "call-1", Name = "small", ArgumentsJson = "{}" },
            _context);

        Assert.IsFalse(result.Truncated);
        Assert.AreEqual("ok", result.Content);
    }

    [TestMethod]
    public async Task ExecuteAsync_UnknownTool_ReturnsErrorWithoutThrowing()
    {
        var executor = CreateExecutor();

        var result = await executor.ExecuteAsync(
            new LlmToolCall { Id = "call-1", Name = "missing", ArgumentsJson = "{}" },
            _context);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "Unknown or unavailable tool");
    }

    [TestMethod]
    public async Task ExecuteAsync_InvalidArgumentsJson_ReturnsError()
    {
        var tool = new FakeAiTool { Definition = new LlmToolDefinition { Name = "test" } };
        var executor = CreateExecutor(tool);

        var result = await executor.ExecuteAsync(
            new LlmToolCall { Id = "call-1", Name = "test", ArgumentsJson = "not json" },
            _context);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "valid JSON");
    }

    [TestMethod]
    public async Task ExecuteAsync_NonObjectArguments_ReturnsError()
    {
        var tool = new FakeAiTool { Definition = new LlmToolDefinition { Name = "test" } };
        var executor = CreateExecutor(tool);

        var result = await executor.ExecuteAsync(
            new LlmToolCall { Id = "call-1", Name = "test", ArgumentsJson = "[1,2]" },
            _context);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "JSON object");
    }

    [TestMethod]
    public async Task ExecuteAsync_ToolThrows_ReturnsGenericErrorWithoutLeakingMessage()
    {
        var tool = new FakeAiTool
        {
            Definition = new LlmToolDefinition { Name = "broken" },
            Handler = (_, _, _) => throw new InvalidOperationException("secret /srv/private/file")
        };
        var executor = CreateExecutor(tool);

        var result = await executor.ExecuteAsync(
            new LlmToolCall { Id = "call-1", Name = "broken", ArgumentsJson = "{}" },
            _context);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "could not complete");
        Assert.IsFalse(result.Content.Contains("secret", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task ExecuteAsync_PassesAssertedContextToTool()
    {
        AiToolExecutionContext? observed = null;
        var tool = new FakeAiTool
        {
            Definition = new LlmToolDefinition { Name = "whoami" },
            Handler = (context, _, _) =>
            {
                observed = context;
                return Task.FromResult(new AiToolResult { Content = "ok" });
            }
        };
        var executor = CreateExecutor(tool);

        await executor.ExecuteAsync(
            new LlmToolCall { Id = "call-1", Name = "whoami", ArgumentsJson = "{}" },
            _context);

        Assert.IsNotNull(observed);
        Assert.AreEqual(_caller.UserId, observed.Caller.UserId);
        Assert.AreEqual(_context.ConversationId, observed.ConversationId);
        Assert.AreEqual("call-1", observed.ToolCallId);
    }

    [TestMethod]
    public async Task ExecuteAsync_UnavailableTool_ReturnsError()
    {
        var tool = new FakeAiTool
        {
            Definition = new LlmToolDefinition { Name = "hidden" },
            Available = false
        };
        var executor = CreateExecutor(tool);

        var result = await executor.ExecuteAsync(
            new LlmToolCall { Id = "call-1", Name = "hidden", ArgumentsJson = "{}" },
            _context);

        Assert.IsTrue(result.IsError);
    }

    private static bool HasUnpairedSurrogate(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1]))
                {
                    return true;
                }

                i++;
            }
            else if (char.IsLowSurrogate(value[i]))
            {
                return true;
            }
        }

        return false;
    }

    private AiToolExecutor CreateExecutor(params IAiTool[] tools)
        => new(tools, _settingsMock.Object, NullLogger<AiToolExecutor>.Instance);

    private sealed class FakeAiTool : IAiTool
    {
        public LlmToolDefinition Definition { get; init; } = new() { Name = "test" };

        public bool Available { get; init; } = true;

        public Func<AiToolExecutionContext, JsonElement, CancellationToken, Task<AiToolResult>>? Handler { get; init; }

        public bool IsAvailable(AiToolExecutionContext context) => Available;

        public Task<AiToolResult> ExecuteAsync(
            AiToolExecutionContext context,
            JsonElement arguments,
            CancellationToken cancellationToken = default)
            => Handler is null
                ? Task.FromResult(new AiToolResult { Content = "ok" })
                : Handler(context, arguments, cancellationToken);
    }
}
