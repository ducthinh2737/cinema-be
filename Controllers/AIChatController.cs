using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Logging;
using CinemaBooking.API.DTOs.AIChat;
using CinemaBooking.API.Services.AI;
using CinemaBooking.API.Services.Interfaces;

namespace CinemaBooking.API.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class AIChatController : ControllerBase
    {
        private readonly IAIChatService _chatService;
        private readonly ICurrentUserService _currentUserService;
        private readonly IAIKnowledgeService _knowledgeService;
        private readonly ILogger<AIChatController> _logger;

        public AIChatController(
            IAIChatService chatService,
            ICurrentUserService currentUserService,
            IAIKnowledgeService knowledgeService,
            ILogger<AIChatController> logger)
        {
            _chatService = chatService;
            _currentUserService = currentUserService;
            _knowledgeService = knowledgeService;
            _logger = logger;
        }

        private int? GetCurrentUserId()
        {
            // Security: Strictly verify authenticated identity via valid JWT
            if (User?.Identity?.IsAuthenticated != true)
            {
                return null;
            }

            var subClaim = User.FindFirstValue(ClaimTypes.NameIdentifier)
                           ?? User.FindFirstValue("id")
                           ?? User.FindFirstValue("UserId");

            if (int.TryParse(subClaim, out var id) && id > 0)
            {
                return id;
            }

            if (int.TryParse(_currentUserService.UserId, out var svcId) && svcId > 0)
            {
                return svcId;
            }

            return null;
        }

        private string? GetGuestToken()
        {
            // Security: Only read GuestToken from X-Guest-Token HTTP header. Query string is strictly forbidden.
            if (Request.Headers.TryGetValue("X-Guest-Token", out var headerVal) && !string.IsNullOrWhiteSpace(headerVal))
            {
                return headerVal.ToString().Trim();
            }

            return null;
        }

        [HttpPost("sessions")]
        public async Task<IActionResult> GetOrCreateSession([FromQuery] string? sessionCode, CancellationToken cancellationToken)
        {
            if (!string.IsNullOrWhiteSpace(sessionCode) && sessionCode.Length > 64)
            {
                return BadRequest(ApiResponse.Fail<AIChatSessionDto>("Mã phiên trò chuyện không hợp lệ hoặc vượt quá độ dài quy định (tối đa 64 ký tự)."));
            }

            var guestToken = GetGuestToken();
            if (!string.IsNullOrWhiteSpace(guestToken) && guestToken.Length > 128)
            {
                return BadRequest(ApiResponse.Fail<AIChatSessionDto>("Guest token không hợp lệ hoặc vượt quá độ dài quy định (tối đa 128 ký tự)."));
            }

            var userId = GetCurrentUserId();

            try
            {
                var session = await _chatService.GetOrCreateSessionAsync(sessionCode, guestToken, userId, cancellationToken);
                return Ok(ApiResponse.Success(session, "Khởi tạo phiên hội thoại thành công."));
            }
            catch (UnauthorizedAccessException ex)
            {
                return StatusCode(403, ApiResponse.Fail<AIChatSessionDto>(ex.Message));
            }
        }

        [HttpGet("sessions")]
        public async Task<IActionResult> GetUserSessions(CancellationToken cancellationToken)
        {
            var userId = GetCurrentUserId();
            if (!userId.HasValue)
            {
                return Ok(ApiResponse.Success(Array.Empty<AIChatSessionDto>(), "Khách vãng lai không có lịch sử phiên lưu trữ."));
            }

            var sessions = await _chatService.GetUserSessionsAsync(userId.Value, cancellationToken);
            return Ok(ApiResponse.Success(sessions, "Lấy danh sách phiên hội thoại thành công."));
        }

        [HttpGet("sessions/{sessionCode}/messages")]
        public async Task<IActionResult> GetSessionMessages(string sessionCode, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(sessionCode) || sessionCode.Length > 64)
            {
                return BadRequest(ApiResponse.Fail<List<AIChatMessageDto>>("Mã phiên trò chuyện không hợp lệ hoặc vượt quá độ dài quy định."));
            }

            var guestToken = GetGuestToken();
            if (!string.IsNullOrWhiteSpace(guestToken) && guestToken.Length > 128)
            {
                return BadRequest(ApiResponse.Fail<List<AIChatMessageDto>>("Guest token không hợp lệ hoặc vượt quá độ dài quy định."));
            }

            var userId = GetCurrentUserId();

            try
            {
                var messages = await _chatService.GetSessionMessagesAsync(sessionCode, guestToken, userId, cancellationToken);
                return Ok(ApiResponse.Success(messages, "Lấy lịch sử tin nhắn thành công."));
            }
            catch (UnauthorizedAccessException ex)
            {
                return StatusCode(403, ApiResponse.Fail<List<AIChatMessageDto>>(ex.Message));
            }
        }

        [HttpDelete("sessions/{sessionCode}")]
        public async Task<IActionResult> DeleteSession(string sessionCode, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(sessionCode) || sessionCode.Length > 64)
            {
                return BadRequest(ApiResponse.Fail<bool>("Mã phiên trò chuyện không hợp lệ hoặc vượt quá độ dài quy định."));
            }

            var guestToken = GetGuestToken();
            if (!string.IsNullOrWhiteSpace(guestToken) && guestToken.Length > 128)
            {
                return BadRequest(ApiResponse.Fail<bool>("Guest token không hợp lệ hoặc vượt quá độ dài quy định."));
            }

            var userId = GetCurrentUserId();

            try
            {
                var success = await _chatService.DeleteSessionAsync(sessionCode, guestToken, userId, cancellationToken);
                if (!success)
                {
                    return NotFound(ApiResponse.Fail<bool>("Không tìm thấy phiên trò chuyện cần xóa."));
                }
                return Ok(ApiResponse.Success(true, "Đã xóa phiên trò chuyện thành công."));
            }
            catch (UnauthorizedAccessException ex)
            {
                return StatusCode(403, ApiResponse.Fail<bool>(ex.Message));
            }
        }

        [HttpDelete("sessions")]
        public async Task<IActionResult> DeleteAllUserSessions(CancellationToken cancellationToken)
        {
            var userId = GetCurrentUserId();
            if (!userId.HasValue)
            {
                return Unauthorized(ApiResponse.Fail<bool>("Vui lòng đăng nhập để thực hiện thao tác này."));
            }

            try
            {
                var count = await _chatService.DeleteAllUserSessionsAsync(userId.Value, cancellationToken);
                return Ok(ApiResponse.Success(true, $"Đã xóa {count} phiên trò chuyện thành công."));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Lỗi khi xóa toàn bộ phiên trò chuyện của người dùng {UserId}", userId.Value);
                return StatusCode(500, ApiResponse.Fail<bool>("Đã xảy ra lỗi khi xóa các phiên trò chuyện."));
            }
        }

        [EnableRateLimiting("AIChatPolicy")]
        [HttpPost("messages")]
        public async Task<IActionResult> SendMessage([FromBody] AIChatRequestDto request, CancellationToken cancellationToken)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Message))
            {
                return BadRequest(ApiResponse.Fail<AIChatResponseDto>("Nội dung câu hỏi không được để trống."));
            }

            if (request.Message.Length > 1000)
            {
                return BadRequest(ApiResponse.Fail<AIChatResponseDto>("Nội dung câu hỏi quá dài (tối đa 1000 ký tự)."));
            }

            if (!string.IsNullOrWhiteSpace(request.SessionCode) && request.SessionCode.Length > 64)
            {
                return BadRequest(ApiResponse.Fail<AIChatResponseDto>("Mã phiên trò chuyện không hợp lệ hoặc vượt quá độ dài quy định (tối đa 64 ký tự)."));
            }

            var guestToken = !string.IsNullOrWhiteSpace(request.GuestToken)
                ? request.GuestToken
                : GetGuestToken();

            if (!string.IsNullOrWhiteSpace(guestToken) && guestToken.Length > 128)
            {
                return BadRequest(ApiResponse.Fail<AIChatResponseDto>("Guest token không hợp lệ hoặc vượt quá độ dài quy định (tối đa 128 ký tự)."));
            }

            request.GuestToken = guestToken;
            var userId = GetCurrentUserId();

            try
            {
                var response = await _chatService.SendMessageAsync(request, userId, cancellationToken);
                return Ok(ApiResponse.Success(response, "Xử lý tin nhắn thành công."));
            }
            catch (UnauthorizedAccessException ex)
            {
                return StatusCode(403, ApiResponse.Fail<AIChatResponseDto>(ex.Message));
            }
        }

        [HttpGet("knowledge")]
        public async Task<IActionResult> GetKnowledgeArticles([FromQuery] string? query, CancellationToken cancellationToken)
        {
            if (!string.IsNullOrWhiteSpace(query) && query.Length > 100)
            {
                query = query.Substring(0, 100);
            }

            var articles = string.IsNullOrWhiteSpace(query)
                ? await _knowledgeService.GetAllActiveArticlesAsync(cancellationToken)
                : await _knowledgeService.SearchArticlesAsync(query, cancellationToken);

            // Limit returned articles and expose only safe, public fields
            var publicArticles = articles.Take(6).Select(a => new
            {
                category = a.Category,
                title = a.Title,
                content = a.Content
            }).ToList();

            return Ok(ApiResponse.Success(publicArticles, "Lấy danh mục chính sách rạp thành công."));
        }
    }
}
