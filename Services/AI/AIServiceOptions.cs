namespace CinemaBooking.API.Services.AI
{
    public class AIServiceOptions
    {
        public const string SectionName = "AIService";

        /// <summary>
        /// Provider type: "OpenAI", "Groq", "Mock", etc.
        /// </summary>
        public string Provider { get; set; } = "OpenAI";

        public string ApiKey { get; set; } = string.Empty;

        public string BaseUrl { get; set; } = "https://api.openai.com/v1";

        public string Model { get; set; } = "gpt-4o-mini";

        public double Temperature { get; set; } = 0.3;

        public int MaxTokens { get; set; } = 1200;

        public int TimeoutSeconds { get; set; } = 30;

        public int TotalConversationTimeoutSeconds { get; set; } = 90;

        public int MaxToolRounds { get; set; } = 4;

        public int MaxTotalToolCalls { get; set; } = 6;

        public int RateLimitPerMinute { get; set; } = 30;

        public int RetryCount { get; set; } = 2;
    }
}
