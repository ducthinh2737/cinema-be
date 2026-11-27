using System.Collections.Generic;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace CinemaBooking.API.Services.AI
{
    public class AIChatCompletionMessage
    {
        [JsonPropertyName("role")]
        public string Role { get; set; } = "user"; // "system", "user", "assistant", "tool"

        [JsonPropertyName("content")]
        public string? Content { get; set; }

        [JsonPropertyName("tool_call_id")]
        public string? ToolCallId { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("tool_calls")]
        public List<AIToolCallDefinition>? ToolCalls { get; set; }
    }

    public class AIToolCallDefinition
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [JsonPropertyName("type")]
        public string Type { get; set; } = "function";

        [JsonPropertyName("function")]
        public AIFunctionCall Function { get; set; } = new();
    }

    public class AIFunctionCall
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("arguments")]
        public string Arguments { get; set; } = "{}";
    }

    public class AIToolDefinition
    {
        [JsonPropertyName("type")]
        public string Type { get; set; } = "function";

        [JsonPropertyName("function")]
        public AIFunctionDefinition Function { get; set; } = new();
    }

    public class AIFunctionDefinition
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("description")]
        public string Description { get; set; } = string.Empty;

        [JsonPropertyName("parameters")]
        public object Parameters { get; set; } = new();
    }

    public class AICompletionRequest
    {
        public List<AIChatCompletionMessage> Messages { get; set; } = new();
        public List<AIToolDefinition>? Tools { get; set; }
        public string? ToolChoice { get; set; } = "auto";
        public double Temperature { get; set; } = 0.3;
        public int MaxTokens { get; set; } = 1200;
    }

    public class AICompletionResponse
    {
        public bool IsSuccess { get; set; }
        public string? Content { get; set; }
        public List<AIToolCallDefinition>? ToolCalls { get; set; }
        public string? FinishReason { get; set; }
        public string? ErrorMessage { get; set; }
        public int? StatusCode { get; set; }
        public long ExecutionDurationMs { get; set; }
        public int AiCallCount { get; set; } = 1;
    }

    /// <summary>
    /// Pluggable AI Provider contract for LLM communication.
    /// Supports OpenAI, Azure OpenAI, Groq, Ollama, DeepSeek, or Mock.
    /// </summary>
    public interface IAIProvider
    {
        string ProviderName { get; }
        Task<AICompletionResponse> CompleteChatAsync(AICompletionRequest request, CancellationToken cancellationToken = default);
    }
}
