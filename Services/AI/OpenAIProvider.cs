using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CinemaBooking.API.Services.AI
{
    public class OpenAIProvider : IAIProvider
    {
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly AIServiceOptions _options;
        private readonly ILogger<OpenAIProvider> _logger;
        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        public string ProviderName => _options.Provider ?? "AI Provider";

        public OpenAIProvider(
            IHttpClientFactory httpClientFactory,
            IOptions<AIServiceOptions> options,
            ILogger<OpenAIProvider> logger)
        {
            _httpClientFactory = httpClientFactory;
            _options = options.Value;
            _logger = logger;
        }

        public async Task<AICompletionResponse> CompleteChatAsync(
            AICompletionRequest request,
            CancellationToken cancellationToken = default)
        {
            var sw = Stopwatch.StartNew();
            int callCount = 0;

            if (string.IsNullOrWhiteSpace(_options.ApiKey) || _options.ApiKey.StartsWith("YOUR_"))
            {
                _logger.LogWarning("AI ApiKey is not configured. Returning 401 configuration error.");
                return new AICompletionResponse
                {
                    IsSuccess = false,
                    StatusCode = 401,
                    ErrorMessage = "Dịch vụ AI chưa được cấu hình khóa truy cập (API Key). Vui lòng liên hệ quản trị viên.",
                    ExecutionDurationMs = sw.ElapsedMilliseconds,
                    AiCallCount = 0
                };
            }

            var client = _httpClientFactory.CreateClient("OpenAIClient");
            client.BaseUrlOrTimeout(_options);

            var payload = new
            {
                model = _options.Model,
                messages = request.Messages,
                tools = request.Tools,
                tool_choice = (request.Tools != null && request.Tools.Count > 0) ? request.ToolChoice : null,
                temperature = request.Temperature,
                max_tokens = request.MaxTokens
            };

            var jsonPayload = JsonSerializer.Serialize(payload, JsonOpts);
            int maxRetries = Math.Max(0, _options.RetryCount);

            int maxTotalTurnMs = (_options.TotalConversationTimeoutSeconds > 0 ? _options.TotalConversationTimeoutSeconds : 90) * 1000;

            for (int attempt = 0; attempt <= maxRetries; attempt++)
            {
                callCount++;
                if (cancellationToken.IsCancellationRequested)
                {
                    _logger.LogInformation("AI request was canceled by caller via CancellationToken.");
                    return new AICompletionResponse
                    {
                        IsSuccess = false,
                        ErrorMessage = "Yêu cầu đã bị hủy bởi người dùng.",
                        ExecutionDurationMs = sw.ElapsedMilliseconds,
                        AiCallCount = callCount
                    };
                }

                if (sw.ElapsedMilliseconds >= maxTotalTurnMs)
                {
                    _logger.LogWarning("Total conversation turn timeout ({TimeoutMs}ms) exceeded during AI Provider communication", maxTotalTurnMs);
                    return new AICompletionResponse
                    {
                        IsSuccess = false,
                        ErrorMessage = "Thời gian xử lý yêu cầu AI đã vượt quá giới hạn tổng (Timeout).",
                        ExecutionDurationMs = sw.ElapsedMilliseconds,
                        AiCallCount = callCount
                    };
                }

                using var httpContent = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
                using var reqMsg = new HttpRequestMessage(HttpMethod.Post, $"{_options.BaseUrl.TrimEnd('/')}/chat/completions")
                {
                    Content = httpContent
                };
                reqMsg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromSeconds(_options.TimeoutSeconds > 0 ? _options.TimeoutSeconds : 30));

                HttpResponseMessage? resMsg = null;
                try
                {
                    resMsg = await client.SendAsync(reqMsg, cts.Token);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    _logger.LogInformation("AI request was canceled by caller via CancellationToken.");
                    return new AICompletionResponse
                    {
                        IsSuccess = false,
                        ErrorMessage = "Yêu cầu đã bị hủy bởi người dùng.",
                        ExecutionDurationMs = sw.ElapsedMilliseconds,
                        AiCallCount = callCount
                    };
                }
                catch (OperationCanceledException)
                {
                    _logger.LogWarning("AI Provider request timed out after {Timeout}s on attempt {Attempt}/{Max}", _options.TimeoutSeconds, attempt + 1, maxRetries + 1);
                    if (attempt < maxRetries && (sw.ElapsedMilliseconds + 500 * (attempt + 1) < maxTotalTurnMs))
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(500 * (attempt + 1)), cancellationToken);
                        continue;
                    }

                    return new AICompletionResponse
                    {
                        IsSuccess = false,
                        ErrorMessage = "Hệ thống AI phản hồi quá thời gian quy định (Timeout). Vui lòng thử lại với câu hỏi ngắn hơn.",
                        ExecutionDurationMs = sw.ElapsedMilliseconds,
                        AiCallCount = callCount
                    };
                }
                catch (Exception ex)
                {
                    if (attempt < maxRetries && (sw.ElapsedMilliseconds + 500 * (attempt + 1) < maxTotalTurnMs))
                    {
                        _logger.LogWarning(ex, "Transient network exception contacting AI Provider on attempt {Attempt}. Retrying...", attempt + 1);
                        await Task.Delay(TimeSpan.FromMilliseconds(500 * (attempt + 1)), cancellationToken);
                        continue;
                    }

                    _logger.LogError(ex, "Unexpected error communicating with AI Provider after {Attempts} attempts", callCount);
                    return new AICompletionResponse
                    {
                        IsSuccess = false,
                        ErrorMessage = "Không thể kết nối đến dịch vụ AI. Vui lòng thử lại sau ít phút.",
                        ExecutionDurationMs = sw.ElapsedMilliseconds,
                        AiCallCount = callCount
                    };
                }

                try
                {
                    int statusCode = (int)resMsg.StatusCode;

                    // Handle non-success HTTP status codes
                    if (!resMsg.IsSuccessStatusCode)
                    {
                        _logger.LogWarning("AI Provider returned non-success HTTP status code {StatusCode} on attempt {Attempt}/{Max}",
                            statusCode, attempt + 1, maxRetries + 1);

                        // Strictly DO NOT retry client configuration errors (401 Unauthorized, 403 Forbidden, 404 Not Found)
                        if (statusCode == 401 || statusCode == 403 || statusCode == 404)
                        {
                            string configMessage = statusCode switch
                            {
                                401 => "Dịch vụ AI không thể xác thực (API Key không hợp lệ hoặc đã hết hạn).",
                                403 => "Dịch vụ AI từ chối truy cập (Forbidden - Không có quyền sử dụng model này).",
                                404 => "Không tìm thấy tài nguyên AI (Model Not Found hoặc sai URL).",
                                _ => "Lỗi cấu hình dịch vụ AI."
                            };

                            return new AICompletionResponse
                            {
                                IsSuccess = false,
                                StatusCode = statusCode,
                                ErrorMessage = configMessage,
                                ExecutionDurationMs = sw.ElapsedMilliseconds,
                                AiCallCount = callCount
                            };
                        }

                        // Retry on Rate Limit (429) or transient server errors (500, 502, 503, 504)
                        bool isTransient = statusCode == 429 || statusCode == 500 || statusCode == 502 || statusCode == 503 || statusCode == 504;
                        if (isTransient && attempt < maxRetries)
                        {
                            TimeSpan retryDelay = GetRetryDelay(resMsg.Headers.RetryAfter, attempt);
                            if (sw.ElapsedMilliseconds + retryDelay.TotalMilliseconds < maxTotalTurnMs)
                            {
                                _logger.LogInformation("Retrying AI Provider request after {DelayMs}ms due to status code {StatusCode}", retryDelay.TotalMilliseconds, statusCode);
                                await Task.Delay(retryDelay, cancellationToken);
                                continue;
                            }
                        }

                        string friendlyMessage = statusCode switch
                        {
                            429 => "Hệ thống AI đang quá tải hoặc đạt giới hạn lượt gọi (Rate limit). Vui lòng thử lại sau ít phút.",
                            500 => "Máy chủ dịch vụ AI gặp sự cố nội bộ. Vui lòng thử lại sau.",
                            502 => "Máy chủ AI nhận được phản hồi không hợp lệ từ cổng kết nối. Vui lòng thử lại sau.",
                            503 => "Dịch vụ AI hiện đang tạm thời bảo trì hoặc không sẵn sàng. Vui lòng thử lại sau.",
                            504 => "Cổng kết nối AI quá thời gian chờ (Gateway Timeout). Vui lòng thử lại sau.",
                            _ => $"Dịch vụ AI phản hồi mã lỗi HTTP {statusCode}. Vui lòng thử lại sau."
                        };

                        return new AICompletionResponse
                        {
                            IsSuccess = false,
                            StatusCode = statusCode,
                            ErrorMessage = friendlyMessage,
                            ExecutionDurationMs = sw.ElapsedMilliseconds,
                            AiCallCount = callCount
                        };
                    }

                    // Parse successful response
                    var rawResponse = await resMsg.Content.ReadAsStringAsync(cts.Token);
                    using var doc = JsonDocument.Parse(rawResponse);
                    var root = doc.RootElement;
                    if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
                    {
                        return new AICompletionResponse
                        {
                            IsSuccess = false,
                            StatusCode = statusCode,
                            ErrorMessage = "Phản hồi từ AI Provider không hợp lệ (không có choices).",
                            ExecutionDurationMs = sw.ElapsedMilliseconds,
                            AiCallCount = callCount
                        };
                    }

                    var firstChoice = choices[0];
                    var messageElem = firstChoice.GetProperty("message");
                    string? content = messageElem.TryGetProperty("content", out var cElem) && cElem.ValueKind != JsonValueKind.Null
                        ? cElem.GetString()
                        : null;

                    string? finishReason = firstChoice.TryGetProperty("finish_reason", out var frElem)
                        ? frElem.GetString()
                        : null;

                    if (string.Equals(finishReason, "length", StringComparison.OrdinalIgnoreCase))
                    {
                        _logger.LogWarning("AI Provider response was truncated due to max_tokens limit (finish_reason = length).");
                        if (!string.IsNullOrWhiteSpace(content))
                        {
                            content = content.TrimEnd() + " ... (Phản hồi bị cắt ngắn do đạt giới hạn độ dài)";
                        }
                    }

                    List<AIToolCallDefinition>? toolCalls = null;
                    if (messageElem.TryGetProperty("tool_calls", out var tcElem) && tcElem.ValueKind == JsonValueKind.Array)
                    {
                        toolCalls = new List<AIToolCallDefinition>();
                        var validToolNames = new HashSet<string>(AIToolRegistry.GetToolNames(), StringComparer.OrdinalIgnoreCase);

                        foreach (var tc in tcElem.EnumerateArray())
                        {
                            var callId = tc.TryGetProperty("id", out var idElem) ? idElem.GetString() : null;
                            if (string.IsNullOrWhiteSpace(callId))
                            {
                                callId = $"call_{Guid.NewGuid():N}";
                            }

                            if (tc.TryGetProperty("function", out var fnElem))
                            {
                                var fnName = fnElem.TryGetProperty("name", out var nElem) ? nElem.GetString() ?? string.Empty : string.Empty;
                                var fnArgs = fnElem.TryGetProperty("arguments", out var aElem) ? aElem.GetString() ?? "{}" : "{}";

                                // Validate recognized tool name
                                if (!validToolNames.Contains(fnName))
                                {
                                    _logger.LogWarning("AI Provider returned unrecognized tool name: {ToolName}", fnName);
                                    continue;
                                }

                                // Validate JSON arguments structure. Strictly DO NOT execute tool with invalid JSON!
                                bool isValidJson = false;
                                try
                                {
                                    using var testDoc = JsonDocument.Parse(fnArgs);
                                    isValidJson = testDoc.RootElement.ValueKind == JsonValueKind.Object;
                                }
                                catch (JsonException)
                                {
                                    _logger.LogWarning("AI Provider returned malformed JSON arguments for tool {ToolName}. Skipping invalid tool execution.", fnName);
                                }

                                if (!isValidJson)
                                {
                                    _logger.LogWarning("Tool call {ToolName} rejected because arguments are not a valid JSON object.", fnName);
                                    continue;
                                }

                                toolCalls.Add(new AIToolCallDefinition
                                {
                                    Id = callId,
                                    Type = "function",
                                    Function = new AIFunctionCall
                                    {
                                        Name = fnName,
                                        Arguments = fnArgs
                                    }
                                });
                            }
                        }
                    }

                    return new AICompletionResponse
                    {
                        IsSuccess = true,
                        StatusCode = statusCode,
                        Content = content,
                        ToolCalls = toolCalls,
                        FinishReason = finishReason,
                        ExecutionDurationMs = sw.ElapsedMilliseconds,
                        AiCallCount = callCount
                    };
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to parse AI Provider JSON response");
                    return new AICompletionResponse
                    {
                        IsSuccess = false,
                        ErrorMessage = "Không thể phân tích phản hồi từ dịch vụ AI.",
                        ExecutionDurationMs = sw.ElapsedMilliseconds,
                        AiCallCount = callCount
                    };
                }
                finally
                {
                    resMsg?.Dispose();
                }
            }

            return new AICompletionResponse
            {
                IsSuccess = false,
                ErrorMessage = "Dịch vụ AI không thể hoàn thành yêu cầu sau nhiều lần thử lại.",
                ExecutionDurationMs = sw.ElapsedMilliseconds,
                AiCallCount = callCount
            };
        }

        private static TimeSpan GetRetryDelay(RetryConditionHeaderValue? retryAfter, int attempt)
        {
            if (retryAfter != null)
            {
                if (retryAfter.Delta.HasValue)
                {
                    var seconds = retryAfter.Delta.Value.TotalSeconds;
                    return TimeSpan.FromSeconds(Math.Clamp(seconds, 1.0, 10.0));
                }

                if (retryAfter.Date.HasValue)
                {
                    var diff = (retryAfter.Date.Value - DateTimeOffset.UtcNow).TotalSeconds;
                    return TimeSpan.FromSeconds(Math.Clamp(diff, 1.0, 10.0));
                }
            }

            // Exponential backoff with jitter: 1s, 2s, 4s...
            double baseMs = Math.Pow(2, attempt) * 1000;
            int jitter = Random.Shared.Next(100, 300);
            return TimeSpan.FromMilliseconds(Math.Min(baseMs + jitter, 10000));
        }
    }

    public static class HttpClientExtensions
    {
        public static void BaseUrlOrTimeout(this HttpClient client, AIServiceOptions options)
        {
            try
            {
                var timeout = TimeSpan.FromSeconds(options.TimeoutSeconds > 0 ? options.TimeoutSeconds + 5 : 35);
                if (client.Timeout != timeout)
                {
                    client.Timeout = timeout;
                }
            }
            catch (InvalidOperationException)
            {
                // HttpClient instance already initiated requests; cannot modify timeout on reused instance.
            }
        }
    }
}
