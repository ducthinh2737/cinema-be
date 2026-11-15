using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using CinemaBooking.API.Data;
using CinemaBooking.API.DTOs.Common;
using CinemaBooking.API.DTOs.GroupSales;
using CinemaBooking.API.Models.Bookings;
using CinemaBooking.API.Models.Cinemas;
using CinemaBooking.API.Models.Enums;
using CinemaBooking.API.Models.Payments;
using CinemaBooking.API.Models.Showtimes;
using CinemaBooking.API.Models.Users;
using CinemaBooking.API.Services.Interfaces;
using CinemaBooking.API.SignalR;
using CinemaBooking.API.Domain.Policies;
using CinemaBooking.API.Helpers;
using CinemaBooking.API.Models.Movies;

namespace CinemaBooking.API.Services.Implementations
{
    public class GroupBookingService : IGroupBookingService
    {
        private readonly CinemaDbContext _context;
        private readonly IConfiguration _configuration;
        private readonly ILogger<GroupBookingService> _logger;
        private readonly IHubContext<SeatHub> _hubContext;
        private readonly IHubContext<NotificationHub> _notificationHub;
        private readonly ISeatLockService _seatLockService;

        public GroupBookingService(
            CinemaDbContext context,
            IConfiguration configuration,
            ILogger<GroupBookingService> logger,
            IHubContext<SeatHub> hubContext,
            IHubContext<NotificationHub> notificationHub,
            ISeatLockService seatLockService)
        {
            _context = context;
            _configuration = configuration;
            _logger = logger;
            _hubContext = hubContext;
            _notificationHub = notificationHub;
            _seatLockService = seatLockService;
        }

        #region Public Configuration Settings

        public Task<ApiResponse<GroupBookingSettingsDto>> GetSettingsAsync(CancellationToken ct = default)
        {
            var settings = new GroupBookingSettingsDto
            {
                MinTicketsStandard = _configuration.GetValue<int>("GroupBookingSettings:MinTicketsStandard", 10),
                MinTicketsPrivate = _configuration.GetValue<int>("GroupBookingSettings:MinTicketsPrivate", 30),
                DefaultDepositRate = _configuration.GetValue<decimal>("GroupBookingSettings:DefaultDepositRate", 0.3m),
                MaxDiscountRateStaff = _configuration.GetValue<decimal>("GroupBookingSettings:MaxDiscountRateStaff", 0.15m),
                DefaultQuotationValidityHours = _configuration.GetValue<int>("GroupBookingSettings:DefaultQuotationValidityHours", 1),
                DefaultSeatHoldMinutes = _configuration.GetValue<int>("GroupBookingSettings:DefaultSeatHoldMinutes", 1440),
                StandardTicketPrice = _configuration.GetValue<decimal>("GroupBookingSettings:StandardTicketPrice", 85000),
                PrivateScreeningBaseFee = _configuration.GetValue<decimal>("GroupBookingSettings:PrivateScreeningBaseFee", 1500000)
            };

            return Task.FromResult(ApiResponse.Success(settings));
        }

        #endregion

        #region Customer Operations

        public async Task<ApiResponse<GroupSaleResponseDto>> CreateInquiryAsync(GroupSaleInquiryDto dto, int? userId, CancellationToken ct = default)
        {
            var inquiry = new GroupSaleRequest
            {
                FullName = dto.FullName.Trim(),
                PhoneNumber = dto.PhoneNumber.Trim(),
                Email = string.IsNullOrWhiteSpace(dto.Email) ? null : dto.Email.Trim(),
                CompanyName = string.IsNullOrWhiteSpace(dto.CompanyName) ? null : dto.CompanyName.Trim(),
                EstimatedTickets = dto.EstimatedTickets > 0 ? dto.EstimatedTickets : 10,
                ShowtimeId = dto.ShowtimeId,
                CinemaId = dto.CinemaId,
                MovieTitle = string.IsNullOrWhiteSpace(dto.MovieTitle) ? null : dto.MovieTitle.Trim(),
                DesiredDate = dto.DesiredDate,
                DesiredTimeSlot = string.IsNullOrWhiteSpace(dto.DesiredTimeSlot) ? null : dto.DesiredTimeSlot.Trim(),
                IsPrivateScreening = dto.IsPrivateScreening,
                HasFandB = dto.HasFandB,
                RequiresInvoice = dto.RequiresInvoice,
                TaxNumber = string.IsNullOrWhiteSpace(dto.TaxNumber) ? null : dto.TaxNumber.Trim(),
                CompanyAddress = string.IsNullOrWhiteSpace(dto.CompanyAddress) ? null : dto.CompanyAddress.Trim(),
                InvoiceRecipientEmail = string.IsNullOrWhiteSpace(dto.InvoiceRecipientEmail) ? null : dto.InvoiceRecipientEmail.Trim(),
                Notes = string.IsNullOrWhiteSpace(dto.Notes) ? null : dto.Notes.Trim(),
                Status = GroupBookingStatus.Submitted.ToString(),
                ApprovalStatus = GroupApprovalStatus.NotRequired.ToString(),
                PaymentStatus = GroupPaymentStatus.Unpaid.ToString(),
                TicketStatus = GroupTicketStatus.Unissued.ToString(),
                UserId = userId,
                CreatedAt = DateTime.UtcNow
            };

            // Auto-fill related fields if ShowtimeId is specified
            if (inquiry.ShowtimeId.HasValue)
            {
                var showtime = await _context.Showtimes
                    .Include(s => s.Movie)
                    .Include(s => s.Hall).ThenInclude(h => h.Cinema)
                    .FirstOrDefaultAsync(s => s.ShowtimeId == inquiry.ShowtimeId.Value, ct);

                if (showtime != null)
                {
                    if (string.IsNullOrEmpty(inquiry.MovieTitle)) inquiry.MovieTitle = showtime.Movie?.Title;
                    if (!inquiry.CinemaId.HasValue) inquiry.CinemaId = showtime.Hall?.CinemaId;
                    if (!inquiry.DesiredDate.HasValue) inquiry.DesiredDate = showtime.StartTime;
                }
            }
            else if (dto.MovieId.HasValue && string.IsNullOrEmpty(inquiry.MovieTitle))
            {
                var movie = await _context.Movies.FindAsync(new object[] { dto.MovieId.Value }, ct);
                if (movie != null) inquiry.MovieTitle = movie.Title;
            }

            _context.GroupSaleRequests.Add(inquiry);
            await _context.SaveChangesAsync(ct);

            // Generate unique formal request code: GB-YYYYMMDD-XXXX
            inquiry.RequestCode = $"GB-{inquiry.CreatedAt:yyyyMMdd}-{inquiry.Id:D4}";

            // Add Audit log
            _context.GroupBookingLogs.Add(new GroupBookingLog
            {
                GroupSaleRequestId = inquiry.Id,
                UserId = userId,
                Action = "Created",
                PreviousStatus = null,
                NewStatus = inquiry.Status,
                Notes = $"Khách hàng gửi yêu cầu vé đoàn ({inquiry.EstimatedTickets} vé{(inquiry.IsPrivateScreening ? ", Suất chiếu riêng" : "")}).",
                CreatedAt = DateTime.UtcNow
            });

            await _context.SaveChangesAsync(ct);

            _logger.LogInformation("New group booking inquiry {Code} created for {Customer} ({Phone})", inquiry.RequestCode, inquiry.FullName, inquiry.PhoneNumber);

            var resultDto = await MapToResponseDtoAsync(inquiry, ct);
            return ApiResponse.Success(resultDto, "Đã gửi yêu cầu đặt vé đoàn thành công! Tư vấn viên của rạp sẽ liên hệ trong ít phút.");
        }

        public async Task<ApiResponse<GroupSaleResponseDto>> TrackInquiryPublicAsync(string requestCode, string phoneOrEmail, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(requestCode) || string.IsNullOrWhiteSpace(phoneOrEmail))
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Vui lòng cung cấp mã yêu cầu và số điện thoại hoặc email tra cứu.");
            }

            await SweepExpiredInquiriesAsync(ct);

            var cleanCode = requestCode.Trim().ToUpper();
            var cleanContact = phoneOrEmail.Trim().ToLower();

            var query = _context.GroupSaleRequests
                .Include(g => g.Showtime).ThenInclude(s => s!.Hall)
                .Include(g => g.Cinema)
                .Include(g => g.AssignedHall)
                .Include(g => g.AssignedStaff)
                .Include(g => g.RescheduleTargetShowtime).ThenInclude(s => s!.Hall)
                .Include(g => g.RescheduleTargetHall)
                .Include(g => g.RescheduleReviewedByUser)
                .Include(g => g.Items).ThenInclude(i => i.Combo)
                .Include(g => g.Payments)
                .Include(g => g.Logs)
                .AsNoTracking();

            var inquiry = await query.FirstOrDefaultAsync(g =>
                g.RequestCode.ToUpper() == cleanCode &&
                (g.PhoneNumber == cleanContact || (g.Email != null && g.Email.ToLower() == cleanContact)), ct);

            if (inquiry == null)
            {
                // Fallback check by numerical ID if user entered ID
                if (int.TryParse(cleanCode.Replace("GB-", ""), out int id))
                {
                    inquiry = await query.FirstOrDefaultAsync(g =>
                        g.Id == id &&
                        (g.PhoneNumber == cleanContact || (g.Email != null && g.Email.ToLower() == cleanContact)), ct);
                }
            }

            if (inquiry == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không tìm thấy yêu cầu vé đoàn khớp với thông tin cung cấp.");
            }

            var dto = await MapToResponseDtoAsync(inquiry, ct);
            return ApiResponse.Success(dto);
        }

        public async Task<ApiResponse<IEnumerable<GroupSaleResponseDto>>> GetUserInquiriesAsync(int userId, CancellationToken ct = default)
        {
            await SweepExpiredInquiriesAsync(ct);

            var user = await _context.Users.FindAsync(new object[] { userId }, ct);
            if (user == null)
            {
                return ApiResponse.Fail<IEnumerable<GroupSaleResponseDto>>("Người dùng không tồn tại.");
            }

            var items = await _context.GroupSaleRequests
                .Include(g => g.Showtime).ThenInclude(s => s!.Hall)
                .Include(g => g.Cinema)
                .Include(g => g.AssignedHall)
                .Include(g => g.AssignedStaff)
                .Include(g => g.Items).ThenInclude(i => i.Combo)
                .Include(g => g.Payments)
                .Include(g => g.Logs)
                .Where(g => g.UserId == userId || g.PhoneNumber == user.PhoneNumber || (g.Email != null && g.Email == user.Email))
                .OrderByDescending(g => g.CreatedAt)
                .AsNoTracking()
                .ToListAsync(ct);

            var dtos = new List<GroupSaleResponseDto>();
            foreach (var item in items)
            {
                dtos.Add(await MapToResponseDtoAsync(item, ct));
            }

            return ApiResponse.Success(dtos.AsEnumerable());
        }

        public async Task<ApiResponse<GroupSaleResponseDto>> CustomerConfirmQuotationAsync(
            int id,
            GroupBookingCustomerConfirmDto dto,
            int? userId,
            string? phoneOrEmail,
            CancellationToken ct = default)
        {
            var inquiry = await _context.GroupSaleRequests
                .Include(g => g.Showtime)
                .Include(g => g.Items)
                .Include(g => g.Payments)
                .Include(g => g.Logs)
                .FirstOrDefaultAsync(g => g.Id == id, ct);

            if (inquiry == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không tìm thấy yêu cầu vé đoàn.");
            }

            // Verify access permission
            if (userId.HasValue && inquiry.UserId.HasValue && inquiry.UserId != userId)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Bạn không có quyền truy cập yêu cầu này.");
            }
            if (!userId.HasValue && !string.IsNullOrWhiteSpace(phoneOrEmail))
            {
                var clean = phoneOrEmail.Trim().ToLower();
                if (inquiry.PhoneNumber != clean && inquiry.Email?.ToLower() != clean)
                {
                    return ApiResponse.Fail<GroupSaleResponseDto>("Thông tin xác thực không khớp.");
                }
            }

            // Check quotation validity
            if (inquiry.Status != GroupBookingStatus.Quoted.ToString() &&
                inquiry.Status != GroupBookingStatus.AwaitingCustomerConfirmation.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>($"Đơn đoàn đang ở trạng thái '{inquiry.Status}', không thể xác nhận báo giá.");
            }

            if (inquiry.RequiresManagerApproval && inquiry.ApprovalStatus != GroupApprovalStatus.Approved.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Báo giá này đang chờ Quản lý phê duyệt chiết khấu đặc biệt trước khi khách hàng có thể chốt đơn.");
            }

            if (inquiry.QuotationExpiresAt.HasValue && inquiry.QuotationExpiresAt.Value < DateTime.UtcNow)
            {
                inquiry.Status = GroupBookingStatus.Expired.ToString();
                inquiry.UpdatedAt = DateTime.UtcNow;
                await _context.SaveChangesAsync(ct);
                return ApiResponse.Fail<GroupSaleResponseDto>("Báo giá này đã hết thời hạn hiệu lực. Vui lòng liên hệ nhân viên rạp để lập báo giá mới.");
            }

            var previousStatus = inquiry.Status;

            if (dto.Confirmed)
            {
                // Double check seat availability if seats were selected
                if (!string.IsNullOrWhiteSpace(inquiry.AllocatedSeatIds) && inquiry.ShowtimeId.HasValue)
                {
                    var seatIdList = inquiry.AllocatedSeatIds.Split(',', StringSplitOptions.RemoveEmptyEntries)
                        .Select(int.Parse).ToList();

                    var conflicts = await _context.BookingSeats
                        .Include(bs => bs.Booking)
                        .Where(bs => bs.Booking.ShowtimeId == inquiry.ShowtimeId.Value &&
                                     seatIdList.Contains(bs.SeatId) &&
                                     bs.Booking.BookingStatus != BookingStatus.Cancelled.ToString() &&
                                     bs.Booking.BookingStatus != BookingStatus.Expired.ToString() &&
                                     bs.Booking.BookingCode != inquiry.RequestCode)
                        .Select(bs => bs.SeatId)
                        .ToListAsync(ct);

                    if (conflicts.Any())
                    {
                        return ApiResponse.Fail<GroupSaleResponseDto>("Một số ghế trong báo giá đã được đặt bởi khách hàng khác. Nhân viên rạp sẽ liên hệ điều chỉnh vị trí ghế ngồi.");
                    }
                }

                inquiry.Status = GroupBookingStatus.AwaitingPayment.ToString();
                inquiry.CustomerConfirmedAt = DateTime.UtcNow;
                inquiry.CustomerRejectionReason = null;
                inquiry.UpdatedAt = DateTime.UtcNow;

                _context.GroupBookingLogs.Add(new GroupBookingLog
                {
                    GroupSaleRequestId = inquiry.Id,
                    UserId = userId,
                    Action = "CustomerConfirmed",
                    PreviousStatus = previousStatus,
                    NewStatus = inquiry.Status,
                    Notes = "Khách hàng đã chấp thuận phương án báo giá. Chuyển sang chờ thanh toán/đặt cọc.",
                    CreatedAt = DateTime.UtcNow
                });
            }
            else
            {
                inquiry.Status = GroupBookingStatus.Rejected.ToString();
                inquiry.CustomerRejectionReason = dto.RejectionReason?.Trim() ?? "Khách hàng không đồng ý phương án báo giá.";
                inquiry.UpdatedAt = DateTime.UtcNow;

                _context.GroupBookingLogs.Add(new GroupBookingLog
                {
                    GroupSaleRequestId = inquiry.Id,
                    UserId = userId,
                    Action = "CustomerRejected",
                    PreviousStatus = previousStatus,
                    NewStatus = inquiry.Status,
                    Notes = $"Khách hàng từ chối báo giá. Lý do: {inquiry.CustomerRejectionReason}",
                    CreatedAt = DateTime.UtcNow
                });
            }

            await _context.SaveChangesAsync(ct);
            var result = await MapToResponseDtoAsync(inquiry, ct);
            return ApiResponse.Success(result, dto.Confirmed ? "Đã xác nhận báo giá thành công! Vui lòng thực hiện thanh toán theo hướng dẫn." : "Đã ghi nhận từ chối báo giá.");
        }

        #endregion

        #region Expiration & Sweep Operations

        private async Task SweepExpiredInquiriesAsync(CancellationToken ct = default)
        {
            var now = DateTime.UtcNow;

            var expiredInquiries = await _context.GroupSaleRequests
                .Include(g => g.Payments)
                .Where(g =>
                    // Case 1: Quotation expired without confirmation
                    ((g.Status == GroupBookingStatus.Quoted.ToString() || g.Status == GroupBookingStatus.AwaitingCustomerConfirmation.ToString()) &&
                     g.QuotationExpiresAt.HasValue && g.QuotationExpiresAt.Value < now)
                    ||
                    // Case 2: Customer confirmed quotation but failed to pay deposit within 1 hour
                    (g.Status == GroupBookingStatus.AwaitingPayment.ToString() && g.PaidAmount <= 0 &&
                     ((g.CustomerConfirmedAt.HasValue && g.CustomerConfirmedAt.Value.AddHours(1) < now) ||
                      (g.QuotationExpiresAt.HasValue && g.QuotationExpiresAt.Value < now)))
                )
                .ToListAsync(ct);

            if (expiredInquiries.Any())
            {
                foreach (var exp in expiredInquiries)
                {
                    var prevStatus = exp.Status;
                    exp.Status = GroupBookingStatus.Expired.ToString();
                    exp.UpdatedAt = now;

                    // Cancel pending payments associated with this inquiry
                    if (exp.Payments != null)
                    {
                        foreach (var p in exp.Payments.Where(p => p.Status == "Pending"))
                        {
                            p.Status = "Cancelled";
                            p.Notes = "Hết hạn nộp cọc (1 giờ), mã thanh toán VietQR tự động bị hủy hiệu lực.";
                        }
                    }

                    // Release confirmed booking if any
                    if (exp.ConfirmedBookingId.HasValue)
                    {
                        var booking = await _context.Bookings
                            .Include(b => b.BookingSeats)
                            .FirstOrDefaultAsync(b => b.BookingId == exp.ConfirmedBookingId.Value, ct);

                        if (booking != null)
                        {
                            booking.BookingStatus = BookingStatus.Expired.ToString();
                            var seatIds = booking.BookingSeats.Select(bs => bs.SeatId).ToList();

                            try
                            {
                                await _seatLockService.UnlockMultipleSeatsAsync(booking.ShowtimeId, seatIds, "SYSTEM", string.Empty, force: true);
                                await _hubContext.Clients.All.SendAsync("BookingCancelled", booking.ShowtimeId, seatIds, ct);
                            }
                            catch (Exception ex)
                            {
                                _logger.LogWarning(ex, "Failed to broadcast expiration for booking #{Id}", booking.BookingId);
                            }
                        }
                    }

                    _context.GroupBookingLogs.Add(new GroupBookingLog
                    {
                        GroupSaleRequestId = exp.Id,
                        Action = "AutoExpired",
                        PreviousStatus = prevStatus,
                        NewStatus = GroupBookingStatus.Expired.ToString(),
                        Notes = prevStatus == GroupBookingStatus.AwaitingPayment.ToString()
                            ? "Hết thời hạn nộp tiền cọc (1 giờ kể từ khi chốt báo giá). Hệ thống tự động chuyển sang Hết hạn (Expired), thu hồi ghế và vô hiệu hóa mã VietQR."
                            : "Báo giá tự động hết hạn do quá thời gian hiệu lực.",
                        CreatedAt = now
                    });
                }

                await _context.SaveChangesAsync(ct);
            }
        }

        #endregion

        #region Admin & Staff Operations

        public async Task<ApiResponse<object>> GetInquiriesAdminAsync(
            string? status,
            string? paymentStatus,
            int? cinemaId,
            string? search,
            DateTime? fromDate,
            DateTime? toDate,
            int? assignedStaffId,
            string? approvalStatus,
            bool? isPrivateScreening,
            int page,
            int pageSize,
            CancellationToken ct = default)
        {
            if (page < 1) page = 1;
            if (pageSize < 1 || pageSize > 100) pageSize = 20;

            // Sweep auto-expired inquiries
            await SweepExpiredInquiriesAsync(ct);

            var query = _context.GroupSaleRequests
                .Include(g => g.Showtime).ThenInclude(s => s!.Hall)
                .Include(g => g.Cinema)
                .Include(g => g.AssignedHall)
                .Include(g => g.AssignedStaff)
                .Include(g => g.Items).ThenInclude(i => i.Combo)
                .Include(g => g.Payments)
                .AsNoTracking();

            // Status filter
            if (!string.IsNullOrWhiteSpace(status) && status != "All")
            {
                query = query.Where(g => g.Status.ToLower() == status.ToLower());
            }

            // PaymentStatus filter
            if (!string.IsNullOrWhiteSpace(paymentStatus) && paymentStatus != "All")
            {
                query = query.Where(g => g.PaymentStatus.ToLower() == paymentStatus.ToLower());
            }

            // ApprovalStatus filter
            if (!string.IsNullOrWhiteSpace(approvalStatus) && approvalStatus != "All")
            {
                query = query.Where(g => g.ApprovalStatus.ToLower() == approvalStatus.ToLower());
            }

            // Private screening / standard booking type filter
            if (isPrivateScreening.HasValue)
            {
                query = query.Where(g => g.IsPrivateScreening == isPrivateScreening.Value);
            }

            // Cinema filter
            if (cinemaId.HasValue && cinemaId.Value > 0)
            {
                query = query.Where(g => g.CinemaId == cinemaId.Value);
            }

            // Staff filter
            if (assignedStaffId.HasValue && assignedStaffId.Value > 0)
            {
                query = query.Where(g => g.AssignedStaffId == assignedStaffId.Value);
            }

            // Date range filter
            if (fromDate.HasValue)
            {
                query = query.Where(g => g.CreatedAt >= fromDate.Value);
            }
            if (toDate.HasValue)
            {
                var endOfDay = toDate.Value.Date.AddDays(1).AddTicks(-1);
                query = query.Where(g => g.CreatedAt <= endOfDay);
            }

            // Search by RequestCode, Name, Phone, Email, Company, Movie
            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim().ToLower();
                query = query.Where(g =>
                    g.RequestCode.ToLower().Contains(term) ||
                    g.FullName.ToLower().Contains(term) ||
                    g.PhoneNumber.Contains(term) ||
                    (g.Email != null && g.Email.ToLower().Contains(term)) ||
                    (g.CompanyName != null && g.CompanyName.ToLower().Contains(term)) ||
                    (g.MovieTitle != null && g.MovieTitle.ToLower().Contains(term)));
            }

            var totalCount = await query.CountAsync(ct);

            var rawItems = await query
                .OrderByDescending(g => g.CreatedAt)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync(ct);

            var dtos = new List<GroupSaleResponseDto>();
            foreach (var item in rawItems)
            {
                dtos.Add(await MapToResponseDtoAsync(item, ct));
            }

            var stats = await CalculateStatsAsync(ct);

            return ApiResponse.Success<object>(new
            {
                Items = dtos,
                TotalCount = totalCount,
                Page = page,
                PageSize = pageSize,
                TotalPages = (int)Math.Ceiling(totalCount / (double)pageSize),
                Stats = stats
            });
        }

        public async Task<ApiResponse<GroupSaleResponseDto>> GetInquiryByIdAsync(int id, int? requestingUserId, bool isAdminOrStaff, CancellationToken ct = default)
        {
            await SweepExpiredInquiriesAsync(ct);

            var inquiry = await _context.GroupSaleRequests
                .Include(x => x.Showtime).ThenInclude(s => s!.Hall)
                .Include(x => x.Cinema)
                .Include(x => x.AssignedHall)
                .Include(x => x.AssignedStaff)
                .Include(x => x.ApprovedByUser)
                .Include(x => x.ConfirmedBooking)
                .Include(x => x.RescheduleTargetShowtime).ThenInclude(s => s!.Hall)
                .Include(x => x.RescheduleTargetHall)
                .Include(x => x.RescheduleReviewedByUser)
                .Include(x => x.Items).ThenInclude(i => i.Combo)
                .Include(x => x.Payments).ThenInclude(p => p.ConfirmedByUser)
                .Include(x => x.Logs).ThenInclude(l => l.User)
                .FirstOrDefaultAsync(x => x.Id == id, ct);

            if (inquiry == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không tìm thấy yêu cầu vé đoàn.");
            }

            if (!isAdminOrStaff && inquiry.UserId.HasValue && inquiry.UserId != requestingUserId)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Bạn không có quyền xem đơn vé đoàn này.");
            }

            var dto = await MapToResponseDtoAsync(inquiry, ct);
            return ApiResponse.Success(dto);
        }

        public async Task<ApiResponse<GroupSaleResponseDto>> AssignStaffAsync(int id, int staffId, int currentUserId, CancellationToken ct = default)
        {
            var inquiry = await _context.GroupSaleRequests
                .Include(g => g.AssignedStaff)
                .FirstOrDefaultAsync(g => g.Id == id, ct);

            if (inquiry == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không tìm thấy yêu cầu vé đoàn.");
            }

            if (inquiry.Status == GroupBookingStatus.Completed.ToString() ||
                inquiry.Status == GroupBookingStatus.Cancelled.ToString() ||
                inquiry.Status == GroupBookingStatus.Rejected.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Đơn vé đoàn đã hoàn tất hoặc kết thúc, không thể thay đổi nhân viên phụ trách.");
            }

            var staff = await _context.Users.FindAsync(new object[] { staffId }, ct);
            if (staff == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Nhân viên được gán không tồn tại.");
            }

            var previousStaff = inquiry.AssignedStaff?.FullName ?? "Chưa phân công";
            inquiry.AssignedStaffId = staffId;
            inquiry.UpdatedAt = DateTime.UtcNow;

            if (inquiry.Status == GroupBookingStatus.Submitted.ToString())
            {
                inquiry.Status = GroupBookingStatus.UnderReview.ToString();
            }

            _context.GroupBookingLogs.Add(new GroupBookingLog
            {
                GroupSaleRequestId = inquiry.Id,
                UserId = currentUserId,
                Action = "AssignedStaff",
                PreviousStatus = inquiry.Status,
                NewStatus = inquiry.Status,
                Notes = $"Phân công phụ trách từ '{previousStaff}' sang '{staff.FullName}'.",
                CreatedAt = DateTime.UtcNow
            });

            await _context.SaveChangesAsync(ct);
            var result = await MapToResponseDtoAsync(inquiry, ct);
            return ApiResponse.Success(result, $"Đã phân công nhân viên {staff.FullName} phụ trách đơn.");
        }

        public async Task<ApiResponse<GroupSaleResponseDto>> SubmitQuotationAsync(
            int id,
            GroupBookingQuoteRequestDto dto,
            int currentUserId,
            CancellationToken ct = default)
        {
            var inquiry = await _context.GroupSaleRequests
                .Include(g => g.Items)
                .Include(g => g.Logs)
                .FirstOrDefaultAsync(g => g.Id == id, ct);

            if (inquiry == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không tìm thấy yêu cầu vé đoàn.");
            }

            if (inquiry.Status == GroupBookingStatus.Confirmed.ToString() ||
                inquiry.Status == GroupBookingStatus.InProgress.ToString() ||
                inquiry.Status == GroupBookingStatus.Completed.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Đơn đoàn đã xác nhận hoặc hoàn tất, không thể ghi đè báo giá. Vui lòng tạo phụ lục điều chỉnh.");
            }

            // If quote is changed, require customer to re-confirm
            if (inquiry.CustomerConfirmedAt.HasValue)
            {
                inquiry.CustomerConfirmedAt = null;
            }

            // Backend Price Calculation (Strict Business Logic)
            var ticketUnitPrice = dto.TicketUnitPrice;
            var ticketQty = dto.TicketQuantity > 0 ? dto.TicketQuantity : inquiry.EstimatedTickets;
            var ticketSubtotal = ticketUnitPrice * ticketQty;

            decimal comboSubtotal = 0;
            var newItems = new List<GroupBookingItem>();

            if (dto.Items != null && dto.Items.Any())
            {
                foreach (var itemInput in dto.Items)
                {
                    var lineTotal = itemInput.UnitPrice * itemInput.Quantity;
                    comboSubtotal += lineTotal;

                    newItems.Add(new GroupBookingItem
                    {
                        GroupSaleRequestId = inquiry.Id,
                        ComboId = itemInput.ComboId,
                        ItemName = itemInput.ItemName.Trim(),
                        Quantity = itemInput.Quantity,
                        UnitPrice = itemInput.UnitPrice,
                        TotalPrice = lineTotal,
                        Notes = itemInput.Notes?.Trim(),
                        CreatedAt = DateTime.UtcNow
                    });
                }
            }

            var extraServicesFee = Math.Max(0, dto.ExtraServicesFee);
            var discountRate = Math.Clamp(dto.DiscountRate, 0, 0.9m);
            var subtotalBeforeDiscount = ticketSubtotal + comboSubtotal + extraServicesFee;
            var discountAmount = Math.Round((ticketSubtotal + comboSubtotal) * discountRate, 2);
            var totalAmount = Math.Max(0, subtotalBeforeDiscount - discountAmount);

            var defaultDepositRate = _configuration.GetValue<decimal>("GroupBookingSettings:DefaultDepositRate", 0.3m);
            var depositAmount = dto.CustomDepositAmount.HasValue && dto.CustomDepositAmount.Value > 0
                ? dto.CustomDepositAmount.Value
                : Math.Round(totalAmount * defaultDepositRate, 0);

            var remainingAmount = Math.Max(0, totalAmount - inquiry.PaidAmount);

            // Replace existing items
            if (inquiry.Items.Any())
            {
                _context.GroupBookingItems.RemoveRange(inquiry.Items);
            }
            foreach (var ni in newItems)
            {
                _context.GroupBookingItems.Add(ni);
            }

            inquiry.TicketUnitPrice = ticketUnitPrice;
            inquiry.TicketQuantity = ticketQty;
            inquiry.TicketSubtotal = ticketSubtotal;
            inquiry.ComboSubtotal = comboSubtotal;
            inquiry.ExtraServicesFee = extraServicesFee;
            inquiry.DiscountRate = discountRate;
            inquiry.DiscountAmount = discountAmount;
            inquiry.QuotedPrice = totalAmount;
            inquiry.TotalAmount = totalAmount;
            inquiry.DepositAmount = depositAmount;
            inquiry.RemainingAmount = remainingAmount;
            inquiry.QuotationExpiresAt = DateTime.UtcNow.AddHours(dto.QuotationValidityHours > 0 ? dto.QuotationValidityHours : 1);
            inquiry.QuotationTerms = dto.QuotationTerms?.Trim() ??
                "• Đặt cọc giữ chỗ: Chuyển khoản đặt cọc tối thiểu 30% giá trị đơn hàng trong vòng 1 giờ kể từ khi chốt báo giá để chính thức giữ rạp & khóa ghế trên hệ thống.\n" +
                "• Thanh toán nốt 70% còn lại: • Thanh toán online trước giờ chiếu tối thiểu 24 giờ, hoặc thanh toán trực tiếp tại quầy chậm nhất 30 phút trước giờ chiếu. Vé và QR check-in điện tử sẽ được cấp ngay sau khi hệ thống ghi nhận thanh toán đủ 100%.\n" +
                "• Đổi lịch chiếu: Yêu cầu đổi lịch chiếu phải được thông báo trước giờ chiếu tối thiểu 24 giờ và chỉ được hỗ trợ thay đổi tối đa 01 lần tùy thuộc vào phòng trống..\n" +
                "• Hoàn hủy & Mất cọc: Rạp chỉ chấp nhận hủy đơn và hoàn cọc trong vòng 1 giờ kể từ khi khách chuyển cọc thành công. Sau thời gian này, rạp sẽ không hoàn trả tiền cọc với bất kỳ lý do nào.\n" +
                "• Quy trình hoàn tiền: Số tiền hoàn trả hợp lệ sẽ được chuyển về đúng tài khoản ngân hàng nguồn của quý khách trong vòng 3 - 5 ngày làm việc.";
            if (!string.IsNullOrWhiteSpace(dto.StaffNotes)) inquiry.StaffNotes = dto.StaffNotes.Trim();
            inquiry.UpdatedAt = DateTime.UtcNow;

            // Check Manager Approval Threshold
            var maxStaffDiscount = _configuration.GetValue<decimal>("GroupBookingSettings:MaxDiscountRateStaff", 0.15m);
            var previousStatus = inquiry.Status;

            if (discountRate > maxStaffDiscount)
            {
                inquiry.RequiresManagerApproval = true;
                inquiry.ApprovalStatus = GroupApprovalStatus.Pending.ToString();
                inquiry.ApprovedByUserId = null;
                inquiry.ApprovedAt = null;
                inquiry.Status = GroupBookingStatus.UnderReview.ToString();

                _context.GroupBookingLogs.Add(new GroupBookingLog
                {
                    GroupSaleRequestId = inquiry.Id,
                    UserId = currentUserId,
                    Action = "SubmittedQuotationForApproval",
                    PreviousStatus = previousStatus,
                    NewStatus = inquiry.Status,
                    Notes = $"Lập báo giá {totalAmount:N0}đ (Chiết khấu {discountRate * 100}%, vượt mức nhân viên {maxStaffDiscount * 100}%). Chờ Quản lý phê duyệt.",
                    CreatedAt = DateTime.UtcNow
                });
            }
            else
            {
                inquiry.RequiresManagerApproval = false;
                inquiry.ApprovalStatus = GroupApprovalStatus.NotRequired.ToString();
                inquiry.Status = GroupBookingStatus.Quoted.ToString();

                _context.GroupBookingLogs.Add(new GroupBookingLog
                {
                    GroupSaleRequestId = inquiry.Id,
                    UserId = currentUserId,
                    Action = "Quoted",
                    PreviousStatus = previousStatus,
                    NewStatus = inquiry.Status,
                    Notes = $"Lập báo giá thành công. Tổng tiền: {totalAmount:N0}đ, Cọc: {depositAmount:N0}đ, Chiết khấu: {discountRate * 100}%. Gửi khách hàng xác nhận.",
                    CreatedAt = DateTime.UtcNow
                });
            }

            await _context.SaveChangesAsync(ct);
            var result = await MapToResponseDtoAsync(inquiry, ct);
            return ApiResponse.Success(result, inquiry.RequiresManagerApproval
                ? "Báo giá vượt thẩm quyền chiết khấu (>15%), đã chuyển đến Quản lý để phê duyệt."
                : "Đã lập báo giá và gửi đến khách hàng thành công.");
        }

        public async Task<ApiResponse<GroupSaleResponseDto>> ApproveQuotationAsync(
            int id,
            GroupBookingQuoteApprovalDto dto,
            int currentUserId,
            CancellationToken ct = default)
        {
            var inquiry = await _context.GroupSaleRequests
                .Include(g => g.Logs)
                .FirstOrDefaultAsync(g => g.Id == id, ct);

            if (inquiry == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không tìm thấy yêu cầu vé đoàn.");
            }

            if (!inquiry.RequiresManagerApproval)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Báo giá này không yêu cầu cấp quản lý phê duyệt.");
            }

            var previousStatus = inquiry.Status;

            if (dto.Approved)
            {
                inquiry.RequiresManagerApproval = false;
                inquiry.ApprovalStatus = GroupApprovalStatus.Approved.ToString();
                inquiry.ApprovedByUserId = currentUserId;
                inquiry.ApprovedAt = DateTime.UtcNow;
                inquiry.Status = GroupBookingStatus.Quoted.ToString();
                inquiry.UpdatedAt = DateTime.UtcNow;

                _context.GroupBookingLogs.Add(new GroupBookingLog
                {
                    GroupSaleRequestId = inquiry.Id,
                    UserId = currentUserId,
                    Action = "ApprovedQuotation",
                    PreviousStatus = previousStatus,
                    NewStatus = inquiry.Status,
                    Notes = $"Quản lý đã phê duyệt báo giá (Ghi chú: {dto.Notes ?? "Đồng ý"}). Báo giá sẵn sàng gửi khách hàng.",
                    CreatedAt = DateTime.UtcNow
                });
            }
            else
            {
                inquiry.ApprovalStatus = GroupApprovalStatus.Rejected.ToString();
                inquiry.Status = GroupBookingStatus.UnderReview.ToString();
                inquiry.UpdatedAt = DateTime.UtcNow;

                _context.GroupBookingLogs.Add(new GroupBookingLog
                {
                    GroupSaleRequestId = inquiry.Id,
                    UserId = currentUserId,
                    Action = "RejectedQuotation",
                    PreviousStatus = previousStatus,
                    NewStatus = inquiry.Status,
                    Notes = $"Quản lý từ chối phê duyệt mức chiết khấu. Lý do: {dto.Notes ?? "Không phù hợp chính sách"}",
                    CreatedAt = DateTime.UtcNow
                });
            }

            await _context.SaveChangesAsync(ct);
            var result = await MapToResponseDtoAsync(inquiry, ct);
            return ApiResponse.Success(result, dto.Approved ? "Đã phê duyệt báo giá thành công." : "Đã từ chối báo giá, chuyển nhân viên điều chỉnh lại.");
        }

        public async Task<ApiResponse<GroupSaleResponseDto>> AllocateSeatsAsync(
            int id,
            GroupBookingSeatAllocationDto dto,
            int currentUserId,
            CancellationToken ct = default)
        {
            var inquiry = await _context.GroupSaleRequests
                .Include(g => g.Logs)
                .FirstOrDefaultAsync(g => g.Id == id, ct);

            if (inquiry == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không tìm thấy yêu cầu vé đoàn.");
            }

            if (inquiry.Status == GroupBookingStatus.Completed.ToString() ||
                inquiry.Status == GroupBookingStatus.Cancelled.ToString() ||
                inquiry.Status == GroupBookingStatus.Rejected.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Đơn vé đoàn đã hoàn tất hoặc kết thúc, không thể thay đổi phân bổ ghế.");
            }

            var showtime = await _context.Showtimes
                .Include(s => s.Hall).ThenInclude(h => h.Cinema)
                .FirstOrDefaultAsync(s => s.ShowtimeId == dto.ShowtimeId, ct);

            if (showtime == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Suất chiếu không tồn tại.");
            }

            // Verify all seats belong to this hall
            var validSeats = await _context.Seats
                .Where(s => s.HallId == showtime.HallId && dto.SeatIds.Contains(s.SeatId) && !s.IsDeleted)
                .OrderBy(s => s.SeatCode)
                .ToListAsync(ct);

            if (validSeats.Count != dto.SeatIds.Count)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Một số ghế đã chọn không thuộc phòng chiếu này hoặc đã bị vô hiệu hóa.");
            }

            // Check seat conflict against already booked tickets (excluding this group booking)
            var bookedSeats = await _context.BookingSeats
                .Include(bs => bs.Booking)
                .Where(bs => bs.Booking.ShowtimeId == dto.ShowtimeId &&
                             dto.SeatIds.Contains(bs.SeatId) &&
                             bs.Booking.BookingStatus != BookingStatus.Cancelled.ToString() &&
                             bs.Booking.BookingStatus != BookingStatus.Expired.ToString() &&
                             bs.Booking.BookingCode != inquiry.RequestCode)
                .Select(bs => bs.SeatId)
                .ToListAsync(ct);

            if (bookedSeats.Any())
            {
                var conflictNames = validSeats.Where(s => bookedSeats.Contains(s.SeatId)).Select(s => s.SeatCode).ToList();
                return ApiResponse.Fail<GroupSaleResponseDto>($"Ghế sau đã được bán cho khách hàng khác: {string.Join(", ", conflictNames)}");
            }

            inquiry.ShowtimeId = dto.ShowtimeId;
            inquiry.CinemaId = showtime.Hall?.CinemaId;
            inquiry.AssignedHallId = showtime.HallId;
            inquiry.AllocatedSeatIds = string.Join(",", dto.SeatIds);
            inquiry.AllocatedSeatNames = string.Join(", ", validSeats.Select(s => s.SeatCode));
            if (inquiry.EstimatedTickets <= 0)
            {
                inquiry.EstimatedTickets = validSeats.Count;
            }
            inquiry.TicketQuantity = validSeats.Count;
            inquiry.UpdatedAt = DateTime.UtcNow;

            _context.GroupBookingLogs.Add(new GroupBookingLog
            {
                GroupSaleRequestId = inquiry.Id,
                UserId = currentUserId,
                Action = "AllocatedSeats",
                PreviousStatus = inquiry.Status,
                NewStatus = inquiry.Status,
                Notes = $"Bố trí {validSeats.Count} ghế cho đoàn tại Suất #{dto.ShowtimeId} ({showtime.StartTime:dd/MM/yyyy HH:mm}, Phòng {showtime.Hall?.HallName}): {inquiry.AllocatedSeatNames}.",
                CreatedAt = DateTime.UtcNow
            });

            await _context.SaveChangesAsync(ct);
            var result = await MapToResponseDtoAsync(inquiry, ct);
            return ApiResponse.Success(result, $"Đã gán thành công {validSeats.Count} ghế cho đơn vé đoàn.");
        }

        #endregion

        #region Payment & Ticket Integration

        public async Task<ApiResponse<GroupBookingPaymentDto>> CreateVietQRPaymentAsync(
            int id,
            string paymentType,
            decimal? customAmount,
            int? currentUserId,
            CancellationToken ct = default)
        {
            var inquiry = await _context.GroupSaleRequests
                .Include(g => g.Payments)
                .FirstOrDefaultAsync(g => g.Id == id, ct);

            if (inquiry == null)
            {
                return ApiResponse.Fail<GroupBookingPaymentDto>("Không tìm thấy yêu cầu vé đoàn.");
            }

            if (inquiry.Status == GroupBookingStatus.Completed.ToString() ||
                inquiry.Status == GroupBookingStatus.Cancelled.ToString() ||
                inquiry.Status == GroupBookingStatus.Rejected.ToString() ||
                inquiry.Status == GroupBookingStatus.Expired.ToString())
            {
                return ApiResponse.Fail<GroupBookingPaymentDto>("Đơn vé đoàn đã hoàn tất, bị hủy hoặc đã hết hạn hiệu lực. Không thể tạo thêm yêu cầu thanh toán.");
            }

            if (inquiry.Status == GroupBookingStatus.AwaitingPayment.ToString() && inquiry.PaidAmount <= 0)
            {
                var now = DateTime.UtcNow;
                var isExpired = (inquiry.CustomerConfirmedAt.HasValue && inquiry.CustomerConfirmedAt.Value.AddHours(1) < now) ||
                                (inquiry.QuotationExpiresAt.HasValue && inquiry.QuotationExpiresAt.Value < now);
                if (isExpired)
                {
                    inquiry.Status = GroupBookingStatus.Expired.ToString();
                    inquiry.UpdatedAt = now;
                    await _context.SaveChangesAsync(ct);
                    return ApiResponse.Fail<GroupBookingPaymentDto>("Đã hết thời hạn 1 giờ nộp tiền cọc. Mã thanh toán VietQR đã bị vô hiệu hóa.");
                }
            }

            decimal paymentAmount = 0;
            var pType = paymentType.Trim();

            if (customAmount.HasValue && customAmount.Value > 0)
            {
                paymentAmount = customAmount.Value;
            }
            else if (pType.Equals("Deposit", StringComparison.OrdinalIgnoreCase))
            {
                paymentAmount = inquiry.DepositAmount ?? Math.Round((inquiry.TotalAmount ?? 0) * 0.3m, 0);
            }
            else if (pType.Equals("Remaining", StringComparison.OrdinalIgnoreCase))
            {
                paymentAmount = inquiry.RemainingAmount ?? Math.Max(0, (inquiry.TotalAmount ?? 0) - inquiry.PaidAmount);
            }
            else
            {
                paymentAmount = inquiry.TotalAmount ?? 0;
            }

            if (paymentAmount <= 0)
            {
                return ApiResponse.Fail<GroupBookingPaymentDto>("Số tiền thanh toán phải lớn hơn 0.");
            }

            var bankId = _configuration["VietQR:BankId"] ?? "MB";
            var accountNo = _configuration["VietQR:AccountNo"] ?? "0382300380";
            var template = _configuration["VietQR:Template"] ?? "compact2";
            var accountName = _configuration["VietQR:AccountName"] ?? "VU DUC THINH";

            var paymentCount = inquiry.Payments.Count + 1;
            var paymentCode = $"PAY-{inquiry.RequestCode}-{paymentCount:D2}";
            var transferContent = inquiry.RequestCode.Replace("-", "");

            var qrUrl = $"https://img.vietqr.io/image/{bankId}-{accountNo}-{template}.png?amount={Convert.ToInt64(paymentAmount)}&addInfo={transferContent}&accountName={Uri.EscapeDataString(accountName)}";

            var payment = new GroupBookingPayment
            {
                GroupSaleRequestId = inquiry.Id,
                PaymentCode = paymentCode,
                PaymentType = pType,
                Amount = paymentAmount,
                PaymentMethod = "VietQR",
                Status = "Pending",
                QrImageUrl = qrUrl,
                TransferContent = transferContent,
                CreatedAt = DateTime.UtcNow
            };

            _context.GroupBookingPayments.Add(payment);

            _context.GroupBookingLogs.Add(new GroupBookingLog
            {
                GroupSaleRequestId = inquiry.Id,
                UserId = currentUserId,
                Action = "CreatedPaymentRequest",
                PreviousStatus = inquiry.Status,
                NewStatus = inquiry.Status,
                Notes = $"Tạo yêu cầu thanh toán {pType} ({paymentAmount:N0}đ) qua VietQR. Mã giao dịch: {paymentCode}.",
                CreatedAt = DateTime.UtcNow
            });

            await _context.SaveChangesAsync(ct);

            var dto = new GroupBookingPaymentDto
            {
                Id = payment.Id,
                PaymentCode = payment.PaymentCode,
                PaymentType = payment.PaymentType,
                Amount = payment.Amount,
                PaymentMethod = payment.PaymentMethod,
                Status = payment.Status,
                QrImageUrl = payment.QrImageUrl,
                TransferContent = payment.TransferContent,
                CreatedAt = payment.CreatedAt
            };

            return ApiResponse.Success(dto, "Đã tạo mã thanh toán VietQR thành công.");
        }

        public async Task<ApiResponse<GroupSaleResponseDto>> ConfirmPaymentAsync(
            int id,
            int paymentId,
            string? transactionRef,
            int currentUserId,
            CancellationToken ct = default)
        {
            var inquiry = await _context.GroupSaleRequests
                .Include(g => g.Payments)
                .Include(g => g.Logs)
                .FirstOrDefaultAsync(g => g.Id == id, ct);

            if (inquiry == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không tìm thấy yêu cầu vé đoàn.");
            }

            if (inquiry.Status == GroupBookingStatus.Completed.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Đơn vé đoàn này đã hoàn tất trước đó, không thể ghi nhận thêm thanh toán.");
            }

            var payment = inquiry.Payments.FirstOrDefault(p => p.Id == paymentId);
            if (payment == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không tìm thấy giao dịch thanh toán.");
            }

            if (payment.Status == "Paid")
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Giao dịch này đã được xác nhận thanh toán trước đó.");
            }

            // Confirm payment
            payment.Status = "Paid";
            payment.ConfirmedByUserId = currentUserId;
            payment.ConfirmedAt = DateTime.UtcNow;
            if (!string.IsNullOrWhiteSpace(transactionRef))
            {
                var cleanRef = transactionRef.Trim();
                var isDuplicateRef = await _context.GroupBookingPayments.AnyAsync(p =>
                    p.TransactionReference == cleanRef && p.Status == "Paid" && p.Id != payment.Id, ct);
                if (isDuplicateRef)
                {
                    return ApiResponse.Fail<GroupSaleResponseDto>($"Mã giao dịch tham chiếu '{cleanRef}' đã được ghi nhận trong một thanh toán thành công khác.");
                }
                payment.TransactionReference = cleanRef;
            }
            else
            {
                payment.TransactionReference = $"REF-{inquiry.RequestCode}-{DateTime.UtcNow:yyMMddHHmmss}";
            }

            // Recalculate paid & remaining amounts
            inquiry.PaidAmount += payment.Amount;
            inquiry.RemainingAmount = Math.Max(0, (inquiry.TotalAmount ?? 0) - inquiry.PaidAmount);

            if (inquiry.PaidAmount >= (inquiry.TotalAmount ?? 0))
            {
                inquiry.PaymentStatus = GroupPaymentStatus.Paid.ToString();
            }
            else if (inquiry.PaidAmount > 0)
            {
                inquiry.PaymentStatus = GroupPaymentStatus.PartiallyPaid.ToString();
            }

            _context.GroupBookingLogs.Add(new GroupBookingLog
            {
                GroupSaleRequestId = inquiry.Id,
                UserId = currentUserId,
                Action = "ConfirmedPayment",
                PreviousStatus = inquiry.Status,
                NewStatus = inquiry.Status,
                Notes = $"Xác nhận đã thu {payment.Amount:N0}đ ({payment.PaymentType}) qua {payment.PaymentMethod}. Tổng đã thu: {inquiry.PaidAmount:N0}đ.",
                CreatedAt = DateTime.UtcNow
            });

            // If minimum condition satisfied (Deposit received or fully paid) and still in AwaitingPayment, auto-confirm reservation/seat holds
            if (inquiry.Status == GroupBookingStatus.AwaitingPayment.ToString() &&
                inquiry.PaidAmount >= (inquiry.DepositAmount ?? 0))
            {
                inquiry.Status = GroupBookingStatus.Confirmed.ToString();
            }

            // Strictly issue tickets ONLY when 100% of TOTAL AMOUNT is paid (Deposit only holds seats!)
            if (inquiry.PaidAmount >= (inquiry.TotalAmount ?? 0) &&
                !string.IsNullOrWhiteSpace(inquiry.AllocatedSeatIds) &&
                inquiry.ShowtimeId.HasValue &&
                inquiry.TicketStatus == GroupTicketStatus.Unissued.ToString())
            {
                await ExecuteIssueTicketsInternalAsync(inquiry, currentUserId, ct);
            }

            // Auto-finalize pending reschedule when RescheduleDifference is paid
            if (payment.PaymentType == "RescheduleDifference" &&
                inquiry.RescheduleStatus == GroupRescheduleStatus.ReschedulePendingPayment &&
                inquiry.RescheduleTargetShowtimeId.HasValue)
            {
                var targetSeatIds = !string.IsNullOrWhiteSpace(inquiry.RescheduleAllocatedSeatIds)
                    ? inquiry.RescheduleAllocatedSeatIds.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList()
                    : new List<int>();
                await FinalizeApprovedRescheduleAsync(inquiry, inquiry.RescheduleTargetShowtimeId.Value, targetSeatIds, currentUserId, ct);
            }

            inquiry.UpdatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync(ct);

            try
            {
                await _notificationHub.Clients.All.SendAsync("GroupBookingPaymentUpdated", new
                {
                    groupBookingId = inquiry.Id,
                    requestCode = inquiry.RequestCode,
                    paidAmount = inquiry.PaidAmount,
                    remainingAmount = inquiry.RemainingAmount,
                    paymentStatus = inquiry.PaymentStatus,
                    status = inquiry.Status,
                    ticketStatus = inquiry.TicketStatus,
                    amountReceived = payment.Amount
                }, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to broadcast GroupBookingPaymentUpdated via NotificationHub");
            }

            var result = await MapToResponseDtoAsync(inquiry, ct);
            return ApiResponse.Success(result, $"Xác nhận thanh toán thành công {payment.Amount:N0}đ.");
        }

        public async Task<ApiResponse<GroupSaleResponseDto>> IssueTicketsAsync(int id, int currentUserId, CancellationToken ct = default)
        {
            var inquiry = await _context.GroupSaleRequests
                .Include(g => g.ConfirmedBooking)
                .Include(g => g.Logs)
                .FirstOrDefaultAsync(g => g.Id == id, ct);

            if (inquiry == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không tìm thấy yêu cầu vé đoàn.");
            }

            if (inquiry.Status == GroupBookingStatus.Completed.ToString() ||
                inquiry.Status == GroupBookingStatus.Cancelled.ToString() ||
                inquiry.Status == GroupBookingStatus.Rejected.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Đơn vé đoàn đã hoàn tất hoặc kết thúc, không thể phát hành vé.");
            }

            if (inquiry.TicketStatus == GroupTicketStatus.Issued.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Vé đã được phát hành cho đơn hàng này trước đó.");
            }

            if (!inquiry.ShowtimeId.HasValue || string.IsNullOrWhiteSpace(inquiry.AllocatedSeatIds))
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Vui lòng bố trí suất chiếu và danh sách ghế trước khi phát hành vé.");
            }

            await ExecuteIssueTicketsInternalAsync(inquiry, currentUserId, ct);
            await _context.SaveChangesAsync(ct);

            var result = await MapToResponseDtoAsync(inquiry, ct);
            return ApiResponse.Success(result, "Phát hành vé điện tử và mã QR đoàn thành công.");
        }

        private async Task ExecuteIssueTicketsInternalAsync(GroupSaleRequest inquiry, int currentUserId, CancellationToken ct)
        {
            var showtimeId = inquiry.ShowtimeId!.Value;
            var seatIds = inquiry.AllocatedSeatIds!.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(int.Parse).ToList();

            // Ensure booking record exists in main Bookings table to integrate with existing check-in / seat maps
            var booking = await _context.Bookings
                .Include(b => b.BookingSeats)
                .FirstOrDefaultAsync(b => b.BookingCode == inquiry.RequestCode, ct);

            if (booking == null)
            {
                // Fallback to system admin user ID if inquiry has no associated user
                var fallbackUserId = inquiry.UserId ?? currentUserId;
                if (fallbackUserId <= 0) fallbackUserId = 1;

                booking = new Booking
                {
                    BookingCode = inquiry.RequestCode,
                    UserId = fallbackUserId,
                    ShowtimeId = showtimeId,
                    TotalAmount = inquiry.TotalAmount ?? 0,
                    BookingStatus = BookingStatus.Confirmed.ToString(),
                    ServiceFee = 0,
                    DiscountAmount = inquiry.DiscountAmount ?? 0,
                    QRCodeUrl = $"https://api.qrserver.com/v1/create-qr-code/?size=250x250&data={inquiry.RequestCode}",
                    CreatedAt = DateTime.UtcNow
                };

                _context.Bookings.Add(booking);
                await _context.SaveChangesAsync(ct);

                // Add BookingSeats and Tickets
                var unitPrice = inquiry.TicketUnitPrice ?? (inquiry.TicketSubtotal.HasValue && seatIds.Count > 0 ? inquiry.TicketSubtotal.Value / seatIds.Count : 85000);
                var seatEntities = await _context.Seats.Where(s => seatIds.Contains(s.SeatId)).ToListAsync(ct);

                foreach (var seat in seatEntities)
                {
                    var bookingSeat = new BookingSeat
                    {
                        BookingId = booking.BookingId,
                        SeatId = seat.SeatId,
                        UnitPrice = unitPrice
                    };
                    _context.BookingSeats.Add(bookingSeat);
                    await _context.SaveChangesAsync(ct);

                    var ticket = new Ticket
                    {
                        TicketCode = $"{inquiry.RequestCode}-{seat.SeatCode}",
                        Price = unitPrice,
                        BookingId = booking.BookingId,
                        BookingSeatId = bookingSeat.BookingSeatId
                    };
                    _context.Tickets.Add(ticket);
                }

                await _context.SaveChangesAsync(ct);
            }

            inquiry.ConfirmedBookingId = booking.BookingId;
            inquiry.TicketStatus = GroupTicketStatus.Issued.ToString();
            inquiry.Status = GroupBookingStatus.Confirmed.ToString();

            _context.GroupBookingLogs.Add(new GroupBookingLog
            {
                GroupSaleRequestId = inquiry.Id,
                UserId = currentUserId,
                Action = "IssuedTickets",
                PreviousStatus = inquiry.Status,
                NewStatus = inquiry.Status,
                Notes = $"Phát hành {seatIds.Count} vé điện tử thành công liên kết mã Booking #{booking.BookingId}.",
                CreatedAt = DateTime.UtcNow
            });

            // Unlock any in-memory Redis/MemoryCache holds and notify clients through SignalR SeatHub
            try
            {
                await _seatLockService.UnlockMultipleSeatsAsync(showtimeId, seatIds, "SYSTEM", string.Empty, force: true);
                await _hubContext.Clients.All.SendAsync("BookingConfirmed", showtimeId, seatIds, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to broadcast seat confirmation via SignalR for group booking #{Id}", inquiry.Id);
            }
        }

        public async Task<ApiResponse<GroupSaleResponseDto>> CheckInTicketAsync(int id, string? codeOrId, int currentUserId, CancellationToken ct = default)
        {
            var inquiry = await _context.GroupSaleRequests
                .Include(g => g.ConfirmedBooking)
                .Include(g => g.Logs)
                .FirstOrDefaultAsync(g => g.Id == id, ct);

            if (inquiry == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không tìm thấy yêu cầu vé đoàn.");
            }

            if (inquiry.Status == GroupBookingStatus.Completed.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Đơn đoàn này đã hoàn tất, không thể thực hiện check-in lại.");
            }

            if (inquiry.TicketStatus == GroupTicketStatus.Used.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("VÉ ĐOÀN NÀY ĐÃ ĐƯỢC CHECK-IN TOÀN BỘ TRƯỚC ĐÓ!");
            }

            if (inquiry.TicketStatus != GroupTicketStatus.Issued.ToString() && inquiry.TicketStatus != GroupTicketStatus.PartiallyUsed.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>($"Vé chưa được phát hành hoặc đang ở trạng thái '{inquiry.TicketStatus}'.");
            }

            inquiry.TicketStatus = GroupTicketStatus.Used.ToString();
            inquiry.Status = GroupBookingStatus.InProgress.ToString();
            inquiry.UpdatedAt = DateTime.UtcNow;

            if (inquiry.ConfirmedBookingId.HasValue)
            {
                var booking = await _context.Bookings.FindAsync(new object[] { inquiry.ConfirmedBookingId.Value }, ct);
                if (booking != null)
                {
                    booking.BookingStatus = "CheckedIn";
                }
            }

            _context.GroupBookingLogs.Add(new GroupBookingLog
            {
                GroupSaleRequestId = inquiry.Id,
                UserId = currentUserId,
                Action = "CheckIn",
                PreviousStatus = inquiry.Status,
                NewStatus = inquiry.Status,
                Notes = $"Nhân viên đã soát vé và đón đoàn vào phòng chiếu. Chuyển sang đang phục vụ (InProgress).",
                CreatedAt = DateTime.UtcNow
            });

            await _context.SaveChangesAsync(ct);
            var result = await MapToResponseDtoAsync(inquiry, ct);
            return ApiResponse.Success(result, "CHECK-IN VÉ ĐOÀN THÀNH CÔNG! ĐÓN ĐOÀN VÀO PHÒNG CHIẾU.");
        }

        public async Task<ApiResponse<GroupSaleResponseDto>> CompleteBookingAsync(int id, int currentUserId, CancellationToken ct = default)
        {
            var inquiry = await _context.GroupSaleRequests
                .Include(g => g.Logs)
                .FirstOrDefaultAsync(g => g.Id == id, ct);

            if (inquiry == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không tìm thấy yêu cầu vé đoàn.");
            }

            if (inquiry.Status == GroupBookingStatus.Completed.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Đơn đoàn này đã hoàn tất trước đó.");
            }

            var previousStatus = inquiry.Status;
            inquiry.Status = GroupBookingStatus.Completed.ToString();
            inquiry.UpdatedAt = DateTime.UtcNow;

            _context.GroupBookingLogs.Add(new GroupBookingLog
            {
                GroupSaleRequestId = inquiry.Id,
                UserId = currentUserId,
                Action = "Completed",
                PreviousStatus = previousStatus,
                NewStatus = inquiry.Status,
                Notes = "Đã hoàn thành nghĩa vụ giao dịch, đối soát doanh thu và đóng đơn đoàn.",
                CreatedAt = DateTime.UtcNow
            });

            await _context.SaveChangesAsync(ct);
            var result = await MapToResponseDtoAsync(inquiry, ct);
            return ApiResponse.Success(result, "Đã đóng đơn vé đoàn hoàn tất thành công.");
        }

        public async Task<ApiResponse<GroupSaleResponseDto>> CancelBookingAsync(int id, string? reason, int currentUserId, CancellationToken ct = default)
        {
            var inquiry = await _context.GroupSaleRequests
                .Include(g => g.ConfirmedBooking)
                .Include(g => g.Payments)
                .Include(g => g.Logs)
                .FirstOrDefaultAsync(g => g.Id == id, ct);

            if (inquiry == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không tìm thấy yêu cầu vé đoàn.");
            }

            if (inquiry.Status == GroupBookingStatus.Cancelled.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Đơn đã ở trạng thái hủy trước đó.");
            }

            if (inquiry.TicketStatus == GroupTicketStatus.Used.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Vé đoàn đã sử dụng, không thể hủy đơn.");
            }

            var previousStatus = inquiry.Status;
            inquiry.Status = GroupBookingStatus.Cancelled.ToString();
            inquiry.TicketStatus = GroupTicketStatus.Cancelled.ToString();
            inquiry.UpdatedAt = DateTime.UtcNow;

            // Release confirmed booking if any
            if (inquiry.ConfirmedBookingId.HasValue)
            {
                var booking = await _context.Bookings
                    .Include(b => b.BookingSeats)
                    .FirstOrDefaultAsync(b => b.BookingId == inquiry.ConfirmedBookingId.Value, ct);

                if (booking != null)
                {
                    booking.BookingStatus = BookingStatus.Cancelled.ToString();
                    var seatIds = booking.BookingSeats.Select(bs => bs.SeatId).ToList();

                    try
                    {
                        await _seatLockService.UnlockMultipleSeatsAsync(booking.ShowtimeId, seatIds, "SYSTEM", string.Empty, force: true);
                        await _hubContext.Clients.All.SendAsync("BookingCancelled", booking.ShowtimeId, seatIds, ct);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to broadcast cancellation for booking #{Id}", booking.BookingId);
                    }
                }
            }

            // Cancel pending payments
            foreach (var p in inquiry.Payments.Where(p => p.Status == "Pending"))
            {
                p.Status = "Cancelled";
            }

            _context.GroupBookingLogs.Add(new GroupBookingLog
            {
                GroupSaleRequestId = inquiry.Id,
                UserId = currentUserId,
                Action = "Cancelled",
                PreviousStatus = previousStatus,
                NewStatus = inquiry.Status,
                Notes = $"Đã hủy đơn đoàn. Lý do: {reason ?? "Theo yêu cầu khách hàng hoặc quá hạn"}. Ghế ngồi đã được giải phóng.",
                CreatedAt = DateTime.UtcNow
            });

            await _context.SaveChangesAsync(ct);
            var result = await MapToResponseDtoAsync(inquiry, ct);
            return ApiResponse.Success(result, "Đã hủy đơn vé đoàn và giải phóng ghế thành công.");
        }

        public async Task<ApiResponse<GroupSaleResponseDto>> UpdateStatusWithGuardAsync(
            int id,
            string newStatus,
            string? notes,
            int currentUserId,
            string userRole,
            CancellationToken ct = default)
        {
            var inquiry = await _context.GroupSaleRequests
                .Include(g => g.ConfirmedBooking)
                .Include(g => g.Payments)
                .Include(g => g.Logs)
                .FirstOrDefaultAsync(g => g.Id == id, ct);

            if (inquiry == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không tìm thấy yêu cầu vé đoàn.");
            }

            if (!ValidateStateTransition(inquiry, newStatus, userRole, out var errorMsg))
            {
                return ApiResponse.Fail<GroupSaleResponseDto>(errorMsg);
            }

            var previousStatus = inquiry.Status;
            inquiry.Status = newStatus;
            if (!string.IsNullOrWhiteSpace(notes))
            {
                inquiry.StaffNotes = string.IsNullOrWhiteSpace(inquiry.StaffNotes)
                    ? notes.Trim()
                    : $"{inquiry.StaffNotes}\n[{DateTime.UtcNow:dd/MM HH:mm}]: {notes.Trim()}";
            }
            inquiry.UpdatedAt = DateTime.UtcNow;

            if (newStatus == GroupBookingStatus.Cancelled.ToString())
            {
                inquiry.CancellationReason = notes ?? "Nhân viên hủy đơn";
                inquiry.TicketStatus = GroupTicketStatus.Cancelled.ToString();
                foreach (var p in inquiry.Payments.Where(p => p.Status == "Pending"))
                {
                    p.Status = "Cancelled";
                }
            }
            else if (newStatus == GroupBookingStatus.Rejected.ToString())
            {
                inquiry.CustomerRejectionReason = notes ?? "Từ chối yêu cầu";
            }

            _context.GroupBookingLogs.Add(new GroupBookingLog
            {
                GroupSaleRequestId = inquiry.Id,
                UserId = currentUserId,
                Action = $"StatusChangedTo{newStatus}",
                PreviousStatus = previousStatus,
                NewStatus = newStatus,
                Notes = notes ?? $"Chuyển trạng thái từ {previousStatus} sang {newStatus}.",
                CreatedAt = DateTime.UtcNow
            });

            await _context.SaveChangesAsync(ct);
            var result = await MapToResponseDtoAsync(inquiry, ct);
            return ApiResponse.Success(result, $"Đã chuyển trạng thái sang '{newStatus}' thành công.");
        }

        public async Task<ApiResponse<List<HallSurveyResultDto>>> SurveyHallsAsync(
            int cinemaId,
            DateTime desiredDate,
            string? desiredTimeSlot,
            int? movieId,
            int estimatedTickets,
            int? durationMinutes = null,
            int? requestId = null,
            CancellationToken ct = default)
        {
            var cinema = await _context.Cinemas.FindAsync(new object[] { cinemaId }, ct);
            if (cinema == null || cinema.IsDeleted)
            {
                return ApiResponse.Fail<List<HallSurveyResultDto>>("Rạp chiếu không tồn tại hoặc đã ngừng hoạt động.");
            }

            TimeSpan timeSlot = DateTimeHelper.ParseFlexibleTime(desiredTimeSlot, TimeSpan.FromHours(14));

            var localDate = desiredDate.Date.Add(timeSlot);
            var startTimeUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(localDate, DateTimeKind.Unspecified), ShowtimeSchedulingPolicy.LocalTimeZone);

            int finalDurationMinutes = 120;
            Movie? movie = null;
            if (movieId.HasValue && movieId.Value > 0)
            {
                movie = await _context.Movies.FindAsync(new object[] { movieId.Value }, ct);
                if (movie != null) finalDurationMinutes = movie.Duration;
            }
            if (durationMinutes.HasValue && durationMinutes.Value > 0)
            {
                finalDurationMinutes = durationMinutes.Value;
            }

            var endTimeUtc = startTimeUtc.AddMinutes(finalDurationMinutes);
            var cleanUpBuffer = ShowtimeSchedulingPolicy.CleanUpBufferMinutes;

            bool withinOperatingHours = true;
            string? operatingHoursError = null;
            try
            {
                ShowtimeSchedulingPolicy.ValidateOperatingHours(startTimeUtc, endTimeUtc, cinema);
            }
            catch (Exception ex)
            {
                withinOperatingHours = false;
                operatingHoursError = ex.Message;
            }

            var halls = await _context.Halls
                .Include(h => h.HallType)
                .Where(h => h.CinemaId == cinemaId && !h.IsDeleted)
                .OrderBy(h => h.HallName)
                .ToListAsync(ct);

            var dayStartLocal = desiredDate.Date;
            var dayEndLocal = dayStartLocal.AddDays(1);
            var dayStartUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(dayStartLocal, DateTimeKind.Unspecified), ShowtimeSchedulingPolicy.LocalTimeZone);
            var dayEndUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(dayEndLocal, DateTimeKind.Unspecified), ShowtimeSchedulingPolicy.LocalTimeZone);

            var existingShowtimes = await _context.Showtimes
                .Include(s => s.Movie)
                .Where(s => halls.Select(h => h.HallId).Contains(s.HallId) &&
                            !s.IsDeleted &&
                            s.StartTime >= dayStartUtc && s.StartTime < dayEndUtc)
                .ToListAsync(ct);

            var activeGroupBookings = await _context.GroupSaleRequests
                .Where(g => g.CinemaId == cinemaId &&
                            (!requestId.HasValue || g.Id != requestId.Value) &&
                            g.Status != GroupBookingStatus.Cancelled.ToString() &&
                            g.Status != GroupBookingStatus.Rejected.ToString() &&
                            g.Status != GroupBookingStatus.Expired.ToString() &&
                            g.DesiredDate.HasValue &&
                            g.DesiredDate.Value.Date == desiredDate.Date &&
                            g.AssignedHallId.HasValue)
                .ToListAsync(ct);

            var results = new List<HallSurveyResultDto>();

            foreach (var hall in halls)
            {
                var hallShowtimes = existingShowtimes.Where(s => s.HallId == hall.HallId).ToList();
                var conflictingShowtime = hallShowtimes.FirstOrDefault(s =>
                    ConflictPolicy.Overlaps(startTimeUtc, endTimeUtc, s.StartTime, s.EndTime, cleanUpBuffer));

                GroupSaleRequest? conflictingGroupBooking = null;
                foreach (var gb in activeGroupBookings.Where(g => g.AssignedHallId == hall.HallId))
                {
                    TimeSpan gbTimeSlot = DateTimeHelper.ParseFlexibleTime(gb.DesiredTimeSlot, TimeSpan.FromHours(14));
                    var gbStartLocal = gb.DesiredDate!.Value.Date.Add(gbTimeSlot);
                    var gbStartUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(gbStartLocal, DateTimeKind.Unspecified), ShowtimeSchedulingPolicy.LocalTimeZone);
                    var gbEndUtc = gbStartUtc.AddMinutes(120);

                    if (ConflictPolicy.Overlaps(startTimeUtc, endTimeUtc, gbStartUtc, gbEndUtc, cleanUpBuffer))
                    {
                        conflictingGroupBooking = gb;
                        break;
                    }
                }

                bool isAvailable = true;
                string? conflictReason = null;

                if (!withinOperatingHours)
                {
                    isAvailable = false;
                    conflictReason = operatingHoursError;
                }
                else if (conflictingShowtime != null)
                {
                    isAvailable = false;
                    var sLocal = TimeZoneInfo.ConvertTimeFromUtc(conflictingShowtime.StartTime, ShowtimeSchedulingPolicy.LocalTimeZone);
                    var eLocal = TimeZoneInfo.ConvertTimeFromUtc(conflictingShowtime.EndTime, ShowtimeSchedulingPolicy.LocalTimeZone);
                    conflictReason = $"Xung đột với suất phim \"{conflictingShowtime.Movie?.Title}\" ({sLocal:HH:mm} - {eLocal:HH:mm}) (yêu cầu đệm {cleanUpBuffer} phút).";
                }
                else if (conflictingGroupBooking != null)
                {
                    isAvailable = false;
                    conflictReason = $"Phòng đang được giữ bởi đơn đoàn #{conflictingGroupBooking.RequestCode} ({conflictingGroupBooking.DesiredTimeSlot}).";
                }
                else if (estimatedTickets > hall.Capacity)
                {
                    isAvailable = true;
                    conflictReason = $"Sức chứa phòng ({hall.Capacity} chỗ) nhỏ hơn đoàn ({estimatedTickets} khách) - Hãy chọn thêm phòng để đáp ứng đủ số lượng.";
                }

                results.Add(new HallSurveyResultDto
                {
                    HallId = hall.HallId,
                    HallName = hall.HallName,
                    HallTypeName = hall.HallType?.TypeName ?? "2D",
                    Capacity = hall.Capacity,
                    AvailableSeatCount = hall.Capacity,
                    IsAvailable = isAvailable,
                    ConflictReason = conflictReason,
                    ProposedStartTime = localDate,
                    ProposedEndTime = localDate.AddMinutes(finalDurationMinutes),
                    ExistingShowtimes = hallShowtimes.Select(s => new ExistingShowtimeSlotDto
                    {
                        ShowtimeId = s.ShowtimeId,
                        MovieTitle = s.Movie?.Title ?? "N/A",
                        StartTime = TimeZoneInfo.ConvertTimeFromUtc(s.StartTime, ShowtimeSchedulingPolicy.LocalTimeZone),
                        EndTime = TimeZoneInfo.ConvertTimeFromUtc(s.EndTime, ShowtimeSchedulingPolicy.LocalTimeZone),
                        Status = s.Status
                    }).OrderBy(s => s.StartTime).ToList()
                });
            }

            return ApiResponse.Success(results);
        }

        public async Task<ApiResponse<GroupSaleResponseDto>> ProposeAlternativeAsync(
            int id,
            ProposeAlternativeDto dto,
            int currentUserId,
            CancellationToken ct = default)
        {
            var inquiry = await _context.GroupSaleRequests
                .Include(g => g.ProposedHall)
                .FirstOrDefaultAsync(g => g.Id == id, ct);

            if (inquiry == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không tìm thấy yêu cầu vé đoàn.");
            }

            if (inquiry.Status == GroupBookingStatus.Completed.ToString() ||
                inquiry.Status == GroupBookingStatus.Cancelled.ToString() ||
                inquiry.Status == GroupBookingStatus.Rejected.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Đơn vé đoàn đã hoàn tất hoặc kết thúc, không thể đề xuất phương án mới.");
            }

            inquiry.ProposedDate = dto.ProposedDate;
            inquiry.ProposedTimeSlot = dto.ProposedTimeSlot;

            if (dto.ProposedHallIds != null && dto.ProposedHallIds.Count > 0)
            {
                var cleanIds = dto.ProposedHallIds.Distinct().ToList();
                inquiry.ProposedHallId = cleanIds.First();
                inquiry.AssignedHallId = cleanIds.First();
                inquiry.AssignedHallIds = string.Join(",", cleanIds);
            }
            else
            {
                inquiry.ProposedHallId = dto.ProposedHallId;
                if (dto.ProposedHallId.HasValue)
                {
                    inquiry.AssignedHallId = dto.ProposedHallId.Value;
                    inquiry.AssignedHallIds = dto.ProposedHallId.Value.ToString();
                }
            }

            inquiry.ProposedNotes = dto.Notes;
            inquiry.UpdatedAt = DateTime.UtcNow;

            if (inquiry.Status == GroupBookingStatus.Submitted.ToString())
            {
                inquiry.Status = GroupBookingStatus.UnderReview.ToString();
            }

            var assignedHalls = await GetAssignedHallsAsync(inquiry.AssignedHallIds, inquiry.ProposedHallId, ct);
            var hallNames = assignedHalls.Any()
                ? string.Join(", ", assignedHalls.Select(h => $"{h.HallName} ({h.Capacity} chỗ)"))
                : (dto.ProposedHallId.HasValue
                    ? (await _context.Halls.FindAsync(new object[] { dto.ProposedHallId.Value }, ct))?.HallName ?? "Chưa gán"
                    : "Không đổi phòng");
            var totalCap = assignedHalls.Sum(h => h.Capacity);

            _context.GroupBookingLogs.Add(new GroupBookingLog
            {
                GroupSaleRequestId = inquiry.Id,
                UserId = currentUserId,
                Action = "ProposedAlternative",
                PreviousStatus = inquiry.Status,
                NewStatus = inquiry.Status,
                Notes = $"Đề xuất phương án mới cho khách: Ngày {dto.ProposedDate:dd/MM/yyyy}, Giờ {dto.ProposedTimeSlot}, Phòng: {hallNames}{(totalCap > 0 ? $" (Tổng {totalCap} chỗ)" : "")}. Ghi chú: {dto.Notes}",
                CreatedAt = DateTime.UtcNow
            });

            await _context.SaveChangesAsync(ct);
            var result = await MapToResponseDtoAsync(inquiry, ct);
            return ApiResponse.Success(result, "Đã lưu phương án đề xuất cho khách hàng thành công.");
        }

        public async Task<ApiResponse<GroupSaleResponseDto>> AssignHallsAsync(
            int id,
            List<int> hallIds,
            int currentUserId,
            CancellationToken ct = default)
        {
            var inquiry = await _context.GroupSaleRequests
                .Include(g => g.Cinema)
                .Include(g => g.Logs)
                .FirstOrDefaultAsync(g => g.Id == id, ct);

            if (inquiry == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không tìm thấy yêu cầu vé đoàn.");
            }

            if (inquiry.Status == GroupBookingStatus.Completed.ToString() ||
                inquiry.Status == GroupBookingStatus.Cancelled.ToString() ||
                inquiry.Status == GroupBookingStatus.Rejected.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Đơn vé đoàn đã hoàn tất hoặc kết thúc, không thể thay đổi phòng chiếu.");
            }

            if (hallIds == null || !hallIds.Any())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Vui lòng chọn ít nhất một phòng chiếu.");
            }

            var cleanHallIds = hallIds.Distinct().ToList();
            var halls = await _context.Halls
                .Where(h => cleanHallIds.Contains(h.HallId))
                .ToListAsync(ct);

            if (halls.Count != cleanHallIds.Count)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Một số phòng chiếu đã chọn không tồn tại.");
            }

            inquiry.AssignedHallIds = string.Join(",", cleanHallIds);
            inquiry.AssignedHallId = cleanHallIds.First();
            inquiry.ProposedHallId = cleanHallIds.First();
            inquiry.UpdatedAt = DateTime.UtcNow;

            var hallNames = string.Join(", ", halls.Select(h => $"{h.HallName} ({h.Capacity} chỗ)"));
            var totalCapacity = halls.Sum(h => h.Capacity);

            _context.GroupBookingLogs.Add(new GroupBookingLog
            {
                GroupSaleRequestId = inquiry.Id,
                UserId = currentUserId,
                Action = "AssignedMultipleHalls",
                PreviousStatus = inquiry.Status,
                NewStatus = inquiry.Status,
                Notes = $"Đã chỉ định {halls.Count} phòng chiếu cho đoàn: {hallNames}. Tổng sức chứa: {totalCapacity} ghế.",
                CreatedAt = DateTime.UtcNow
            });

            await _context.SaveChangesAsync(ct);
            var result = await MapToResponseDtoAsync(inquiry, ct);
            return ApiResponse.Success(result, $"Đã gán thành công {halls.Count} phòng ({totalCapacity} chỗ) cho đoàn.");
        }

        public async Task<ApiResponse<GroupSaleResponseDto>> ApproveRefundAsync(
            int id,
            int currentUserId,
            CancellationToken ct = default)
        {
            var inquiry = await _context.GroupSaleRequests
                .Include(g => g.Payments).ThenInclude(p => p.ConfirmedByUser)
                .Include(g => g.Logs).ThenInclude(l => l.User)
                .FirstOrDefaultAsync(g => g.Id == id, ct);

            if (inquiry == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không tìm thấy yêu cầu vé đoàn.");
            }

            if (inquiry.PaymentStatus == GroupPaymentStatus.Refunded.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Đơn này đã được hoàn tiền thành công trước đó.");
            }

            // KIỂM TRA ĐIỀU KIỆN HỦY Ở BACKEND
            var firstPaidPayment = inquiry.Payments
                .Where(p => (p.PaymentType == "Deposit" || p.PaymentType == "Full") && p.Status == "Paid")
                .OrderBy(p => p.ConfirmedAt ?? p.CreatedAt)
                .FirstOrDefault();

            if (inquiry.PaidAmount <= 0 || firstPaidPayment == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Yêu cầu không hợp lệ: Đơn hàng chưa phát sinh thanh toán tiền cọc thành công.");
            }

            var depositPaidAt = firstPaidPayment.ConfirmedAt ?? firstPaidPayment.CreatedAt;
            var requestedAt = inquiry.RefundRequestedAt ?? DateTime.UtcNow;
            var elapsed = requestedAt - depositPaidAt;
            if (elapsed.TotalMinutes > 60.0)
            {
                var elapsedHours = Math.Floor(elapsed.TotalHours);
                var elapsedMins = elapsed.Minutes;
                var timeStr = elapsedHours > 0 ? $"{elapsedHours} giờ {elapsedMins} phút" : $"{elapsedMins} phút";
                return ApiResponse.Fail<GroupSaleResponseDto>(
                    $"Yêu cầu hoàn cọc vi phạm chính sách: Thời điểm gửi yêu cầu cách thời điểm cọc {timeStr} (vượt quá hạn 1 giờ). Rạp từ chối duyệt hoàn cọc.");
            }

            if (inquiry.TicketStatus == GroupTicketStatus.Used.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Vé đoàn đã sử dụng hết tại rạp, không thể hoàn tiền.");
            }

            if (inquiry.Status != "RefundPending" && inquiry.PaymentStatus != GroupPaymentStatus.RefundPending.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Chỉ có thể duyệt khi đơn đang ở trạng thái Chờ duyệt hoàn tiền (RefundPending).");
            }

            var refundAmount = inquiry.RefundAmount ?? inquiry.PaidAmount;
            var currentUser = await _context.Users.FindAsync(new object[] { currentUserId }, ct);
            var staffName = currentUser?.FullName ?? "Admin";

            // Sau khi duyệt, chuyển trạng thái sang RefundProcessing
            var previousStatus = inquiry.Status;
            inquiry.Status = GroupBookingStatus.RefundProcessing.ToString();
            inquiry.PaymentStatus = GroupPaymentStatus.RefundProcessing.ToString();
            inquiry.UpdatedAt = DateTime.UtcNow;

            _context.GroupBookingLogs.Add(new GroupBookingLog
            {
                GroupSaleRequestId = inquiry.Id,
                UserId = currentUserId,
                Action = "RefundApproved",
                PreviousStatus = previousStatus,
                NewStatus = "RefundProcessing",
                Notes = $"{staffName} đã kiểm tra xác minh điều kiện hoàn cọc (gửi trong 1 giờ kể từ khi cọc). Đã DUYỆT yêu cầu hoàn cọc {refundAmount:N0}đ. Trạng thái chuyển sang 'Đang xử lý hoàn tiền' (RefundProcessing). Chờ kế toán/thủ quỹ chuyển khoản và đối soát.",
                CreatedAt = DateTime.UtcNow
            });

            await _context.SaveChangesAsync(ct);

            try
            {
                await _notificationHub.Clients.All.SendAsync("GroupBookingPaymentUpdated", new
                {
                    groupBookingId = inquiry.Id,
                    requestCode = inquiry.RequestCode,
                    paidAmount = inquiry.PaidAmount,
                    remainingAmount = inquiry.RemainingAmount,
                    paymentStatus = inquiry.PaymentStatus,
                    status = inquiry.Status,
                    ticketStatus = inquiry.TicketStatus,
                    amountReceived = 0,
                    refundAmount = refundAmount
                }, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to broadcast refund approval for group booking #{Id}", inquiry.Id);
            }

            var result = await MapToResponseDtoAsync(inquiry, ct);
            return ApiResponse.Success(result, $"Đã duyệt yêu cầu hoàn cọc {refundAmount:N0}đ thành công! Đơn chuyển sang trạng thái Đang xử lý hoàn tiền (RefundProcessing).");
        }

        public async Task<ApiResponse<GroupSaleResponseDto>> RejectRefundAsync(
            int id,
            GroupBookingRejectRefundDto dto,
            int currentUserId,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(dto.Reason))
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Vui lòng cung cấp lý do từ chối hoàn tiền rõ ràng.");
            }

            var inquiry = await _context.GroupSaleRequests
                .Include(g => g.Payments).ThenInclude(p => p.ConfirmedByUser)
                .Include(g => g.Logs).ThenInclude(l => l.User)
                .FirstOrDefaultAsync(g => g.Id == id, ct);

            if (inquiry == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không tìm thấy yêu cầu vé đoàn.");
            }

            if (inquiry.PaymentStatus == GroupPaymentStatus.Refunded.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Đơn này đã được hoàn tiền trước đó, không thể từ chối.");
            }

            var previousStatus = inquiry.Status;
            var currentUser = await _context.Users.FindAsync(new object[] { currentUserId }, ct);
            var staffName = currentUser?.FullName ?? "Admin";

            inquiry.RefundNotes = $"Admin từ chối hoàn tiền: {dto.Reason}";
            inquiry.PaymentStatus = inquiry.PaidAmount > 0 ? GroupPaymentStatus.Paid.ToString() : GroupPaymentStatus.Unpaid.ToString();
            inquiry.Status = GroupBookingStatus.Cancelled.ToString();
            inquiry.UpdatedAt = DateTime.UtcNow;

            _context.GroupBookingLogs.Add(new GroupBookingLog
            {
                GroupSaleRequestId = inquiry.Id,
                UserId = currentUserId,
                Action = "RefundRejected",
                PreviousStatus = previousStatus,
                NewStatus = inquiry.Status,
                Notes = $"{staffName} đã TỪ CHỐI hoàn cọc. Lý do: {dto.Reason}. Tiền cọc được giữ lại theo quy định rạp.",
                CreatedAt = DateTime.UtcNow
            });

            await _context.SaveChangesAsync(ct);

            var result = await MapToResponseDtoAsync(inquiry, ct);
            return ApiResponse.Success(result, $"Đã từ chối yêu cầu hoàn cọc cho đoàn {inquiry.RequestCode}.");
        }

        public async Task<ApiResponse<GroupSaleResponseDto>> ConfirmRefundAsync(
            int id,
            GroupBookingConfirmRefundDto dto,
            int currentUserId,
            CancellationToken ct = default)
        {
            // Nếu admin/thủ quỹ quét mã VietQR và không nhập mã GD, tự động sinh mã đối soát duy nhất cho giao dịch hoàn tiền
            var cleanRef = !string.IsNullOrWhiteSpace(dto.TransactionReference)
                ? dto.TransactionReference.Trim()
                : $"QR-REF-{DateTime.UtcNow:yyyyMMddHHmmss}-{new Random().Next(100, 999)}";

            using var tx = await _context.Database.BeginTransactionAsync(ct);

            var inquiry = await _context.GroupSaleRequests
                .Include(g => g.Payments).ThenInclude(p => p.ConfirmedByUser)
                .Include(g => g.Logs).ThenInclude(l => l.User)
                .FirstOrDefaultAsync(g => g.Id == id, ct);

            if (inquiry == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không tìm thấy yêu cầu vé đoàn.");
            }

            if (inquiry.Status == GroupBookingStatus.Completed.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Đơn vé đoàn đã hoàn tất, không thể xử lý hoàn tiền tại quy trình này.");
            }

            if (inquiry.PaidAmount <= 0)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Đơn hàng chưa phát sinh thanh toán, không cần hoàn tiền.");
            }

            // KIỂM TRA ĐIỀU KIỆN HOÀN TIỀN Ở BACKEND
            var firstPaidPayment = inquiry.Payments
                .Where(p => (p.PaymentType == "Deposit" || p.PaymentType == "Full") && p.Status == "Paid")
                .OrderBy(p => p.ConfirmedAt ?? p.CreatedAt)
                .FirstOrDefault();

            if (firstPaidPayment == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Đơn hàng không có giao dịch đặt cọc thành công.");
            }

            var depositPaidAt = firstPaidPayment.ConfirmedAt ?? firstPaidPayment.CreatedAt;
            var requestedAt = inquiry.RefundRequestedAt ?? DateTime.UtcNow;
            var elapsed = requestedAt - depositPaidAt;
            if (elapsed.TotalMinutes > 60.0)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>(
                    $"Yêu cầu hoàn cọc vi phạm chính sách: Thời điểm gửi yêu cầu cách thời điểm cọc {elapsed.TotalMinutes:F0} phút (> 1 giờ). Không thể thực hiện hoàn tiền.");
            }

            // Chỉ cho xác nhận khi đơn ở RefundProcessing hoặc RefundPending
            if (inquiry.Status != "RefundProcessing" && inquiry.Status != "RefundPending" &&
                inquiry.PaymentStatus != "RefundProcessing" && inquiry.PaymentStatus != "RefundPending")
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Chỉ có thể xác nhận đã chuyển khoản khi đơn đã được duyệt hoàn tiền (RefundProcessing).");
            }

            // Chống hoàn tiền trùng: Kiểm tra trạng thái và bản ghi đã Refunded
            if (inquiry.PaymentStatus == GroupPaymentStatus.Refunded.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Đơn vé đoàn này đã được xác nhận hoàn tiền thành công trước đó (chống hoàn trùng).");
            }

            var alreadyRefunded = await _context.GroupBookingPayments.AnyAsync(p =>
                p.GroupSaleRequestId == inquiry.Id && p.PaymentType == "Refund" && (p.Status == "Refunded" || p.Status == "Paid"), ct);

            if (alreadyRefunded)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Hệ thống đã ghi nhận giao dịch hoàn tiền thành công cho đơn này, không thể hoàn trùng.");
            }

            // Kiểm tra trùng mã tham chiếu giao dịch ngân hàng thực tế
            var isDuplicateRef = await _context.GroupBookingPayments.AnyAsync(p =>
                p.TransactionReference == cleanRef && (p.Status == "Refunded" || p.Status == "Paid"), ct);

            if (isDuplicateRef)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>($"Mã giao dịch ngân hàng '{cleanRef}' đã được ghi nhận trong một giao dịch khác.");
            }

            // Số tiền hoàn do Server tính toán: 100% tiền cọc đã thu (không tin client)
            var refundAmount = inquiry.RefundAmount.HasValue && inquiry.RefundAmount.Value > 0
                ? inquiry.RefundAmount.Value
                : inquiry.PaidAmount;

            var originalRef = firstPaidPayment.TransactionReference ?? firstPaidPayment.PaymentCode;

            inquiry.RefundAmount = refundAmount;
            inquiry.PaymentStatus = GroupPaymentStatus.Refunded.ToString();
            inquiry.Status = GroupBookingStatus.Cancelled.ToString();
            inquiry.TicketStatus = GroupTicketStatus.Cancelled.ToString();
            inquiry.UpdatedAt = DateTime.UtcNow;

            var paymentCount = inquiry.Payments.Count + 1;
            var refundPayment = new GroupBookingPayment
            {
                GroupSaleRequestId = inquiry.Id,
                PaymentCode = $"REF-{inquiry.RequestCode}-{paymentCount:D2}",
                PaymentType = "Refund",
                Amount = refundAmount,
                PaymentMethod = "VietQR / BankTransfer",
                Status = "Refunded",
                TransactionReference = cleanRef,
                Notes = $"Hoàn tiền cọc 100% ({refundAmount:N0}đ) cho đơn {inquiry.RequestCode} về NH: {inquiry.RefundBankName ?? "Tài khoản nguồn"} - STK: {inquiry.RefundBankAccountNumber ?? "N/A"} - Chủ TK: {inquiry.RefundBankAccountName ?? inquiry.FullName}. Mã GD cọc gốc: {originalRef}. Đối soát: {dto.Notes ?? "Đã chuyển khoản thực tế thành công"}",
                ConfirmedByUserId = currentUserId,
                ConfirmedAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow
            };
            _context.GroupBookingPayments.Add(refundPayment);

            _context.GroupBookingLogs.Add(new GroupBookingLog
            {
                GroupSaleRequestId = inquiry.Id,
                UserId = currentUserId,
                Action = "RefundConfirmed",
                PreviousStatus = "RefundProcessing",
                NewStatus = "Refunded",
                Notes = $"Đã thực hiện chuyển khoản thực tế và đối soát hoàn cọc 100% ({refundAmount:N0}đ) thành công. Mã GD ngân hàng: {cleanRef}. Tài khoản nhận: {inquiry.RefundBankName} - {inquiry.RefundBankAccountNumber} ({inquiry.RefundBankAccountName}). Ghi chú đối soát: {dto.Notes}",
                CreatedAt = DateTime.UtcNow
            });

            await _context.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            try
            {
                await _notificationHub.Clients.All.SendAsync("GroupBookingPaymentUpdated", new
                {
                    groupBookingId = inquiry.Id,
                    requestCode = inquiry.RequestCode,
                    paidAmount = inquiry.PaidAmount,
                    remainingAmount = inquiry.RemainingAmount,
                    paymentStatus = inquiry.PaymentStatus,
                    status = inquiry.Status,
                    ticketStatus = inquiry.TicketStatus,
                    amountReceived = 0,
                    refundAmount = refundAmount
                }, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to broadcast refund confirmation for group booking #{Id}", inquiry.Id);
            }

            var result = await MapToResponseDtoAsync(inquiry, ct);
            return ApiResponse.Success(result, $"Đã xác nhận hoàn tiền {refundAmount:N0}đ cho đoàn {inquiry.RequestCode} thành công. Mã GD đối soát: {cleanRef}.");
        }

        public async Task<ApiResponse<GroupSaleResponseDto>> FailRefundAsync(
            int id,
            GroupBookingFailRefundDto dto,
            int currentUserId,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(dto.FailureReason))
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Vui lòng cung cấp nguyên nhân giao dịch hoàn tiền thất bại.");
            }

            var inquiry = await _context.GroupSaleRequests
                .Include(g => g.Payments).ThenInclude(p => p.ConfirmedByUser)
                .Include(g => g.Logs).ThenInclude(l => l.User)
                .FirstOrDefaultAsync(g => g.Id == id, ct);

            if (inquiry == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không tìm thấy yêu cầu vé đoàn.");
            }

            // Chỉ cho phép dùng sau khi đã duyệt/thực hiện giao dịch và thất bại
            if (inquiry.Status != "RefundProcessing" && inquiry.Status != "RefundPending")
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Chỉ có thể báo lỗi giao dịch khi đơn đang trong quá trình xử lý hoàn tiền.");
            }

            var refundAmount = inquiry.RefundAmount ?? inquiry.PaidAmount;
            var paymentCount = inquiry.Payments.Count + 1;

            var failedPayment = new GroupBookingPayment
            {
                GroupSaleRequestId = inquiry.Id,
                PaymentCode = $"REF-{inquiry.RequestCode}-{paymentCount:D2}",
                PaymentType = "Refund",
                Amount = refundAmount,
                PaymentMethod = "VietQR / BankTransfer",
                Status = "Failed",
                TransactionReference = dto.TransactionReference,
                Notes = $"Chuyển khoản hoàn tiền thất bại: {dto.FailureReason}",
                ConfirmedByUserId = currentUserId,
                CreatedAt = DateTime.UtcNow
            };
            _context.GroupBookingPayments.Add(failedPayment);

            // TUYỆT ĐỐI KHÔNG ĐÁNH DẤU LÀ ĐÃ HOÀN TIỀN
            // Giữ nguyên đơn ở trạng thái RefundProcessing để thử lại an toàn
            inquiry.RefundNotes = $"Giao dịch hoàn tiền gần nhất thất bại: {dto.FailureReason}. Cần xử lý lại.";
            inquiry.UpdatedAt = DateTime.UtcNow;

            _context.GroupBookingLogs.Add(new GroupBookingLog
            {
                GroupSaleRequestId = inquiry.Id,
                UserId = currentUserId,
                Action = "RefundFailed",
                PreviousStatus = inquiry.Status,
                NewStatus = inquiry.Status,
                Notes = $"Giao dịch chuyển khoản hoàn tiền thất bại. Mã GD lỗi: {dto.TransactionReference ?? "N/A"}. Nguyên nhân: {dto.FailureReason}. Giữ nguyên trạng thái để thủ quỹ/kế toán thử lại an toàn.",
                CreatedAt = DateTime.UtcNow
            });

            await _context.SaveChangesAsync(ct);

            var result = await MapToResponseDtoAsync(inquiry, ct);
            return ApiResponse.Success(result, $"Đã ghi nhận giao dịch hoàn tiền thất bại ({dto.FailureReason}). Đơn được giữ nguyên để thử lại.");
        }

        public async Task<ApiResponse<GroupSaleResponseDto>> ProcessRefundAsync(
            int id,
            RefundProcessingDto dto,
            int currentUserId,
            CancellationToken ct = default)
        {
            return await ConfirmRefundAsync(id, new GroupBookingConfirmRefundDto
            {
                TransactionReference = !string.IsNullOrWhiteSpace(dto.TransactionReference) ? dto.TransactionReference : $"REF-{DateTime.UtcNow:yyyyMMddHHmmss}",
                Notes = dto.Notes
            }, currentUserId, ct);
        }

        public async Task<ApiResponse<GroupSaleResponseDto>> RequestCancellationRefundAsync(
            int id,
            GroupBookingCancelRefundRequestDto dto,
            int? currentUserId,
            string? contact,
            bool isAdminOrStaff,
            CancellationToken ct = default)
        {
            var inquiry = await _context.GroupSaleRequests
                .Include(g => g.ConfirmedBooking)
                .Include(g => g.Payments)
                .Include(g => g.Logs)
                .FirstOrDefaultAsync(g => g.Id == id, ct);

            if (inquiry == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không tìm thấy yêu cầu vé đoàn.");
            }

            // Customer verification if not admin
            if (!isAdminOrStaff)
            {
                if (currentUserId.HasValue && inquiry.UserId.HasValue && inquiry.UserId != currentUserId)
                {
                    return ApiResponse.Fail<GroupSaleResponseDto>("Bạn không có quyền thực hiện yêu cầu này.");
                }
                if (!currentUserId.HasValue && !string.IsNullOrWhiteSpace(contact))
                {
                    var clean = contact.Trim().ToLower();
                    if (inquiry.PhoneNumber != clean && inquiry.Email?.ToLower() != clean)
                    {
                        return ApiResponse.Fail<GroupSaleResponseDto>("Thông tin xác thực không khớp.");
                    }
                }
            }

            // Cannot cancel if already completed
            if (inquiry.Status == GroupBookingStatus.Completed.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Đơn vé đoàn đã hoàn tất, không thể yêu cầu hủy.");
            }

            // Cannot cancel if tickets already used
            if (inquiry.TicketStatus == GroupTicketStatus.Used.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Vé đoàn đã sử dụng hết tại rạp, không thể hủy đơn.");
            }

            // Cannot re-request if already cancelled or refund processed
            if (inquiry.Status == GroupBookingStatus.Cancelled.ToString() ||
                inquiry.PaymentStatus == GroupPaymentStatus.Refunded.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Đơn này đã được hủy hoặc hoàn tiền trước đó.");
            }

            if (inquiry.Status == "RefundPending" || inquiry.PaymentStatus == GroupPaymentStatus.RefundPending.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Đơn này đang trong quá trình chờ hoàn tiền (3 - 5 ngày làm việc).");
            }

            var previousStatus = inquiry.Status;

            // KIỂM TRA ĐIỀU KIỆN
            // 1. Đã cọc thành công?
            var firstPaidPayment = inquiry.Payments
                .Where(p => (p.PaymentType == "Deposit" || p.PaymentType == "Full") && p.Status == "Paid")
                .OrderBy(p => p.ConfirmedAt ?? p.CreatedAt)
                .FirstOrDefault();

            var hasDepositPaid = inquiry.PaidAmount > 0 && firstPaidPayment != null;

            if (!hasDepositPaid)
            {
                // Chưa cọc tiền -> Hủy đơn bình thường, không hoàn cọc
                inquiry.Status = GroupBookingStatus.Cancelled.ToString();
                inquiry.TicketStatus = GroupTicketStatus.Cancelled.ToString();
                inquiry.CancellationReason = dto.Reason;
                inquiry.UpdatedAt = DateTime.UtcNow;

                await ReleaseAllocatedSeatsAndBookingAsync(inquiry, ct);

                _context.GroupBookingLogs.Add(new GroupBookingLog
                {
                    GroupSaleRequestId = inquiry.Id,
                    UserId = currentUserId,
                    Action = "CancelledWithoutDeposit",
                    PreviousStatus = previousStatus,
                    NewStatus = inquiry.Status,
                    Notes = $"Hủy đơn chưa nộp tiền cọc. Lý do: {dto.Reason}",
                    CreatedAt = DateTime.UtcNow
                });

                await _context.SaveChangesAsync(ct);
                var resultNoDeposit = await MapToResponseDtoAsync(inquiry, ct);
                return ApiResponse.Success(resultNoDeposit, "Đã hủy đơn vé đoàn thành công.");
            }

            // 2. Trong vòng 1 giờ kể từ khi cọc?
            var depositPaidAt = firstPaidPayment!.ConfirmedAt ?? firstPaidPayment.CreatedAt;
            var elapsed = DateTime.UtcNow - depositPaidAt;
            var isWithinOneHour = elapsed.TotalMinutes <= 60.0;

            if (!isWithinOneHour)
            {
                // NHÁNH KHÔNG: TỪ CHỐI HOÀN CỌC
                // Đã quá 1 giờ kể từ khi cọc -> Không lý do nào được chấp nhận -> Giữ nguyên trạng thái đơn
                var elapsedHours = Math.Floor(elapsed.TotalHours);
                var elapsedMins = elapsed.Minutes;
                var timeStr = elapsedHours > 0 ? $"{elapsedHours} giờ {elapsedMins} phút" : $"{elapsedMins} phút";

                _context.GroupBookingLogs.Add(new GroupBookingLog
                {
                    GroupSaleRequestId = inquiry.Id,
                    UserId = currentUserId,
                    Action = "RefundRejectedOverdue",
                    PreviousStatus = inquiry.Status,
                    NewStatus = inquiry.Status,
                    Notes = $"Khách yêu cầu hủy đơn sau {timeStr} kể từ khi cọc (đã quá 1 giờ). Hệ thống TỪ CHỐI hoàn cọc theo chính sách và GIỮ NGUYÊN trạng thái đơn hàng. Lý do khách đưa ra: {dto.Reason}",
                    CreatedAt = DateTime.UtcNow
                });

                await _context.SaveChangesAsync(ct);

                return ApiResponse.Fail<GroupSaleResponseDto>(
                    $"Yêu cầu hoàn cọc bị từ chối: Đơn hàng đã chuyển cọc cách đây {timeStr} (vượt quá thời hạn 1 giờ theo chính sách). Theo quy định rạp, chỉ chấp nhận hủy hoàn cọc trong vòng 1 giờ kể từ khi chuyển cọc. Đơn hàng tiếp tục giữ nguyên hiệu lực và không hoàn cọc.");
            }

            // NHÁNH CÓ: TRONG VÒNG 1 GIỜ KỂ TỪ KHI CỌC
            // 3. Xác nhận hủy & Chuyển đơn sang trạng thái chờ hoàn tiền
            inquiry.Status = "RefundPending";
            inquiry.PaymentStatus = GroupPaymentStatus.RefundPending.ToString();
            inquiry.TicketStatus = GroupTicketStatus.Cancelled.ToString();
            inquiry.RefundAmount = inquiry.PaidAmount; // Hoàn cọc 100%
            inquiry.CancellationReason = dto.Reason;
            inquiry.RefundRequestedAt = DateTime.UtcNow;
            inquiry.RefundBankName = dto.BankName;
            inquiry.RefundBankAccountNumber = dto.BankAccountNumber;
            inquiry.RefundBankAccountName = dto.BankAccountName;
            inquiry.RefundNotes = $"Yêu cầu hoàn cọc trong vòng 1 giờ ({elapsed.TotalMinutes:F0} phút sau khi cọc). Hoàn 100% ({inquiry.PaidAmount:N0}đ) về NH: {dto.BankName ?? "Tài khoản nguồn"} - STK: {dto.BankAccountNumber ?? "N/A"} - Chủ TK: {dto.BankAccountName ?? "N/A"}. Lý do hủy: {dto.Reason}";
            inquiry.UpdatedAt = DateTime.UtcNow;

            // Giải phóng ghế / phòng chiếu
            await ReleaseAllocatedSeatsAndBookingAsync(inquiry, ct);

            // Vô hiệu hóa các mã VietQR chưa thanh toán
            foreach (var p in inquiry.Payments.Where(p => p.Status == "Pending"))
            {
                p.Status = "Cancelled";
            }

            _context.GroupBookingLogs.Add(new GroupBookingLog
            {
                GroupSaleRequestId = inquiry.Id,
                UserId = currentUserId,
                Action = "RefundPendingConfirmed",
                PreviousStatus = previousStatus,
                NewStatus = "RefundPending",
                Notes = $"Khách yêu cầu hủy đơn hợp lệ trong vòng 1 giờ kể từ khi cọc ({elapsed.TotalMinutes:F0} phút). Chuyển đơn sang trạng thái CHỜ HOÀN TIỀN 100% ({inquiry.PaidAmount:N0}đ). Rạp sẽ thực hiện hoàn cọc về tài khoản nguồn trong vòng 3 - 5 ngày làm việc.",
                CreatedAt = DateTime.UtcNow
            });

            await _context.SaveChangesAsync(ct);

            // Broadcast SignalR
            try
            {
                await _notificationHub.Clients.All.SendAsync("GroupBookingPaymentUpdated", new
                {
                    groupBookingId = inquiry.Id,
                    requestCode = inquiry.RequestCode,
                    paidAmount = inquiry.PaidAmount,
                    remainingAmount = inquiry.RemainingAmount,
                    paymentStatus = inquiry.PaymentStatus,
                    status = inquiry.Status,
                    ticketStatus = inquiry.TicketStatus,
                    refundAmount = inquiry.RefundAmount
                }, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to broadcast refund pending update for group booking #{Id}", inquiry.Id);
            }

            var result = await MapToResponseDtoAsync(inquiry, ct);
            return ApiResponse.Success(result, $"Yêu cầu hủy đơn hợp lệ (trong vòng 1 giờ kể từ khi cọc). Đơn hàng đã được chuyển sang trạng thái 'Chờ hoàn tiền'. Tiền cọc 100% ({inquiry.PaidAmount:N0}đ) sẽ được rạp hoàn về tài khoản ngân hàng nguồn trong vòng 3 - 5 ngày làm việc.");
        }

        private async Task ReleaseAllocatedSeatsAndBookingAsync(GroupSaleRequest inquiry, CancellationToken ct)
        {
            if (inquiry.ConfirmedBookingId.HasValue)
            {
                var booking = await _context.Bookings
                    .Include(b => b.BookingSeats)
                    .FirstOrDefaultAsync(b => b.BookingId == inquiry.ConfirmedBookingId.Value, ct);

                if (booking != null)
                {
                    booking.BookingStatus = BookingStatus.Cancelled.ToString();
                    var seatIds = booking.BookingSeats.Select(bs => bs.SeatId).ToList();

                    try
                    {
                        await _seatLockService.UnlockMultipleSeatsAsync(booking.ShowtimeId, seatIds, "SYSTEM", string.Empty, force: true);
                        await _hubContext.Clients.All.SendAsync("BookingCancelled", booking.ShowtimeId, seatIds, ct);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to broadcast cancellation for booking #{Id}", booking.BookingId);
                    }
                }
            }
            else if (!string.IsNullOrWhiteSpace(inquiry.AllocatedSeatIds) && inquiry.ShowtimeId.HasValue)
            {
                var seatIdList = inquiry.AllocatedSeatIds.Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Select(int.Parse).ToList();
                try
                {
                    await _seatLockService.UnlockMultipleSeatsAsync(inquiry.ShowtimeId.Value, seatIdList, "SYSTEM", string.Empty, force: true);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to unlock allocated seats for inquiry #{Id}", inquiry.Id);
                }
            }
        }

        public async Task<ApiResponse<GroupSaleResponseDto>> CreatePrivateShowtimeAndConfirmAsync(
            int id,
            int currentUserId,
            int? hallId = null,
            string? hallIds = null,
            CancellationToken ct = default)
        {
            var inquiry = await _context.GroupSaleRequests
                .Include(g => g.Cinema)
                .Include(g => g.AssignedHall)
                .Include(g => g.Payments)
                .Include(g => g.Logs)
                .FirstOrDefaultAsync(g => g.Id == id, ct);

            if (inquiry == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không tìm thấy yêu cầu vé đoàn.");
            }

            if (inquiry.Status == GroupBookingStatus.Completed.ToString() ||
                inquiry.Status == GroupBookingStatus.Cancelled.ToString() ||
                inquiry.Status == GroupBookingStatus.Rejected.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Đơn vé đoàn đã hoàn tất hoặc kết thúc, không thể tạo lại suất chiếu.");
            }

            if (!inquiry.IsPrivateScreening)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Chức năng này chỉ áp dụng cho đơn Bao rạp / Suất chiếu riêng.");
            }

            if (inquiry.ShowtimeId.HasValue && inquiry.Status == GroupBookingStatus.Confirmed.ToString())
            {
                var existingResult = await MapToResponseDtoAsync(inquiry, ct);
                return ApiResponse.Success(existingResult, "Suất chiếu riêng đã được tạo và xác nhận trước đó.");
            }

            var resolvedHallIds = new List<int>();
            if (!string.IsNullOrWhiteSpace(hallIds))
            {
                foreach (var part in hallIds.Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (int.TryParse(part.Trim(), out var parsedId) && parsedId > 0 && !resolvedHallIds.Contains(parsedId))
                    {
                        resolvedHallIds.Add(parsedId);
                    }
                }
            }

            if (!resolvedHallIds.Any() && hallId.HasValue && hallId.Value > 0)
            {
                resolvedHallIds.Add(hallId.Value);
            }

            if (!resolvedHallIds.Any() && !string.IsNullOrWhiteSpace(inquiry.AssignedHallIds))
            {
                foreach (var part in inquiry.AssignedHallIds.Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (int.TryParse(part.Trim(), out var parsedId) && parsedId > 0 && !resolvedHallIds.Contains(parsedId))
                    {
                        resolvedHallIds.Add(parsedId);
                    }
                }
            }

            if (!resolvedHallIds.Any() && inquiry.AssignedHallId.HasValue)
            {
                resolvedHallIds.Add(inquiry.AssignedHallId.Value);
            }
            else if (!resolvedHallIds.Any() && inquiry.ProposedHallId.HasValue)
            {
                resolvedHallIds.Add(inquiry.ProposedHallId.Value);
            }

            if (!resolvedHallIds.Any())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Vui lòng chọn ít nhất một phòng chiếu trước khi tạo suất chiếu.");
            }

            inquiry.AssignedHallId = resolvedHallIds.First();
            inquiry.AssignedHallIds = string.Join(",", resolvedHallIds);

            if (!inquiry.DesiredDate.HasValue && inquiry.ProposedDate.HasValue)
            {
                inquiry.DesiredDate = inquiry.ProposedDate.Value;
            }

            if (string.IsNullOrWhiteSpace(inquiry.DesiredTimeSlot) && !string.IsNullOrWhiteSpace(inquiry.ProposedTimeSlot))
            {
                inquiry.DesiredTimeSlot = inquiry.ProposedTimeSlot;
            }

            if (!inquiry.DesiredDate.HasValue)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Vui lòng xác định ngày chiếu mong muốn.");
            }

            if (!inquiry.TotalAmount.HasValue || inquiry.TotalAmount <= 0)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Đơn chưa có báo giá chính thức.");
            }

            if (!inquiry.CustomerConfirmedAt.HasValue &&
                inquiry.Status != GroupBookingStatus.AwaitingPayment.ToString() &&
                inquiry.Status != GroupBookingStatus.Confirmed.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Khách hàng chưa xác nhận báo giá. Không thể tạo suất chiếu riêng.");
            }

            var requiredDeposit = inquiry.DepositAmount ?? Math.Round((inquiry.TotalAmount ?? 0) * 0.3m, 0);
            if (inquiry.PaidAmount < requiredDeposit)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>($"Đơn chưa đáp ứng tiền cọc tối thiểu {requiredDeposit:N0}đ (Đã thu: {inquiry.PaidAmount:N0}đ).");
            }

            if (inquiry.RequiresManagerApproval && inquiry.ApprovalStatus != GroupApprovalStatus.Approved.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Báo giá chưa được Quản lý phê duyệt.");
            }

            var resolvedHalls = await _context.Halls
                .Include(h => h.Cinema)
                .Include(h => h.Seats)
                .Where(h => resolvedHallIds.Contains(h.HallId))
                .ToListAsync(ct);

            if (resolvedHalls.Count != resolvedHallIds.Count)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Một số phòng chiếu đã chọn không tồn tại.");
            }

            var effectiveDate = inquiry.ProposedDate ?? inquiry.DesiredDate.Value;
            var timeSlotCandidate = !string.IsNullOrWhiteSpace(inquiry.ProposedTimeSlot)
                ? inquiry.ProposedTimeSlot
                : inquiry.DesiredTimeSlot;
            TimeSpan timeSlot = DateTimeHelper.ParseFlexibleTime(timeSlotCandidate, TimeSpan.FromHours(14));

            var localDate = effectiveDate.Date.Add(timeSlot);
            var startTimeUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(localDate, DateTimeKind.Unspecified), ShowtimeSchedulingPolicy.LocalTimeZone);

            var movie = await _context.Movies.FirstOrDefaultAsync(m => m.Title == inquiry.MovieTitle && !m.IsDeleted, ct)
                        ?? await _context.Movies.FirstOrDefaultAsync(m => !m.IsDeleted, ct);

            if (movie == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không tìm thấy thông tin phim phù hợp trong hệ thống.");
            }

            var endTimeUtc = startTimeUtc.AddMinutes(movie.Duration);

            var price = await _context.Prices.FirstOrDefaultAsync(ct);
            if (price == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Hệ thống chưa cấu hình bảng giá vé chuẩn.");
            }

            using var transaction = await _context.Database.BeginTransactionAsync(ct);
            try
            {
                var cleanUpBuffer = ShowtimeSchedulingPolicy.CleanUpBufferMinutes;
                foreach (var hall in resolvedHalls)
                {
                    var existingShowtimes = await _context.Showtimes
                        .Where(s => s.HallId == hall.HallId && !s.IsDeleted)
                        .ToListAsync(ct);

                    var conflict = existingShowtimes.FirstOrDefault(s =>
                        ConflictPolicy.Overlaps(startTimeUtc, endTimeUtc, s.StartTime, s.EndTime, cleanUpBuffer));

                    if (conflict != null)
                    {
                        var cStart = TimeZoneInfo.ConvertTimeFromUtc(conflict.StartTime, ShowtimeSchedulingPolicy.LocalTimeZone);
                        var cEnd = TimeZoneInfo.ConvertTimeFromUtc(conflict.EndTime, ShowtimeSchedulingPolicy.LocalTimeZone);
                        return ApiResponse.Fail<GroupSaleResponseDto>($"Xung đột phòng chiếu: Phòng '{hall.HallName}' đã có suất chiếu khác từ {cStart:HH:mm} đến {cEnd:HH:mm}.");
                    }
                }

                var createdShowtimes = new List<Showtime>();
                foreach (var hall in resolvedHalls)
                {
                    var showtime = new Showtime
                    {
                        MovieId = movie.Id,
                        HallId = hall.HallId,
                        PriceId = price.PriceId,
                        StartTime = startTimeUtc,
                        EndTime = endTimeUtc,
                        Status = "Private",
                        IsPriceOverride = true,
                        CustomPrice = 0
                    };
                    _context.Showtimes.Add(showtime);
                    createdShowtimes.Add(showtime);
                }
                await _context.SaveChangesAsync(ct);

                inquiry.ShowtimeId = createdShowtimes.First().ShowtimeId;
                inquiry.CinemaId = resolvedHalls.First().CinemaId;

                var allSeats = await _context.Seats
                    .Where(s => resolvedHallIds.Contains(s.HallId) && !s.IsDeleted)
                    .OrderBy(s => s.HallId).ThenBy(s => s.SeatCode)
                    .ToListAsync(ct);

                var hallDict = resolvedHalls.ToDictionary(h => h.HallId, h => h.HallName);
                inquiry.AllocatedSeatIds = string.Join(",", allSeats.Select(s => s.SeatId));
                inquiry.AllocatedSeatNames = string.Join(", ", allSeats.Select(s => resolvedHalls.Count > 1 ? $"{hallDict.GetValueOrDefault(s.HallId, "")}-{s.SeatCode}" : s.SeatCode));
                if (inquiry.EstimatedTickets <= 0)
                {
                    inquiry.EstimatedTickets = allSeats.Count;
                }
                inquiry.TicketQuantity = allSeats.Count;

                var previousStatus = inquiry.Status;
                inquiry.Status = GroupBookingStatus.Confirmed.ToString();
                inquiry.UpdatedAt = DateTime.UtcNow;

                var hallNamesStr = string.Join(", ", resolvedHalls.Select(h => h.HallName));
                _context.GroupBookingLogs.Add(new GroupBookingLog
                {
                    GroupSaleRequestId = inquiry.Id,
                    UserId = currentUserId,
                    Action = "CreatedPrivateShowtimeAndConfirmed",
                    PreviousStatus = previousStatus,
                    NewStatus = inquiry.Status,
                    Notes = $"Khởi tạo Suất chiếu riêng độc quyền tại {resolvedHalls.Count} phòng ({hallNamesStr}) ({localDate:dd/MM/yyyy HH:mm} - {localDate.AddMinutes(movie.Duration):HH:mm}) và bao trọn {allSeats.Count} ghế.",
                    CreatedAt = DateTime.UtcNow
                });

                await _context.SaveChangesAsync(ct);

                // Strictly issue tickets ONLY when 100% of TOTAL AMOUNT is paid
                if (inquiry.PaidAmount >= (inquiry.TotalAmount ?? 0))
                {
                    await ExecuteIssueTicketsInternalAsync(inquiry, currentUserId, ct);
                    await _context.SaveChangesAsync(ct);
                }
                else
                {
                    inquiry.TicketStatus = GroupTicketStatus.Unissued.ToString();
                    await _context.SaveChangesAsync(ct);
                }

                await transaction.CommitAsync(ct);

                var result = await MapToResponseDtoAsync(inquiry, ct);
                return ApiResponse.Success(result, $"Đã tạo thành công Suất chiếu riêng cho {resolvedHalls.Count} phòng ({hallNamesStr}) và phát hành vé độc quyền cho đoàn.");
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(ct);
                _logger.LogError(ex, "Failed to create private showtime for group booking #{Id}", id);
                return ApiResponse.Fail<GroupSaleResponseDto>($"Lỗi khi tạo suất chiếu: {ex.Message}");
            }
        }

        private bool ValidateStateTransition(GroupSaleRequest inquiry, string targetStatus, string userRole, out string errorMessage)
        {
            errorMessage = string.Empty;
            var current = inquiry.Status;

            if (current == targetStatus) return true;

            if (current == GroupBookingStatus.Completed.ToString())
            {
                errorMessage = "Đơn vé đoàn đã hoàn tất, không thể thay đổi trạng thái.";
                return false;
            }

            if (current == GroupBookingStatus.Rejected.ToString() && targetStatus != GroupBookingStatus.UnderReview.ToString())
            {
                errorMessage = "Đơn vé đoàn đã bị từ chối. Chỉ có thể mở lại để khảo sát lại.";
                return false;
            }

            switch (targetStatus)
            {
                case "UnderReview":
                    if (current != GroupBookingStatus.Submitted.ToString() &&
                        current != GroupBookingStatus.Draft.ToString() &&
                        current != GroupBookingStatus.Quoted.ToString() &&
                        current != GroupBookingStatus.Rejected.ToString())
                    {
                        errorMessage = $"Không thể chuyển từ '{current}' sang 'Khảo sát (UnderReview)'.";
                        return false;
                    }
                    break;

                case "Quoted":
                    if (current != GroupBookingStatus.UnderReview.ToString() &&
                        current != GroupBookingStatus.Submitted.ToString())
                    {
                        errorMessage = $"Đơn phải trải qua bước Tiếp nhận/Khảo sát trước khi Lập báo giá (Quoted). Hiện tại: '{current}'.";
                        return false;
                    }
                    break;

                case "AwaitingCustomerConfirmation":
                    if (inquiry.RequiresManagerApproval && inquiry.ApprovalStatus != GroupApprovalStatus.Approved.ToString())
                    {
                        errorMessage = "Báo giá vượt hạn mức chiết khấu và chưa được Quản lý phê duyệt.";
                        return false;
                    }
                    if (current != GroupBookingStatus.Quoted.ToString() && current != GroupBookingStatus.UnderReview.ToString())
                    {
                        errorMessage = $"Chỉ có thể chuyển sang 'Chờ khách duyệt' từ trạng thái 'Đã báo giá'. Hiện tại: '{current}'.";
                        return false;
                    }
                    break;

                case "AwaitingPayment":
                    if (current != GroupBookingStatus.AwaitingCustomerConfirmation.ToString() &&
                        current != GroupBookingStatus.Quoted.ToString())
                    {
                        errorMessage = $"Chỉ có thể chuyển sang 'Chờ đặt cọc' sau khi khách hàng đã xác nhận báo giá. Hiện tại: '{current}'.";
                        return false;
                    }
                    break;

                case "Confirmed":
                    var requiredDeposit = inquiry.DepositAmount ?? Math.Round((inquiry.TotalAmount ?? 0) * 0.3m, 0);
                    if (inquiry.PaidAmount < requiredDeposit)
                    {
                        errorMessage = $"Chưa đủ điều kiện xác nhận: Khách cần thanh toán tiền cọc tối thiểu {requiredDeposit:N0}đ (Đã thu: {inquiry.PaidAmount:N0}đ).";
                        return false;
                    }
                    if (inquiry.RequiresManagerApproval && inquiry.ApprovalStatus != GroupApprovalStatus.Approved.ToString())
                    {
                        errorMessage = "Chưa thể xác nhận đơn: Báo giá chưa được Quản lý phê duyệt.";
                        return false;
                    }
                    if (current != GroupBookingStatus.AwaitingPayment.ToString() &&
                        current != GroupBookingStatus.AwaitingCustomerConfirmation.ToString() &&
                        current != GroupBookingStatus.Quoted.ToString())
                    {
                        errorMessage = $"Không thể nhảy cóc sang 'Đã xác nhận' từ trạng thái '{current}'.";
                        return false;
                    }
                    break;

                case "InProgress":
                    if (current != GroupBookingStatus.Confirmed.ToString())
                    {
                        errorMessage = $"Đơn phải ở trạng thái 'Đã xác nhận' trước khi chuyển sang 'Đang phục vụ'. Hiện tại: '{current}'.";
                        return false;
                    }
                    break;

                case "Completed":
                    if (current != GroupBookingStatus.InProgress.ToString() && current != GroupBookingStatus.Confirmed.ToString())
                    {
                        errorMessage = $"Đơn chỉ có thể hoàn tất sau khi đã xác nhận hoặc đang phục vụ. Hiện tại: '{current}'.";
                        return false;
                    }
                    break;

                case "Cancelled":
                    if (inquiry.TicketStatus == GroupTicketStatus.Used.ToString())
                    {
                        errorMessage = "Vé đoàn đã được sử dụng hết tại rạp, không thể hủy đơn.";
                        return false;
                    }
                    break;

                case "RefundPending":
                    if (inquiry.TicketStatus == GroupTicketStatus.Used.ToString())
                    {
                        errorMessage = "Vé đoàn đã được sử dụng hết tại rạp, không thể chuyển sang trạng thái hoàn tiền.";
                        return false;
                    }
                    if (inquiry.PaidAmount <= 0)
                    {
                        errorMessage = "Đơn chưa có thanh toán tiền cọc, không thể chuyển sang trạng thái Chờ hoàn tiền.";
                        return false;
                    }
                    break;

                case "Rejected":
                    if (current == GroupBookingStatus.Confirmed.ToString() || current == GroupBookingStatus.InProgress.ToString())
                    {
                        errorMessage = $"Đơn đã xác nhận/đang phục vụ không thể từ chối, vui lòng dùng chức năng Hủy đơn.";
                        return false;
                    }
                    break;

                default:
                    errorMessage = $"Trạng thái mục tiêu '{targetStatus}' không được hệ thống hỗ trợ.";
                    return false;
            }

            return true;
        }

        #endregion

        #region Statistics & Reporting

        public async Task<ApiResponse<GroupBookingStatsDto>> GetStatsAsync(DateTime? fromDate, DateTime? toDate, int? cinemaId, CancellationToken ct = default)
        {
            var stats = await CalculateStatsAsync(ct, fromDate, toDate, cinemaId);
            return ApiResponse.Success(stats);
        }

        private async Task<GroupBookingStatsDto> CalculateStatsAsync(
            CancellationToken ct,
            DateTime? fromDate = null,
            DateTime? toDate = null,
            int? cinemaId = null)
        {
            var query = _context.GroupSaleRequests.AsNoTracking();

            if (cinemaId.HasValue && cinemaId.Value > 0)
            {
                query = query.Where(g => g.CinemaId == cinemaId.Value);
            }
            if (fromDate.HasValue)
            {
                query = query.Where(g => g.CreatedAt >= fromDate.Value);
            }
            if (toDate.HasValue)
            {
                var endOfDay = toDate.Value.Date.AddDays(1).AddTicks(-1);
                query = query.Where(g => g.CreatedAt <= endOfDay);
            }

            var all = await query.ToListAsync(ct);

            var totalRevenue = all
                .Where(g => g.Status != GroupBookingStatus.Cancelled.ToString() && g.Status != GroupBookingStatus.Rejected.ToString())
                .Sum(g => g.TotalAmount ?? 0);

            var totalCollected = all.Sum(g => g.PaidAmount);
            var totalPending = Math.Max(0, totalRevenue - totalCollected);
            var totalCombos = all.Sum(g => g.ComboSubtotal ?? 0);

            var totalIssued = all.Where(g => g.TicketStatus == GroupTicketStatus.Issued.ToString() || g.TicketStatus == GroupTicketStatus.Used.ToString())
                .Sum(g => g.TicketQuantity ?? g.EstimatedTickets);

            var totalUsed = all.Where(g => g.TicketStatus == GroupTicketStatus.Used.ToString())
                .Sum(g => g.TicketQuantity ?? g.EstimatedTickets);

            return new GroupBookingStatsDto
            {
                TotalRequests = all.Count,
                SubmittedCount = all.Count(g => g.Status == GroupBookingStatus.Submitted.ToString()),
                UnderReviewCount = all.Count(g => g.Status == GroupBookingStatus.UnderReview.ToString()),
                QuotedCount = all.Count(g => g.Status == GroupBookingStatus.Quoted.ToString()),
                AwaitingCustomerConfirmationCount = all.Count(g => g.Status == GroupBookingStatus.AwaitingCustomerConfirmation.ToString()),
                AwaitingPaymentCount = all.Count(g => g.Status == GroupBookingStatus.AwaitingPayment.ToString()),
                ConfirmedCount = all.Count(g => g.Status == GroupBookingStatus.Confirmed.ToString()),
                InProgressCount = all.Count(g => g.Status == GroupBookingStatus.InProgress.ToString()),
                CompletedCount = all.Count(g => g.Status == GroupBookingStatus.Completed.ToString()),
                RejectedCount = all.Count(g => g.Status == GroupBookingStatus.Rejected.ToString()),
                CancelledCount = all.Count(g => g.Status == GroupBookingStatus.Cancelled.ToString()),
                ExpiredCount = all.Count(g => g.Status == GroupBookingStatus.Expired.ToString()),

                TotalRevenue = totalRevenue,
                TotalCollectedRevenue = totalCollected,
                TotalPendingRevenue = totalPending,
                TotalComboRevenue = totalCombos,

                TotalTicketsIssued = totalIssued,
                TotalTicketsUsed = totalUsed
            };
        }

        #endregion

        #region Helper Mappers

        private async Task<GroupSaleResponseDto> MapToResponseDtoAsync(GroupSaleRequest g, CancellationToken ct)
        {
            var assignedHalls = await GetAssignedHallsAsync(g.AssignedHallIds, g.AssignedHallId, ct);
            var totalCap = assignedHalls.Sum(h => h.Capacity);
            var hallNames = assignedHalls.Any()
                ? string.Join(", ", assignedHalls.Select(h => h.HallName))
                : g.AssignedHall?.HallName;

            var itemsDto = g.Items.Select(i => new GroupBookingItemDto
            {
                Id = i.Id,
                ComboId = i.ComboId,
                ItemName = i.ItemName,
                Quantity = i.Quantity,
                UnitPrice = i.UnitPrice,
                TotalPrice = i.TotalPrice,
                Notes = i.Notes
            }).ToList();

            var paymentsDto = g.Payments.Select(p => new GroupBookingPaymentDto
            {
                Id = p.Id,
                PaymentCode = p.PaymentCode,
                PaymentType = p.PaymentType,
                Amount = p.Amount,
                PaymentMethod = p.PaymentMethod,
                Status = p.Status,
                QrImageUrl = p.QrImageUrl,
                TransferContent = p.TransferContent,
                TransactionReference = p.TransactionReference,
                Notes = p.Notes,
                ConfirmedByName = p.ConfirmedByUser?.FullName,
                ConfirmedAt = AsUtc(p.ConfirmedAt),
                CreatedAt = AsUtc(p.CreatedAt)
            }).OrderByDescending(p => p.CreatedAt).ToList();

            var logsDto = g.Logs.Select(l => new GroupBookingLogDto
            {
                Id = l.Id,
                Action = l.Action,
                PreviousStatus = l.PreviousStatus,
                NewStatus = l.NewStatus,
                Notes = l.Notes,
                UserName = l.User?.FullName,
                CreatedAt = AsUtc(l.CreatedAt)
            }).OrderByDescending(l => l.CreatedAt).ToList();

            var firstPaidPayment = g.Payments
                .Where(p => (p.PaymentType == "Deposit" || p.PaymentType == "Full") && p.Status == "Paid")
                .OrderBy(p => p.ConfirmedAt ?? p.CreatedAt)
                .FirstOrDefault();

            var refundPayment = g.Payments
                .Where(p => p.PaymentType == "Refund" && (p.Status == "Refunded" || p.Status == "Paid"))
                .OrderByDescending(p => p.ConfirmedAt ?? p.CreatedAt)
                .FirstOrDefault();

            var failedRefund = g.Payments
                .Where(p => p.PaymentType == "Refund" && p.Status == "Failed")
                .OrderByDescending(p => p.CreatedAt)
                .FirstOrDefault();

            var isRefundApproved = g.Logs.Any(l => l.Action == "RefundApproved");

            var depositPaidAt = firstPaidPayment?.ConfirmedAt ?? firstPaidPayment?.CreatedAt;
            var refundExpiresAt = depositPaidAt?.AddHours(1);

            bool isEligibleForRefund;
            if (g.PaymentStatus == GroupPaymentStatus.Refunded.ToString())
            {
                isEligibleForRefund = false;
            }
            else if (g.RefundRequestedAt.HasValue && depositPaidAt.HasValue && refundExpiresAt.HasValue)
            {
                isEligibleForRefund = g.RefundRequestedAt.Value <= refundExpiresAt.Value &&
                                      g.PaidAmount > 0 &&
                                      g.Status != GroupBookingStatus.Completed.ToString();
            }
            else
            {
                isEligibleForRefund = depositPaidAt.HasValue &&
                                      refundExpiresAt.HasValue &&
                                      DateTime.UtcNow <= refundExpiresAt.Value &&
                                      g.PaidAmount > 0 &&
                                      g.Status != GroupBookingStatus.Completed.ToString();
            }

            return new GroupSaleResponseDto
            {
                Id = g.Id,
                RequestCode = g.RequestCode,
                UserId = g.UserId,
                FullName = g.FullName,
                PhoneNumber = g.PhoneNumber,
                Email = g.Email,
                CompanyName = g.CompanyName,
                EstimatedTickets = g.EstimatedTickets,
                ShowtimeId = g.ShowtimeId,
                CinemaId = g.CinemaId,
                CinemaName = g.Cinema?.CinemaName,
                HallName = g.Showtime?.Hall?.HallName,
                ShowtimeStartTime = AsUtc(g.Showtime?.StartTime),
                DesiredDate = g.DesiredDate,
                DesiredTimeSlot = g.DesiredTimeSlot,

                IsPrivateScreening = g.IsPrivateScreening,
                HasFandB = g.HasFandB,
                RequiresInvoice = g.RequiresInvoice,
                TaxNumber = g.TaxNumber,
                CompanyAddress = g.CompanyAddress,
                InvoiceRecipientEmail = g.InvoiceRecipientEmail,

                AssignedHallId = g.AssignedHallId,
                AssignedHallName = hallNames,
                AssignedHallCapacity = totalCap > 0 ? totalCap : g.AssignedHall?.Capacity,
                AssignedHallIds = g.AssignedHallIds ?? (g.AssignedHallId.HasValue ? g.AssignedHallId.Value.ToString() : null),
                AssignedHalls = assignedHalls,
                TotalAssignedCapacity = totalCap,

                MovieTitle = g.MovieTitle,
                Notes = g.Notes,

                Status = g.Status,
                ApprovalStatus = g.ApprovalStatus,
                PaymentStatus = g.PaymentStatus,
                TicketStatus = g.TicketStatus,

                // Khảo sát & Đề xuất phòng/giờ
                ProposedDate = g.ProposedDate,
                ProposedTimeSlot = g.ProposedTimeSlot,
                ProposedHallId = g.ProposedHallId,
                ProposedHallName = g.ProposedHall?.HallName,
                ProposedNotes = g.ProposedNotes,

                TicketUnitPrice = g.TicketUnitPrice,
                TicketQuantity = g.TicketQuantity,
                TicketSubtotal = g.TicketSubtotal,
                ComboSubtotal = g.ComboSubtotal,
                ExtraServicesFee = g.ExtraServicesFee,
                DiscountRate = g.DiscountRate,
                DiscountAmount = g.DiscountAmount,
                QuotedPrice = g.QuotedPrice,
                TotalAmount = g.TotalAmount,
                DepositAmount = g.DepositAmount,
                PaidAmount = g.PaidAmount,
                RemainingAmount = g.RemainingAmount,
                QuotationExpiresAt = AsUtc(g.QuotationExpiresAt),
                QuotationTerms = g.QuotationTerms,

                RequiresManagerApproval = g.RequiresManagerApproval,
                ApprovedByUserId = g.ApprovedByUserId,
                ApprovedByName = g.ApprovedByUser?.FullName,
                ApprovedAt = AsUtc(g.ApprovedAt),

                CustomerConfirmedAt = AsUtc(g.CustomerConfirmedAt),
                CustomerRejectionReason = g.CustomerRejectionReason,

                // Hủy & Hoàn tiền
                CancellationReason = g.CancellationReason,
                RefundAmount = g.RefundAmount,
                RefundNotes = g.RefundNotes,
                DepositPaidAt = AsUtc(depositPaidAt),
                RefundEligibilityExpiresAt = AsUtc(refundExpiresAt),
                IsEligibleForRefund = isEligibleForRefund,
                RefundRequestedAt = AsUtc(g.RefundRequestedAt),
                RefundBankName = g.RefundBankName,
                RefundBankAccountNumber = g.RefundBankAccountNumber,
                RefundBankAccountName = g.RefundBankAccountName,
                OriginalPaymentCode = firstPaidPayment?.PaymentCode,
                OriginalTransactionReference = firstPaidPayment?.TransactionReference,
                OriginalPaymentAmount = firstPaidPayment?.Amount,
                OriginalPaymentConfirmedAt = AsUtc(firstPaidPayment?.ConfirmedAt),
                RefundProcessedAt = AsUtc(refundPayment?.ConfirmedAt),
                RefundProcessedByName = refundPayment?.ConfirmedByUser?.FullName,
                RefundTransactionReference = refundPayment?.TransactionReference,
                RefundProcessingDeadline = AsUtc(g.RefundRequestedAt.HasValue ? g.RefundRequestedAt.Value.AddDays(5) : null),
                RefundStatus = g.PaymentStatus == "Refunded" ? "Refunded" :
                               (g.Status == "RefundPending" || g.PaymentStatus == "RefundPending" ? (isRefundApproved ? "Approved" : "Pending") : g.PaymentStatus),
                RefundFailureReason = failedRefund?.Notes,

                // Đổi Lịch Chiếu (Reschedule)
                RescheduleStatus = g.RescheduleStatus ?? "None",
                RescheduleRequestedAt = AsUtc(g.RescheduleRequestedAt),
                RescheduleDesiredDate = g.RescheduleDesiredDate,
                RescheduleDesiredTimeSlot = g.RescheduleDesiredTimeSlot,
                RescheduleReason = g.RescheduleReason,
                RescheduleTargetShowtimeId = g.RescheduleTargetShowtimeId,
                RescheduleTargetShowtimeTime = AsUtc(g.RescheduleTargetShowtime?.StartTime),
                RescheduleTargetHallId = g.RescheduleTargetHallId,
                RescheduleTargetHallName = g.RescheduleTargetHall?.HallName,
                RescheduleAllocatedSeatIds = g.RescheduleAllocatedSeatIds,
                RescheduleAllocatedSeatNames = g.RescheduleAllocatedSeatNames,
                RescheduleOldPrice = g.RescheduleOldPrice,
                RescheduleNewPrice = g.RescheduleNewPrice,
                ReschedulePriceDifference = g.ReschedulePriceDifference,
                RescheduleReviewedByUserId = g.RescheduleReviewedByUserId,
                RescheduleReviewedByName = g.RescheduleReviewedByUser?.FullName,
                RescheduleReviewedAt = AsUtc(g.RescheduleReviewedAt),
                RescheduleStaffNotes = g.RescheduleStaffNotes,
                RescheduleRejectionReason = g.RescheduleRejectionReason,
                RescheduleCompletedAt = AsUtc(g.RescheduleCompletedAt),

                AllocatedSeatIds = g.AllocatedSeatIds,
                AllocatedSeatNames = g.AllocatedSeatNames,
                ConfirmedBookingId = g.ConfirmedBookingId,
                ConfirmedBookingCode = g.ConfirmedBooking?.BookingCode ?? g.RequestCode,
                QRCodeUrl = g.ConfirmedBooking?.QRCodeUrl ?? $"https://api.qrserver.com/v1/create-qr-code/?size=250x250&data={g.RequestCode}",

                StaffNotes = g.StaffNotes,
                AssignedStaffId = g.AssignedStaffId,
                AssignedStaffName = g.AssignedStaff?.FullName,
                CreatedAt = AsUtc(g.CreatedAt),
                UpdatedAt = AsUtc(g.UpdatedAt),

                Items = itemsDto,
                Payments = paymentsDto,
                Logs = logsDto
            };
        }

        private static DateTime? AsUtc(DateTime? dt)
        {
            if (!dt.HasValue) return null;
            return DateTime.SpecifyKind(dt.Value, DateTimeKind.Utc);
        }

        private static DateTime AsUtc(DateTime dt)
        {
            return DateTime.SpecifyKind(dt, DateTimeKind.Utc);
        }

        private async Task<List<AssignedHallSummaryDto>> GetAssignedHallsAsync(string? assignedHallIds, int? fallbackHallId, CancellationToken ct)
        {
            var idList = new List<int>();
            if (!string.IsNullOrWhiteSpace(assignedHallIds))
            {
                var parts = assignedHallIds.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var p in parts)
                {
                    if (int.TryParse(p.Trim(), out var hid) && hid > 0 && !idList.Contains(hid))
                    {
                        idList.Add(hid);
                    }
                }
            }
            else if (fallbackHallId.HasValue && fallbackHallId.Value > 0)
            {
                idList.Add(fallbackHallId.Value);
            }

            if (!idList.Any()) return new List<AssignedHallSummaryDto>();

            return await _context.Halls
                .Include(h => h.HallType)
                .Where(h => idList.Contains(h.HallId))
                .Select(h => new AssignedHallSummaryDto
                {
                    HallId = h.HallId,
                    HallName = h.HallName,
                    HallTypeName = h.HallType != null ? h.HallType.TypeName : "2D",
                    Capacity = h.Capacity
                })
                .ToListAsync(ct);
        }

        #endregion

        #region Reschedule Operations

        public async Task<ApiResponse<GroupSaleResponseDto>> RequestRescheduleAsync(
            int id,
            GroupBookingRequestRescheduleDto dto,
            int? userId,
            string? contact,
            bool isAdminOrStaff,
            CancellationToken ct = default)
        {
            var inquiry = await _context.GroupSaleRequests
                .Include(g => g.Showtime).ThenInclude(s => s!.Hall)
                .Include(g => g.Cinema)
                .Include(g => g.AssignedHall)
                .Include(g => g.ConfirmedBooking)
                .Include(g => g.Payments)
                .Include(g => g.Logs)
                .FirstOrDefaultAsync(g => g.Id == id, ct);

            if (inquiry == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không tìm thấy yêu cầu vé đoàn.");
            }

            // Ownership check
            if (!isAdminOrStaff)
            {
                if (userId.HasValue && inquiry.UserId.HasValue && inquiry.UserId != userId)
                {
                    return ApiResponse.Fail<GroupSaleResponseDto>("Bạn không có quyền truy cập yêu cầu này.");
                }
                if (!userId.HasValue && !string.IsNullOrWhiteSpace(contact))
                {
                    var clean = contact.Trim().ToLower();
                    if (inquiry.PhoneNumber != clean && inquiry.Email?.ToLower() != clean)
                    {
                        return ApiResponse.Fail<GroupSaleResponseDto>("Thông tin xác thực không khớp.");
                    }
                }
            }

            // Status check
            if (inquiry.Status == GroupBookingStatus.Completed.ToString() ||
                inquiry.Status == GroupBookingStatus.Cancelled.ToString() ||
                inquiry.Status == GroupBookingStatus.Rejected.ToString() ||
                inquiry.Status == GroupBookingStatus.Expired.ToString())
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Đơn vé đoàn đã hoàn tất hoặc kết thúc, không thể đổi lịch.");
            }

            // Prevent multiple pending reschedules
            if (inquiry.RescheduleStatus == GroupRescheduleStatus.RescheduleRequested ||
                inquiry.RescheduleStatus == GroupRescheduleStatus.RescheduleReviewing ||
                inquiry.RescheduleStatus == GroupRescheduleStatus.ReschedulePendingPayment)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Đơn hàng đang có một yêu cầu đổi lịch đang chờ xử lý. Vui lòng đợi nhân viên rạp phản hồi.");
            }

            // 24-hour notice policy check
            if (!isAdminOrStaff)
            {
                DateTime? showtimeStartUtc = inquiry.Showtime?.StartTime;
                if (!showtimeStartUtc.HasValue && inquiry.DesiredDate.HasValue)
                {
                    TimeSpan slot = DateTimeHelper.ParseFlexibleTime(inquiry.DesiredTimeSlot, TimeSpan.FromHours(14));
                    var localStart = inquiry.DesiredDate.Value.Date.Add(slot);
                    showtimeStartUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(localStart, DateTimeKind.Unspecified), ShowtimeSchedulingPolicy.LocalTimeZone);
                }

                if (showtimeStartUtc.HasValue && DateTime.UtcNow >= showtimeStartUtc.Value.AddHours(-24))
                {
                    return ApiResponse.Fail<GroupSaleResponseDto>("Theo chính sách vé đoàn, yêu cầu đổi lịch phải được gửi trước giờ chiếu tối thiểu 24 giờ. Rất tiếc hiện đã quá thời hạn hỗ trợ đổi lịch.");
                }
            }

            if (dto.DesiredDate.Date < DateTime.UtcNow.Date)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Ngày chiếu mới mong muốn không thể là ngày trong quá khứ.");
            }

            inquiry.RescheduleStatus = GroupRescheduleStatus.RescheduleRequested;
            inquiry.RescheduleRequestedAt = DateTime.UtcNow;
            inquiry.RescheduleDesiredDate = dto.DesiredDate;
            inquiry.RescheduleDesiredTimeSlot = dto.DesiredTimeSlot.Trim();
            inquiry.RescheduleReason = dto.Reason.Trim();
            inquiry.RescheduleRejectionReason = null;
            inquiry.UpdatedAt = DateTime.UtcNow;

            _context.GroupBookingLogs.Add(new GroupBookingLog
            {
                GroupSaleRequestId = inquiry.Id,
                UserId = userId,
                Action = "RescheduleRequested",
                PreviousStatus = inquiry.Status,
                NewStatus = inquiry.Status,
                Notes = $"Khách hàng gửi yêu cầu đổi lịch chiếu sang ngày {dto.DesiredDate:dd/MM/yyyy} (khung giờ: {dto.DesiredTimeSlot}). Lý do: {dto.Reason}",
                CreatedAt = DateTime.UtcNow
            });

            await _context.SaveChangesAsync(ct);

            try
            {
                await _notificationHub.Clients.All.SendAsync("GroupBookingRescheduleRequested", new
                {
                    InquiryId = inquiry.Id,
                    RequestCode = inquiry.RequestCode,
                    DesiredDate = dto.DesiredDate,
                    DesiredTimeSlot = dto.DesiredTimeSlot,
                    Reason = dto.Reason,
                    RequestedAt = inquiry.RescheduleRequestedAt
                }, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to broadcast reschedule request event via SignalR for inquiry #{Id}", inquiry.Id);
            }

            var result = await MapToResponseDtoAsync(inquiry, ct);
            return ApiResponse.Success(result, "Đã gửi yêu cầu đổi lịch chiếu thành công. Nhân viên rạp sẽ khảo sát lịch và phản hồi sớm nhất.");
        }

        public async Task<ApiResponse<GroupSaleResponseDto>> CancelRescheduleRequestAsync(
            int id,
            int? userId,
            string? contact,
            bool isAdminOrStaff,
            CancellationToken ct = default)
        {
            var inquiry = await _context.GroupSaleRequests
                .Include(g => g.Logs)
                .FirstOrDefaultAsync(g => g.Id == id, ct);

            if (inquiry == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không tìm thấy yêu cầu vé đoàn.");
            }

            if (!isAdminOrStaff)
            {
                if (userId.HasValue && inquiry.UserId.HasValue && inquiry.UserId != userId)
                {
                    return ApiResponse.Fail<GroupSaleResponseDto>("Bạn không có quyền truy cập yêu cầu này.");
                }
                if (!userId.HasValue && !string.IsNullOrWhiteSpace(contact))
                {
                    var clean = contact.Trim().ToLower();
                    if (inquiry.PhoneNumber != clean && inquiry.Email?.ToLower() != clean)
                    {
                        return ApiResponse.Fail<GroupSaleResponseDto>("Thông tin xác thực không khớp.");
                    }
                }
            }

            if (inquiry.RescheduleStatus != GroupRescheduleStatus.RescheduleRequested &&
                inquiry.RescheduleStatus != GroupRescheduleStatus.RescheduleReviewing &&
                inquiry.RescheduleStatus != GroupRescheduleStatus.ReschedulePendingPayment)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không thể rút lại yêu cầu đổi lịch ở trạng thái hiện tại.");
            }

            // Release temporarily locked seats if any
            if (inquiry.RescheduleTargetShowtimeId.HasValue && !string.IsNullOrWhiteSpace(inquiry.RescheduleAllocatedSeatIds))
            {
                var seatIds = inquiry.RescheduleAllocatedSeatIds.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList();
                try
                {
                    await _seatLockService.UnlockMultipleSeatsAsync(inquiry.RescheduleTargetShowtimeId.Value, seatIds, "SYSTEM", string.Empty, force: true);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to unlock staged seats on cancel reschedule request for inquiry #{Id}", inquiry.Id);
                }
            }

            inquiry.RescheduleStatus = GroupRescheduleStatus.RescheduleCancelled;
            inquiry.UpdatedAt = DateTime.UtcNow;

            _context.GroupBookingLogs.Add(new GroupBookingLog
            {
                GroupSaleRequestId = inquiry.Id,
                UserId = userId,
                Action = "RescheduleCancelled",
                PreviousStatus = inquiry.Status,
                NewStatus = inquiry.Status,
                Notes = "Khách hàng đã rút lại yêu cầu đổi lịch chiếu. Giữ nguyên lịch chiếu hiện tại.",
                CreatedAt = DateTime.UtcNow
            });

            await _context.SaveChangesAsync(ct);
            var result = await MapToResponseDtoAsync(inquiry, ct);
            return ApiResponse.Success(result, "Đã rút lại yêu cầu đổi lịch chiếu thành công. Lịch chiếu cũ vẫn được bảo lưu nguyên vẹn.");
        }

        public async Task<ApiResponse<GroupSaleResponseDto>> ReviewRescheduleAsync(
            int id,
            GroupBookingReviewRescheduleDto dto,
            int currentUserId,
            CancellationToken ct = default)
        {
            var inquiry = await _context.GroupSaleRequests
                .Include(g => g.Logs)
                .FirstOrDefaultAsync(g => g.Id == id, ct);

            if (inquiry == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không tìm thấy yêu cầu vé đoàn.");
            }

            if (inquiry.RescheduleStatus != GroupRescheduleStatus.RescheduleRequested &&
                inquiry.RescheduleStatus != GroupRescheduleStatus.RescheduleReviewing)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Chỉ có thể tiếp nhận khảo sát yêu cầu đổi lịch đang chờ xử lý.");
            }

            inquiry.RescheduleStatus = GroupRescheduleStatus.RescheduleReviewing;
            if (dto.TargetShowtimeId.HasValue) inquiry.RescheduleTargetShowtimeId = dto.TargetShowtimeId.Value;
            if (dto.TargetHallId.HasValue) inquiry.RescheduleTargetHallId = dto.TargetHallId.Value;
            if (dto.SeatIds != null && dto.SeatIds.Any())
            {
                inquiry.RescheduleAllocatedSeatIds = string.Join(",", dto.SeatIds);
            }
            if (!string.IsNullOrWhiteSpace(dto.StaffNotes)) inquiry.RescheduleStaffNotes = dto.StaffNotes.Trim();
            inquiry.RescheduleReviewedByUserId = currentUserId;
            inquiry.RescheduleReviewedAt = DateTime.UtcNow;
            inquiry.UpdatedAt = DateTime.UtcNow;

            _context.GroupBookingLogs.Add(new GroupBookingLog
            {
                GroupSaleRequestId = inquiry.Id,
                UserId = currentUserId,
                Action = "RescheduleReviewing",
                PreviousStatus = inquiry.Status,
                NewStatus = inquiry.Status,
                Notes = $"Nhân viên đã tiếp nhận khảo sát lịch mới cho đoàn. Ghi chú: {dto.StaffNotes}",
                CreatedAt = DateTime.UtcNow
            });

            await _context.SaveChangesAsync(ct);
            var result = await MapToResponseDtoAsync(inquiry, ct);
            return ApiResponse.Success(result, "Đã cập nhật trạng thái khảo sát yêu cầu đổi lịch.");
        }

        public async Task<ApiResponse<GroupSaleResponseDto>> RejectRescheduleAsync(
            int id,
            GroupBookingRejectRescheduleDto dto,
            int currentUserId,
            CancellationToken ct = default)
        {
            var inquiry = await _context.GroupSaleRequests
                .Include(g => g.Logs)
                .FirstOrDefaultAsync(g => g.Id == id, ct);

            if (inquiry == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không tìm thấy yêu cầu vé đoàn.");
            }

            if (inquiry.RescheduleStatus != GroupRescheduleStatus.RescheduleRequested &&
                inquiry.RescheduleStatus != GroupRescheduleStatus.RescheduleReviewing &&
                inquiry.RescheduleStatus != GroupRescheduleStatus.ReschedulePendingPayment)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không thể từ chối yêu cầu đổi lịch ở trạng thái hiện tại.");
            }

            if (inquiry.RescheduleTargetShowtimeId.HasValue && !string.IsNullOrWhiteSpace(inquiry.RescheduleAllocatedSeatIds))
            {
                var seatIds = inquiry.RescheduleAllocatedSeatIds.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList();
                try
                {
                    await _seatLockService.UnlockMultipleSeatsAsync(inquiry.RescheduleTargetShowtimeId.Value, seatIds, "SYSTEM", string.Empty, force: true);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to unlock staged seats on reject reschedule for inquiry #{Id}", inquiry.Id);
                }
            }

            inquiry.RescheduleStatus = GroupRescheduleStatus.RescheduleRejected;
            inquiry.RescheduleRejectionReason = dto.Reason.Trim();
            inquiry.RescheduleReviewedByUserId = currentUserId;
            inquiry.RescheduleReviewedAt = DateTime.UtcNow;
            inquiry.UpdatedAt = DateTime.UtcNow;

            _context.GroupBookingLogs.Add(new GroupBookingLog
            {
                GroupSaleRequestId = inquiry.Id,
                UserId = currentUserId,
                Action = "RescheduleRejected",
                PreviousStatus = inquiry.Status,
                NewStatus = inquiry.Status,
                Notes = $"Từ chối yêu cầu đổi lịch của đoàn. Lý do: {dto.Reason}. Lịch cũ vẫn được bảo lưu.",
                CreatedAt = DateTime.UtcNow
            });

            await _context.SaveChangesAsync(ct);

            try
            {
                await _notificationHub.Clients.All.SendAsync("GroupBookingRescheduleRejected", new
                {
                    InquiryId = inquiry.Id,
                    RequestCode = inquiry.RequestCode,
                    Reason = dto.Reason
                }, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to broadcast reschedule rejection via SignalR for inquiry #{Id}", inquiry.Id);
            }

            var result = await MapToResponseDtoAsync(inquiry, ct);
            return ApiResponse.Success(result, "Đã từ chối yêu cầu đổi lịch. Lịch chiếu và quyền lợi ban đầu của đoàn vẫn được bảo lưu.");
        }

        public async Task<ApiResponse<GroupSaleResponseDto>> ApproveRescheduleAsync(
            int id,
            GroupBookingApproveRescheduleDto dto,
            int currentUserId,
            CancellationToken ct = default)
        {
            var inquiry = await _context.GroupSaleRequests
                .Include(g => g.Showtime).ThenInclude(s => s!.Hall).ThenInclude(h => h.Cinema)
                .Include(g => g.AssignedHall)
                .Include(g => g.ConfirmedBooking).ThenInclude(b => b!.BookingSeats)
                .Include(g => g.Payments)
                .Include(g => g.Logs)
                .Include(g => g.Items)
                .FirstOrDefaultAsync(g => g.Id == id, ct);

            if (inquiry == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Không tìm thấy yêu cầu vé đoàn.");
            }

            if (inquiry.RescheduleStatus != GroupRescheduleStatus.RescheduleRequested &&
                inquiry.RescheduleStatus != GroupRescheduleStatus.RescheduleReviewing &&
                inquiry.RescheduleStatus != GroupRescheduleStatus.ReschedulePendingPayment)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Yêu cầu đổi lịch này không ở trạng thái có thể phê duyệt.");
            }

            // Case A: Private Screening (Thuê trọn rạp)
            if (inquiry.IsPrivateScreening)
            {
                var targetHallId = dto.TargetHallId ?? inquiry.RescheduleTargetHallId ?? inquiry.AssignedHallId;
                if (!targetHallId.HasValue || targetHallId.Value <= 0)
                {
                    return ApiResponse.Fail<GroupSaleResponseDto>("Vui lòng chọn phòng chiếu hợp lệ cho suất chiếu riêng.");
                }

                var targetDate = inquiry.RescheduleDesiredDate ?? inquiry.DesiredDate;
                var targetTimeSlot = !string.IsNullOrWhiteSpace(inquiry.RescheduleDesiredTimeSlot)
                    ? inquiry.RescheduleDesiredTimeSlot
                    : inquiry.DesiredTimeSlot;

                if (!targetDate.HasValue || string.IsNullOrWhiteSpace(targetTimeSlot))
                {
                    return ApiResponse.Fail<GroupSaleResponseDto>("Vui lòng xác định ngày và khung giờ chiếu mới.");
                }

                var hall = await _context.Halls
                    .Include(h => h.Cinema)
                    .Include(h => h.Seats)
                    .FirstOrDefaultAsync(h => h.HallId == targetHallId.Value && !h.IsDeleted, ct);

                if (hall == null)
                {
                    return ApiResponse.Fail<GroupSaleResponseDto>("Phòng chiếu không tồn tại hoặc đã bị xóa.");
                }

                TimeSpan slot = DateTimeHelper.ParseFlexibleTime(targetTimeSlot, TimeSpan.FromHours(14));
                var localDate = targetDate.Value.Date.Add(slot);
                var startTimeUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(localDate, DateTimeKind.Unspecified), ShowtimeSchedulingPolicy.LocalTimeZone);

                var movie = await _context.Movies.FirstOrDefaultAsync(m => m.Title == inquiry.MovieTitle && !m.IsDeleted, ct)
                            ?? await _context.Movies.FirstOrDefaultAsync(m => !m.IsDeleted, ct);
                var duration = movie?.Duration ?? 120;
                var endTimeUtc = startTimeUtc.AddMinutes(duration);
                var cleanUpBuffer = ShowtimeSchedulingPolicy.CleanUpBufferMinutes;

                // Check conflict excluding current showtime
                var existingShowtimes = await _context.Showtimes
                    .Where(s => s.HallId == hall.HallId && !s.IsDeleted && (!inquiry.ShowtimeId.HasValue || s.ShowtimeId != inquiry.ShowtimeId.Value))
                    .ToListAsync(ct);

                var conflict = existingShowtimes.FirstOrDefault(s =>
                    ConflictPolicy.Overlaps(startTimeUtc, endTimeUtc, s.StartTime, s.EndTime, cleanUpBuffer));

                if (conflict != null)
                {
                    var cStart = TimeZoneInfo.ConvertTimeFromUtc(conflict.StartTime, ShowtimeSchedulingPolicy.LocalTimeZone);
                    var cEnd = TimeZoneInfo.ConvertTimeFromUtc(conflict.EndTime, ShowtimeSchedulingPolicy.LocalTimeZone);
                    return ApiResponse.Fail<GroupSaleResponseDto>($"Xung đột phòng chiếu: Phòng '{hall.HallName}' đã có suất chiếu khác từ {cStart:HH:mm} đến {cEnd:HH:mm}.");
                }
                var isRelational = _context.Database.IsRelational();
                using var transaction = isRelational ? await _context.Database.BeginTransactionAsync(ct) : null;
                try
                {
                    Showtime showtime;
                    if (inquiry.ShowtimeId.HasValue)
                    {
                        showtime = await _context.Showtimes.FindAsync(new object[] { inquiry.ShowtimeId.Value }, ct)
                                   ?? new Showtime();
                        showtime.HallId = hall.HallId;
                        showtime.StartTime = startTimeUtc;
                        showtime.EndTime = endTimeUtc;
                        showtime.Status = "Private";
                    }
                    else
                    {
                        var price = await _context.Prices.FirstOrDefaultAsync(ct);
                        showtime = new Showtime
                        {
                            MovieId = movie?.Id ?? 1,
                            HallId = hall.HallId,
                            PriceId = price?.PriceId ?? 1,
                            StartTime = startTimeUtc,
                            EndTime = endTimeUtc,
                            Status = "Private",
                            IsPriceOverride = true,
                            CustomPrice = 0
                        };
                        _context.Showtimes.Add(showtime);
                        await _context.SaveChangesAsync(ct);
                        inquiry.ShowtimeId = showtime.ShowtimeId;
                    }

                    var allSeats = hall.Seats.Where(s => !s.IsDeleted).OrderBy(s => s.SeatCode).ToList();
                    inquiry.AssignedHallId = hall.HallId;
                    inquiry.AssignedHallIds = hall.HallId.ToString();
                    inquiry.CinemaId = hall.CinemaId;
                    inquiry.AllocatedSeatIds = string.Join(",", allSeats.Select(s => s.SeatId));
                    inquiry.AllocatedSeatNames = string.Join(", ", allSeats.Select(s => s.SeatCode));
                    inquiry.DesiredDate = targetDate.Value.Date;
                    inquiry.DesiredTimeSlot = targetTimeSlot;

                    if (inquiry.ConfirmedBookingId.HasValue)
                    {
                        var booking = await _context.Bookings.FindAsync(new object[] { inquiry.ConfirmedBookingId.Value }, ct);
                        if (booking != null)
                        {
                            booking.ShowtimeId = showtime.ShowtimeId;
                        }
                    }

                    inquiry.RescheduleStatus = GroupRescheduleStatus.RescheduleApproved;
                    inquiry.RescheduleCompletedAt = DateTime.UtcNow;
                    inquiry.RescheduleReviewedByUserId = currentUserId;
                    inquiry.RescheduleReviewedAt = DateTime.UtcNow;
                    inquiry.UpdatedAt = DateTime.UtcNow;

                    _context.GroupBookingLogs.Add(new GroupBookingLog
                    {
                        GroupSaleRequestId = inquiry.Id,
                        UserId = currentUserId,
                        Action = "RescheduleApproved",
                        PreviousStatus = inquiry.Status,
                        NewStatus = inquiry.Status,
                        Notes = $"Đã phê duyệt đổi lịch Suất chiếu riêng sang {localDate:dd/MM/yyyy HH:mm}, Phòng {hall.HallName}.",
                        CreatedAt = DateTime.UtcNow
                    });

                    await _context.SaveChangesAsync(ct);
                    if (transaction != null) await transaction.CommitAsync(ct);

                    var result = await MapToResponseDtoAsync(inquiry, ct);
                    return ApiResponse.Success(result, $"Đã cập nhật thành công suất chiếu riêng cho đoàn sang {localDate:dd/MM/yyyy HH:mm} tại phòng {hall.HallName}.");
                }
                catch (Exception ex)
                {
                    if (transaction != null) await transaction.RollbackAsync(ct);
                    _logger.LogError(ex, "Failed to approve private screening reschedule for inquiry #{Id}", id);
                    return ApiResponse.Fail<GroupSaleResponseDto>($"Lỗi khi đổi lịch suất chiếu riêng: {ex.Message}");
                }
            }

            // Case B: Standard Screening (Suất chiếu chung)
            var targetShowtimeId = dto.TargetShowtimeId ?? inquiry.RescheduleTargetShowtimeId;
            if (!targetShowtimeId.HasValue || targetShowtimeId.Value <= 0)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Vui lòng chọn suất chiếu mới cho đoàn.");
            }

            var targetShowtime = await _context.Showtimes
                .Include(s => s.Hall).ThenInclude(h => h.Cinema)
                .Include(s => s.Price)
                .FirstOrDefaultAsync(s => s.ShowtimeId == targetShowtimeId.Value && !s.IsDeleted, ct);

            if (targetShowtime == null)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Suất chiếu mới đã chọn không tồn tại hoặc đã bị hủy.");
            }

            List<int> targetSeatIds;
            if (dto.SeatIds != null && dto.SeatIds.Any())
            {
                targetSeatIds = dto.SeatIds.Distinct().ToList();
            }
            else if (!string.IsNullOrWhiteSpace(inquiry.RescheduleAllocatedSeatIds))
            {
                targetSeatIds = inquiry.RescheduleAllocatedSeatIds.Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Select(int.Parse).Distinct().ToList();
            }
            else
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Vui lòng chọn danh sách ghế tại suất chiếu mới.");
            }

            var validSeats = await _context.Seats
                .Where(s => s.HallId == targetShowtime.HallId && targetSeatIds.Contains(s.SeatId) && !s.IsDeleted)
                .OrderBy(s => s.SeatCode)
                .ToListAsync(ct);

            if (validSeats.Count != targetSeatIds.Count)
            {
                return ApiResponse.Fail<GroupSaleResponseDto>("Một số ghế đã chọn không thuộc phòng chiếu mới hoặc đã bị vô hiệu hóa.");
            }

            // Check seat conflicts in target showtime excluding this booking
            var bookedSeats = await _context.BookingSeats
                .Include(bs => bs.Booking)
                .Where(bs => bs.Booking.ShowtimeId == targetShowtime.ShowtimeId &&
                             targetSeatIds.Contains(bs.SeatId) &&
                             bs.Booking.BookingStatus != BookingStatus.Cancelled.ToString() &&
                             bs.Booking.BookingStatus != BookingStatus.Expired.ToString() &&
                             bs.Booking.BookingCode != inquiry.RequestCode)
                .Select(bs => bs.SeatId)
                .ToListAsync(ct);

            if (bookedSeats.Any())
            {
                var conflictCodes = validSeats.Where(s => bookedSeats.Contains(s.SeatId)).Select(s => s.SeatCode).ToList();
                return ApiResponse.Fail<GroupSaleResponseDto>($"Ghế sau đã được đặt bởi khách hàng khác tại suất chiếu mới: {string.Join(", ", conflictCodes)}");
            }

            // Pricing check & calculation
            var oldTotal = inquiry.TotalAmount ?? 0;
            var newUnitPrice = targetShowtime.IsPriceOverride == true && targetShowtime.CustomPrice.HasValue
                ? targetShowtime.CustomPrice.Value
                : (targetShowtime.Price?.Value ?? inquiry.TicketUnitPrice ?? 85000);

            var newTicketSubtotal = validSeats.Count * newUnitPrice;
            var comboSubtotal = inquiry.ComboSubtotal ?? 0;
            var extraFee = inquiry.ExtraServicesFee ?? 0;
            var discountRate = inquiry.DiscountRate ?? 0;

            var subtotal = newTicketSubtotal + comboSubtotal + extraFee;
            var discountAmount = Math.Round(subtotal * discountRate, 0);
            var newTotal = subtotal - discountAmount;
            var difference = newTotal - oldTotal;

            inquiry.RescheduleOldPrice = oldTotal;
            inquiry.RescheduleNewPrice = newTotal;
            inquiry.ReschedulePriceDifference = difference;
            inquiry.RescheduleTargetShowtimeId = targetShowtime.ShowtimeId;
            inquiry.RescheduleAllocatedSeatIds = string.Join(",", validSeats.Select(s => s.SeatId));
            inquiry.RescheduleAllocatedSeatNames = string.Join(", ", validSeats.Select(s => s.SeatCode));

            // Price increase check
            if (difference > 0 && !dto.ForceApproveDifference && inquiry.RescheduleStatus != GroupRescheduleStatus.ReschedulePendingPayment)
            {
                // Hold target seats in memory cache for group
                try
                {
                    await _seatLockService.LockMultipleSeatsAsync(targetShowtime.ShowtimeId, targetSeatIds, $"GROUP-{inquiry.RequestCode}", string.Empty, 1440, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to hold seats in memory for pending difference payment on inquiry #{Id}", inquiry.Id);
                }

                // Generate difference payment
                var paymentCode = $"DIFF-{inquiry.RequestCode}-{DateTime.UtcNow:yyMMddHHmm}";
                var transferContent = $"{inquiry.RequestCode.Replace("-", "")} DIFF";
                var qrUrl = $"https://img.vietqr.io/image/MB-0382300380-print.png?amount={Convert.ToInt64(difference)}&addInfo={inquiry.RequestCode.Replace("-", "")}%20DIFF&accountName=VU%20DUC%20THINH";

                var diffPayment = new GroupBookingPayment
                {
                    GroupSaleRequestId = inquiry.Id,
                    PaymentCode = paymentCode,
                    PaymentType = "RescheduleDifference",
                    Amount = difference,
                    PaymentMethod = "VietQR",
                    Status = "Pending",
                    QrImageUrl = qrUrl,
                    TransferContent = transferContent,
                    CreatedAt = DateTime.UtcNow,
                    Notes = $"Thu bổ sung phần chênh lệch giá vé do đổi sang suất chiếu #{targetShowtime.ShowtimeId}"
                };

                _context.GroupBookingPayments.Add(diffPayment);
                inquiry.RescheduleStatus = GroupRescheduleStatus.ReschedulePendingPayment;
                inquiry.RescheduleReviewedByUserId = currentUserId;
                inquiry.RescheduleReviewedAt = DateTime.UtcNow;
                inquiry.UpdatedAt = DateTime.UtcNow;

                _context.GroupBookingLogs.Add(new GroupBookingLog
                {
                    GroupSaleRequestId = inquiry.Id,
                    UserId = currentUserId,
                    Action = "ReschedulePendingPayment",
                    PreviousStatus = inquiry.Status,
                    NewStatus = inquiry.Status,
                    Notes = $"Suất chiếu mới có giá cao hơn {difference:N0}đ (Cũ: {oldTotal:N0}đ, Mới: {newTotal:N0}đ). Chờ khách thanh toán phần chênh lệch qua VietQR.",
                    CreatedAt = DateTime.UtcNow
                });

                await _context.SaveChangesAsync(ct);
                var pendingResult = await MapToResponseDtoAsync(inquiry, ct);
                return ApiResponse.Success(pendingResult, $"Suất chiếu mới có giá cao hơn {difference:N0}đ. Đơn đã được chuyển sang 'Chờ thanh toán chênh lệch' kèm mã VietQR cho khách.");
            }

            // Difference <= 0 or already paid or force approved: finalize atomically!
            var isRelationalTx = _context.Database.IsRelational();
            using var tx = isRelationalTx ? await _context.Database.BeginTransactionAsync(ct) : null;
            try
            {
                await FinalizeApprovedRescheduleAsync(inquiry, targetShowtime.ShowtimeId, targetSeatIds, currentUserId, ct);
                if (tx != null) await tx.CommitAsync(ct);

                var successResult = await MapToResponseDtoAsync(inquiry, ct);
                return ApiResponse.Success(successResult, $"Phê duyệt đổi lịch chiếu thành công sang Suất #{targetShowtime.ShowtimeId} ({targetShowtime.StartTime:dd/MM/yyyy HH:mm}, Phòng {targetShowtime.Hall?.HallName})!");
            }
            catch (Exception ex)
            {
                if (tx != null) await tx.RollbackAsync(ct);
                _logger.LogError(ex, "Failed to finalize reschedule approval for inquiry #{Id}", id);
                return ApiResponse.Fail<GroupSaleResponseDto>($"Lỗi khi hoàn tất đổi lịch: {ex.Message}");
            }
        }

        private async Task FinalizeApprovedRescheduleAsync(
            GroupSaleRequest inquiry,
            int targetShowtimeId,
            List<int> targetSeatIds,
            int currentUserId,
            CancellationToken ct)
        {
            var targetShowtime = await _context.Showtimes
                .Include(s => s.Hall).ThenInclude(h => h.Cinema)
                .Include(s => s.Price)
                .FirstOrDefaultAsync(s => s.ShowtimeId == targetShowtimeId, ct);

            if (targetShowtime == null) return;

            var validSeats = await _context.Seats
                .Where(s => targetSeatIds.Contains(s.SeatId) && s.HallId == targetShowtime.HallId && !s.IsDeleted)
                .OrderBy(s => s.SeatCode)
                .ToListAsync(ct);

            var oldShowtimeId = inquiry.ShowtimeId;
            var oldSeatIds = !string.IsNullOrWhiteSpace(inquiry.AllocatedSeatIds)
                ? inquiry.AllocatedSeatIds.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList()
                : new List<int>();

            var newUnitPrice = targetShowtime.IsPriceOverride == true && targetShowtime.CustomPrice.HasValue
                ? targetShowtime.CustomPrice.Value
                : (targetShowtime.Price?.Value ?? inquiry.TicketUnitPrice ?? 85000);

            var newTicketSubtotal = validSeats.Count * newUnitPrice;
            var comboSubtotal = inquiry.ComboSubtotal ?? 0;
            var extraFee = inquiry.ExtraServicesFee ?? 0;
            var discountRate = inquiry.DiscountRate ?? 0;
            var subtotal = newTicketSubtotal + comboSubtotal + extraFee;
            var discountAmount = Math.Round(subtotal * discountRate, 0);
            var newTotal = subtotal - discountAmount;

            // Update or recreate BookingSeats and Tickets
            if (inquiry.ConfirmedBookingId.HasValue)
            {
                var booking = await _context.Bookings
                    .Include(b => b.BookingSeats)
                    .FirstOrDefaultAsync(b => b.BookingId == inquiry.ConfirmedBookingId.Value, ct);

                if (booking != null)
                {
                    booking.ShowtimeId = targetShowtimeId;
                    booking.TotalAmount = newTotal;

                    var oldTickets = await _context.Tickets.Where(t => t.BookingId == booking.BookingId).ToListAsync(ct);
                    _context.Tickets.RemoveRange(oldTickets);
                    _context.BookingSeats.RemoveRange(booking.BookingSeats);
                    await _context.SaveChangesAsync(ct);

                    foreach (var seat in validSeats)
                    {
                        var bs = new BookingSeat
                        {
                            BookingId = booking.BookingId,
                            SeatId = seat.SeatId,
                            UnitPrice = newUnitPrice
                        };
                        _context.BookingSeats.Add(bs);
                        await _context.SaveChangesAsync(ct);

                        var ticket = new Ticket
                        {
                            TicketCode = $"{inquiry.RequestCode}-{seat.SeatCode}",
                            Price = newUnitPrice,
                            BookingId = booking.BookingId,
                            BookingSeatId = bs.BookingSeatId
                        };
                        _context.Tickets.Add(ticket);
                    }
                }
            }

            inquiry.ShowtimeId = targetShowtimeId;
            inquiry.CinemaId = targetShowtime.Hall?.CinemaId;
            inquiry.AssignedHallId = targetShowtime.HallId;
            inquiry.AllocatedSeatIds = string.Join(",", validSeats.Select(s => s.SeatId));
            inquiry.AllocatedSeatNames = string.Join(", ", validSeats.Select(s => s.SeatCode));
            inquiry.TicketUnitPrice = newUnitPrice;
            inquiry.TicketSubtotal = newTicketSubtotal;
            inquiry.DiscountAmount = discountAmount;
            inquiry.TotalAmount = newTotal;
            inquiry.DesiredDate = targetShowtime.StartTime.Date;
            inquiry.DesiredTimeSlot = targetShowtime.StartTime.ToString("HH:mm");

            inquiry.RescheduleStatus = GroupRescheduleStatus.RescheduleApproved;
            inquiry.RescheduleCompletedAt = DateTime.UtcNow;
            inquiry.RescheduleReviewedByUserId = currentUserId;
            inquiry.RescheduleReviewedAt = DateTime.UtcNow;
            inquiry.UpdatedAt = DateTime.UtcNow;

            _context.GroupBookingLogs.Add(new GroupBookingLog
            {
                GroupSaleRequestId = inquiry.Id,
                UserId = currentUserId,
                Action = "RescheduleApproved",
                PreviousStatus = inquiry.Status,
                NewStatus = inquiry.Status,
                Notes = $"Hoàn tất đổi lịch chiếu sang Suất #{targetShowtimeId} ({targetShowtime.StartTime:dd/MM/yyyy HH:mm}, Phòng {targetShowtime.Hall?.HallName}). Ghế mới: {inquiry.AllocatedSeatNames}.",
                CreatedAt = DateTime.UtcNow
            });

            await _context.SaveChangesAsync(ct);

            // Unlock old seats
            if (oldShowtimeId.HasValue && oldSeatIds.Any())
            {
                try
                {
                    await _seatLockService.UnlockMultipleSeatsAsync(oldShowtimeId.Value, oldSeatIds, "SYSTEM", string.Empty, force: true);
                    await _hubContext.Clients.All.SendAsync("SeatsUnlocked", oldShowtimeId.Value, oldSeatIds, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to unlock old seats via SignalR during reschedule");
                }
            }

            // Broadcast new seat confirmation
            try
            {
                await _seatLockService.UnlockMultipleSeatsAsync(targetShowtimeId, targetSeatIds, "SYSTEM", string.Empty, force: true);
                await _hubContext.Clients.All.SendAsync("BookingConfirmed", targetShowtimeId, targetSeatIds, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to broadcast new seat confirmation via SignalR during reschedule");
            }
        }

        #endregion

    }
}
