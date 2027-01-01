using System.Net;
using System.Text;
using System.Text.Json;
using DotNetCloud.Core.AI;
using DotNetCloud.Modules.AI.Data.Services;
using DotNetCloud.Modules.AI.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.Protected;

namespace DotNetCloud.Modules.AI.Tests;

/// <summary>
/// Tests for <see cref="OllamaClient"/>.
/// Uses a mocked HttpMessageHandler to test without a real Ollama instance.
/// </summary>
[TestClass]
public class OllamaClientTests
{
    private Mock<HttpMessageHandler> _handlerMock;
    private HttpClient _httpClient;
    private OllamaClient _client;

    [TestInitialize]
    public void Setup()
    {
        _handlerMock = new Mock<HttpMessageHandler>();
        _httpClient = new HttpClient(_handlerMock.Object)
        {
            BaseAddress = new Uri("http://localhost:11434")
        };

        var settingsProvider = new Mock<IAiSettingsProvider>();
        settingsProvider.Setup(s => s.GetApiBaseUrlAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync("http://localhost:11434/");

        _client = new OllamaClient(_httpClient, settingsProvider.Object, NullLogger<OllamaClient>.Instance);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _httpClient.Dispose();
    }

    [TestMethod]
    public async Task IsHealthy_SuccessResponse_ReturnsTrue()
    {
        SetupResponse(HttpStatusCode.OK, "Ollama is running", "/");

        var result = await _client.IsHealthyAsync();

        Assert.IsTrue(result);
    }

    [TestMethod]
    public async Task IsHealthy_FailedResponse_ReturnsFalse()
    {
        SetupResponse(HttpStatusCode.ServiceUnavailable, "Error", "/");

        var result = await _client.IsHealthyAsync();

        Assert.IsFalse(result);
    }

    [TestMethod]
    public async Task IsHealthy_ConnectionError_ReturnsFalse()
    {
        _handlerMock.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("Connection refused"));

        var result = await _client.IsHealthyAsync();

        Assert.IsFalse(result);
    }

    [TestMethod]
    public async Task ChatAsync_ValidRequest_ReturnsResponse()
    {
        var responseJson = JsonSerializer.Serialize(new
        {
            model = "gpt-oss:20b",
            message = new { role = "assistant", content = "Hello there!" },
            done = true,
            total_duration = 1234567890L,
            prompt_eval_count = 10,
            eval_count = 5
        });

        SetupResponse(HttpStatusCode.OK, responseJson, "/api/chat");

        var request = new LlmRequest
        {
            Model = "gpt-oss:20b",
            Messages = new[] { new LlmMessage("user", "Hello") }
        };

        var response = await _client.ChatAsync(request);

        Assert.AreEqual("gpt-oss:20b", response.Model);
        Assert.AreEqual("Hello there!", response.Message.Content);
        Assert.AreEqual("assistant", response.Message.Role);
        Assert.IsTrue(response.Done);
        Assert.AreEqual(10, response.PromptEvalCount);
        Assert.AreEqual(5, response.EvalCount);
    }

    [TestMethod]
    public async Task ListModels_ReturnsModelList()
    {
        var responseJson = JsonSerializer.Serialize(new
        {
            models = new[]
            {
                new
                {
                    name = "gpt-oss:20b",
                    size = 12345678L,
                    modified_at = "2026-01-01T00:00:00Z",
                    details = new { parameter_size = "20B", quantization_level = "Q4_K_M" }
                },
                new
                {
                    name = "llama3:8b",
                    size = 9876543L,
                    modified_at = "2026-02-01T00:00:00Z",
                    details = new { parameter_size = "8B", quantization_level = "Q4_K_M" }
                }
            }
        });

        SetupResponse(HttpStatusCode.OK, responseJson, "/api/tags");

        var models = await _client.ListModelsAsync();

        Assert.AreEqual(2, models.Count);
        Assert.AreEqual("gpt-oss:20b", models[0].Id);
        Assert.AreEqual("ollama", models[0].Provider);
        Assert.AreEqual("llama3:8b", models[1].Id);
    }

    [TestMethod]
    public async Task ChatAsync_WithSystemPrompt_IncludesInRequest()
    {
        string? capturedBody = null;

        _handlerMock.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            // Read the body inside the callback: the client disposes the request (and its
            // content) as soon as SendAsync returns.
            .Callback<HttpRequestMessage, CancellationToken>((req, _) =>
                capturedBody = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult())
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new
                    {
                        model = "gpt-oss:20b",
                        message = new { role = "assistant", content = "I'm a coding assistant." },
                        done = true
                    }),
                    Encoding.UTF8, "application/json")
            });

        var request = new LlmRequest
        {
            Model = "gpt-oss:20b",
            Messages = new[] { new LlmMessage("user", "What are you?") },
            SystemPrompt = "You are a coding assistant."
        };

        await _client.ChatAsync(request);

        Assert.IsNotNull(capturedBody);
        Assert.IsTrue(capturedBody.Contains("coding assistant"));
    }

    [TestMethod]
    public async Task ChatAsync_DefaultOptions_SendsThinkFalseAndOmitsNumCtx()
    {
        var capturedBody = CaptureRequestBody();

        var request = new LlmRequest
        {
            Model = "gpt-oss:20b",
            Messages = new[] { new LlmMessage("user", "Hello") }
        };

        await _client.ChatAsync(request);

        Assert.IsNotNull(capturedBody.Value);
        using var document = JsonDocument.Parse(capturedBody.Value!);
        var root = document.RootElement;

        Assert.IsTrue(root.TryGetProperty("think", out var think), "requests must explicitly disable thinking");
        Assert.IsFalse(think.GetBoolean());
        Assert.IsFalse(root.TryGetProperty("num_ctx", out _), "num_ctx is a runner property and must not be sent");
        Assert.IsFalse(root.TryGetProperty("keep_alive", out _), "keep_alive is a server setting and must not be sent");

        var message = root.GetProperty("messages")[0];
        Assert.IsFalse(message.TryGetProperty("thinking", out _), "thinking must never be replayed");
    }

    [TestMethod]
    public async Task ChatAsync_ThinkOverride_SendsTrue()
    {
        var capturedBody = CaptureRequestBody();

        var request = new LlmRequest
        {
            Model = "gpt-oss:20b",
            Messages = new[] { new LlmMessage("user", "Hello") },
            Think = true
        };

        await _client.ChatAsync(request);

        Assert.IsNotNull(capturedBody.Value);
        using var document = JsonDocument.Parse(capturedBody.Value!);
        Assert.IsTrue(document.RootElement.GetProperty("think").GetBoolean());
    }

    [TestMethod]
    public async Task ChatAsync_WithTools_SendsToolDefinitionsAndReplaysToolMessages()
    {
        var capturedBody = CaptureRequestBody();

        var request = new LlmRequest
        {
            Model = "gpt-4o",
            Messages =
            [
                new LlmMessage("user", "What is 17*23?"),
                new LlmMessage("assistant", string.Empty)
                {
                    ToolCalls = [new LlmToolCall("call-1", "calculate", "{\"expression\":\"17*23\"}")],
                },
                new LlmMessage("tool", "{\"value\":391}") { ToolCallId = "call-1", ToolName = "calculate" },
            ],
            Tools = [new LlmToolDefinition("calculate", "Does arithmetic.", "{\"type\":\"object\"}")],
        };

        await _client.ChatAsync(request);

        Assert.IsNotNull(capturedBody.Value);
        using var document = JsonDocument.Parse(capturedBody.Value!);
        var root = document.RootElement;

        var tool = root.GetProperty("tools")[0];
        Assert.AreEqual("function", tool.GetProperty("type").GetString());
        var function = tool.GetProperty("function");
        Assert.AreEqual("calculate", function.GetProperty("name").GetString());
        Assert.AreEqual("Does arithmetic.", function.GetProperty("description").GetString());
        Assert.AreEqual("object", function.GetProperty("parameters").GetProperty("type").GetString());

        var assistantCall = root.GetProperty("messages")[1].GetProperty("tool_calls")[0];
        Assert.AreEqual("call-1", assistantCall.GetProperty("id").GetString());
        Assert.AreEqual("calculate", assistantCall.GetProperty("function").GetProperty("name").GetString());
        Assert.AreEqual("17*23", assistantCall.GetProperty("function").GetProperty("arguments").GetProperty("expression").GetString());

        var toolMessage = root.GetProperty("messages")[2];
        Assert.AreEqual("tool", toolMessage.GetProperty("role").GetString());
        Assert.AreEqual("calculate", toolMessage.GetProperty("tool_name").GetString());
        Assert.AreEqual("call-1", toolMessage.GetProperty("tool_call_id").GetString());
    }

    [TestMethod]
    public async Task ChatAsync_ToolCallsResponse_IsParsedIntoCoreDtos()
    {
        var responseJson = JsonSerializer.Serialize(new
        {
            model = "gpt-4o",
            message = new
            {
                role = "assistant",
                content = string.Empty,
                tool_calls = new[]
                {
                    new { function = new { name = "calculate", arguments = new { expression = "17*23" } } }
                }
            },
            done = true,
            prompt_eval_count = 20,
            eval_count = 5
        });
        SetupResponse(HttpStatusCode.OK, responseJson, "/api/chat");

        var response = await _client.ChatAsync(new LlmRequest
        {
            Model = "gpt-4o",
            Messages = [new LlmMessage("user", "What is 17*23?")]
        });

        Assert.IsNotNull(response.ToolCalls);
        Assert.AreEqual(1, response.ToolCalls!.Count);
        Assert.AreEqual("calculate", response.ToolCalls[0].Name);
        Assert.AreEqual("{\"expression\":\"17*23\"}", response.ToolCalls[0].ArgumentsJson);
        Assert.IsFalse(string.IsNullOrWhiteSpace(response.ToolCalls[0].Id));
        Assert.IsNotNull(response.Message.ToolCalls);
    }

    [TestMethod]
    public async Task ChatStreaming_ToolCallsFinalChunk_AreSurfacedOnTheChunk()
    {
        var lines =
            JsonSerializer.Serialize(new
            {
                model = "gpt-4o",
                message = new
                {
                    role = "assistant",
                    content = string.Empty,
                    tool_calls = new[]
                    {
                        new { function = new { name = "calculate", arguments = new { expression = "1+1" } } }
                    }
                },
                done = true
            }) + "\n";
        SetupResponse(HttpStatusCode.OK, lines, "/api/chat");

        IReadOnlyList<LlmToolCall>? calls = null;
        await foreach (var chunk in _client.ChatStreamingAsync(new LlmRequest
        {
            Model = "gpt-4o",
            Messages = [new LlmMessage("user", "1+1?")]
        }))
        {
            calls = chunk.ToolCalls ?? calls;
        }

        Assert.IsNotNull(calls);
        Assert.AreEqual("calculate", calls![0].Name);
    }

    [TestMethod]
    public async Task ChatStreaming_FinalChunk_ReportsPromptEvalCount()
    {
        var lines =
            JsonSerializer.Serialize(new
            {
                model = "gpt-oss:20b",
                message = new { role = "assistant", content = "Hi" },
                done = false
            }) + "\n" +
            JsonSerializer.Serialize(new
            {
                model = "gpt-oss:20b",
                message = new { role = "assistant", content = string.Empty },
                done = true,
                eval_count = 2,
                prompt_eval_count = 11
            }) + "\n";

        SetupResponse(HttpStatusCode.OK, lines, "/api/chat");

        var chunks = new List<LlmResponseChunk>();
        await foreach (var chunk in _client.ChatStreamingAsync(new LlmRequest
        {
            Model = "gpt-oss:20b",
            Messages = new[] { new LlmMessage("user", "Hello") }
        }))
        {
            chunks.Add(chunk);
        }

        Assert.HasCount(2, chunks);
        Assert.IsNull(chunks[0].PromptEvalCount);
        Assert.AreEqual(11, chunks[1].PromptEvalCount);
        Assert.AreEqual(2, chunks[1].EvalCount);
    }

    [TestMethod]
    public async Task ChatAsync_HttpContextLengthError_ThrowsAiContextLimitException()
    {
        SetupResponse(
            HttpStatusCode.BadRequest,
            "{\"error\":\"the prompt is longer than the context length currently available\"}",
            "/api/chat");

        var request = new LlmRequest
        {
            Model = "gpt-oss:20b",
            Messages = new[] { new LlmMessage("user", "Hello") }
        };

        await Assert.ThrowsExactlyAsync<DotNetCloud.Modules.AI.Services.AiContextLimitException>(
            () => _client.ChatAsync(request));
    }

    [TestMethod]
    public async Task ChatAsync_DoneReasonLength_ThrowsAiContextLimitException()
    {
        var responseJson = JsonSerializer.Serialize(new
        {
            model = "gpt-4o",
            message = new { role = "assistant", content = "partial" },
            done = true,
            done_reason = "length"
        });
        SetupResponse(HttpStatusCode.OK, responseJson, "/api/chat");

        var request = new LlmRequest
        {
            Model = "gpt-oss:20b",
            Messages = new[] { new LlmMessage("user", "Hello") }
        };

        await Assert.ThrowsExactlyAsync<DotNetCloud.Modules.AI.Services.AiContextLimitException>(
            () => _client.ChatAsync(request));
    }

    private CapturedBody CaptureRequestBody()
    {
        var captured = new CapturedBody();

        _handlerMock.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Callback<HttpRequestMessage, CancellationToken>((req, _) =>
                captured.Value = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult())
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new
                    {
                        model = "gpt-oss:20b",
                        message = new { role = "assistant", content = "ok" },
                        done = true
                    }),
                    Encoding.UTF8, "application/json")
            });

        return captured;
    }

    private sealed class CapturedBody
    {
        public string? Value { get; set; }
    }

    private void SetupResponse(HttpStatusCode statusCode, string content, string expectedPath)
    {
        _handlerMock.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.Is<HttpRequestMessage>(r => r.RequestUri!.PathAndQuery.StartsWith(expectedPath)),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(content, Encoding.UTF8, "application/json")
            });
    }
}
