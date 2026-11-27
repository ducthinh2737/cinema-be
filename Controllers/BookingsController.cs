using System;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using CinemaBooking.API.DTOs.Bookings;
using CinemaBooking.API.Services.Interfaces;
using CinemaBooking.API.Services.Implementations;

using Microsoft.AspNetCore.RateLimiting;
using CinemaBooking.API.Domain.Exceptions;

namespace CinemaBooking.API.Controllers
{
    [Authorize]
    [ApiController]
    [Route("api/[controller]")]
    public class BookingsController : ControllerBase
    {
        private readonly IBookingService _bookingService;
        private readonly ISeatHoldPolicyService _seatHoldPolicyService;
        private readonly IConfiguration _configuration;

        public BookingsController(
            IBookingService bookingService,
            ISeatHoldPolicyService seatHoldPolicyService,
            IConfiguration configuration)
        {
            _bookingService = bookingService;
            _seatHoldPolicyService = seatHoldPolicyService;
            _configuration = configuration;
        }

        [AllowAnonymous]
        [HttpGet("config")]
        public IActionResult GetBookingConfig()
        {
            var maxTickets = _configuration.GetValue<int>("SeatHoldPolicy:MaxSeatsPerBooking",
                _configuration.GetValue<int>("BookingSettings:MaxTicketsPerOrder", 8));
            var holdDuration = _configuration.GetValue<int>("SeatHoldPolicy:HoldDurationMinutes", 10);

            return Ok(ApiResponse.Success(new
            {
                MaxTicketsPerOrder = maxTickets,
                HoldDurationMinutes = holdDuration,
                Message = $"Số lượng vé tối đa trong một đơn hàng là {maxTickets}. Vui lòng chia thành nhiều đơn hoặc liên hệ rạp để mua vé số lượng lớn."
            }));
        }

        [HttpGet("hold-restriction")]
        public async Task<IActionResult> GetHoldRestriction()
        {
            var userId = GetUserId();
            if (userId == null) return Unauthorized(ApiResponse.Fail<object>("Unauthorized access."));

            var restriction = await _seatHoldPolicyService.GetRestrictionAsync(userId.Value);
            return Ok(ApiResponse.Success(restriction));
        }

        [EnableRateLimiting("BookingCreatePolicy")]
        [HttpPost("create")]
        public async Task<IActionResult> CreateBooking([FromBody] BookingCreateDto createDto)
        {
            var userId = GetUserId();
            if (userId == null) return Unauthorized(ApiResponse.Fail<object>("Unauthorized access."));

            try
            {
                var result = await _bookingService.CreateBookingAsync(userId.Value, createDto);
                if (!result.IsSuccess)
                {
                    return BadRequest(result);
                }
                return CreatedAtAction(nameof(GetBookingById), new { id = result.Data.BookingId }, result);
            }
            catch (SeatHoldPolicyException ex)
            {
                return BadRequest(ApiResponse.Fail<object>(
                    ex.Message,
                    errorCode: ex.ErrorCode,
                    restrictedUntil: ex.RestrictedUntil,
                    retryAfterSeconds: ex.RetryAfterSeconds,
                    pendingBookingId: ex.PendingBookingId,
                    pendingBookingCode: ex.PendingBookingCode
                ));
            }
        }

        [HttpPost("{id:int}/apply-discount")]
        public async Task<IActionResult> ApplyDiscount(int id, [FromBody] BookingApplyDiscountDto dto)
        {
            var result = await _bookingService.ApplyDiscountAsync(id, dto.PromoCode, dto.PointsToRedeem);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        [HttpPost("confirm")]
        public async Task<IActionResult> ConfirmBooking([FromBody] BookingConfirmDto confirmDto)
        {
            var userId = GetUserId();
            var isAdminOrStaff = User.IsInRole("Admin") || User.IsInRole("Staff");
            var result = await _bookingService.ConfirmBookingAsync(confirmDto, isAdminOrStaff ? null : userId, isAdminOrStaff);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        [HttpPost("cancel")]
        public async Task<IActionResult> CancelBooking([FromBody] BookingCancelDto cancelDto)
        {
            var userId = GetUserId();
            var isAdminOrStaff = User.IsInRole("Admin") || User.IsInRole("Staff");
            var result = await _bookingService.CancelBookingAsync(cancelDto.BookingId, isAdminOrStaff ? null : userId, cancelDto.Reason);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        [HttpPost("revert-to-hold")]
        public async Task<IActionResult> RevertBookingToHold([FromBody] BookingRevertHoldDto dto)
        {
            var userId = GetUserId();
            var isAdminOrStaff = User.IsInRole("Admin") || User.IsInRole("Staff");
            var result = await _bookingService.RevertBookingToHoldAsync(dto.BookingId, dto.SessionId, isAdminOrStaff ? null : userId);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        [Authorize(Roles = "Admin")]
        [HttpGet]
        public async Task<IActionResult> GetAllBookings()
        {
            var result = await _bookingService.GetAllBookingsAsync();
            return Ok(result);
        }

        [HttpGet("my-bookings")]
        public async Task<IActionResult> GetMyBookings()
        {
            var userId = GetUserId();
            if (userId == null) return Unauthorized(ApiResponse.Fail<object>("Unauthorized access."));

            var result = await _bookingService.GetUserBookingsAsync(userId.Value);
            return Ok(result);
        }


        [HttpGet("{id:int}")]
        public async Task<IActionResult> GetBookingById(int id)
        {
            var result = await _bookingService.GetBookingByIdAsync(id);
            if (!result.IsSuccess)
            {
                return NotFound(result);
            }

            var userId = GetUserId();
            var role = User.FindFirstValue(ClaimTypes.Role);
            if (result.Data.UserId != userId && role != "Admin" && role != "Staff")
            {
                return Forbid();
            }

            return Ok(result);
        }

        [Authorize(Roles = "Admin,Staff")]
        [HttpPost("{id:int}/checkin")]
        public async Task<IActionResult> CheckInBooking(int id)
        {
            var result = await _bookingService.CheckInBookingAsync(id);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Verifies ticket details by ID or booking code for staff QR scanner.
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpGet("verify/{*codeOrId}")]
        public async Task<IActionResult> VerifyTicket(string codeOrId)
        {
            try
            {
                var result = await _bookingService.VerifyBookingByCodeAsync(codeOrId);
                return Ok(result);
            }
            catch (Exception ex)
            {
                return BadRequest(new { Message = ex.Message });
            }
        }

        /// <summary>
        /// Checks in a ticket by ID or booking code.
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpPost("checkin-code/{*codeOrId}")]
        public async Task<IActionResult> CheckInByCode(string codeOrId)
        {
            try
            {
                var result = await _bookingService.CheckInByCodeAsync(codeOrId);
                return Ok(result);
            }
            catch (Exception ex)
            {
                return BadRequest(new { Message = ex.Message });
            }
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
    }
}
