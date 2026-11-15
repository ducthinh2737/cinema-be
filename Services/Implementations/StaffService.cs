using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using CinemaBooking.API.Data;
using CinemaBooking.API.DTOs.Staff;
using CinemaBooking.API.Models.Bookings;
using CinemaBooking.API.Models.Combos;
using CinemaBooking.API.Models.Payments;
using CinemaBooking.API.Models.Staff;
using CinemaBooking.API.Services.Interfaces;
using CinemaBooking.API.SignalR;

namespace CinemaBooking.API.Services.Implementations
{
    public class StaffService : IStaffService
    {
        private readonly CinemaDbContext _context;
        private readonly ISeatLockService _seatLockService;
        private readonly IHubContext<SeatHub> _seatHubContext;
        private readonly ILogger<StaffService> _logger;

        public StaffService(
            CinemaDbContext context,
            ISeatLockService seatLockService,
            IHubContext<SeatHub> seatHubContext,
            ILogger<StaffService> logger)
        {
            _context = context;
            _seatLockService = seatLockService;
            _seatHubContext = seatHubContext;
            _logger = logger;
        }

        #region Shift Management (Ca làm việc & Xác thực)

        public async Task<ApiResponse<StaffShiftResponseDto>> GetCurrentShiftAsync(int staffUserId, CancellationToken ct = default)
        {
            var activeShift = await _context.StaffShifts
                .Where(s => s.StaffUserId == staffUserId && s.Status == "Active")
                .OrderByDescending(s => s.StartTime)
                .FirstOrDefaultAsync(ct);

            if (activeShift == null)
            {
                return ApiResponse.Success<StaffShiftResponseDto>(null!, "Không có ca trực nào đang mở.");
            }

            return ApiResponse.Success(MapToShiftDto(activeShift), "Lấy thông tin ca trực thành công.");
        }

        public async Task<ApiResponse<StaffShiftResponseDto>> StartShiftAsync(int staffUserId, StaffShiftStartDto dto, CancellationToken ct = default)
        {
            var existingShift = await _context.StaffShifts
                .Where(s => s.StaffUserId == staffUserId && s.Status == "Active")
                .OrderByDescending(s => s.StartTime)
                .FirstOrDefaultAsync(ct);

            if (existingShift != null)
            {
                return ApiResponse.Success(MapToShiftDto(existingShift), "Bạn đã có ca trực đang hoạt động.");
            }

            var staffUser = await _context.Users.FindAsync(new object[] { staffUserId }, ct);
            var staffName = staffUser?.FullName ?? "Nhân viên rạp";

            var cinema = await _context.Cinemas.FindAsync(new object[] { dto.CinemaId }, ct);
            var cinemaName = cinema?.CinemaName ?? "CinemaPass";

            var newShift = new StaffShift
            {
                StaffUserId = staffUserId,
                StaffName = staffName,
                CinemaId = dto.CinemaId,
                CinemaName = cinemaName,
                CounterCode = string.IsNullOrWhiteSpace(dto.CounterCode) ? "POS-01" : dto.CounterCode.Trim(),
                StartTime = DateTime.UtcNow,
                InitialCash = dto.InitialCash,
                Status = "Active"
            };

            await _context.StaffShifts.AddAsync(newShift, ct);
            await _context.SaveChangesAsync(ct);

            _logger.LogInformation("Staff {StaffName} (ID: {StaffId}) opened shift #{ShiftId} at {CinemaName} ({CounterCode})",
                staffName, staffUserId, newShift.ShiftId, cinemaName, newShift.CounterCode);

            return ApiResponse.Success(MapToShiftDto(newShift), "Mở ca trực thu ngân thành công!");
        }

        public async Task<ApiResponse<StaffShiftResponseDto>> EndShiftAsync(int staffUserId, StaffShiftEndDto dto, CancellationToken ct = default)
        {
            var activeShift = await _context.StaffShifts
                .Where(s => s.StaffUserId == staffUserId && s.Status == "Active")
                .OrderByDescending(s => s.StartTime)
                .FirstOrDefaultAsync(ct);

            if (activeShift == null)
            {
                return ApiResponse.Fail<StaffShiftResponseDto>("Không tìm thấy ca trực đang hoạt động để đóng ca.");
            }

            activeShift.EndTime = DateTime.UtcNow;
            activeShift.Status = "Closed";
            if (!string.IsNullOrWhiteSpace(dto.Notes))
            {
                activeShift.Notes = dto.Notes.Trim();
            }

            await _context.SaveChangesAsync(ct);

            _logger.LogInformation("Staff {StaffName} closed shift #{ShiftId}. Revenue: {TotalRevenue:N0}đ",
                activeShift.StaffName, activeShift.ShiftId, activeShift.TotalRevenue);

            return ApiResponse.Success(MapToShiftDto(activeShift), "Đã kết ca và hoàn tất bàn giao ca trực!");
        }

        public async Task<ApiResponse<List<StaffShiftResponseDto>>> GetShiftHistoryAsync(int? cinemaId, CancellationToken ct = default)
        {
            var query = _context.StaffShifts.AsNoTracking();
            if (cinemaId.HasValue && cinemaId.Value > 0)
            {
                query = query.Where(s => s.CinemaId == cinemaId.Value);
            }

            var list = await query
                .OrderByDescending(s => s.StartTime)
                .Take(50)
                .ToListAsync(ct);

            var dtos = list.Select(MapToShiftDto).ToList();
            return ApiResponse.Success(dtos);
        }

        #endregion

        #region Box Office POS (Bán vé & Bắp nước tại quầy)

        public async Task<ApiResponse<StaffTicketPrintPayloadDto>> CreatePosOrderAsync(int staffUserId, StaffPosOrderDto dto, CancellationToken ct = default)
        {
            if (dto.SeatIds == null || !dto.SeatIds.Any())
            {
                return ApiResponse.Fail<StaffTicketPrintPayloadDto>("Vui lòng chọn ít nhất một ghế để bán vé.");
            }

            var showtime = await _context.Showtimes
                .Include(s => s.Movie)
                .Include(s => s.Hall).ThenInclude(h => h.Cinema)
                .Include(s => s.Price)
                .FirstOrDefaultAsync(s => s.ShowtimeId == dto.ShowtimeId, ct);

            if (showtime == null)
            {
                return ApiResponse.Fail<StaffTicketPrintPayloadDto>("Suất chiếu không tồn tại.");
            }

            // Check if seats already booked
            var alreadyBookedSeats = await _context.BookingSeats
                .Where(bs => dto.SeatIds.Contains(bs.SeatId) &&
                             bs.Booking.ShowtimeId == dto.ShowtimeId &&
                             (bs.Booking.BookingStatus == "Confirmed" || bs.Booking.BookingStatus == "Paid" || bs.Booking.BookingStatus == "CheckedIn"))
                .Select(bs => bs.Seat.SeatCode)
                .ToListAsync(ct);

            if (alreadyBookedSeats.Any())
            {
                return ApiResponse.Fail<StaffTicketPrintPayloadDto>(
                    $"Các ghế sau đã có khách đặt trước: {string.Join(", ", alreadyBookedSeats)}. Vui lòng chọn ghế khác.");
            }

            var seats = await _context.Seats
                .Include(s => s.SeatType)
                .Where(s => dto.SeatIds.Contains(s.SeatId))
                .ToListAsync(ct);

            if (seats.Count != dto.SeatIds.Count)
            {
                return ApiResponse.Fail<StaffTicketPrintPayloadDto>("Một hoặc nhiều ghế chọn không hợp lệ.");
            }

            // Calculate Ticket Subtotal
            decimal baseTicketPrice = showtime.Price?.Value ?? 80000m;
            decimal ticketSubtotal = 0;
            var bookingSeatsList = new List<BookingSeat>();

            // Discount rate: HSSV/Cao tuổi = 20% discount on ticket
            decimal discountPercent = 0m;
            if (string.Equals(dto.DiscountType, "Student", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(dto.DiscountType, "HSSV", StringComparison.OrdinalIgnoreCase))
            {
                discountPercent = 0.20m;
            }
            else if (string.Equals(dto.DiscountType, "Senior", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(dto.DiscountType, "CaoTuoi", StringComparison.OrdinalIgnoreCase))
            {
                discountPercent = 0.20m;
            }

            foreach (var seat in seats)
            {
                decimal unitPrice = baseTicketPrice;
                var typeName = seat.SeatType?.TypeName?.ToUpper() ?? "STANDARD";
                if (typeName.Contains("VIP"))
                {
                    unitPrice += 20000m;
                }
                else if (typeName.Contains("SWEETBOX") || typeName.Contains("COUPLE"))
                {
                    unitPrice += 40000m;
                }

                ticketSubtotal += unitPrice;
                bookingSeatsList.Add(new BookingSeat
                {
                    SeatId = seat.SeatId,
                    UnitPrice = unitPrice
                });
            }

            decimal discountAmount = ticketSubtotal * discountPercent;
            decimal discountedTicketTotal = ticketSubtotal - discountAmount;

            // Calculate Combos
            decimal comboSubtotal = 0;
            var orderCombos = new List<OrderCombo>();
            var printableCombos = new List<PrintableComboItemDto>();

            if (dto.Combos != null && dto.Combos.Any())
            {
                var comboIds = dto.Combos.Select(c => c.ComboId).Distinct().ToList();
                var dbCombos = await _context.Combos.Where(c => comboIds.Contains(c.Id)).ToListAsync(ct);

                foreach (var item in dto.Combos)
                {
                    var foundCombo = dbCombos.FirstOrDefault(c => c.Id == item.ComboId);
                    if (foundCombo != null && item.Quantity > 0)
                    {
                        var itemPrice = foundCombo.Price;
                        comboSubtotal += itemPrice * item.Quantity;
                        orderCombos.Add(new OrderCombo
                        {
                            ComboId = item.ComboId,
                            Quantity = item.Quantity,
                            Price = itemPrice
                        });
                        printableCombos.Add(new PrintableComboItemDto
                        {
                            ComboName = foundCombo.Name,
                            Quantity = item.Quantity,
                            Price = itemPrice
                        });
                    }
                }
            }

            decimal finalTotalAmount = discountedTicketTotal + comboSubtotal;

            // Cash calculations
            decimal? cashGiven = dto.CashGiven;
            decimal? cashChange = null;
            if (string.Equals(dto.PaymentMethod, "Cash", StringComparison.OrdinalIgnoreCase) && cashGiven.HasValue)
            {
                cashChange = Math.Max(0, cashGiven.Value - finalTotalAmount);
            }

            // Staff info
            var staffUser = await _context.Users.FindAsync(new object[] { staffUserId }, ct);
            var staffName = staffUser?.FullName ?? "Nhân viên quầy";

            // Active Shift
            var activeShift = await _context.StaffShifts
                .Where(s => s.StaffUserId == staffUserId && s.Status == "Active")
                .OrderByDescending(s => s.StartTime)
                .FirstOrDefaultAsync(ct);

            var counterCode = activeShift?.CounterCode ?? "POS-01";

            var bookingCode = $"POS-{DateTime.UtcNow:yyyyMMddHHmmss}-{new Random().Next(100, 999)}";
            var qrCodeUrl = $"https://api.qrserver.com/v1/create-qr-code/?size=250x250&data={bookingCode}";

            var booking = new Booking
            {
                BookingCode = bookingCode,
                UserId = staffUserId,
                ShowtimeId = dto.ShowtimeId,
                TotalAmount = finalTotalAmount,
                ServiceFee = 0,
                DiscountAmount = discountAmount,
                BookingStatus = "Confirmed",
                CreatedAt = DateTime.UtcNow,
                QRCodeUrl = qrCodeUrl,
                BookingSeats = bookingSeatsList,
                OrderCombos = orderCombos
            };

            await _context.Bookings.AddAsync(booking, ct);
            await _context.SaveChangesAsync(ct);

            var paymentMethodStr = dto.PaymentMethod switch
            {
                "Cash" => "Tiền mặt (Cash)",
                "VietQR" => "VietQR / Chuyển khoản",
                "POS_Card" => "Thẻ POS ngân hàng",
                _ => dto.PaymentMethod
            };

            var payment = new Payment
            {
                BookingId = booking.BookingId,
                Amount = finalTotalAmount,
                PaymentMethod = dto.PaymentMethod,
                PaymentStatus = "Paid",
                PaymentDate = DateTime.UtcNow
            };
            await _context.Payments.AddAsync(payment, ct);

            // Update shift counters if shift is active
            if (activeShift != null)
            {
                activeShift.TotalTicketsSold += dto.SeatIds.Count;
                activeShift.TotalCombosSold += orderCombos.Sum(c => c.Quantity);
                if (dto.PaymentMethod == "Cash")
                {
                    activeShift.TotalCashRevenue += finalTotalAmount;
                }
                else
                {
                    activeShift.TotalCardQrRevenue += finalTotalAmount;
                }
                activeShift.TotalRevenue += finalTotalAmount;
            }

            await _context.SaveChangesAsync(ct);

            // Broadcast SignalR to update online booking clients
            try
            {
                await _seatHubContext.Clients.Group($"Showtime_{dto.ShowtimeId}")
                    .SendAsync("SeatBooked", new { showtimeId = dto.ShowtimeId, seatIds = dto.SeatIds });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to broadcast SeatBooked for showtime {ShowtimeId}", dto.ShowtimeId);
            }

            string posAgeRatingCode = "P";
            if (showtime.Movie != null && showtime.Movie.AgeRatingId > 0)
            {
                var ar = await _context.AgeRatings.AsNoTracking().FirstOrDefaultAsync(a => a.AgeRatingId == showtime.Movie.AgeRatingId, ct);
                if (ar != null && !string.IsNullOrWhiteSpace(ar.RatingCode)) posAgeRatingCode = ar.RatingCode;
            }

            var printPayload = new StaffTicketPrintPayloadDto
            {
                BookingId = booking.BookingId,
                BookingCode = bookingCode,
                CinemaName = showtime.Hall?.Cinema?.CinemaName ?? "CinemaPass",
                CinemaAddress = showtime.Hall?.Cinema?.Address,
                MovieTitle = showtime.Movie?.Title ?? "Phim chiếu rạp",
                AgeRating = posAgeRatingCode,
                HallName = showtime.Hall?.HallName ?? "Phòng chiếu",
                ShowtimeStartTime = showtime.StartTime,
                Seats = seats.Select(s => s.SeatCode).OrderBy(s => s).ToList(),
                SeatTypes = string.Join(", ", seats.Select(s => s.SeatType?.TypeName ?? "Thường").Distinct()),
                TicketSubtotal = ticketSubtotal,
                ComboSubtotal = comboSubtotal,
                DiscountAmount = discountAmount,
                TotalAmount = finalTotalAmount,
                PaymentMethod = paymentMethodStr,
                CashGiven = cashGiven,
                CashChange = cashChange,
                Combos = printableCombos,
                CashierName = staffName,
                CounterCode = counterCode,
                PrintTime = DateTime.UtcNow,
                QRCodeUrl = qrCodeUrl,
                IsReprint = false
            };

            return ApiResponse.Success(printPayload, "Bán vé tại quầy thành công! Sẵn sàng in vé nhiệt.");
        }

        #endregion

        #region Support & Incident Handling (In lại vé & Đổi ghế sự cố)

        public async Task<ApiResponse<StaffTicketPrintPayloadDto>> GetTicketPrintPayloadAsync(
            string codeOrId,
            bool isReprint = false,
            string? reprintReason = null,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(codeOrId))
            {
                return ApiResponse.Fail<StaffTicketPrintPayloadDto>("Mã vé không được để trống.");
            }

            var trimmed = codeOrId.Trim();
            var isNumeric = int.TryParse(trimmed, out int parsedId);

            var query = _context.Bookings
                .Include(b => b.User)
                .Include(b => b.BookingSeats).ThenInclude(bs => bs.Seat).ThenInclude(s => s.SeatType)
                .Include(b => b.Showtime).ThenInclude(s => s.Movie)
                .Include(b => b.Showtime).ThenInclude(s => s.Hall).ThenInclude(h => h.Cinema)
                .Include(b => b.OrderCombos).ThenInclude(oc => oc.Combo)
                .Include(b => b.Payments)
                .AsNoTracking();

            Booking? booking = null;
            if (isNumeric)
            {
                booking = await query.FirstOrDefaultAsync(b => b.BookingId == parsedId, ct);
            }
            if (booking == null)
            {
                booking = await query.FirstOrDefaultAsync(b => b.BookingCode.ToLower() == trimmed.ToLower(), ct);
            }

            if (booking == null)
            {
                return ApiResponse.Fail<StaffTicketPrintPayloadDto>($"Không tìm thấy vé với mã: {codeOrId}");
            }

            var showtime = booking.Showtime;
            var seats = booking.BookingSeats.Select(bs => bs.Seat).Where(s => s != null).ToList();
            var payment = booking.Payments.FirstOrDefault(p => p.PaymentStatus == "Paid") ?? booking.Payments.FirstOrDefault();

            var printableCombos = (booking.OrderCombos ?? new List<OrderCombo>())
                .Select(oc => new PrintableComboItemDto
                {
                    ComboName = oc.Combo?.Name ?? "Combo bắp nước",
                    Quantity = oc.Quantity,
                    Price = oc.Price
                }).ToList();

            string printAgeRatingCode = "P";
            if (showtime?.Movie != null && showtime.Movie.AgeRatingId > 0)
            {
                var ar = await _context.AgeRatings.AsNoTracking().FirstOrDefaultAsync(a => a.AgeRatingId == showtime.Movie.AgeRatingId, ct);
                if (ar != null && !string.IsNullOrWhiteSpace(ar.RatingCode)) printAgeRatingCode = ar.RatingCode;
            }

            var payload = new StaffTicketPrintPayloadDto
            {
                BookingId = booking.BookingId,
                BookingCode = booking.BookingCode,
                CinemaName = showtime?.Hall?.Cinema?.CinemaName ?? "CinemaPass",
                CinemaAddress = showtime?.Hall?.Cinema?.Address,
                MovieTitle = showtime?.Movie?.Title ?? "Phim chiếu rạp",
                AgeRating = printAgeRatingCode,
                HallName = showtime?.Hall?.HallName ?? "Phòng chiếu",
                ShowtimeStartTime = showtime?.StartTime ?? DateTime.UtcNow,
                Seats = seats.Select(s => s.SeatCode).OrderBy(s => s).ToList(),
                SeatTypes = string.Join(", ", seats.Select(s => s.SeatType?.TypeName ?? "Thường").Distinct()),
                TicketSubtotal = booking.BookingSeats.Sum(bs => bs.UnitPrice),
                ComboSubtotal = printableCombos.Sum(c => c.TotalPrice),
                DiscountAmount = booking.DiscountAmount,
                TotalAmount = booking.TotalAmount,
                PaymentMethod = payment?.PaymentMethod ?? "Đã thanh toán",
                Combos = printableCombos,
                CashierName = booking.User?.FullName ?? "Nhân viên rạp",
                CounterCode = "POS",
                PrintTime = DateTime.UtcNow,
                QRCodeUrl = booking.QRCodeUrl ?? $"https://api.qrserver.com/v1/create-qr-code/?size=250x250&data={booking.BookingCode}",
                IsReprint = isReprint,
                ReprintReason = isReprint ? (reprintReason ?? "Vé hỏng / rách / khách làm mất vé giấy") : null
            };

            return ApiResponse.Success(payload, isReprint ? "Tạo bản in lại vé thành công!" : "Lấy dữ liệu in vé thành công!");
        }

        public async Task<ApiResponse<StaffTicketPrintPayloadDto>> ChangeSeatAsync(int staffUserId, StaffChangeSeatDto dto, CancellationToken ct = default)
        {
            var booking = await _context.Bookings
                .Include(b => b.BookingSeats).ThenInclude(bs => bs.Seat)
                .Include(b => b.Showtime).ThenInclude(s => s.Hall)
                .FirstOrDefaultAsync(b => b.BookingId == dto.BookingId, ct);

            if (booking == null)
            {
                return ApiResponse.Fail<StaffTicketPrintPayloadDto>($"Không tìm thấy vé đặt #{dto.BookingId}.");
            }

            if (booking.BookingStatus != "Confirmed" && booking.BookingStatus != "Paid" && booking.BookingStatus != "CheckedIn")
            {
                return ApiResponse.Fail<StaffTicketPrintPayloadDto>("Chỉ có thể đổi ghế cho vé đã thanh toán thành công.");
            }

            var currentBookingSeat = booking.BookingSeats.FirstOrDefault(bs => bs.SeatId == dto.OldSeatId);
            if (currentBookingSeat == null)
            {
                return ApiResponse.Fail<StaffTicketPrintPayloadDto>("Ghế cũ không nằm trong danh sách ghế của đơn hàng này.");
            }

            var oldSeat = currentBookingSeat.Seat;
            var newSeat = await _context.Seats
                .Include(s => s.SeatType)
                .FirstOrDefaultAsync(s => s.SeatId == dto.NewSeatId, ct);

            if (newSeat == null)
            {
                return ApiResponse.Fail<StaffTicketPrintPayloadDto>("Ghế mới không tồn tại.");
            }

            if (newSeat.HallId != booking.Showtime?.HallId)
            {
                return ApiResponse.Fail<StaffTicketPrintPayloadDto>("Ghế mới phải thuộc cùng phòng chiếu của suất phim này.");
            }

            // Check if new seat is already booked
            var isNewSeatBooked = await _context.BookingSeats
                .AnyAsync(bs => bs.SeatId == dto.NewSeatId &&
                                bs.Booking.ShowtimeId == booking.ShowtimeId &&
                                bs.BookingId != booking.BookingId &&
                                (bs.Booking.BookingStatus == "Confirmed" || bs.Booking.BookingStatus == "Paid" || bs.Booking.BookingStatus == "CheckedIn"), ct);

            if (isNewSeatBooked)
            {
                return ApiResponse.Fail<StaffTicketPrintPayloadDto>($"Ghế mới ({newSeat.SeatCode}) đã có khách khác đặt. Vui lòng chọn ghế khác.");
            }

            // Perform seat change
            currentBookingSeat.SeatId = dto.NewSeatId;
            currentBookingSeat.Seat = newSeat;

            await _context.SaveChangesAsync(ct);

            _logger.LogInformation("Staff {StaffUserId} changed seat for Booking #{BookingCode}: {OldSeat} -> {NewSeat}. Reason: {Reason}",
                staffUserId, booking.BookingCode, oldSeat?.SeatCode, newSeat.SeatCode, dto.Reason);

            // Broadcast SignalR for seat changes
            try
            {
                await _seatHubContext.Clients.Group($"Showtime_{booking.ShowtimeId}")
                    .SendAsync("SeatReleased", new { showtimeId = booking.ShowtimeId, seatIds = new[] { dto.OldSeatId } });
                await _seatHubContext.Clients.Group($"Showtime_{booking.ShowtimeId}")
                    .SendAsync("SeatBooked", new { showtimeId = booking.ShowtimeId, seatIds = new[] { dto.NewSeatId } });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to broadcast seat change via SignalR");
            }

            return await GetTicketPrintPayloadAsync(
                booking.BookingCode,
                isReprint: true,
                reprintReason: $"Đổi ghế sự cố phòng: {oldSeat?.SeatCode} ➔ {newSeat.SeatCode} ({dto.Reason})",
                ct: ct
            );
        }

        public async Task<ApiResponse<bool>> DeliverCombosAsync(string codeOrId, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(codeOrId))
            {
                return ApiResponse.Fail<bool>("Mã vé không được để trống.");
            }

            var trimmed = codeOrId.Trim();
            var isNumeric = int.TryParse(trimmed, out int parsedId);

            var booking = await _context.Bookings
                .Include(b => b.OrderCombos)
                .FirstOrDefaultAsync(b => (isNumeric && b.BookingId == parsedId) || b.BookingCode.ToLower() == trimmed.ToLower(), ct);

            if (booking == null)
            {
                return ApiResponse.Fail<bool>($"Không tìm thấy vé #{codeOrId}.");
            }

            if (booking.OrderCombos == null || !booking.OrderCombos.Any())
            {
                return ApiResponse.Fail<bool>("Vé này không có combo bắp nước nào cần giao.");
            }

            _logger.LogInformation("Combos delivered for booking #{BookingCode}", booking.BookingCode);
            return ApiResponse.Success(true, "Đã xác nhận giao đầy đủ Combo bắp nước cho khách hàng!");
        }

        #endregion

        #region Helpers

        private static StaffShiftResponseDto MapToShiftDto(StaffShift s)
        {
            return new StaffShiftResponseDto
            {
                ShiftId = s.ShiftId,
                StaffUserId = s.StaffUserId,
                StaffName = s.StaffName,
                CinemaId = s.CinemaId,
                CinemaName = s.CinemaName,
                CounterCode = s.CounterCode,
                StartTime = s.StartTime,
                EndTime = s.EndTime,
                InitialCash = s.InitialCash,
                TotalTicketsSold = s.TotalTicketsSold,
                TotalCombosSold = s.TotalCombosSold,
                TotalCashRevenue = s.TotalCashRevenue,
                TotalCardQrRevenue = s.TotalCardQrRevenue,
                TotalRevenue = s.TotalRevenue,
                Notes = s.Notes,
                Status = s.Status
            };
        }

        #endregion
    }
}
