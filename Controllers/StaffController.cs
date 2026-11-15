using System;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using CinemaBooking.API.DTOs.Staff;
using CinemaBooking.API.Services.Interfaces;

namespace CinemaBooking.API.Controllers
{
    [Authorize(Roles = "Admin,Staff")]
    [ApiController]
    [Route("api/[controller]")]
    public class StaffController : ControllerBase
    {
        private readonly IStaffService _staffService;

        public StaffController(IStaffService staffService)
        {
            _staffService = staffService;
        }

        private int? GetUserId()
        {
            var idString = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (int.TryParse(idString, out int id))
            {
                return id;
            }
            return null;
        }

        /// <summary>
        /// Lấy thông tin ca làm việc hiện tại của nhân viên đang đăng nhập.
        /// </summary>
        [HttpGet("shift/current")]
        public async Task<IActionResult> GetCurrentShift(CancellationToken ct)
        {
            var userId = GetUserId();
            if (userId == null) return Unauthorized(ApiResponse.Fail<object>("Vui lòng đăng nhập tài khoản nhân viên."));

            var result = await _staffService.GetCurrentShiftAsync(userId.Value, ct);
            return Ok(result);
        }

        /// <summary>
        /// Bắt đầu ca trực tại quầy bán vé.
        /// </summary>
        [HttpPost("shift/start")]
        public async Task<IActionResult> StartShift([FromBody] StaffShiftStartDto dto, CancellationToken ct)
        {
            var userId = GetUserId();
            if (userId == null) return Unauthorized(ApiResponse.Fail<object>("Vui lòng đăng nhập tài khoản nhân viên."));

            var result = await _staffService.StartShiftAsync(userId.Value, dto, ct);
            if (!result.IsSuccess) return BadRequest(result);
            return Ok(result);
        }

        /// <summary>
        /// Kết thúc ca trực, chốt doanh thu và giao ban.
        /// </summary>
        [HttpPost("shift/end")]
        public async Task<IActionResult> EndShift([FromBody] StaffShiftEndDto dto, CancellationToken ct)
        {
            var userId = GetUserId();
            if (userId == null) return Unauthorized(ApiResponse.Fail<object>("Vui lòng đăng nhập tài khoản nhân viên."));

            var result = await _staffService.EndShiftAsync(userId.Value, dto, ct);
            if (!result.IsSuccess) return BadRequest(result);
            return Ok(result);
        }

        /// <summary>
        /// Xem lịch sử các ca trực.
        /// </summary>
        [HttpGet("shift/history")]
        public async Task<IActionResult> GetShiftHistory([FromQuery] int? cinemaId, CancellationToken ct)
        {
            var result = await _staffService.GetShiftHistoryAsync(cinemaId, ct);
            return Ok(result);
        }

        /// <summary>
        /// Bán vé và bắp nước tại quầy POS.
        /// </summary>
        [HttpPost("pos/create-order")]
        public async Task<IActionResult> CreatePosOrder([FromBody] StaffPosOrderDto dto, CancellationToken ct)
        {
            var userId = GetUserId();
            if (userId == null) return Unauthorized(ApiResponse.Fail<object>("Vui lòng đăng nhập tài khoản nhân viên."));

            var result = await _staffService.CreatePosOrderAsync(userId.Value, dto, ct);
            if (!result.IsSuccess) return BadRequest(result);
            return Ok(result);
        }

        /// <summary>
        /// Lấy dữ liệu in hóa đơn / vé nhiệt 80mm cho đơn hàng.
        /// </summary>
        [HttpGet("tickets/print/{*codeOrId}")]
        public async Task<IActionResult> GetTicketPrintPayload(string codeOrId, CancellationToken ct)
        {
            var result = await _staffService.GetTicketPrintPayloadAsync(codeOrId, isReprint: false, null, ct);
            if (!result.IsSuccess) return NotFound(result);
            return Ok(result);
        }

        /// <summary>
        /// In lại vé cho khách khi vé bị rách, mất (kèm lý do và watermark REPRINT).
        /// </summary>
        [HttpPost("tickets/reprint/{*codeOrId}")]
        public async Task<IActionResult> ReprintTicket(string codeOrId, [FromBody] StaffReprintTicketDto? dto, CancellationToken ct)
        {
            var result = await _staffService.GetTicketPrintPayloadAsync(codeOrId, isReprint: true, dto?.Reason, ct);
            if (!result.IsSuccess) return NotFound(result);
            return Ok(result);
        }

        /// <summary>
        /// Xử lý sự cố phòng chiếu: đổi ghế cho khách sang ghế trống khác cùng phòng.
        /// </summary>
        [HttpPost("tickets/change-seat")]
        public async Task<IActionResult> ChangeSeat([FromBody] StaffChangeSeatDto dto, CancellationToken ct)
        {
            var userId = GetUserId();
            if (userId == null) return Unauthorized(ApiResponse.Fail<object>("Vui lòng đăng nhập tài khoản nhân viên."));

            var result = await _staffService.ChangeSeatAsync(userId.Value, dto, ct);
            if (!result.IsSuccess) return BadRequest(result);
            return Ok(result);
        }

        /// <summary>
        /// Xác nhận đã giao bắp nước combo cho khách.
        /// </summary>
        [HttpPost("tickets/deliver-combos/{*codeOrId}")]
        public async Task<IActionResult> DeliverCombos(string codeOrId, CancellationToken ct)
        {
            var result = await _staffService.DeliverCombosAsync(codeOrId, ct);
            if (!result.IsSuccess) return BadRequest(result);
            return Ok(result);
        }
    }
}
