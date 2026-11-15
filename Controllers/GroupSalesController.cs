using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using CinemaBooking.API.Data;
using CinemaBooking.API.DTOs.Common;
using CinemaBooking.API.DTOs.GroupSales;
using CinemaBooking.API.Services.Interfaces;

namespace CinemaBooking.API.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class GroupSalesController : ControllerBase
    {
        private readonly IGroupBookingService _groupBookingService;
        private readonly CinemaDbContext _context;
        private readonly IPaymentService _paymentService;

        public GroupSalesController(
            IGroupBookingService groupBookingService,
            CinemaDbContext context,
            IPaymentService paymentService)
        {
            _groupBookingService = groupBookingService;
            _context = context;
            _paymentService = paymentService;
        }

        #region Public & Customer Endpoints

        /// <summary>
        /// Public: Get group booking system policy configurations
        /// </summary>
        [AllowAnonymous]
        [HttpGet("config")]
        [HttpGet("admin/settings")]
        public async Task<IActionResult> GetConfig(CancellationToken ct)
        {
            var result = await _groupBookingService.GetSettingsAsync(ct);
            return Ok(result);
        }

        /// <summary>
        /// Public: Submit a group booking inquiry from website
        /// </summary>
        [AllowAnonymous]
        [HttpPost("inquiry")]
        public async Task<IActionResult> CreateInquiry([FromBody] GroupSaleInquiryDto dto, CancellationToken ct)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ApiResponse.Fail<object>("Thông tin yêu cầu không hợp lệ."));
            }

            var userId = GetCurrentUserId();
            var result = await _groupBookingService.CreateInquiryAsync(dto, userId, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }

            return CreatedAtAction(nameof(GetInquiryByIdPublic), new { id = result.Data.Id }, result);
        }

        /// <summary>
        /// Public: Track inquiry status using RequestCode + Phone or Email
        /// </summary>
        [AllowAnonymous]
        [HttpGet("track")]
        [HttpGet("status")]
        public async Task<IActionResult> TrackInquiry(
            [FromQuery] string? requestCode,
            [FromQuery] string? code,
            [FromQuery] string? contact,
            [FromQuery] string? phone,
            [FromQuery] string? phoneOrEmail,
            CancellationToken ct)
        {
            var targetCode = !string.IsNullOrWhiteSpace(requestCode) ? requestCode : (code ?? string.Empty);
            var targetContact = !string.IsNullOrWhiteSpace(contact) ? contact : (!string.IsNullOrWhiteSpace(phone) ? phone : (phoneOrEmail ?? string.Empty));
            var result = await _groupBookingService.TrackInquiryPublicAsync(targetCode, targetContact, ct);
            if (!result.IsSuccess)
            {
                return NotFound(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Customer: Get inquiries submitted by current authenticated user
        /// </summary>
        [Authorize]
        [HttpGet("my-inquiries")]
        [HttpGet("my-requests")]
        public async Task<IActionResult> GetMyInquiries(CancellationToken ct)
        {
            var userId = GetCurrentUserId();
            if (userId == null) return Unauthorized(ApiResponse.Fail<object>("Vui lòng đăng nhập."));

            var result = await _groupBookingService.GetUserInquiriesAsync(userId.Value, ct);
            return Ok(result);
        }

        /// <summary>
        /// Customer or Public with Contact: Get single inquiry by ID
        /// </summary>
        [AllowAnonymous]
        [HttpGet("public/{id:int}")]
        public async Task<IActionResult> GetInquiryByIdPublic(
            int id,
            [FromQuery] string? contact,
            CancellationToken ct)
        {
            var userId = GetCurrentUserId();
            var isAdminOrStaff = User.IsInRole("Admin");

            var result = await _groupBookingService.GetInquiryByIdAsync(id, userId, isAdminOrStaff, ct);
            if (!result.IsSuccess)
            {
                return NotFound(result);
            }

            // If public customer without auth, verify contact
            if (!isAdminOrStaff && !userId.HasValue)
            {
                if (string.IsNullOrWhiteSpace(contact))
                {
                    return Forbid();
                }
                var clean = contact.Trim().ToLower();
                if (result.Data.PhoneNumber != clean && result.Data.Email?.ToLower() != clean)
                {
                    return Forbid();
                }
            }

            return Ok(result);
        }

        /// <summary>
        /// Customer: Accept or reject quotation
        /// </summary>
        [AllowAnonymous]
        [HttpPost("{id:int}/customer-confirm")]
        [HttpPost("{id:int}/confirm")]
        public async Task<IActionResult> CustomerConfirmQuotation(
            int id,
            [FromBody] GroupBookingCustomerConfirmDto dto,
            [FromQuery] string? contact,
            CancellationToken ct)
        {
            var userId = GetCurrentUserId();
            var result = await _groupBookingService.CustomerConfirmQuotationAsync(id, dto, userId, contact, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Customer / Public: Request cancellation & refund according to 1-hour deposit policy
        /// </summary>
        [AllowAnonymous]
        [HttpPost("{id:int}/request-refund")]
        [HttpPost("{id:int}/cancel-request")]
        public async Task<IActionResult> CustomerRequestRefund(
            int id,
            [FromBody] GroupBookingCancelRefundRequestDto dto,
            [FromQuery] string? contact,
            CancellationToken ct)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ApiResponse.Fail<object>("Vui lòng nhập lý do hủy đơn."));
            }

            var userId = GetCurrentUserId();
            var isAdminOrStaff = User.IsInRole("Admin") || User.IsInRole("Staff");
            var result = await _groupBookingService.RequestCancellationRefundAsync(id, dto, userId, contact, isAdminOrStaff, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Customer or Admin: Generate VietQR bank transfer payment payload
        /// </summary>
        [AllowAnonymous]
        [HttpPost("{id:int}/vietqr/create")]
        [HttpPost("admin/{id:int}/payments/vietqr")]
        public async Task<IActionResult> CreateVietQRPayment(
            int id,
            [FromQuery] string? paymentType,
            [FromQuery] decimal? amount,
            CancellationToken ct)
        {
            var userId = GetCurrentUserId();
            var pType = string.IsNullOrWhiteSpace(paymentType) ? "Deposit" : paymentType;
            var result = await _groupBookingService.CreateVietQRPaymentAsync(id, pType, amount, userId, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Customer / Public: Request showtime reschedule for group booking
        /// </summary>
        [AllowAnonymous]
        [HttpPost("{id:int}/reschedule/request")]
        public async Task<IActionResult> RequestReschedule(
            int id,
            [FromBody] GroupBookingRequestRescheduleDto dto,
            [FromQuery] string? contact,
            CancellationToken ct)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ApiResponse.Fail<object>("Thông tin yêu cầu đổi lịch không hợp lệ."));
            }

            var userId = GetCurrentUserId();
            var isAdminOrStaff = User.IsInRole("Admin") || User.IsInRole("Staff");
            var result = await _groupBookingService.RequestRescheduleAsync(id, dto, userId, contact, isAdminOrStaff, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Customer / Public: Cancel pending showtime reschedule request
        /// </summary>
        [AllowAnonymous]
        [HttpPost("{id:int}/reschedule/cancel")]
        public async Task<IActionResult> CancelReschedule(
            int id,
            [FromQuery] string? contact,
            CancellationToken ct)
        {
            var userId = GetCurrentUserId();
            var isAdminOrStaff = User.IsInRole("Admin") || User.IsInRole("Staff");
            var result = await _groupBookingService.CancelRescheduleRequestAsync(id, userId, contact, isAdminOrStaff, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        #endregion

        #region Admin & Staff Management Endpoints

        /// <summary>
        /// Admin: Get paginated list of inquiries with filters and metrics
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpGet("admin")]
        public async Task<IActionResult> GetInquiriesAdmin(
            [FromQuery] string? status,
            [FromQuery] string? paymentStatus,
            [FromQuery] string? approvalStatus,
            [FromQuery] bool? isPrivateScreening,
            [FromQuery] int? cinemaId,
            [FromQuery] string? search,
            [FromQuery] DateTime? fromDate,
            [FromQuery] DateTime? toDate,
            [FromQuery] int? assignedStaffId,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 20,
            CancellationToken ct = default)
        {
            var result = await _groupBookingService.GetInquiriesAdminAsync(
                status,
                paymentStatus,
                cinemaId,
                search,
                fromDate,
                toDate,
                assignedStaffId,
                approvalStatus,
                isPrivateScreening,
                page,
                pageSize,
                ct);

            return Ok(result);
        }

        /// <summary>
        /// Admin: Get overall statistics and revenue reports
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpGet("admin/stats")]
        public async Task<IActionResult> GetStats(
            [FromQuery] DateTime? fromDate,
            [FromQuery] DateTime? toDate,
            [FromQuery] int? cinemaId,
            CancellationToken ct = default)
        {
            var result = await _groupBookingService.GetStatsAsync(fromDate, toDate, cinemaId, ct);
            return Ok(result);
        }

        /// <summary>
        /// Admin: Get single inquiry by ID with full details
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpGet("admin/{id:int}")]
        public async Task<IActionResult> GetInquiryById(int id, CancellationToken ct)
        {
            var result = await _groupBookingService.GetInquiryByIdAsync(id, null, true, ct);
            if (!result.IsSuccess)
            {
                return NotFound(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Admin: Assign staff to handle inquiry
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpPut("admin/{id:int}/assign")]
        public async Task<IActionResult> AssignStaff(
            int id,
            [FromBody] AssignStaffInputDto dto,
            CancellationToken ct)
        {
            var currentUserId = GetCurrentUserId() ?? 1;
            var result = await _groupBookingService.AssignStaffAsync(id, dto.StaffId, currentUserId, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Admin: Submit formal quotation with backend price calculations
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpPost("admin/{id:int}/quote")]
        public async Task<IActionResult> SubmitQuotation(
            int id,
            [FromBody] GroupBookingQuoteRequestDto dto,
            CancellationToken ct)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ApiResponse.Fail<object>("Dữ liệu báo giá không hợp lệ."));
            }

            var currentUserId = GetCurrentUserId() ?? 1;
            var result = await _groupBookingService.SubmitQuotationAsync(id, dto, currentUserId, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Admin / Manager: Approve or reject quotation exceeding discount threshold
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpPost("admin/{id:int}/approve-quote")]
        [HttpPost("admin/{id:int}/approve")]
        public async Task<IActionResult> ApproveQuotation(
            int id,
            [FromBody] GroupBookingQuoteApprovalDto dto,
            CancellationToken ct)
        {
            var currentUserId = GetCurrentUserId() ?? 1;
            var result = await _groupBookingService.ApproveQuotationAsync(id, dto, currentUserId, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Admin: Allocate showtime and specific seats for group
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpPost("admin/{id:int}/allocate-seats")]
        public async Task<IActionResult> AllocateSeats(
            int id,
            [FromBody] GroupBookingSeatAllocationDto dto,
            CancellationToken ct)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ApiResponse.Fail<object>("Dữ liệu bố trí ghế không hợp lệ."));
            }

            var currentUserId = GetCurrentUserId() ?? 1;
            var result = await _groupBookingService.AllocateSeatsAsync(id, dto, currentUserId, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Admin: Confirm received payment and auto-generate tickets if criteria met
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpPost("admin/{id:int}/confirm-payment")]
        [HttpPost("admin/{id:int}/payments/record")]
        public async Task<IActionResult> ConfirmPayment(
            int id,
            [FromBody] ConfirmPaymentInputDto dto,
            CancellationToken ct)
        {
            var currentUserId = GetCurrentUserId() ?? 1;
            var result = await _groupBookingService.ConfirmPaymentAsync(id, dto.PaymentId, dto.TransactionReference, currentUserId, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Admin: Simulate SePay Webhook incoming transfer for auto confirmation without entering reference code
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpPost("admin/{id:int}/simulate-sepay-webhook")]
        public async Task<IActionResult> SimulateSePayWebhook(
            int id,
            [FromQuery] decimal? amount = null,
            CancellationToken ct = default)
        {
            var inquiry = await _context.GroupSaleRequests.FindAsync(new object[] { id }, ct);
            if (inquiry == null)
            {
                return NotFound(ApiResponse.Fail<object>("Không tìm thấy yêu cầu vé đoàn."));
            }

            var defaultAmount = (inquiry.PaidAmount > 0 && inquiry.RemainingAmount.HasValue && inquiry.RemainingAmount.Value > 0)
                ? inquiry.RemainingAmount.Value
                : (inquiry.DepositAmount ?? Math.Round((inquiry.TotalAmount ?? 0) * 0.3m, 0));
            var transferAmount = amount ?? defaultAmount;
            if (transferAmount <= 0)
            {
                transferAmount = inquiry.TotalAmount ?? 100000;
            }

            var sepayDto = new SePayWebhookDto
            {
                Id = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Gateway = "MBBank",
                TransactionDate = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                AccountNumber = "0382300380",
                Content = inquiry.RequestCode.Replace("-", ""),
                TransferType = "in",
                TransferAmount = transferAmount,
                ReferenceCode = $"WEBHOOK-{DateTime.UtcNow:yyyyMMddHHmmss}"
            };

            await _paymentService.ProcessSePayWebhookAsync(sepayDto);
            var updatedInquiry = await _groupBookingService.GetInquiryByIdAsync(id, GetCurrentUserId(), true, ct);
            return Ok(ApiResponse.Success(updatedInquiry.Data, $"Đã xác nhận tự động qua Webhook SePay thành công! Nhận {transferAmount:N0}đ."));
        }

        /// <summary>
        /// Admin: Manually trigger issuing tickets and QR code for group
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpPost("admin/{id:int}/issue-tickets")]
        public async Task<IActionResult> IssueTickets(int id, CancellationToken ct)
        {
            var currentUserId = GetCurrentUserId() ?? 1;
            var result = await _groupBookingService.IssueTicketsAsync(id, currentUserId, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Admin: Check-in / Scan ticket for group arrival at cinema
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpPost("admin/{id:int}/checkin")]
        public async Task<IActionResult> CheckIn(
            int id,
            [FromBody] CheckInInputDto? dto,
            CancellationToken ct)
        {
            var currentUserId = GetCurrentUserId() ?? 1;
            var result = await _groupBookingService.CheckInTicketAsync(id, dto?.CodeOrId, currentUserId, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Admin: Complete and close group booking
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpPost("admin/{id:int}/complete")]
        public async Task<IActionResult> CompleteBooking(int id, CancellationToken ct)
        {
            var currentUserId = GetCurrentUserId() ?? 1;
            var result = await _groupBookingService.CompleteBookingAsync(id, currentUserId, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Admin: Cancel booking and release seats
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpPost("admin/{id:int}/cancel")]
        public async Task<IActionResult> CancelBooking(
            int id,
            [FromBody] CancelBookingInputDto? dto,
            CancellationToken ct)
        {
            var currentUserId = GetCurrentUserId() ?? 1;
            var result = await _groupBookingService.CancelBookingAsync(id, dto?.Reason, currentUserId, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Admin: Process cancellation and check 1-hour refund policy
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpPost("admin/{id:int}/request-refund")]
        public async Task<IActionResult> AdminRequestRefund(
            int id,
            [FromBody] GroupBookingCancelRefundRequestDto dto,
            CancellationToken ct)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ApiResponse.Fail<object>("Vui lòng nhập lý do hủy đơn."));
            }

            var currentUserId = GetCurrentUserId() ?? 1;
            var result = await _groupBookingService.RequestCancellationRefundAsync(id, dto, currentUserId, null, true, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Admin: Get halls for a specific cinema
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpGet("admin/cinemas/{cinemaId:int}/halls")]
        public async Task<IActionResult> GetHallsForCinema(int cinemaId, CancellationToken ct)
        {
            var halls = await _context.Halls
                .Include(h => h.HallType)
                .Where(h => h.CinemaId == cinemaId && !h.IsDeleted)
                .OrderBy(h => h.HallName)
                .Select(h => new
                {
                    h.HallId,
                    h.HallName,
                    h.Capacity,
                    HallTypeName = h.HallType != null ? h.HallType.TypeName : "2D"
                })
                .ToListAsync(ct);

            return Ok(ApiResponse.Success(halls));
        }

        /// <summary>
        /// Admin: Survey cinema halls availability and schedule conflicts
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpGet("admin/survey-halls")]
        public async Task<IActionResult> SurveyHalls(
            [FromQuery] int cinemaId,
            [FromQuery] DateTime desiredDate,
            [FromQuery] string? desiredTimeSlot,
            [FromQuery] int? movieId,
            [FromQuery] int estimatedTickets = 10,
            [FromQuery] int? durationMinutes = null,
            [FromQuery] int? requestId = null,
            CancellationToken ct = default)
        {
            var result = await _groupBookingService.SurveyHallsAsync(cinemaId, desiredDate, desiredTimeSlot, movieId, estimatedTickets, durationMinutes, requestId, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Admin: Propose alternative date/slot/hall to customer
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpPost("admin/{id:int}/propose-alternative")]
        public async Task<IActionResult> ProposeAlternative(
            int id,
            [FromBody] ProposeAlternativeDto dto,
            CancellationToken ct)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ApiResponse.Fail<object>("Dữ liệu đề xuất không hợp lệ."));
            }

            var currentUserId = GetCurrentUserId() ?? 1;
            var result = await _groupBookingService.ProposeAlternativeAsync(id, dto, currentUserId, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Admin: Update inquiry status with strict state transition validation
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpPost("admin/{id:int}/status")]
        [HttpPatch("admin/{id:int}/status")]
        public async Task<IActionResult> UpdateStatus(
            int id,
            [FromBody] ChangeGroupStatusDto dto,
            CancellationToken ct)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ApiResponse.Fail<object>("Trạng thái không hợp lệ."));
            }

            var currentUserId = GetCurrentUserId() ?? 1;
            var userRole = User.IsInRole("Admin") ? "Admin" : "Staff";
            var result = await _groupBookingService.UpdateStatusWithGuardAsync(id, dto.Status, dto.Notes, currentUserId, userRole, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Admin: Assign multiple halls to group booking
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpPost("admin/{id:int}/assign-halls")]
        public async Task<IActionResult> AssignHalls(
            int id,
            [FromBody] AssignHallsDto dto,
            CancellationToken ct)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ApiResponse.Fail<object>("Dữ liệu danh sách phòng không hợp lệ."));
            }

            var currentUserId = GetCurrentUserId() ?? 1;
            var result = await _groupBookingService.AssignHallsAsync(id, dto.HallIds, currentUserId, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Admin: Create dedicated private screening showtime and confirm booking
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpPost("admin/{id:int}/create-private-showtime")]
        public async Task<IActionResult> CreatePrivateShowtime(
            int id,
            [FromQuery] int? hallId = null,
            [FromQuery] string? hallIds = null,
            CancellationToken ct = default)
        {
            var currentUserId = GetCurrentUserId() ?? 1;
            var result = await _groupBookingService.CreatePrivateShowtimeAndConfirmAsync(id, currentUserId, hallId, hallIds, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Admin: Approve refund request
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpPost("admin/{id:int}/refund/approve")]
        public async Task<IActionResult> ApproveRefund(int id, CancellationToken ct)
        {
            var currentUserId = GetCurrentUserId() ?? 1;
            var result = await _groupBookingService.ApproveRefundAsync(id, currentUserId, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Admin: Reject refund request with reason
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpPost("admin/{id:int}/refund/reject")]
        public async Task<IActionResult> RejectRefund(
            int id,
            [FromBody] GroupBookingRejectRefundDto dto,
            CancellationToken ct)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ApiResponse.Fail<object>("Vui lòng nhập lý do từ chối hoàn tiền."));
            }

            var currentUserId = GetCurrentUserId() ?? 1;
            var result = await _groupBookingService.RejectRefundAsync(id, dto, currentUserId, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Admin: Confirm refund transfer after manual bank transfer with transaction reference
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpPost("admin/{id:int}/refund/confirm")]
        public async Task<IActionResult> ConfirmRefund(
            int id,
            [FromBody] GroupBookingConfirmRefundDto dto,
            CancellationToken ct)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ApiResponse.Fail<object>("Vui lòng nhập mã giao dịch ngân hàng thực tế để đối soát."));
            }

            var currentUserId = GetCurrentUserId() ?? 1;
            var result = await _groupBookingService.ConfirmRefundAsync(id, dto, currentUserId, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Admin: Report refund transfer failure and keep order in RefundPending for retry
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpPost("admin/{id:int}/refund/fail")]
        public async Task<IActionResult> FailRefund(
            int id,
            [FromBody] GroupBookingFailRefundDto dto,
            CancellationToken ct)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ApiResponse.Fail<object>("Vui lòng nhập nguyên nhân thất bại."));
            }

            var currentUserId = GetCurrentUserId() ?? 1;
            var result = await _groupBookingService.FailRefundAsync(id, dto, currentUserId, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Admin: Process refund for cancelled group booking (backward-compatible)
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpPost("admin/{id:int}/refund")]
        public async Task<IActionResult> ProcessRefund(
            int id,
            [FromBody] RefundProcessingDto dto,
            CancellationToken ct)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ApiResponse.Fail<object>("Dữ liệu hoàn tiền không hợp lệ."));
            }

            var currentUserId = GetCurrentUserId() ?? 1;
            var result = await _groupBookingService.ProcessRefundAsync(id, dto, currentUserId, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Backward-compatible update endpoint
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpPut("admin/{id:int}")]
        public async Task<IActionResult> UpdateInquiryLegacy(int id, [FromBody] GroupSaleUpdateDto dto, CancellationToken ct)
        {
            var inquiry = await _context.GroupSaleRequests.FindAsync(new object[] { id }, ct);
            if (inquiry == null)
            {
                return NotFound(ApiResponse.Fail<object>("Không tìm thấy yêu cầu vé đoàn."));
            }

            inquiry.Status = dto.Status;
            inquiry.QuotedPrice = dto.QuotedPrice;
            inquiry.DepositAmount = dto.DepositAmount;
            inquiry.StaffNotes = dto.StaffNotes;
            inquiry.AssignedStaffId = dto.AssignedStaffId;
            inquiry.ShowtimeId = dto.ShowtimeId ?? inquiry.ShowtimeId;
            inquiry.UpdatedAt = DateTime.UtcNow;

            await _context.SaveChangesAsync(ct);
            return Ok(ApiResponse.Success(inquiry, "Cập nhật yêu cầu vé đoàn thành công."));
        }

        /// <summary>
        /// Admin: Delete inquiry
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpDelete("admin/{id:int}")]
        public async Task<IActionResult> DeleteInquiry(int id, CancellationToken ct)
        {
            var inquiry = await _context.GroupSaleRequests.FindAsync(new object[] { id }, ct);
            if (inquiry == null)
            {
                return NotFound(ApiResponse.Fail<object>("Không tìm thấy yêu cầu vé đoàn."));
            }

            _context.GroupSaleRequests.Remove(inquiry);
            await _context.SaveChangesAsync(ct);

            return Ok(ApiResponse.Success<object>(null, "Đã xóa yêu cầu vé đoàn."));
        }

        /// <summary>
        /// Admin: Review / Stage reschedule request
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpPost("admin/{id:int}/reschedule/review")]
        public async Task<IActionResult> ReviewReschedule(
            int id,
            [FromBody] GroupBookingReviewRescheduleDto dto,
            CancellationToken ct)
        {
            var currentUserId = GetCurrentUserId() ?? 1;
            var result = await _groupBookingService.ReviewRescheduleAsync(id, dto, currentUserId, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Admin: Reject reschedule request
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpPost("admin/{id:int}/reschedule/reject")]
        public async Task<IActionResult> RejectReschedule(
            int id,
            [FromBody] GroupBookingRejectRescheduleDto dto,
            CancellationToken ct)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ApiResponse.Fail<object>("Vui lòng nhập lý do từ chối."));
            }

            var currentUserId = GetCurrentUserId() ?? 1;
            var result = await _groupBookingService.RejectRescheduleAsync(id, dto, currentUserId, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        /// <summary>
        /// Admin: Approve reschedule request
        /// </summary>
        [Authorize(Roles = "Admin,Staff")]
        [HttpPost("admin/{id:int}/reschedule/approve")]
        public async Task<IActionResult> ApproveReschedule(
            int id,
            [FromBody] GroupBookingApproveRescheduleDto dto,
            CancellationToken ct)
        {
            var currentUserId = GetCurrentUserId() ?? 1;
            var result = await _groupBookingService.ApproveRescheduleAsync(id, dto, currentUserId, ct);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }

        #endregion

        #region Helper Methods

        private int? GetCurrentUserId()
        {
            var idString = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (int.TryParse(idString, out int id))
            {
                return id;
            }
            return null;
        }

        #endregion
    }

    public class AssignStaffInputDto
    {
        public int StaffId { get; set; }
    }

    public class ConfirmPaymentInputDto
    {
        public int PaymentId { get; set; }
        public string? TransactionReference { get; set; }
    }

    public class CheckInInputDto
    {
        public string? CodeOrId { get; set; }
    }

    public class CancelBookingInputDto
    {
        public string? Reason { get; set; }
    }
}
