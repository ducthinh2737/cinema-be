using System;
using System.Collections.Generic;
using CinemaBooking.API.Models.Users;

namespace CinemaBooking.API.Models.AIChat
{
    public class AIChatSession
    {
        public int SessionId { get; set; }
        public string SessionCode { get; set; } = Guid.NewGuid().ToString("N");
        public int? UserId { get; set; }
        public User? User { get; set; }
        public string? GuestTokenHash { get; set; }
        public string? Title { get; set; }
        public bool IsActive { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public string? StateJson { get; set; }

        public ICollection<AIChatMessage> Messages { get; set; } = new List<AIChatMessage>();
        public ICollection<AIChatToolLog> ToolLogs { get; set; } = new List<AIChatToolLog>();
    }
}
