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
        settingsProvider.Setup(s => s.GetContextWindowTokensAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(65_536);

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
    public async Task ChatAsync_DoneReasonLengthAtContextWindow_ThrowsAiContextLimitException()
    {
        var responseJson = JsonSerializer.Serialize(new
        {
            model = "gpt-4o",
            message = new { role = "assistant", content = "partial" },
            done = true,
            done_reason = "length",
            prompt_eval_count = 65_000,
            eval_count = 600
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

    [TestMethod]
    public async Task ChatAsync_DoneReasonLengthOutputCap_ReturnsTruncatedResponse()
    {
        var responseJson = JsonSerializer.Serialize(new
        {
            model = "gpt-4o",
            message = new { role = "assistant", content = "partial" },
            done = true,
            done_reason = "length",
            prompt_eval_count = 1_000,
            eval_count = 4_096
        });
        SetupResponse(HttpStatusCode.OK, responseJson, "/api/chat");

        var request = new LlmRequest
        {
            Model = "gpt-oss:20b",
            Messages = new[] { new LlmMessage("user", "Hello") }
        };

        var response = await _client.ChatAsync(request);

        Assert.AreEqual("length", response.DoneReason);
        Assert.AreEqual("partial", response.Message.Content);
    }

    [TestMethod]
    public async Task ChatAsync_WithTools_SendsToolSchemaAndToolHistory()
    {
        var capturedBody = CaptureRequestBody();

        var request = new LlmRequest
        {
            Model = "gpt-oss:20b",
            Messages =
            [
                new LlmMessage("user", "list my shared files"),
                new LlmMessage("assistant", string.Empty)
                {
                    ToolCalls =
                    [
                        new LlmToolCall
                        {
                            Id = "call-1",
                            Name = "files.list",
                            ArgumentsJson = """{"scope":"shared"}"""
                        }
                    ]
                },
                new LlmMessage("tool", """[{"name":"report.txt"}]""")
                {
                    ToolCallId = "call-1",
                    ToolName = "files.list"
                }
            ],
            Tools =
            [
                new LlmToolDefinition
                {
                    Name = "files.list",
                    Description = "List files visible to the user",
                    ParametersJson = """{"type":"object","properties":{"scope":{"type":"string"}}}"""
                }
            ]
        };

        await _client.ChatAsync(request);

        Assert.IsNotNull(capturedBody.Value);
        using var document = JsonDocument.Parse(capturedBody.Value!);
        var root = document.RootElement;

        var tool = root.GetProperty("tools")[0];
        Assert.AreEqual("function", tool.GetProperty("type").GetString());
        Assert.AreEqual("files.list", tool.GetProperty("function").GetProperty("name").GetString());
        Assert.AreEqual(
            "string",
            tool.GetProperty("function").GetProperty("parameters").GetProperty("properties").GetProperty("scope").GetProperty("type").GetString());

        var messages = root.GetProperty("messages");
        var assistant = messages[1];
        var toolCall = assistant.GetProperty("tool_calls")[0].GetProperty("function");
        Assert.AreEqual("files.list", toolCall.GetProperty("name").GetString());
        Assert.AreEqual("shared", toolCall.GetProperty("arguments").GetProperty("scope").GetString());

        var toolResult = messages[2];
        Assert.AreEqual("tool", toolResult.GetProperty("role").GetString());
        Assert.AreEqual("files.list", toolResult.GetProperty("tool_name").GetString());
        Assert.IsFalse(toolResult.TryGetProperty("thinking", out _));
    }

    [TestMethod]
    public async Task ChatAsync_WithoutTools_OmitsToolSchema()
    {
        var capturedBody = CaptureRequestBody();

        await _client.ChatAsync(new LlmRequest
        {
            Model = "gpt-oss:20b",
            Messages = [new LlmMessage("user", "Hello")]
        });

        Assert.IsNotNull(capturedBody.Value);
        using var document = JsonDocument.Parse(capturedBody.Value!);
        Assert.IsFalse(document.RootElement.TryGetProperty("tools", out _));
    }

    [TestMethod]
    public async Task ChatAsync_ToolCallResponse_ParsesToolCalls()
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
                    new
                    {
                        function = new
                        {
                            name = "files.list",
                            arguments = new { scope = "shared" }
                        }
                    }
                }
            },
            done = true,
            done_reason = "stop"
        });
        SetupResponse(HttpStatusCode.OK, responseJson, "/api/chat");

        var response = await _client.ChatAsync(new LlmRequest
        {
            Model = "gpt-4o",
            Messages = [new LlmMessage("user", "list files")]
        });

        Assert.IsNotNull(response.Message.ToolCalls);
        Assert.HasCount(1, response.Message.ToolCalls);
        var call = response.Message.ToolCalls[0];
        Assert.AreEqual("files.list", call.Name);
        Assert.IsFalse(string.IsNullOrWhiteSpace(call.Id));
        using var arguments = JsonDocument.Parse(call.ArgumentsJson);
        Assert.AreEqual("shared", arguments.RootElement.GetProperty("scope").GetString());
        Assert.AreEqual("stop", response.DoneReason);
    }

    [TestMethod]
    public async Task ChatStreaming_ToolCallChunk_ReportsToolCalls()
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
                        new
                        {
                            function = new
                            {
                                name = "files.get_meta",
                                arguments = new { fileId = "abc" }
                            }
                        }
                    }
                },
                done = false
            }) + "\n" +
            JsonSerializer.Serialize(new
            {
                model = "gpt-4o",
                message = new { role = "assistant", content = string.Empty },
                done = true,
                done_reason = "stop",
                eval_count = 2,
                prompt_eval_count = 20
            }) + "\n";

        SetupResponse(HttpStatusCode.OK, lines, "/api/chat");

        var chunks = new List<LlmResponseChunk>();
        await foreach (var chunk in _client.ChatStreamingAsync(new LlmRequest
        {
            Model = "gpt-4o",
            Messages = [new LlmMessage("user", "meta")]
        }))
        {
            chunks.Add(chunk);
        }

        Assert.HasCount(2, chunks);
        Assert.IsNotNull(chunks[0].ToolCalls);
        Assert.HasCount(1, chunks[0].ToolCalls);
        Assert.AreEqual("files.get_meta", chunks[0].ToolCalls[0].Name);
        using var arguments = JsonDocument.Parse(chunks[0].ToolCalls[0].ArgumentsJson);
        Assert.AreEqual("abc", arguments.RootElement.GetProperty("fileId").GetString());
        Assert.IsTrue(chunks[1].Done);
        Assert.AreEqual("stop", chunks[1].DoneReason);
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
