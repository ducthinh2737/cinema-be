using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AutoMapper;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using QRCoder;
using CinemaBooking.API.Data;
using CinemaBooking.API.DTOs.Bookings;
using CinemaBooking.API.Models.Bookings;
using CinemaBooking.API.Models.Payments;
using CinemaBooking.API.Models.Promotions;
using CinemaBooking.API.Models.Showtimes;
using CinemaBooking.API.Models.Cinemas;
using CinemaBooking.API.Repositories.Interfaces;
using CinemaBooking.API.Services.Interfaces;
using CinemaBooking.API.DTOs.Showtimes;
using CinemaBooking.API.DTOs.Users;
using CinemaBooking.API.SignalR;
using CinemaBooking.API.DTOs.Promotions;
using CinemaBooking.API.Domain.Exceptions;
using Microsoft.Extensions.Configuration;
using CinemaBooking.API.DTOs.Combos;

namespace CinemaBooking.API.Services.Implementations
{
    /// <summary>
    /// Production-grade Booking Service managing ticket purchases, concurrent seating locking, and payments.
    /// Consolidated in a single file for deployment and maintenance simplicity.
    /// </summary>
    public class BookingService : IBookingService
    {
        #region Dependencies

        private readonly CinemaDbContext _context;
        private readonly IBookingRepository _bookingRepository;
        private readonly IMapper _mapper;
        private readonly IHubContext<SeatHub> _hubContext;
        private readonly ISeatLockService _seatLockService;
        private readonly IMemoryCache _memoryCache;
        private readonly ILogger<BookingService> _logger;
        private readonly IServiceProvider _serviceProvider;
        private readonly IConfiguration _configuration;
        private readonly ISeatHoldPolicyService _seatHoldPolicyService;

        public BookingService(
            CinemaDbContext context,
            IBookingRepository bookingRepository,
            IMapper mapper,
            IHubContext<SeatHub> hubContext,
            ISeatLockService seatLockService,
            IMemoryCache memoryCache,
            ILogger<BookingService> logger,
            IServiceProvider serviceProvider,
            IConfiguration configuration,
            ISeatHoldPolicyService? seatHoldPolicyService = null)
        {
            _context = context;
            _bookingRepository = bookingRepository;
            _mapper = mapper;
            _hubContext = hubContext;
            _seatLockService = seatLockService;
            _memoryCache = memoryCache;
            _logger = logger;
            _serviceProvider = serviceProvider;
            _configuration = configuration;
            _seatHoldPolicyService = seatHoldPolicyService ?? serviceProvider.GetService(typeof(ISeatHoldPolicyService)) as ISeatHoldPolicyService
                ?? throw new ArgumentNullException(nameof(seatHoldPolicyService));
        }

        #endregion

        #region Public Methods

        /// <summary>
        /// Retrieves a booking by its ID with full details.
        /// </summary>
        public async Task<ApiResponse<BookingResponseDto>> GetBookingByIdAsync(int id, CancellationToken cancellationToken = default)
        {
            _logger.LogInformation("Retrieving booking by ID: {BookingId}", id);
            var booking = await _context.Bookings
                .Include(b => b.User)
                .Include(b => b.BookingSeats).ThenInclude(bs => bs.Seat).ThenInclude(s => s.SeatType)
                .Include(b => b.Showtime).ThenInclude(s => s.Movie)
                .Include(b => b.Showtime).ThenInclude(s => s.Hall).ThenInclude(h => h.Cinema)
                .Include(b => b.OrderCombos).ThenInclude(oc => oc.Combo)
                .Include(b => b.Promotion)
                .Include(b => b.Payments)
                .AsNoTracking()
                .FirstOrDefaultAsync(b => b.BookingId == id, cancellationToken);

            if (booking == null)
            {
                throw new NotFoundException($"Booking with ID {id} not found.");
            }

            var dto = _mapper.Map<BookingDto>(booking);
            if (booking.Payments != null && booking.Payments.Any())
            {
                var latestPayment = booking.Payments
                    .OrderByDescending(p => p.PaymentDate)
                    .FirstOrDefault(p => p.PaymentStatus == CinemaBooking.API.Models.Enums.PaymentStatus.Completed.ToString() 
                                      || p.PaymentStatus == "Success" 
                                      || p.PaymentStatus == "Paid")
                    ?? booking.Payments.OrderByDescending(p => p.PaymentDate).FirstOrDefault();

                if (latestPayment != null)
                {
                    dto.PaymentMethod = latestPayment.PaymentMethod;
                    dto.PaymentDate = latestPayment.PaymentDate;
                    var tx = await _context.PaymentTransactions
                        .AsNoTracking()
                        .Where(pt => pt.PaymentId == latestPayment.PaymentId)
                        .OrderByDescending(pt => pt.CreatedAt)
                        .FirstOrDefaultAsync(cancellationToken);
                    dto.TransactionId = tx?.TransactionReference;
                }
            }
            return ApiResponse.Success(MapToResponseDto(dto, booking.QRCodeUrl));
        }

        /// <summary>
        /// Retrieves all bookings belonging to a specific user.
        /// </summary>
        public async Task<ApiResponse<IEnumerable<BookingResponseDto>>> GetUserBookingsAsync(int userId, CancellationToken cancellationToken = default)
        {
            _logger.LogInformation("Retrieving bookings for User ID: {UserId}", userId);
            var bookings = await _context.Bookings
                .Include(b => b.BookingSeats).ThenInclude(bs => bs.Seat)
                .Include(b => b.Showtime).ThenInclude(s => s.Movie)
                .Include(b => b.Showtime).ThenInclude(s => s.Hall).ThenInclude(h => h.Cinema)
                .Where(b => b.UserId == userId)
                .OrderByDescending(b => b.CreatedAt)
                .AsNoTracking()
                .ToListAsync(cancellationToken);

            var mappedList = bookings.Select(b => {
                var dto = _mapper.Map<BookingDto>(b);
                return MapToResponseDto(dto, b.QRCodeUrl, generateQrIfMissing: false);
            }).ToList();

            return ApiResponse.Success<IEnumerable<BookingResponseDto>>(mappedList);
        }

        /// <summary>
        /// Retrieves all bookings in the system (Admin only).
        /// </summary>
        public async Task<ApiResponse<IEnumerable<BookingResponseDto>>> GetAllBookingsAsync(CancellationToken cancellationToken = default)
        {
            _logger.LogInformation("Retrieving all bookings for Admin");
            var bookings = await _context.Bookings
                .Include(b => b.User)
                .Include(b => b.BookingSeats).ThenInclude(bs => bs.Seat)
                .Include(b => b.Showtime).ThenInclude(s => s.Movie)
                .Include(b => b.Showtime).ThenInclude(s => s.Hall).ThenInclude(h => h.Cinema)
                .OrderByDescending(b => b.CreatedAt)
                .AsNoTracking()
                .ToListAsync(cancellationToken);

            var mappedList = bookings.Select(b => {
                var dto = _mapper.Map<BookingDto>(b);
                return MapToResponseDto(dto, b.QRCodeUrl, generateQrIfMissing: false);
            }).ToList();

            return ApiResponse.Success<IEnumerable<BookingResponseDto>>(mappedList);
        }


        /// <summary>
        /// Creates a new pending booking with concurrency seat reservation checks.
        /// Uses Serializable transaction level and double-check database validation to prevent race conditions.
        /// </summary>
        public async Task<ApiResponse<BookingResponseDto>> CreateBookingAsync(int userId, BookingCreateDto createDto, CancellationToken cancellationToken = default)
        {
            _logger.LogInformation("Attempting to create booking for User ID {UserId} on Showtime ID {ShowtimeId}", userId, createDto?.ShowtimeId);

            if (userId <= 0)
            {
                return ApiResponse.Fail<BookingResponseDto>("Tài khoản người dùng không hợp lệ.", "INVALID_USER");
            }

            if (createDto == null || createDto.ShowtimeId <= 0 || createDto.SeatIds == null || !createDto.SeatIds.Any())
            {
                throw new ValidationException("Dữ liệu đặt vé không hợp lệ.");
            }

            if (createDto.SeatIds.Distinct().Count() != createDto.SeatIds.Count)
            {
                throw new ValidationException("Danh sách ghế không được trùng lặp.");
            }

            var maxTickets = _configuration.GetValue<int>("SeatHoldPolicy:MaxSeatsPerBooking",
                _configuration.GetValue<int>("BookingSettings:MaxTicketsPerOrder", 8));
            if (createDto.SeatIds.Count > maxTickets)
            {
                throw new ValidationException($"Số lượng ghế vượt quá giới hạn tối đa ({maxTickets} ghế/đơn).");
            }

            // 1. Anti Seat Holding Abuse Policy Validation (Pre-lock check)
            var policyValidation = await _seatHoldPolicyService.ValidateHoldRequestAsync(userId, createDto.ShowtimeId, createDto.SeatIds, cancellationToken);
            if (!policyValidation.IsAllowed)
            {
                throw new SeatHoldPolicyException(
                    policyValidation.ErrorCode ?? "SEAT_HOLD_REJECTED",
                    policyValidation.Message ?? "Yêu cầu giữ ghế bị từ chối theo chính sách của hệ thống.",
                    policyValidation.RestrictedUntil,
                    policyValidation.RetryAfterSeconds,
                    policyValidation.ActiveBookingId,
                    policyValidation.ActiveBookingCode);
            }

            // 2. Validate Showtime exists and is active
            var showtime = await _context.Showtimes
                .Include(s => s.Price)
                .Include(s => s.Hall).ThenInclude(h => h.Cinema)
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.ShowtimeId == createDto.ShowtimeId, cancellationToken);

            if (showtime == null)
            {
                throw new NotFoundException($"Suất chiếu {createDto.ShowtimeId} không tồn tại.");
            }

            if (showtime.StartTime <= DateTime.UtcNow)
            {
                throw new BusinessException("Không thể đặt vé cho suất chiếu đã bắt đầu hoặc đã qua.");
            }

            // 3. Load seats metadata and verify hall ownership before holding
            var seats = await _context.Seats
                .Include(s => s.SeatType)
                .Where(s => createDto.SeatIds.Contains(s.SeatId))
                .ToListAsync(cancellationToken);

            if (seats.Count != createDto.SeatIds.Count)
            {
                throw new ValidationException("Một hoặc nhiều mã ghế chọn không hợp lệ.");
            }

            if (seats.Any(s => s.HallId != showtime.HallId))
            {
                throw new ValidationException("Ghế đã chọn không thuộc phòng chiếu của suất chiếu này.");
            }

            // Anti-duplicate Pending Booking check: if user already has an active pending booking for the same seats, return it idempotently
            var existingPendingBooking = await _context.Bookings
                .Include(b => b.BookingSeats)
                .Include(b => b.User)
                .Include(b => b.Showtime).ThenInclude(s => s.Movie)
                .Include(b => b.Showtime).ThenInclude(s => s.Hall).ThenInclude(h => h.Cinema)
                .Where(b => b.UserId == userId 
                         && b.ShowtimeId == createDto.ShowtimeId 
                         && b.BookingStatus == BookingStatus.Pending.ToString() 
                         && (b.ExpiresAt == null || b.ExpiresAt > DateTime.UtcNow))
                .FirstOrDefaultAsync(cancellationToken);

            if (existingPendingBooking != null)
            {
                var existingSeatIds = existingPendingBooking.BookingSeats.Select(bs => bs.SeatId).OrderBy(id => id).ToList();
                var requestedSeatIds = createDto.SeatIds.OrderBy(id => id).ToList();
                if (existingSeatIds.SequenceEqual(requestedSeatIds))
                {
                    _logger.LogInformation("Returning existing active Pending Booking {BookingId} for User {UserId}", existingPendingBooking.BookingId, userId);
                    var existingDto = _mapper.Map<BookingDto>(existingPendingBooking);
                    var existingResponse = MapToResponseDto(existingDto, null);
                    existingResponse.PaymentUrl = $"/api/payments/retry?bookingId={existingPendingBooking.BookingId}&gateway=VietQR";
                    var remainingSecs = (int)Math.Max(0, (existingPendingBooking.ExpiresAt.GetValueOrDefault(DateTime.UtcNow.AddMinutes(10)) - DateTime.UtcNow).TotalSeconds);
                    return ApiResponse.Success(existingResponse, $"Đang có đơn đặt vé chờ thanh toán. Còn lại {remainingSecs} giây.");
                }
                else
                {
                    _logger.LogInformation("User {UserId} changed seat selection from [{OldSeats}] to [{NewSeats}]. Canceling old Pending Booking {BookingId}.",
                        userId, string.Join(",", existingSeatIds), string.Join(",", requestedSeatIds), existingPendingBooking.BookingId);

                    existingPendingBooking.BookingStatus = BookingStatus.Cancelled.ToString();
                    _context.Bookings.Update(existingPendingBooking);
                    await _context.SaveChangesAsync(cancellationToken);

                    var removedSeatIds = existingSeatIds.Except(requestedSeatIds).ToList();
                    if (removedSeatIds.Any())
                    {
                        await _seatLockService.UnlockBookingSeatsAsync(existingPendingBooking.BookingId, createDto.ShowtimeId, removedSeatIds, cancellationToken);
                    }
                    var keptSeatIds = existingSeatIds.Intersect(requestedSeatIds).ToList();
                    if (keptSeatIds.Any())
                    {
                        await _seatLockService.RevertBookingSeatsToHoldAsync(existingPendingBooking.BookingId, createDto.ShowtimeId, keptSeatIds, userId.ToString(), createDto.SessionId ?? string.Empty, cancellationToken);
                    }
                }
            }

            var holdDuration = _configuration.GetValue<int>("SeatHoldPolicy:HoldDurationMinutes", 10);

            var cacheLockAcquired = await _seatLockService.LockMultipleSeatsAsync(
                createDto.ShowtimeId, 
                createDto.SeatIds, 
                userId.ToString(), 
                createDto.SessionId ?? string.Empty,
                minutes: holdDuration,
                cancellationToken
            );

            if (cacheLockAcquired == null || !cacheLockAcquired.Success)
            {
                throw new BusinessException("Một hoặc nhiều ghế bạn chọn đã bị khóa bởi người dùng khác hoặc đã hết hạn giữ chỗ.");
            }

            var lockExpiresAt = cacheLockAcquired.ExpiredAt ?? DateTime.UtcNow.AddMinutes(holdDuration);
            if (lockExpiresAt <= DateTime.UtcNow)
            {
                throw new BusinessException("Thời gian giữ ghế đã hết hạn. Vui lòng chọn lại ghế.");
            }

            // 4. Database Transaction for safe serialization checks to prevent double-booking
            using var transaction = await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            Booking? booking = null;
            bool isCommitted = false;
            try
            {
                // Double check hold policy inside Serializable transaction to prevent race conditions and multi-tab attempts
                var txPolicyCheck = await _seatHoldPolicyService.ValidateHoldRequestAsync(userId, createDto.ShowtimeId, createDto.SeatIds, cancellationToken);
                if (!txPolicyCheck.IsAllowed)
                {
                    throw new SeatHoldPolicyException(
                        txPolicyCheck.ErrorCode ?? "SEAT_HOLD_REJECTED",
                        txPolicyCheck.Message ?? "Yêu cầu giữ ghế bị từ chối theo chính sách của hệ thống.",
                        txPolicyCheck.RestrictedUntil,
                        txPolicyCheck.RetryAfterSeconds,
                        txPolicyCheck.ActiveBookingId,
                        txPolicyCheck.ActiveBookingCode);
                }

                // Double-check seat availability in database
                var seatAvailability = await ValidateSeatsAsync(createDto.ShowtimeId, createDto.SeatIds, userId.ToString(), cancellationToken);
                if (!seatAvailability.IsSuccess)
                {
                    throw new BusinessException(seatAvailability.Message);
                }

                // Calculate amounts
                var totalCalculation = await CalculateTotalAmountAsync(createDto.ShowtimeId, createDto.SeatIds, createDto.PromoCode, cancellationToken);
                if (!totalCalculation.IsSuccess)
                {
                    throw new BusinessException(totalCalculation.Message);
                }

                // Calculate subtotal for discount checks using PricingEngine
                decimal subtotal = 0;
                var bookingSeatsList = new List<BookingSeat>();
                var pricingService = _serviceProvider.GetService(typeof(IPricingService)) as IPricingService;

                foreach (var seat in seats)
                {
                    decimal seatPrice = 0;
                    string seatTypeName = seat.SeatType?.TypeName ?? "STANDARD";
                    if (pricingService != null)
                    {
                        var computeReq = new PricingComputeRequestDto
                        {
                            SeatType = seatTypeName,
                            HallId = showtime.HallId,
                            MovieId = showtime.MovieId,
                            ShowtimeId = showtime.ShowtimeId
                        };
                        var computeRes = await pricingService.ComputePriceAsync(computeReq, cancellationToken);
                        if (computeRes != null && computeRes.IsSuccess)
                        {
                            seatPrice = computeRes.Data.FinalPrice;
                        }
                    }

                    if (seatPrice == 0) // Fallback
                    {
                        seatPrice = showtime.Price?.Value ?? 80000m;
                    }

                    // Đối với ghế đôi: Giá Pricing Engine là trọn gói cho cả cặp ghế đôi.
                    // Chia 2 cho từng vị trí ghế vật lý để tổng tiền cả cặp đúng bằng giá ghế đôi.
                    if (PricingService.IsCoupleSeat(seatTypeName))
                    {
                        seatPrice = seatPrice / 2m;
                    }

                    subtotal += seatPrice;

                    bookingSeatsList.Add(new BookingSeat
                    {
                        SeatId = seat.SeatId,
                        UnitPrice = seatPrice
                    });
                }

                decimal serviceFee = 0m;
                decimal discountAmount = Math.Max(0, (subtotal + serviceFee) - totalCalculation.Data);

                // Check and validate Loyalty Points redemption if requested
                int? pointsRedeemed = null;
                decimal? pointsDiscountAmount = null;
                decimal finalTotalAmount = totalCalculation.Data;

                if (createDto.PointsToRedeem.HasValue && createDto.PointsToRedeem.Value > 0)
                {
                    var loyaltyService = _serviceProvider.GetRequiredService<ILoyaltyService>();
                    var validateResult = await loyaltyService.ValidateRedeemPointsAsync(userId, new LoyaltyRedeemValidateRequestDto
                    {
                        ShowtimeId = createDto.ShowtimeId,
                        SeatIds = createDto.SeatIds,
                        PointsToRedeem = createDto.PointsToRedeem.Value
                    }, cancellationToken);

                    if (!validateResult.IsSuccess || !validateResult.Data.IsValid)
                    {
                        throw new BusinessException(validateResult.Data?.Message ?? "Yêu cầu đổi điểm thành viên không hợp lệ.");
                    }

                    pointsRedeemed = createDto.PointsToRedeem.Value;
                    pointsDiscountAmount = validateResult.Data.DiscountAmount;
                    finalTotalAmount = validateResult.Data.FinalTotalAmount;
                }

                // Check and validate Promotion if requested
                Promotion? promotion = null;
                if (!string.IsNullOrEmpty(createDto.PromoCode))
                {
                    promotion = await _context.Promotions
                        .FirstOrDefaultAsync(p => p.PromoCode == createDto.PromoCode && p.IsActive && !p.IsDeleted, cancellationToken);

                    if (promotion != null)
                    {
                        if (!promotion.AllowZeroPayment && finalTotalAmount <= 0)
                        {
                            throw new BusinessException("Mã giảm giá này không hỗ trợ thanh toán 0đ.");
                        }

                        if (promotion.MinimumPayableAmount.HasValue && finalTotalAmount < promotion.MinimumPayableAmount.Value)
                        {
                            throw new BusinessException($"Số tiền thanh toán sau giảm ({finalTotalAmount:N0}đ) chưa đạt mức tối thiểu {promotion.MinimumPayableAmount.Value:N0}đ.");
                        }
                    }
                }

                // Generate booking code
                var bookingCodeResponse = await GenerateBookingCodeAsync(cancellationToken);
                var bookingCode = bookingCodeResponse.Data;

                booking = new Booking
                {
                    BookingCode = bookingCode,
                    UserId = userId,
                    ShowtimeId = createDto.ShowtimeId,
                    TotalAmount = finalTotalAmount,
                    ServiceFee = serviceFee,
                    DiscountAmount = discountAmount,
                    PromotionId = promotion?.PromotionId,
                    PointsRedeemed = pointsRedeemed,
                    PointsDiscountAmount = pointsDiscountAmount,
                    BookingStatus = BookingStatus.Pending.ToString(),
                    CreatedAt = DateTime.UtcNow,
                    ExpiresAt = lockExpiresAt,
                    BookingSeats = bookingSeatsList
                };

                await _context.Bookings.AddAsync(booking, cancellationToken);
                
                // Save Booking first to generate the database-assigned BookingId identity value
                await _context.SaveChangesAsync(cancellationToken);

                // Transition seats from temporary selection to confirmed pending booking
                var transitionResult = await _seatLockService.TransitionSeatsToBookingAsync(
                    createDto.ShowtimeId,
                    createDto.SeatIds,
                    userId.ToString(),
                    createDto.SessionId ?? string.Empty,
                    booking.BookingId,
                    cancellationToken
                );

                if (transitionResult == null || !transitionResult.Success)
                {
                    throw new BusinessException(transitionResult?.Message ?? "Không thể chuyển trạng thái ghế sang đơn đặt vé chờ thanh toán.");
                }

                // Record seat hold attempt for anti-abuse tracking
                await _seatHoldPolicyService.RecordHoldCreatedAsync(
                    userId,
                    booking.BookingId,
                    createDto.ShowtimeId,
                    createDto.SeatIds,
                    booking.CreatedAt,
                    booking.ExpiresAt.Value,
                    cancellationToken);

                // Deduct points from user balance in DB if points were redeemed
                if (pointsRedeemed.HasValue && pointsRedeemed.Value > 0)
                {
                    var loyaltyService = _serviceProvider.GetRequiredService<ILoyaltyService>();
                    await loyaltyService.RedeemPointsForBookingAsync(userId, booking.BookingId, pointsRedeemed.Value, cancellationToken);
                }
                
                // If promo applied, link it
                if (promotion != null)
                {
                    var bookingPromo = new BookingPromotion
                    {
                        BookingId = booking.BookingId,
                        PromotionId = promotion.PromotionId
                    };
                    await _context.BookingPromotions.AddAsync(bookingPromo, cancellationToken);
                }

                // Add Pending payment record using the generated BookingId
                var payment = new Payment
                {
                    BookingId = booking.BookingId,
                    Amount = booking.TotalAmount,
                    PaymentMethod = PaymentMethod.VietQR.ToString(),
                    PaymentStatus = PaymentStatus.Pending.ToString(),
                    PaymentDate = DateTime.UtcNow
                };
                await _context.Payments.AddAsync(payment, cancellationToken);
                
                // Save associated promotion links and payment records
                await _context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                isCommitted = true;
                
                _logger.LogInformation("Booking created successfully. Code: {BookingCode}, ID: {BookingId}", bookingCode, booking.BookingId);

                // Broadcast SeatSelected realtime events via optimized SignalR helper (non-blocking post-commit)
                try
                {
                    await BroadcastSeatLockedAsync(createDto.ShowtimeId, createDto.SeatIds, userId.ToString());
                }
                catch (Exception bEx)
                {
                    _logger.LogWarning(bEx, "Failed to broadcast SeatLocked event for Showtime {ShowtimeId}", createDto.ShowtimeId);
                }

                // Resolve Payment URL dynamically if available
                var paymentService = _serviceProvider.GetService(typeof(IPaymentService)) as IPaymentService;
                string? paymentUrl = null;
                if (paymentService != null)
                {
                    try
                    {
                        paymentUrl = await paymentService.CreateVietQRPaymentUrlAsync(booking.BookingId);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to dynamically resolve VietQR payment URL.");
                    }
                }

                if (string.IsNullOrEmpty(paymentUrl))
                {
                    paymentUrl = $"/api/payments/retry?bookingId={booking.BookingId}&gateway=VietQR";
                }

                // Fetch final details
                Booking? savedBooking = null;
                try
                {
                    savedBooking = await _context.Bookings
                        .Include(b => b.User)
                        .Include(b => b.BookingSeats).ThenInclude(bs => bs.Seat).ThenInclude(s => s.SeatType)
                        .Include(b => b.Showtime).ThenInclude(s => s.Movie)
                        .Include(b => b.Showtime).ThenInclude(s => s.Hall).ThenInclude(h => h.Cinema)
                        .FirstOrDefaultAsync(b => b.BookingId == booking.BookingId, cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to fetch saved booking details for Booking {BookingId}", booking.BookingId);
                }

                var finalDto = _mapper.Map<BookingDto>(savedBooking ?? booking);
                var response = MapToResponseDto(finalDto, null);
                response.PaymentUrl = paymentUrl;

                return ApiResponse.Success(response, $"Đặt vé tạm thời thành công. Vui lòng thanh toán trong vòng {holdDuration} phút.");
            }
            catch (Exception ex)
            {
                if (isCommitted)
                {
                    _logger.LogError(ex, "Post-commit error in CreateBookingAsync for Booking ID: {BookingId}. Skipping rollback and seat unlock because transaction already committed.", booking?.BookingId);
                    var fallbackDto = _mapper.Map<BookingDto>(booking);
                    var fallbackResponse = MapToResponseDto(fallbackDto, null);
                    fallbackResponse.PaymentUrl = $"/api/payments/retry?bookingId={booking?.BookingId}&gateway=VietQR";
                    return ApiResponse.Success(fallbackResponse, $"Đặt vé tạm thời thành công. Vui lòng thanh toán trong vòng {holdDuration} phút.");
                }

                if (_context.Database.CurrentTransaction != null)
                {
                    try { await transaction.RollbackAsync(cancellationToken); } catch { /* ignore rollback failure */ }
                }

                if (booking != null)
                {
                    if (_context.Database.ProviderName?.Contains("InMemory", StringComparison.OrdinalIgnoreCase) == true)
                    {
                        try
                        {
                            _context.Bookings.Remove(booking);
                            await _context.SaveChangesAsync(CancellationToken.None);
                        }
                        catch { /* ignore cleanup error */ }
                    }
                    else
                    {
                        try { _context.Entry(booking).State = EntityState.Detached; } catch { }
                    }
                }

                // Compensation: safely clean up only seat locks belonging to this user/session
                try
                {
                    await _seatLockService.UnlockMultipleSeatsAsync(
                        createDto.ShowtimeId,
                        createDto.SeatIds,
                        userId.ToString(),
                        createDto.SessionId ?? string.Empty,
                        force: false,
                        cancellationToken: cancellationToken
                    );
                }
                catch (Exception compEx)
                {
                    _logger.LogWarning(compEx, "Compensation: failed to unlock seats after booking creation error for Showtime {ShowtimeId}", createDto.ShowtimeId);
                }

                _logger.LogError(ex, "Error occurred during booking creation. Rolled back transaction and compensated seat locks.");
                throw;
            }
        }

        /// <summary>
        /// Backward compatible confirmation endpoint. Calls ConfirmPaymentAsync internally with authorization checks.
        /// </summary>
        public async Task<ApiResponse<BookingResponseDto>> ConfirmBookingAsync(
            BookingConfirmDto confirmDto, 
            int? requestingUserId = null, 
            bool isAdminOrStaff = false, 
            CancellationToken cancellationToken = default)
        {
            return await ConfirmPaymentAsync(confirmDto.BookingId, confirmDto.PaymentMethod, requestingUserId, isAdminOrStaff, cancellationToken);
        }

        /// <summary>
        /// Cancels a booking, releases database holds, and releases cache locks.
        /// </summary>
        public async Task<ApiResponse<bool>> CancelBookingAsync(int bookingId, int? requestingUserId = null, string? reason = null, CancellationToken cancellationToken = default)
        {
            _logger.LogInformation("Cancelling Booking ID: {BookingId} requested by User: {UserId}, Reason: {Reason}", bookingId, requestingUserId, reason ?? "None");
            _context.ChangeTracker.Clear();
            using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            bool isCommitted = false;
            try
            {
                var booking = await _context.Bookings
                    .Include(b => b.BookingSeats)
                    .FirstOrDefaultAsync(b => b.BookingId == bookingId, cancellationToken);

                if (booking == null)
                {
                    throw new NotFoundException($"Booking with ID {bookingId} not found.");
                }

                // Verify ownership if requestingUserId is provided
                if (requestingUserId.HasValue && booking.UserId != requestingUserId.Value)
                {
                    return ApiResponse.Fail<bool>("Bạn không có quyền hủy đơn đặt vé này.", "FORBIDDEN");
                }

                // Idempotency: if already Cancelled or Expired, return success safely
                if (booking.BookingStatus == BookingStatus.Cancelled.ToString())
                {
                    return ApiResponse.Success(true, "Vé đã ở trạng thái hủy trước đó.");
                }

                if (booking.BookingStatus == BookingStatus.Expired.ToString())
                {
                    return ApiResponse.Success(true, "Vé đã hết hạn và được giải phóng trước đó.");
                }

                // Disallow canceling Confirmed, Paid, or CheckedIn
                if (booking.BookingStatus == BookingStatus.Confirmed.ToString() || 
                    booking.BookingStatus == "Paid" || 
                    booking.BookingStatus == "CheckedIn")
                {
                    return ApiResponse.Fail<bool>("Không thể hủy vé đã được thanh toán hoặc xác nhận. Vui lòng liên hệ quầy vé để được hỗ trợ.", "INVALID_STATUS");
                }

                // Check payment status: reject if any successful payment exists
                var payments = await _context.Payments.Where(p => p.BookingId == bookingId).ToListAsync(cancellationToken);
                var hasSuccessfulPayment = payments.Any(p => p.PaymentStatus == PaymentStatus.Success.ToString() || p.PaymentStatus == "Paid");
                if (hasSuccessfulPayment)
                {
                    return ApiResponse.Fail<bool>("Đơn hàng đã có giao dịch thanh toán thành công, không thể tự hủy.", "ALREADY_PAID");
                }

                var now = DateTime.UtcNow;
                bool isTimeout = string.Equals(reason, "TIMEOUT", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(reason, "EXPIRED", StringComparison.OrdinalIgnoreCase) ||
                                 (booking.ExpiresAt.HasValue && booking.ExpiresAt.Value <= now.AddSeconds(5));

                if (isTimeout)
                {
                    booking.BookingStatus = BookingStatus.Expired.ToString();
                    _context.Bookings.Update(booking);

                    // Refund points redeemed for this booking if any, and cancel pending earn transactions
                    var loyaltyService = _serviceProvider.GetRequiredService<ILoyaltyService>();
                    await loyaltyService.RefundRedeemedPointsAsync(booking.BookingId, cancellationToken);

                    // Cancel payments as well
                    foreach (var payment in payments)
                    {
                        payment.PaymentStatus = PaymentStatus.Cancelled.ToString();
                        _context.Payments.Update(payment);
                    }

                    // Record expired hold in SeatHoldPolicyService
                    await _seatHoldPolicyService.RecordHoldExpiredAsync(bookingId, cancellationToken);
                }
                else
                {
                    booking.BookingStatus = BookingStatus.Cancelled.ToString();
                    _context.Bookings.Update(booking);

                    // Refund points redeemed for this booking if any, and cancel pending earn transactions
                    var loyaltyService = _serviceProvider.GetRequiredService<ILoyaltyService>();
                    await loyaltyService.RefundRedeemedPointsAsync(booking.BookingId, cancellationToken);

                    // Cancel payments as well
                    foreach (var payment in payments)
                    {
                        payment.PaymentStatus = PaymentStatus.Cancelled.ToString();
                        _context.Payments.Update(payment);
                    }

                    // Record cancellation in SeatHoldPolicyService
                    await _seatHoldPolicyService.RecordHoldCancelledAsync(bookingId, cancellationToken);
                }

                await _context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                isCommitted = true;

                // Unlock seats and notify SignalR clients via UnlockBookingSeatsAsync (defensive post-commit)
                try
                {
                    var seatIds = booking.BookingSeats.Select(bs => bs.SeatId).ToList();
                    var unlockResult = await _seatLockService.UnlockBookingSeatsAsync(booking.BookingId, booking.ShowtimeId, seatIds, cancellationToken);
                    if (!unlockResult.Success)
                    {
                        _logger.LogWarning("CancelBooking: Seat lock release returned partial or mismatch for Booking ID {BookingId}. Failed seats: [{Failed}]",
                            booking.BookingId, string.Join(",", unlockResult.FailedSeats));
                    }

                    // If hold expired/timeout, lock seats in cooldown (quarantine) for SameSeatCooldownMinutes so they display as locked
                    var cooldownMinutes = _configuration.GetValue<int>("SeatHoldPolicy:SameSeatCooldownMinutes", 5);
                    if (isTimeout && cooldownMinutes > 0)
                    {
                        await _seatLockService.LockMultipleSeatsAsync(
                            booking.ShowtimeId,
                            seatIds,
                            booking.UserId.ToString(),
                            "cooldown",
                            minutes: cooldownMinutes,
                            cancellationToken
                        );
                    }
                }
                catch (Exception unlockEx)
                {
                    _logger.LogWarning(unlockEx, "CancelBooking: Error unlocking seats for Booking ID {BookingId}", booking.BookingId);
                }

                return ApiResponse.Success(true, "Hủy đặt vé thành công.");
            }
            catch (DbUpdateConcurrencyException)
            {
                if (!isCommitted && _context.Database.CurrentTransaction != null)
                {
                    try { await transaction.RollbackAsync(cancellationToken); } catch { }
                }
                _logger.LogWarning("Concurrency conflict detected while cancelling Booking ID {BookingId}. Checking if it's already cancelled or expired.", bookingId);

                _context.ChangeTracker.Clear();
                var booking = await _context.Bookings.FirstOrDefaultAsync(b => b.BookingId == bookingId, cancellationToken);
                if (booking != null && (booking.BookingStatus == BookingStatus.Cancelled.ToString() || booking.BookingStatus == BookingStatus.Expired.ToString()))
                {
                    return ApiResponse.Success(true, "Vé đã được hủy hoặc hết hạn bởi một tiến trình song song.");
                }
                throw;
            }
            catch (Exception ex)
            {
                if (!isCommitted && _context.Database.CurrentTransaction != null)
                {
                    try { await transaction.RollbackAsync(cancellationToken); } catch { }
                }
                if (isCommitted)
                {
                    _logger.LogError(ex, "Post-commit error in CancelBookingAsync for Booking ID {BookingId}. Cancellation already committed.", bookingId);
                    return ApiResponse.Success(true, "Hủy đặt vé thành công.");
                }
                _logger.LogError(ex, "Error occurred during cancellation of Booking ID {BookingId}", bookingId);
                throw;
            }
        }

        /// <summary>
        /// Reverts a Pending booking back to temporary hold so that user can re-select or modify seats without blocking.
        /// Marks the booking as Cancelled in the database and reverts the seat locks in Redis/cache to TemporarySelection.
        /// </summary>
        public async Task<ApiResponse<bool>> RevertBookingToHoldAsync(int bookingId, string? sessionId, int? requestingUserId = null, CancellationToken cancellationToken = default)
        {
            _logger.LogInformation("Reverting Booking ID: {BookingId} to temporary hold. Requested by User: {UserId}, Session: {SessionId}",
                bookingId, requestingUserId, sessionId);

            var booking = await _context.Bookings
                .Include(b => b.BookingSeats)
                .FirstOrDefaultAsync(b => b.BookingId == bookingId, cancellationToken);

            if (booking == null)
            {
                return ApiResponse.Fail<bool>("Không tìm thấy đơn đặt vé.", "NOT_FOUND");
            }

            if (requestingUserId.HasValue && booking.UserId != requestingUserId.Value)
            {
                return ApiResponse.Fail<bool>("Bạn không có quyền thao tác trên đơn đặt vé này.", "FORBIDDEN");
            }

            if (booking.BookingStatus != BookingStatus.Pending.ToString())
            {
                if (booking.BookingStatus == BookingStatus.Cancelled.ToString())
                {
                    return ApiResponse.Success(true, "Đơn đặt vé đã ở trạng thái hủy trước đó.");
                }
                return ApiResponse.Fail<bool>("Chỉ có thể quay lại chọn ghế khi đơn hàng đang chờ thanh toán.", "INVALID_STATUS");
            }

            // Mark booking as Cancelled
            booking.BookingStatus = BookingStatus.Cancelled.ToString();
            _context.Bookings.Update(booking);

            var payments = await _context.Payments.Where(p => p.BookingId == bookingId).ToListAsync(cancellationToken);
            foreach (var payment in payments)
            {
                if (payment.PaymentStatus != PaymentStatus.Success.ToString() && payment.PaymentStatus != "Paid")
                {
                    payment.PaymentStatus = PaymentStatus.Cancelled.ToString();
                    _context.Payments.Update(payment);
                }
            }

            var loyaltyService = _serviceProvider.GetRequiredService<ILoyaltyService>();
            await loyaltyService.RefundRedeemedPointsAsync(booking.BookingId, cancellationToken);

            await _context.SaveChangesAsync(cancellationToken);

            try
            {
                var seatIds = booking.BookingSeats.Select(bs => bs.SeatId).ToList();
                var effectiveSessionId = !string.IsNullOrEmpty(sessionId) ? sessionId : booking.UserId.ToString();
                var revertResult = await _seatLockService.RevertBookingSeatsToHoldAsync(
                    booking.BookingId,
                    booking.ShowtimeId,
                    seatIds,
                    booking.UserId.ToString(),
                    effectiveSessionId,
                    cancellationToken
                );

                if (!revertResult.Success)
                {
                    _logger.LogWarning("RevertBookingToHold: Seat lock revert returned warning for Booking ID {BookingId}. Message: {Msg}",
                        booking.BookingId, revertResult.Message);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "RevertBookingToHold: Error reverting seat locks for Booking ID {BookingId}", booking.BookingId);
            }

            return ApiResponse.Success(true, "Quay lại chọn ghế thành công.");
        }

        /// <summary>
        /// Releases all expired pending bookings that exceeded the 10-minute hold threshold.
        /// </summary>
        public async Task ReleaseExpiredBookingsAsync(CancellationToken cancellationToken = default)
        {
            var holdDuration = _configuration.GetValue<int>("SeatHoldPolicy:HoldDurationMinutes", 10);
            var threshold = DateTime.UtcNow.AddMinutes(-holdDuration);
            var now = DateTime.UtcNow;
            _logger.LogInformation("Scanning for expired pending bookings created before {Threshold} or expired before {Now}", threshold, now);

            // Fetch candidate expired booking IDs with AsNoTracking to avoid ChangeTracker caching issues
            var candidateIds = await _context.Bookings
                .AsNoTracking()
                .Where(b => b.BookingStatus == BookingStatus.Pending.ToString() &&
                            (b.ExpiresAt != null ? b.ExpiresAt <= now : b.CreatedAt < threshold))
                .Select(b => b.BookingId)
                .ToListAsync(cancellationToken);

            if (!candidateIds.Any()) return;

            foreach (var candidateId in candidateIds)
            {
                _context.ChangeTracker.Clear();
                using var tx = await _context.Database.BeginTransactionAsync(cancellationToken);
                try
                {
                    var booking = await _context.Bookings
                        .Include(b => b.BookingSeats)
                        .FirstOrDefaultAsync(b => b.BookingId == candidateId, cancellationToken);

                    // Strictly check status is still Pending (prevent expiring Confirmed, Paid, CheckedIn, Cancelled)
                    if (booking == null || booking.BookingStatus != BookingStatus.Pending.ToString())
                    {
                        await tx.RollbackAsync(cancellationToken);
                        continue;
                    }

                    // Check if any payment was completed concurrently
                    var hasPaidPayment = await _context.Payments
                        .AnyAsync(p => p.BookingId == candidateId && (p.PaymentStatus == "Paid" || p.PaymentStatus == PaymentStatus.Success.ToString()), cancellationToken);
                    if (hasPaidPayment)
                    {
                        _logger.LogWarning("ReleaseExpiredBookings: Skipping Booking ID {BookingId} because a successful payment was found.", candidateId);
                        await tx.RollbackAsync(cancellationToken);
                        continue;
                    }

                    // Verify it is still actually expired
                    var isStillExpired = booking.ExpiresAt != null 
                        ? booking.ExpiresAt <= DateTime.UtcNow 
                        : booking.CreatedAt < DateTime.UtcNow.AddMinutes(-holdDuration);
                    if (!isStillExpired)
                    {
                        await tx.RollbackAsync(cancellationToken);
                        continue;
                    }

                    _logger.LogInformation("Expiring Booking Code {BookingCode} (ID: {BookingId})", booking.BookingCode, booking.BookingId);
                    booking.BookingStatus = BookingStatus.Expired.ToString();
                    _context.Bookings.Update(booking);

                    // Cancel pending payments
                    var payments = await _context.Payments.Where(p => p.BookingId == booking.BookingId).ToListAsync(cancellationToken);
                    foreach (var p in payments)
                    {
                        p.PaymentStatus = PaymentStatus.Cancelled.ToString();
                        _context.Payments.Update(p);
                    }

                    // Cancel payment transactions
                    var txs = await _context.PaymentTransactions
                        .Where(t => payments.Select(p => p.PaymentId).Contains(t.PaymentId))
                        .ToListAsync(cancellationToken);
                    foreach (var t in txs)
                    {
                        t.Status = "Expired";
                        _context.PaymentTransactions.Update(t);
                    }

                    // Record violation in Anti Seat Holding Abuse engine
                    await _seatHoldPolicyService.RecordHoldExpiredAsync(booking.BookingId, cancellationToken);

                    // Refund points redeemed for expired booking
                    var loyaltyService = _serviceProvider.GetRequiredService<ILoyaltyService>();
                    await loyaltyService.RefundRedeemedPointsAsync(booking.BookingId, cancellationToken);

                    await _context.SaveChangesAsync(cancellationToken);
                    await tx.CommitAsync(cancellationToken);

                    // Only after successful SQL commit, release cache locks and notify SignalR clients
                    try
                    {
                        var seatIds = booking.BookingSeats.Select(bs => bs.SeatId).ToList();
                        var unlockResult = await _seatLockService.UnlockBookingSeatsAsync(booking.BookingId, booking.ShowtimeId, seatIds, cancellationToken);
                        if (!unlockResult.Success)
                        {
                            _logger.LogWarning("ReleaseExpiredBookings: Seat lock release returned partial or mismatch for expired Booking ID {BookingId}. Failed seats: [{Failed}]",
                                booking.BookingId, string.Join(",", unlockResult.FailedSeats));
                        }

                        // Hold seats in cooldown (quarantine) so they continue to display as locked on the seat map
                        var cooldownMinutes = _configuration.GetValue<int>("SeatHoldPolicy:SameSeatCooldownMinutes", 5);
                        if (cooldownMinutes > 0)
                        {
                            await _seatLockService.LockMultipleSeatsAsync(
                                booking.ShowtimeId,
                                seatIds,
                                booking.UserId.ToString(),
                                "cooldown",
                                minutes: cooldownMinutes,
                                cancellationToken
                            );
                        }
                    }
                    catch (Exception unlockEx)
                    {
                        _logger.LogWarning(unlockEx, "ReleaseExpiredBookings: Error unlocking seats for expired Booking ID {BookingId}", booking.BookingId);
                    }
                }
                catch (Exception ex)
                {
                    try { await tx.RollbackAsync(cancellationToken); } catch { }
                    _logger.LogError(ex, "Failed to expire pending booking ID {BookingId}", candidateId);
                }
            }
        }

        /// <summary>
        /// Wrapper mapping for background service calls.
        /// </summary>
        public async Task ExpirePendingBookingsAsync(CancellationToken cancellationToken = default)
        {
            await ReleaseExpiredBookingsAsync(cancellationToken);
            await ReleaseExpiredCooldownSeatsAsync(cancellationToken);
        }

        /// <summary>
        /// Sweeps and releases seats whose cooldown (quarantine) period has expired,
        /// broadcasting SeatsReleased via SignalR so frontend maps update to Available in real-time.
        /// </summary>
        public async Task ReleaseExpiredCooldownSeatsAsync(CancellationToken cancellationToken = default)
        {
            var cooldownMinutes = _configuration.GetValue<int>("SeatHoldPolicy:SameSeatCooldownMinutes", 5);
            if (cooldownMinutes <= 0) return;

            var now = DateTime.UtcNow;
            var cooldownThreshold = now.AddMinutes(-cooldownMinutes);

            var finishedCooldownAttempts = await _context.SeatHoldAttempts
                .Where(a => a.Status == "Expired" &&
                            a.ReleaseReason != "CooldownReleased" &&
                            a.ReleasedAt != null &&
                            a.ReleasedAt <= cooldownThreshold)
                .ToListAsync(cancellationToken);

            if (!finishedCooldownAttempts.Any()) return;

            _logger.LogInformation("Found {Count} seat hold attempts that finished their {Minutes}-minute cooldown. Releasing seats...", 
                finishedCooldownAttempts.Count, cooldownMinutes);

            foreach (var attempt in finishedCooldownAttempts)
            {
                var seatIds = ParseSeatIds(attempt.SeatIds);
                if (seatIds.Any())
                {
                    try
                    {
                        await _seatLockService.UnlockMultipleSeatsAsync(
                            attempt.ShowtimeId,
                            seatIds,
                            attempt.UserId.ToString(),
                            "cooldown",
                            force: true,
                            lockTokens: null,
                            cancellationToken
                        );
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to unlock cooldown seats in cache for attempt {AttemptId} on Showtime {ShowtimeId}", 
                            attempt.Id, attempt.ShowtimeId);
                    }

                    try
                    {
                        var groupName = $"Showtime_{attempt.ShowtimeId}";
                        var groupNameHyphen = $"showtime-{attempt.ShowtimeId}";
                        long releaseVersion = DateTime.UtcNow.Ticks;

                        await _hubContext.Clients.Group(groupName).SendAsync("SeatsReleased", new
                        {
                            showtimeId = attempt.ShowtimeId,
                            seatIds = seatIds,
                            userId = attempt.UserId.ToString(),
                            sessionId = "cooldown",
                            reason = "cooldown_expired",
                            lockVersion = releaseVersion
                        }, cancellationToken);

                        await _hubContext.Clients.Group(groupNameHyphen).SendAsync("SeatsReleased", new
                        {
                            showtimeId = attempt.ShowtimeId,
                            seatIds = seatIds,
                            userId = attempt.UserId.ToString(),
                            sessionId = "cooldown",
                            reason = "cooldown_expired",
                            lockVersion = releaseVersion
                        }, cancellationToken);

                        foreach (var sid in seatIds)
                        {
                            await _hubContext.Clients.Group(groupName).SendAsync("SeatReleased", attempt.ShowtimeId, sid);
                            await _hubContext.Clients.Group(groupNameHyphen).SendAsync("SeatReleased", attempt.ShowtimeId, sid);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to broadcast cooldown release via SignalR for showtime {ShowtimeId}", attempt.ShowtimeId);
                    }
                }

                attempt.ReleaseReason = "CooldownReleased";
                _context.SeatHoldAttempts.Update(attempt);
            }

            await _context.SaveChangesAsync(cancellationToken);
        }

        private static List<int> ParseSeatIds(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return new List<int>();
            return raw.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                      .Select(s => int.TryParse(s.Trim(), out var id) ? id : (int?)null)
                      .Where(id => id.HasValue)
                      .Select(id => id!.Value)
                      .ToList();
        }

        #endregion

        #region Booking Validation

        /// <summary>
        /// Validates seats database booking availability.
        /// </summary>
        public async Task<ApiResponse<bool>> ValidateSeatsAsync(int showtimeId, List<int> seatIds, string userId, CancellationToken cancellationToken = default)
        {
            if (seatIds == null || !seatIds.Any())
            {
                return ApiResponse.Fail<bool>("Danh sách vị trí ghế trống.");
            }

            // Lock hold threshold is 10 minutes
            var holdDuration = _configuration.GetValue<int>("SeatHoldPolicy:HoldDurationMinutes", 10);
            var holdThreshold = DateTime.UtcNow.AddMinutes(-holdDuration);
            var now = DateTime.UtcNow;

            var bookedSeatIds = await _context.BookingSeats
                .AsNoTracking()
                .Where(bs => bs.Booking.ShowtimeId == showtimeId &&
                             bs.Booking.BookingStatus != BookingStatus.Cancelled.ToString() &&
                             bs.Booking.BookingStatus != BookingStatus.Expired.ToString() &&
                             (bs.Booking.BookingStatus == BookingStatus.Confirmed.ToString() || 
                              bs.Booking.BookingStatus == "Paid" || 
                              bs.Booking.BookingStatus == "CheckedIn" || 
                              (bs.Booking.BookingStatus == BookingStatus.Pending.ToString() && 
                               (bs.Booking.ExpiresAt != null ? bs.Booking.ExpiresAt > now : bs.Booking.CreatedAt > holdThreshold))))
                .Select(bs => bs.SeatId)
                .ToListAsync(cancellationToken);

            var doubleBooked = seatIds.Intersect(bookedSeatIds).ToList();
            if (doubleBooked.Any())
            {
                return ApiResponse.Fail<bool>($"Ghế số {string.Join(", ", doubleBooked)} đã có người đặt hoặc đang được giữ chỗ trong một đơn hàng khác.");
            }

            return ApiResponse.Success(true);
        }

        #endregion

        #region Booking Pricing

        /// <summary>
        /// Calculates the final booking price after discounts, applying service fees.
        /// </summary>
        public async Task<ApiResponse<decimal>> CalculateTotalAmountAsync(int showtimeId, List<int> seatIds, string? promoCode, CancellationToken cancellationToken = default)
        {
            var showtime = await _context.Showtimes
                .Include(s => s.Price)
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.ShowtimeId == showtimeId, cancellationToken);

            if (showtime == null)
            {
                return ApiResponse.Fail<decimal>($"Suất chiếu ID {showtimeId} không tồn tại.");
            }

            var seats = await _context.Seats
                .Include(s => s.SeatType)
                .Where(s => seatIds.Contains(s.SeatId))
                .AsNoTracking()
                .ToListAsync(cancellationToken);

            if (seats.Count != seatIds.Count)
            {
                return ApiResponse.Fail<decimal>("Một số ID ghế được chọn không hợp lệ.");
            }

            decimal subtotal = 0;
            var pricingService = _serviceProvider.GetService(typeof(IPricingService)) as IPricingService;

            foreach (var seat in seats)
            {
                decimal seatPrice = 0;
                string seatTypeName = seat.SeatType?.TypeName ?? "STANDARD";
                if (pricingService != null)
                {
                    var computeReq = new PricingComputeRequestDto
                    {
                        SeatType = seatTypeName,
                        HallId = showtime.HallId,
                        MovieId = showtime.MovieId,
                        ShowtimeId = showtime.ShowtimeId
                    };
                    var computeRes = await pricingService.ComputePriceAsync(computeReq, cancellationToken);
                    if (computeRes != null && computeRes.IsSuccess)
                    {
                        seatPrice = computeRes.Data.FinalPrice;
                    }
                }

                if (seatPrice == 0) // Fallback
                {
                    seatPrice = showtime.Price?.Value ?? 80000m;
                }

                // Đối với ghế đôi: Giá Pricing Engine là trọn gói cho cả cặp ghế đôi.
                // Chia 2 cho từng vị trí ghế vật lý để tổng tiền cả cặp đúng bằng giá ghế đôi.
                if (PricingService.IsCoupleSeat(seatTypeName))
                {
                    seatPrice = seatPrice / 2m;
                }

                subtotal += seatPrice;
            }

            decimal serviceFee = 0m;
            decimal discount = 0;

            if (!string.IsNullOrEmpty(promoCode))
            {
                try
                {
                    var promoService = _serviceProvider.GetRequiredService<IPromotionService>();
                    var validateResult = await promoService.ValidatePromotionAsync(new PromotionValidateDto
                    {
                        PromoCode = promoCode,
                        UserId = null,
                        OrderAmount = subtotal,
                        ShowtimeId = showtimeId,
                        SeatCount = seatIds.Count
                    });

                    if (validateResult.IsValid)
                    {
                        discount = validateResult.DiscountAmount;
                    }
                    else
                    {
                        return ApiResponse.Fail<decimal>(validateResult.Message ?? "Mã khuyến mãi không hợp lệ.");
                    }
                }
                catch (Exception ex)
                {
                    return ApiResponse.Fail<decimal>(ex.Message);
                }
            }

            decimal totalAmount = Math.Max(0, subtotal + serviceFee - discount);
            return ApiResponse.Success(totalAmount);
        }

        #endregion

        #region Seat Locking

        // Handled via injected ISeatLockService. Reserved for extension lock logic if needed.

        #endregion

        #region Payment Processing

        /// <summary>
        /// Confirms booking and payment status, generating QR ticket and releasing cache locks.
        /// </summary>
        public async Task<ApiResponse<BookingResponseDto>> ConfirmPaymentAsync(
            int bookingId, 
            string paymentMethod, 
            int? requestingUserId = null, 
            bool isAdminOrStaff = false, 
            CancellationToken cancellationToken = default)
        {
            _logger.LogInformation("Processing payment confirmation for Booking ID: {BookingId} via {PaymentMethod} (Requested by User: {UserId}, IsAdminOrStaff: {IsAdminOrStaff})", 
                bookingId, paymentMethod, requestingUserId, isAdminOrStaff);
            
            _context.ChangeTracker.Clear();
            using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            bool isCommitted = false;
            Booking? booking = null;
            try
            {
                booking = await _context.Bookings
                    .Include(b => b.User)
                    .Include(b => b.BookingSeats).ThenInclude(bs => bs.Seat)
                    .Include(b => b.Showtime).ThenInclude(s => s.Movie)
                    .Include(b => b.Showtime).ThenInclude(s => s.Hall).ThenInclude(h => h.Cinema)
                    .FirstOrDefaultAsync(b => b.BookingId == bookingId, cancellationToken);

                if (booking == null)
                {
                    throw new NotFoundException($"Booking with ID {bookingId} not found.");
                }

                // Idempotency: if already Confirmed, Paid, or CheckedIn, return existing state safely
                if (booking.BookingStatus == BookingStatus.Confirmed.ToString() || booking.BookingStatus == "Paid" || booking.BookingStatus == "CheckedIn")
                {
                    var existingDto = _mapper.Map<BookingDto>(booking);
                    return ApiResponse.Success(MapToResponseDto(existingDto, booking.QRCodeUrl), "Thanh toán đã được xác nhận trước đó.");
                }

                if (booking.BookingStatus == BookingStatus.Cancelled.ToString())
                {
                    return ApiResponse.Fail<BookingResponseDto>("Không thể xác nhận thanh toán cho vé đã hủy.", "CANCELLED");
                }

                if (booking.BookingStatus == BookingStatus.Expired.ToString())
                {
                    return ApiResponse.Fail<BookingResponseDto>("Không thể xác nhận thanh toán cho vé đã hết hạn.", "EXPIRED");
                }

                // Authorization check: regular customers can only confirm their own bookings
                if (requestingUserId.HasValue && !isAdminOrStaff && booking.UserId != requestingUserId.Value)
                {
                    return ApiResponse.Fail<BookingResponseDto>("Bạn không có quyền xác nhận đơn đặt vé này.", "FORBIDDEN");
                }

                bool isZeroPaymentBooking = booking.TotalAmount == 0;
                bool isManualStaffConfirmation = false;

                if (isZeroPaymentBooking)
                {
                    // If total amount is 0, verify that promotion allows zero payment
                    var promo = booking.PromotionId.HasValue 
                        ? await _context.Promotions.FirstOrDefaultAsync(p => p.PromotionId == booking.PromotionId.Value, cancellationToken)
                        : null;
                    if (promo == null || !promo.AllowZeroPayment)
                    {
                        throw new BusinessException("Đơn hàng 0đ chỉ được xác nhận khi áp dụng chương trình khuyến mãi cho phép miễn phí hợp lệ.");
                    }

                    if (paymentMethod != "Promotion" && paymentMethod != PaymentMethod.Cash.ToString() && paymentMethod != PaymentMethod.VietQR.ToString())
                    {
                        paymentMethod = "Promotion";
                    }
                }
                else
                {
                    // Accept only VietQR or Cash for non-zero bookings
                    if (paymentMethod != PaymentMethod.VietQR.ToString() && paymentMethod != PaymentMethod.Cash.ToString())
                    {
                        throw new ValidationException("Chỉ chấp nhận thanh toán qua VietQR hoặc Tiền mặt (Cash).");
                    }

                    if (paymentMethod == PaymentMethod.Cash.ToString() && !isAdminOrStaff)
                    {
                        return ApiResponse.Fail<BookingResponseDto>("Chỉ nhân viên rạp mới có quyền xác nhận thanh toán bằng tiền mặt.", "FORBIDDEN");
                    }

                    // P0: Verify transaction evidence for VietQR payments
                    var existingTx = await _context.PaymentTransactions
                        .Where(pt => pt.Payment.BookingId == booking.BookingId && (pt.Status == "Paid" || pt.Status == "Success" || pt.ResponseCode == "00"))
                        .OrderByDescending(pt => pt.PaymentTransactionId)
                        .FirstOrDefaultAsync(cancellationToken);

                    var existingPaidPayment = await _context.Payments
                        .Where(p => p.BookingId == booking.BookingId && (p.PaymentStatus == "Paid" || p.PaymentStatus == PaymentStatus.Success.ToString()))
                        .FirstOrDefaultAsync(cancellationToken);

                    bool hasValidTransactionEvidence = existingTx != null || existingPaidPayment != null;

                    if (!hasValidTransactionEvidence)
                    {
                        if (!isAdminOrStaff)
                        {
                            // Regular customer cannot self-confirm VietQR without payment evidence
                            return ApiResponse.Fail<BookingResponseDto>("Đơn đặt vé có phí phải được thanh toán qua ngân hàng hoặc được nhân viên xác nhận.", "PAYMENT_REQUIRED");
                        }
                        else
                        {
                            // P0: Differentiate staff manual confirmation
                            isManualStaffConfirmation = true;
                        }
                    }
                }

                // Validate 10-minute timeout hold limit
                var holdDuration = _configuration.GetValue<int>("SeatHoldPolicy:HoldDurationMinutes", 10);
                var isExpired = booking.ExpiresAt != null 
                    ? booking.ExpiresAt < DateTime.UtcNow 
                    : booking.CreatedAt < DateTime.UtcNow.AddMinutes(-holdDuration);

                if (isExpired)
                {
                    // If valid payment was already completed, do not expire
                    var hasPaymentEvidence = await _context.Payments
                        .AnyAsync(p => p.BookingId == booking.BookingId && (p.PaymentStatus == "Paid" || p.PaymentStatus == PaymentStatus.Success.ToString()), cancellationToken)
                        || await _context.PaymentTransactions
                        .AnyAsync(pt => pt.Payment.BookingId == booking.BookingId && (pt.Status == "Paid" || pt.Status == "Success"), cancellationToken);

                    if (!hasPaymentEvidence && !isManualStaffConfirmation)
                    {
                        booking.BookingStatus = BookingStatus.Expired.ToString();
                        _context.Bookings.Update(booking);

                        var paymentsCancel = await _context.Payments.Where(p => p.BookingId == booking.BookingId).ToListAsync(cancellationToken);
                        foreach (var p in paymentsCancel)
                        {
                            p.PaymentStatus = PaymentStatus.Cancelled.ToString();
                            _context.Payments.Update(p);
                        }

                        // Record expired in SeatHoldPolicyService
                        await _seatHoldPolicyService.RecordHoldExpiredAsync(booking.BookingId, cancellationToken);

                        await _context.SaveChangesAsync(cancellationToken);
                        await transaction.CommitAsync(cancellationToken);

                        // Release seats and transition to cooldown
                        try
                        {
                            var expiredSeatIds = booking.BookingSeats.Select(bs => bs.SeatId).ToList();
                            await _seatLockService.UnlockBookingSeatsAsync(booking.BookingId, booking.ShowtimeId, expiredSeatIds, cancellationToken);

                            var cooldownMinutes = _configuration.GetValue<int>("SeatHoldPolicy:SameSeatCooldownMinutes", 5);
                            if (cooldownMinutes > 0)
                            {
                                await _seatLockService.LockMultipleSeatsAsync(
                                    booking.ShowtimeId,
                                    expiredSeatIds,
                                    booking.UserId.ToString(),
                                    "cooldown",
                                    minutes: cooldownMinutes,
                                    cancellationToken
                                );
                            }
                        }
                        catch { }

                        return ApiResponse.Fail<BookingResponseDto>($"Giao dịch đặt vé đã hết thời hạn thanh toán ({holdDuration} phút). Ghế đã được giải phóng.", "EXPIRED");
                    }
                }

                // Confirm booking status & generate local base64 QR Code
                booking.BookingStatus = BookingStatus.Confirmed.ToString();
                booking.QRCodeUrl = GenerateBase64QRCode(booking.BookingCode);

                // Record payment completion
                var payment = await _context.Payments.FirstOrDefaultAsync(p => p.BookingId == booking.BookingId, cancellationToken);
                if (payment == null)
                {
                    payment = new Payment
                    {
                        BookingId = booking.BookingId,
                        Amount = booking.TotalAmount,
                        PaymentMethod = paymentMethod,
                        PaymentStatus = PaymentStatus.Success.ToString(),
                        PaymentDate = DateTime.UtcNow
                    };
                    await _context.Payments.AddAsync(payment, cancellationToken);
                }
                else
                {
                    payment.PaymentMethod = paymentMethod;
                    payment.PaymentStatus = PaymentStatus.Success.ToString();
                    payment.PaymentDate = DateTime.UtcNow;
                    _context.Payments.Update(payment);
                }
                await _context.SaveChangesAsync(cancellationToken);

                // P0: If manual confirmation by staff, record explicit audit and payment transaction
                if (isManualStaffConfirmation)
                {
                    var staffTx = new PaymentTransaction
                    {
                        PaymentId = payment.PaymentId,
                        TransactionReference = $"MANUAL-{booking.BookingCode}-{DateTime.UtcNow:yyyyMMddHHmmss}",
                        GatewayName = paymentMethod == PaymentMethod.Cash.ToString() ? "Cash_StaffManual" : "VietQR_StaffManual",
                        Amount = booking.TotalAmount,
                        Status = "Paid",
                        ResponseCode = "STAFF_MANUAL",
                        ResponseMessage = $"Xác nhận thủ công bởi nhân viên (User ID: {requestingUserId?.ToString() ?? "Staff"}).",
                        CreatedAt = DateTime.UtcNow
                    };
                    await _context.PaymentTransactions.AddAsync(staffTx, cancellationToken);
                    await _context.SaveChangesAsync(cancellationToken);
                    _logger.LogInformation("Staff manual confirmation: User ID {UserId} confirmed booking {BookingCode} via {PaymentMethod}", requestingUserId, booking.BookingCode, paymentMethod);
                }

                // Update Promotion usages safely inside transaction
                var promoLink = await _context.BookingPromotions.FirstOrDefaultAsync(bp => bp.BookingId == booking.BookingId, cancellationToken);
                if (promoLink != null)
                {
                    var promo = await _context.Promotions.FindAsync(new object[] { promoLink.PromotionId }, cancellationToken);
                    if (promo != null)
                    {
                        if (_context.Database.IsRelational())
                        {
                            var affected = await _context.Database.ExecuteSqlRawAsync(
                                "UPDATE Promotions SET CurrentUsage = CurrentUsage + 1 WHERE PromotionId = {0} AND (MaxUsage = 0 OR CurrentUsage < MaxUsage)",
                                new object[] { promo.PromotionId },
                                cancellationToken);
                            if (affected == 0 && promo.MaxUsage > 0)
                            {
                                throw new BusinessException("Chương trình khuyến mãi đã đạt giới hạn lượt sử dụng.");
                            }
                        }
                        else
                        {
                            if (promo.MaxUsage > 0 && promo.CurrentUsage >= promo.MaxUsage)
                            {
                                throw new BusinessException("Chương trình khuyến mãi đã đạt giới hạn lượt sử dụng.");
                            }
                            promo.CurrentUsage++;
                            _context.Promotions.Update(promo);
                        }

                        // Record user promotion usage log
                        var userPromo = new UserPromotion
                        {
                            UserId = booking.UserId,
                            PromotionId = promo.PromotionId,
                            IsUsed = true,
                            UsedAt = DateTime.UtcNow
                        };
                        await _context.UserPromotions.AddAsync(userPromo, cancellationToken);
                    }
                }

                _context.Bookings.Update(booking);
                await _context.SaveChangesAsync(cancellationToken);

                // Record completed hold in SeatHoldPolicyService
                await _seatHoldPolicyService.RecordHoldCompletedAsync(booking.BookingId, cancellationToken);

                // Create pending earn loyalty points transaction
                var loyaltyService = _serviceProvider.GetRequiredService<ILoyaltyService>();
                await loyaltyService.CreatePendingEarnPointsAsync(booking.UserId, booking.BookingId, booking.TotalAmount, cancellationToken);

                await transaction.CommitAsync(cancellationToken);
                isCommitted = true;

                _logger.LogInformation("Payment confirmed successfully for Booking ID: {BookingId}", bookingId);

                // Release seats from cache lock and broadcast BookingConfirmed (defensive post-commit)
                try
                {
                    var confirmedSeatIds = booking.BookingSeats.Select(bs => bs.SeatId).ToList();
                    await _seatLockService.UnlockBookingSeatsAsync(booking.BookingId, booking.ShowtimeId, confirmedSeatIds, cancellationToken);
                    await BroadcastBookingConfirmedAsync(booking.ShowtimeId, confirmedSeatIds);
                }
                catch (Exception postEx)
                {
                    _logger.LogWarning(postEx, "Failed to broadcast or unlock cache after payment confirmation for Booking ID {BookingId}", booking.BookingId);
                }

                var finalDto = _mapper.Map<BookingDto>(booking);
                return ApiResponse.Success(MapToResponseDto(finalDto, booking.QRCodeUrl), "Thanh toán thành công. Vé đã được xác nhận.");
            }
            catch (Exception ex)
            {
                if (!isCommitted && _context.Database.CurrentTransaction != null)
                {
                    try { await transaction.RollbackAsync(cancellationToken); } catch { /* ignore rollback if already completed */ }
                }
                if (isCommitted)
                {
                    _logger.LogError(ex, "Post-commit error in ConfirmPaymentAsync for Booking ID {BookingId}. Returning confirmed response.", bookingId);
                    var finalDto = _mapper.Map<BookingDto>(booking);
                    return ApiResponse.Success(MapToResponseDto(finalDto, booking?.QRCodeUrl), "Thanh toán thành công. Vé đã được xác nhận.");
                }
                _logger.LogError(ex, "Error verifying payment for Booking ID: {BookingId}", bookingId);
                throw;
            }
        }

        #endregion

        #region Booking Code Generator

        /// <summary>
        /// Generates a unique booking code in the format: sepayXXXXXX where XXXXXX is a random hex string.
        /// </summary>
        public Task<ApiResponse<string>> GenerateBookingCodeAsync(CancellationToken cancellationToken = default)
        {
            var randomHex = Guid.NewGuid().ToString("N").Substring(0, 6).ToUpper();
            var code = $"sepay{randomHex}";
            return Task.FromResult(ApiResponse.Success(code));
        }

        public async Task<ApiResponse<BookingResponseDto>> ApplyDiscountAsync(int bookingId, string? promoCode, int? pointsToRedeem, CancellationToken cancellationToken = default)
        {
            _logger.LogInformation("Applying discount to Booking ID: {BookingId}, PromoCode: {PromoCode}, Points: {Points}", bookingId, promoCode, pointsToRedeem);

            using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            bool isCommitted = false;
            try
            {
                var booking = await _context.Bookings
                    .Include(b => b.User)
                    .Include(b => b.BookingSeats).ThenInclude(bs => bs.Seat).ThenInclude(s => s.SeatType)
                    .Include(b => b.OrderCombos).ThenInclude(oc => oc.Combo)
                    .Include(b => b.Showtime).ThenInclude(s => s.Movie)
                    .Include(b => b.Showtime).ThenInclude(s => s.Hall).ThenInclude(h => h.Cinema)
                    .FirstOrDefaultAsync(b => b.BookingId == bookingId, cancellationToken);

                if (booking == null)
                {
                    throw new NotFoundException($"Booking with ID {bookingId} not found.");
                }

                if (booking.BookingStatus != BookingStatus.Pending.ToString())
                {
                    throw new BusinessException("Chỉ có thể áp dụng mã giảm giá cho đơn hàng ở trạng thái Chờ thanh toán.");
                }

                if (booking.ExpiresAt.HasValue && booking.ExpiresAt.Value <= DateTime.UtcNow)
                {
                    throw new BusinessException("Đơn đặt vé đã hết thời hạn giữ chỗ. Vui lòng đặt lại vé.");
                }

                var isPaid = await _context.Payments.AnyAsync(
                    p => p.BookingId == bookingId && (p.PaymentStatus == "Paid" || p.PaymentStatus == PaymentStatus.Success.ToString()), 
                    cancellationToken);
                if (isPaid)
                {
                    throw new BusinessException("Đơn đặt vé đã được thanh toán, không thể thay đổi mã giảm giá.");
                }

                // Refund any previously redeemed points for this booking to avoid double-charging
                if (booking.PointsRedeemed.HasValue && booking.PointsRedeemed.Value > 0)
                {
                    var loyaltyService = _serviceProvider.GetRequiredService<ILoyaltyService>();
                    await loyaltyService.RefundRedeemedPointsAsync(booking.BookingId, cancellationToken);
                    booking.PointsRedeemed = null;
                    booking.PointsDiscountAmount = null;
                }

                // Clear old promotions
                booking.PromotionId = null;
                booking.DiscountAmount = 0;
                var oldPromoLinks = await _context.BookingPromotions.Where(bp => bp.BookingId == bookingId).ToListAsync(cancellationToken);
                _context.BookingPromotions.RemoveRange(oldPromoLinks);

                decimal seatSubtotal = booking.BookingSeats.Sum(bs => bs.UnitPrice);
                decimal serviceFee = 0m;
                decimal combosTotal = booking.OrderCombos.Sum(oc => oc.Price * oc.Quantity);
                decimal baseTotal = seatSubtotal + serviceFee + combosTotal;

                Promotion? promotion = null;
                decimal promoDiscount = 0;
                if (!string.IsNullOrEmpty(promoCode))
                {
                    promotion = await _context.Promotions
                        .FirstOrDefaultAsync(p => p.PromoCode == promoCode && p.IsActive && !p.IsDeleted, cancellationToken);

                    if (promotion == null)
                    {
                        throw new BusinessException("Mã khuyến mãi không tồn tại hoặc đã hết hạn.");
                    }

                    decimal potentialPointsDiscount = (pointsToRedeem.HasValue && pointsToRedeem.Value > 0) ? (pointsToRedeem.Value * 1000m) : 0m;
                    var validateDto = new PromotionValidateDto
                    {
                        PromoCode = promoCode,
                        UserId = booking.UserId,
                        OrderAmount = baseTotal,
                        ShowtimeId = booking.ShowtimeId,
                        SeatCount = booking.BookingSeats.Count,
                        BookingId = booking.BookingId,
                        PointsDiscountAmount = potentialPointsDiscount
                    };

                    var promoService = _serviceProvider.GetRequiredService<IPromotionService>();
                    var validateResult = await promoService.ValidatePromotionAsync(validateDto);
                    if (!validateResult.IsValid)
                    {
                        throw new BusinessException(validateResult.Message);
                    }

                    promoDiscount = validateResult.DiscountAmount;
                    booking.PromotionId = promotion.PromotionId;
                    booking.DiscountAmount = promoDiscount;

                    var bookingPromo = new BookingPromotion
                    {
                        BookingId = booking.BookingId,
                        PromotionId = promotion.PromotionId
                    };
                    await _context.BookingPromotions.AddAsync(bookingPromo, cancellationToken);
                }

                decimal pointsDiscountAmount = 0;
                if (pointsToRedeem.HasValue && pointsToRedeem.Value > 0)
                {
                    var loyaltyService = _serviceProvider.GetRequiredService<ILoyaltyService>();
                    var validateResult = await loyaltyService.ValidateRedeemPointsAsync(booking.UserId, new LoyaltyRedeemValidateRequestDto
                    {
                        ShowtimeId = booking.ShowtimeId,
                        SeatIds = booking.BookingSeats.Select(bs => bs.SeatId).ToList(),
                        PointsToRedeem = pointsToRedeem.Value
                    }, cancellationToken);

                    if (!validateResult.IsSuccess || !validateResult.Data.IsValid)
                    {
                        throw new BusinessException(validateResult.Data?.Message ?? "Yêu cầu đổi điểm thành viên không hợp lệ.");
                    }

                    decimal remainingTotal = baseTotal - promoDiscount;
                    decimal maxAllowedDiscount = remainingTotal * 0.50m;
                    decimal requestedPointsDiscount = pointsToRedeem.Value * 1000m;

                    if (requestedPointsDiscount > maxAllowedDiscount)
                    {
                        int maxAllowedPoints = (int)Math.Floor(maxAllowedDiscount / 1000m);
                        throw new BusinessException($"Số điểm sử dụng vượt quá giới hạn 50% giá trị đơn hàng còn lại. Tối đa có thể sử dụng {maxAllowedPoints} điểm.");
                    }

                    pointsDiscountAmount = requestedPointsDiscount;
                    booking.PointsRedeemed = pointsToRedeem.Value;
                    booking.PointsDiscountAmount = pointsDiscountAmount;

                    await loyaltyService.RedeemPointsForBookingAsync(booking.UserId, booking.BookingId, pointsToRedeem.Value, cancellationToken);
                }

                decimal finalPayable = baseTotal - promoDiscount - pointsDiscountAmount;
                if (promotion != null)
                {
                    if (!promotion.AllowZeroPayment && finalPayable <= 0)
                    {
                        throw new BusinessException("Mã giảm giá này không hỗ trợ thanh toán 0đ.");
                    }

                    if (promotion.MinimumPayableAmount.HasValue && finalPayable < promotion.MinimumPayableAmount.Value)
                    {
                        throw new BusinessException($"Số tiền thanh toán sau giảm ({finalPayable:N0}đ) chưa đạt mức tối thiểu {promotion.MinimumPayableAmount.Value:N0}đ.");
                    }
                }

                booking.TotalAmount = Math.Max(0, finalPayable);

                var payment = await _context.Payments.FirstOrDefaultAsync(p => p.BookingId == booking.BookingId && p.PaymentStatus == PaymentStatus.Pending.ToString(), cancellationToken);
                booking.QRCodeUrl = null;

                if (booking.TotalAmount <= 0)
                {
                    if (payment != null)
                    {
                        payment.Amount = 0;
                        payment.PaymentMethod = "Promotion";
                        _context.Payments.Update(payment);
                    }
                }
                else
                {
                    if (payment != null)
                    {
                        payment.Amount = booking.TotalAmount;
                        payment.PaymentMethod = "VietQR";
                        _context.Payments.Update(payment);
                    }
                }

                if (payment != null)
                {
                    var tx = await _context.PaymentTransactions
                        .FirstOrDefaultAsync(t => t.PaymentId == payment.PaymentId && t.Status == "Pending", cancellationToken);
                    if (tx != null)
                    {
                        tx.Amount = booking.TotalAmount;
                        _context.PaymentTransactions.Update(tx);
                    }
                }

                _context.Bookings.Update(booking);
                await _context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                isCommitted = true;

                var bookingDto = _mapper.Map<BookingDto>(booking);
                var response = MapToResponseDto(bookingDto, null);

                // Fetch final combos list
                response.Combos = booking.OrderCombos.Select(oc => new OrderComboDto
                {
                    ComboId = oc.ComboId,
                    ComboName = oc.Combo != null ? oc.Combo.Name : _context.Combos.Find(oc.ComboId)?.Name ?? "Combo",
                    Quantity = oc.Quantity,
                    Price = oc.Price
                }).ToList();

                return ApiResponse.Success(response, "Áp dụng giảm giá thành công.");
            }
            catch (Exception ex)
            {
                if (!isCommitted && _context.Database.CurrentTransaction != null)
                {
                    try { await transaction.RollbackAsync(cancellationToken); } catch { }
                }
                _context.ChangeTracker.Clear();
                _logger.LogError(ex, "Error applying discount to Booking ID: {BookingId}", bookingId);
                throw;
            }
        }

        #endregion

        #region SignalR Broadcasting

        /// <summary>
        /// Broadcasts seat lock events to the specific showtime SignalR groups.
        /// </summary>
        public async Task BroadcastSeatLockedAsync(int showtimeId, List<int> seatIds, string userId)
        {
            try
            {
                foreach (var seatId in seatIds)
                {
                    await _hubContext.Clients.Group($"Showtime_{showtimeId}").SendAsync("SeatSelected", showtimeId, seatId, userId);
                    await _hubContext.Clients.Group($"showtime-{showtimeId}").SendAsync("SeatSelected", showtimeId, seatId, userId);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to broadcast SeatSelected event to showtime group {ShowtimeId}", showtimeId);
            }
        }

        /// <summary>
        /// Broadcasts seat release events to the specific showtime SignalR groups.
        /// </summary>
        public async Task BroadcastSeatReleasedAsync(int showtimeId, List<int> seatIds)
        {
            try
            {
                foreach (var seatId in seatIds)
                {
                    await _hubContext.Clients.Group($"Showtime_{showtimeId}").SendAsync("SeatReleased", showtimeId, seatId);
                    await _hubContext.Clients.Group($"showtime-{showtimeId}").SendAsync("SeatReleased", showtimeId, seatId);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to broadcast SeatReleased event to showtime group {ShowtimeId}", showtimeId);
            }
        }

        /// <summary>
        /// Broadcasts booking confirmation events to the specific showtime SignalR groups.
        /// </summary>
        public async Task BroadcastBookingConfirmedAsync(int showtimeId, List<int> seatIds)
        {
            try
            {
                await _hubContext.Clients.Group($"Showtime_{showtimeId}").SendAsync("BookingConfirmed", showtimeId, seatIds);
                await _hubContext.Clients.Group($"showtime-{showtimeId}").SendAsync("BookingConfirmed", showtimeId, seatIds);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to broadcast BookingConfirmed event to showtime group {ShowtimeId}", showtimeId);
            }
        }

        #endregion

        /// <summary>
        /// Checks in a confirmed/paid booking (Admin only).
        /// </summary>
        public async Task<ApiResponse<BookingResponseDto>> CheckInBookingAsync(int id, CancellationToken cancellationToken = default)
        {
            _logger.LogInformation("Checking in Booking ID: {BookingId}", id);
            using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                var booking = await _context.Bookings
                    .Include(b => b.User)
                    .Include(b => b.BookingSeats).ThenInclude(bs => bs.Seat)
                    .Include(b => b.Showtime).ThenInclude(s => s.Movie)
                    .Include(b => b.Showtime).ThenInclude(s => s.Hall).ThenInclude(h => h.Cinema)
                    .FirstOrDefaultAsync(b => b.BookingId == id, cancellationToken);

                if (booking == null)
                {
                    throw new NotFoundException($"Không tìm thấy giao dịch đặt vé ID {id}.");
                }

                if (booking.BookingStatus == "CheckedIn")
                {
                    throw new BusinessException("Vé này đã được check-in/sử dụng trước đó!");
                }

                if (booking.BookingStatus != "Confirmed" && booking.BookingStatus != "Paid")
                {
                    throw new BusinessException("Chỉ có thể check-in vé đã thanh toán (Confirmed/Paid).");
                }

                booking.BookingStatus = "CheckedIn";
                _context.Bookings.Update(booking);
                await _context.SaveChangesAsync(cancellationToken);

                var loyaltyService = _serviceProvider.GetRequiredService<ILoyaltyService>();
                await loyaltyService.CompleteEarnPointsAsync(booking.BookingId, cancellationToken);

                await transaction.CommitAsync(cancellationToken);

                _logger.LogInformation("Booking ID {BookingId} checked in successfully.", id);

                var finalDto = _mapper.Map<BookingDto>(booking);
                return ApiResponse.Success(MapToResponseDto(finalDto, booking.QRCodeUrl), "Check-in vé thành công!");
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                _logger.LogError(ex, "Error checking in Booking ID {BookingId}", id);
                throw;
            }
        }

        private static string CleanBookingCodeOrId(string codeOrId)
        {
            if (string.IsNullOrWhiteSpace(codeOrId))
            {
                return string.Empty;
            }

            var trimmed = codeOrId.Trim();
            try
            {
                trimmed = System.Net.WebUtility.UrlDecode(trimmed);
                if (trimmed.Contains('%'))
                {
                    trimmed = System.Net.WebUtility.UrlDecode(trimmed);
                }
            }
            catch { }

            var match = System.Text.RegularExpressions.Regex.Match(
                trimmed,
                @"(?:/booking/|[?&](?:code|bookingId|id)=)([^/?&#\s]+)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase
            );

            if (match.Success)
            {
                return match.Groups[1].Value.Trim();
            }

            if (trimmed.Contains("/booking/", StringComparison.OrdinalIgnoreCase))
            {
                var parts = trimmed.Split(new[] { "/booking/", "/Booking/" }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 1)
                {
                    return parts[^1].Trim().Split(new[] { '?', '/', '#', '&' }, StringSplitOptions.RemoveEmptyEntries)[0];
                }
            }

            return trimmed;
        }

        /// <summary>
        /// Verifies a booking by either its ID or its BookingCode for ticket scanning.
        /// </summary>
        public async Task<ApiResponse<BookingResponseDto>> VerifyBookingByCodeAsync(string codeOrId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(codeOrId))
            {
                throw new BusinessException("Mã vé không được để trống.");
            }

            var trimmed = CleanBookingCodeOrId(codeOrId);

            var isNumeric = int.TryParse(trimmed, out int parsedId);

            var query = _context.Bookings
                .Include(b => b.User)
                .Include(b => b.BookingSeats).ThenInclude(bs => bs.Seat).ThenInclude(s => s.SeatType)
                .Include(b => b.Showtime).ThenInclude(s => s.Movie)
                .Include(b => b.Showtime).ThenInclude(s => s.Hall).ThenInclude(h => h.Cinema)
                .Include(b => b.OrderCombos).ThenInclude(oc => oc.Combo)
                .AsNoTracking();

            Booking? booking = null;
            if (isNumeric)
            {
                booking = await query.FirstOrDefaultAsync(b => b.BookingId == parsedId, cancellationToken);
            }

            if (booking == null)
            {
                booking = await query.FirstOrDefaultAsync(b => b.BookingCode.ToLower() == trimmed.ToLower(), cancellationToken);
            }

            if (booking == null)
            {
                throw new NotFoundException($"Không tìm thấy thông tin vé với mã: {codeOrId}");
            }

            var dto = _mapper.Map<BookingDto>(booking);
            var response = MapToResponseDto(dto, booking.QRCodeUrl);
            if (booking.OrderCombos != null && booking.OrderCombos.Any())
            {
                response.Combos = booking.OrderCombos.Select(oc => new OrderComboDto
                {
                    ComboId = oc.ComboId,
                    ComboName = oc.Combo != null ? oc.Combo.Name : _context.Combos.Find(oc.ComboId)?.Name ?? "Combo",
                    Quantity = oc.Quantity,
                    Price = oc.Price
                }).ToList();
            }

            string message = booking.BookingStatus switch
            {
                "CheckedIn" => "VÉ ĐÃ ĐƯỢC CHECK-IN/SỬ DỤNG TRƯỚC ĐÓ!",
                "Confirmed" or "Paid" => "VÉ HỢP LỆ. SẴN SÀNG VÀO PHÒNG CHIẾU!",
                "Pending" => "VÉ CHƯA ĐƯỢC THANH TOÁN (PENDING)!",
                "Cancelled" or "Expired" => "VÉ NÀY ĐÃ BỊ HỦY HOẶC HẾT HẠN!",
                _ => $"Trạng thái vé: {booking.BookingStatus}"
            };

            return ApiResponse.Success(response, message);
        }

        /// <summary>
        /// Performs check-in for a ticket using either BookingId or BookingCode.
        /// </summary>
        public async Task<ApiResponse<BookingResponseDto>> CheckInByCodeAsync(string codeOrId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(codeOrId))
            {
                throw new BusinessException("Mã vé không được để trống.");
            }

            var trimmed = CleanBookingCodeOrId(codeOrId);

            var isNumeric = int.TryParse(trimmed, out int parsedId);

            using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                var query = _context.Bookings
                    .Include(b => b.User)
                    .Include(b => b.BookingSeats).ThenInclude(bs => bs.Seat)
                    .Include(b => b.Showtime).ThenInclude(s => s.Movie)
                    .Include(b => b.Showtime).ThenInclude(s => s.Hall).ThenInclude(h => h.Cinema)
                    .Include(b => b.OrderCombos).ThenInclude(oc => oc.Combo);

                Booking? booking = null;
                if (isNumeric)
                {
                    booking = await query.FirstOrDefaultAsync(b => b.BookingId == parsedId, cancellationToken);
                }

                if (booking == null)
                {
                    booking = await query.FirstOrDefaultAsync(b => b.BookingCode.ToLower() == trimmed.ToLower(), cancellationToken);
                }

                if (booking == null)
                {
                    throw new NotFoundException($"Không tìm thấy vé với mã: {codeOrId}");
                }

                if (booking.BookingStatus == "CheckedIn")
                {
                    throw new BusinessException("Vé này đã được check-in/sử dụng trước đó!");
                }

                if (booking.BookingStatus != "Confirmed" && booking.BookingStatus != "Paid")
                {
                    throw new BusinessException($"Không thể check-in vé chưa thanh toán (Trạng thái: {booking.BookingStatus}).");
                }

                booking.BookingStatus = "CheckedIn";
                _context.Bookings.Update(booking);
                await _context.SaveChangesAsync(cancellationToken);

                try
                {
                    var loyaltyService = _serviceProvider.GetRequiredService<ILoyaltyService>();
                    await loyaltyService.CompleteEarnPointsAsync(booking.BookingId, cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to complete loyalty points for booking {BookingId}", booking.BookingId);
                }

                await transaction.CommitAsync(cancellationToken);

                _logger.LogInformation("Booking {BookingCode} (ID: {BookingId}) checked in successfully.", booking.BookingCode, booking.BookingId);

                var finalDto = _mapper.Map<BookingDto>(booking);
                var response = MapToResponseDto(finalDto, booking.QRCodeUrl);
                if (booking.OrderCombos != null && booking.OrderCombos.Any())
                {
                    response.Combos = booking.OrderCombos.Select(oc => new OrderComboDto
                    {
                        ComboId = oc.ComboId,
                        ComboName = oc.Combo != null ? oc.Combo.Name : _context.Combos.Find(oc.ComboId)?.Name ?? "Combo",
                        Quantity = oc.Quantity,
                        Price = oc.Price
                    }).ToList();
                }

                return ApiResponse.Success(response, "Check-in vé thành công! Chúc quý khách xem phim vui vẻ.");
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                _logger.LogError(ex, "Error checking in booking code/id {CodeOrId}", codeOrId);
                throw;
            }
        }

        #region QR Generator

        /// <summary>
        /// Generates a local Base64-encoded PNG QR code from the given text using QRCoder.
        /// </summary>
        private string GenerateBase64QRCode(string text)
        {
            try
            {
                using var qrGenerator = new QRCodeGenerator();
                using var qrCodeData = qrGenerator.CreateQrCode(text, QRCodeGenerator.ECCLevel.Q);
                using var qrCode = new PngByteQRCode(qrCodeData);
                byte[] qrCodeBytes = qrCode.GetGraphic(5);
                return "data:image/png;base64," + Convert.ToBase64String(qrCodeBytes);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to generate local QR code for text: {Text}", text);
                return string.Empty;
            }
        }

        #endregion

        #region Private Helpers

        private BookingResponseDto MapToResponseDto(BookingDto dto, string? qrCodeUrl, bool generateQrIfMissing = true)
        {
            var res = _mapper.Map<BookingResponseDto>(dto);
            bool isConfirmedOrPaid = dto.BookingStatus == BookingStatus.Confirmed.ToString() 
                                  || dto.BookingStatus == "Paid" 
                                  || dto.BookingStatus == "CheckedIn";

            res.QRCodeUrl = isConfirmedOrPaid
                ? (!string.IsNullOrEmpty(qrCodeUrl) ? qrCodeUrl : (generateQrIfMissing ? GenerateBase64QRCode(dto.BookingCode) : null))
                : null;

            res.PaymentUrl = (dto.BookingStatus == BookingStatus.Pending.ToString() && dto.TotalAmount > 0)
                ? $"/api/payments/retry?bookingId={dto.BookingId}&gateway=VietQR"
                : null;

            return res;
        }

        #endregion
    }

    #region Exceptions

    /// <summary>
    /// Represents errors that occur due to business rules violations.
    /// Maps to BadRequest (400) in Global Exception Middleware.
    /// </summary>
    public class BusinessException : InvalidOperationException
    {
        public BusinessException(string message) : base(message) { }
    }

    /// <summary>
    /// Represents errors that occur when a resource is not found.
    /// Maps to NotFound (404) in Global Exception Middleware.
    /// </summary>
    public class NotFoundException : KeyNotFoundException
    {
        public NotFoundException(string message) : base(message) { }
    }

    /// <summary>
    /// Represents errors that occur during data validation.
    /// Maps to BadRequest (400) in Global Exception Middleware.
    /// </summary>
    public class ValidationException : ArgumentException
    {
        public ValidationException(string message) : base(message) { }
    }

    #endregion

    #region Enums

    public enum BookingStatus
    {
        Pending,
        Confirmed,
        Cancelled,
        Expired
    }

    public enum PaymentStatus
    {
        Pending,
        Success,
        Cancelled
    }

    public enum PaymentMethod
    {
        VietQR,
        Cash
    }

    #endregion
}
