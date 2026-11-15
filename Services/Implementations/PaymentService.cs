using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using CinemaBooking.API.Data;
using CinemaBooking.API.Models.Bookings;
using CinemaBooking.API.Models.Payments;
using CinemaBooking.API.Models.Logs;
using CinemaBooking.API.Repositories.Interfaces;
using CinemaBooking.API.Services.Interfaces;
using CinemaBooking.API.SignalR;
using CinemaBooking.API.DTOs.GroupSales;
using CinemaBooking.API.Models.Promotions;

namespace CinemaBooking.API.Services.Implementations
{
    /// <summary>
    /// Production-ready VietQR-only payment processor.
    /// Manages the creation, verification, expiration, and logging of bank transfer QR codes.
    /// </summary>
    public class PaymentService : IPaymentService
    {
        private readonly CinemaDbContext _context;
        private readonly IPaymentRepository _paymentRepository;
        private readonly IConfiguration _configuration;
        private readonly ILogger<PaymentService> _logger;
        private readonly IServiceProvider _serviceProvider;

        public PaymentService(
            CinemaDbContext context,
            IPaymentRepository paymentRepository,
            IConfiguration configuration,
            ILogger<PaymentService> logger,
            IServiceProvider serviceProvider)
        {
            _context = context;
            _paymentRepository = paymentRepository;
            _configuration = configuration;
            _logger = logger;
            _serviceProvider = serviceProvider;
        }

        #region Public VietQR Methods

        /// <summary>
        /// Generates a VietQR transfer details payload and records pending payment state.
        /// </summary>
        public async Task<VietQRPaymentResponseDto> CreateVietQRPaymentAsync(int bookingId)
        {
            _logger.LogInformation("Creating VietQR payment for Booking ID {BookingId}", bookingId);

            var booking = await _context.Bookings
                .FirstOrDefaultAsync(b => b.BookingId == bookingId);
            
            if (booking == null)
            {
                throw new KeyNotFoundException($"Không tìm thấy vé đặt có mã ID {bookingId}.");
            }

            if (booking.BookingStatus != "Pending")
            {
                throw new InvalidOperationException($"Giao dịch đặt vé đang ở trạng thái {booking.BookingStatus}. Chỉ vé Pending mới có thể thanh toán.");
            }

            if (booking.ExpiresAt.HasValue && booking.ExpiresAt.Value <= DateTime.UtcNow)
            {
                throw new InvalidOperationException($"Đơn đặt vé {booking.BookingCode} đã hết hạn giữ chỗ (10 phút). Vui lòng đặt lại vé.");
            }

            if (booking.TotalAmount <= 0)
            {
                throw new InvalidOperationException("Đơn đặt vé có số tiền 0đ không cần thanh toán qua VietQR. Vui lòng xác nhận đơn hàng trực tiếp.");
            }

            // Retrieve and validate bank configurations from AppSettings (no fallback to hardcoded fake accounts)
            var bankId = _configuration["VietQR:BankId"];
            var accountNo = _configuration["VietQR:AccountNo"];
            var accountName = _configuration["VietQR:AccountName"] ?? "RAP CHIEU PHIM CINEMA";

            if (string.IsNullOrWhiteSpace(bankId) || string.IsNullOrWhiteSpace(accountNo))
            {
                throw new InvalidOperationException("Cấu hình tài khoản thanh toán VietQR chưa được thiết lập trên hệ thống.");
            }

            using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                // Create or find Payment record
                var payment = await _context.Payments.FirstOrDefaultAsync(p => p.BookingId == bookingId);
                if (payment == null)
                {
                    payment = new Payment
                    {
                        BookingId = bookingId,
                        Amount = booking.TotalAmount,
                        PaymentMethod = "VietQR",
                        PaymentStatus = "Pending",
                        PaymentDate = DateTime.UtcNow
                    };
                    await _context.Payments.AddAsync(payment);
                }
                else
                {
                    payment.Amount = booking.TotalAmount;
                    payment.PaymentMethod = "VietQR";
                    payment.PaymentStatus = "Pending";
                    _context.Payments.Update(payment);
                }
                await _context.SaveChangesAsync();

                // Create or update Payment Transaction log
                var paymentTransaction = await _context.PaymentTransactions
                    .FirstOrDefaultAsync(pt => pt.PaymentId == payment.PaymentId && pt.GatewayName == "VietQR" && pt.Status == "Pending");
                if (paymentTransaction == null)
                {
                    paymentTransaction = new PaymentTransaction
                    {
                        PaymentId = payment.PaymentId,
                        TransactionReference = booking.BookingCode,
                        GatewayName = "VietQR",
                        Amount = booking.TotalAmount,
                        Status = "Pending",
                        CreatedAt = DateTime.UtcNow
                    };
                    await _context.PaymentTransactions.AddAsync(paymentTransaction);
                }
                else
                {
                    paymentTransaction.Amount = booking.TotalAmount;
                    _context.PaymentTransactions.Update(paymentTransaction);
                }
                await _context.SaveChangesAsync();

                await transaction.CommitAsync();

                // Form VietQR compact link with URI-encoded booking code info
                var encodedAddInfo = Uri.EscapeDataString(booking.BookingCode);
                var qrUrl = $"https://img.vietqr.io/image/{bankId}-{accountNo}-compact2.png?amount={Convert.ToInt64(booking.TotalAmount)}&addInfo={encodedAddInfo}";

                _logger.LogInformation("VietQR Payment generated successfully for Booking Code {BookingCode}", booking.BookingCode);
                await LogAuditAsync(booking.UserId, "CreateVietQRPayment", "Payments", payment.PaymentId);

                return new VietQRPaymentResponseDto
                {
                    BookingId = bookingId,
                    BookingCode = booking.BookingCode,
                    Amount = booking.TotalAmount,
                    QrImageUrl = qrUrl,
                    TransferContent = booking.BookingCode,
                    BankName = bankId,
                    AccountNo = accountNo,
                    AccountName = accountName
                };
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error generating VietQR Payment for Booking ID {BookingId}", bookingId);
                throw;
            }
        }

        /// <summary>
        /// Confirms a VietQR bank transfer, confirming booking, generating ticket, and releasing locks.
        /// </summary>
        public async Task<PaymentResponseDto> ConfirmPaymentAsync(int bookingId)
        {
            _logger.LogInformation("Confirming payment bank transfer for Booking ID {BookingId}", bookingId);

            var booking = await _context.Bookings
                .Include(b => b.BookingSeats)
                .Include(b => b.User)
                .FirstOrDefaultAsync(b => b.BookingId == bookingId);

            if (booking == null)
            {
                throw new KeyNotFoundException($"Không tìm thấy vé đặt có mã ID {bookingId}.");
            }

            // Idempotency: if already confirmed or paid, return existing state safely
            if (booking.BookingStatus == "Confirmed" || booking.BookingStatus == "Paid")
            {
                _logger.LogInformation("Booking ID {BookingId} has already been confirmed/paid. Returning existing payment state.", bookingId);
                var existingPayment = await _context.Payments.FirstOrDefaultAsync(p => p.BookingId == bookingId);
                return new PaymentResponseDto
                {
                    PaymentId = existingPayment?.PaymentId ?? 0,
                    BookingId = bookingId,
                    Amount = existingPayment?.Amount ?? booking.TotalAmount,
                    PaymentStatus = existingPayment?.PaymentStatus ?? "Paid",
                    PaymentDate = existingPayment?.PaymentDate ?? DateTime.UtcNow
                };
            }

            if (booking.BookingStatus == "Cancelled")
            {
                _logger.LogWarning("Payment received for cancelled Booking ID {BookingId}. Flagging for refund reconciliation.", bookingId);
                throw new InvalidOperationException($"Đơn đặt vé {booking.BookingCode} đã bị hủy trước khi nhận được thanh toán. Hệ thống đã ghi nhận để đối soát hoàn tiền.");
            }

            if (booking.BookingStatus == "Expired" || (booking.ExpiresAt != null && booking.ExpiresAt <= DateTime.UtcNow))
            {
                _logger.LogWarning("Payment received for expired Booking ID {BookingId}. Flagging for refund reconciliation.", bookingId);
                var existingPayment = await _context.Payments.FirstOrDefaultAsync(p => p.BookingId == bookingId);
                if (existingPayment != null)
                {
                    existingPayment.PaymentStatus = "RequiresReview";
                    _context.Payments.Update(existingPayment);
                    await _context.SaveChangesAsync();
                }
                throw new InvalidOperationException($"Đơn đặt vé {booking.BookingCode} đã quá hạn thanh toán. Hệ thống đã ghi nhận để đối soát hoàn tiền.");
            }

            var seatIds = booking.BookingSeats.Select(bs => bs.SeatId).ToList();

            // Conflict check: Ensure seats are not already sold to another Confirmed/Paid booking
            var conflictingBooking = await _context.BookingSeats
                .Include(bs => bs.Booking)
                .Where(bs => seatIds.Contains(bs.SeatId) 
                          && bs.Booking.ShowtimeId == booking.ShowtimeId 
                          && bs.BookingId != bookingId 
                          && (bs.Booking.BookingStatus == "Confirmed" || bs.Booking.BookingStatus == "Paid" || bs.Booking.BookingStatus == "CheckedIn"))
                .FirstOrDefaultAsync();

            if (conflictingBooking != null)
            {
                _logger.LogCritical("DOUBLE-BOOKING PREVENTED: Booking {BookingId} expired and seats were sold to Booking {OtherBookingId}. Marking payment for refund.",
                    bookingId, conflictingBooking.BookingId);

                var existingPayment = await _context.Payments.FirstOrDefaultAsync(p => p.BookingId == bookingId);
                if (existingPayment != null)
                {
                    existingPayment.PaymentStatus = "RefundPending";
                    _context.Payments.Update(existingPayment);
                    await _context.SaveChangesAsync();
                }

                throw new InvalidOperationException($"Ghế của đơn hàng {booking.BookingCode} đã được bán cho khách hàng khác do quá hạn thanh toán. Vui lòng liên hệ hỗ trợ để được hoàn tiền.");
            }

            using var transaction = (_context.Database.IsRelational() && _context.Database.CurrentTransaction == null) 
                ? await _context.Database.BeginTransactionAsync() 
                : null;
            try
            {
                booking.BookingStatus = "Confirmed";
                booking.QRCodeUrl = $"https://api.qrserver.com/v1/create-qr-code/?size=200x200&data={booking.BookingCode}";
                _context.Bookings.Update(booking);

                // Update or create payment
                var payment = await _context.Payments.FirstOrDefaultAsync(p => p.BookingId == bookingId);
                if (payment == null)
                {
                    payment = new Payment
                    {
                        BookingId = bookingId,
                        Amount = booking.TotalAmount,
                        PaymentMethod = "VietQR",
                        PaymentStatus = "Paid",
                        PaymentDate = DateTime.UtcNow
                    };
                    await _context.Payments.AddAsync(payment);
                }
                else
                {
                    payment.PaymentStatus = "Paid";
                    payment.PaymentDate = DateTime.UtcNow;
                    _context.Payments.Update(payment);
                }
                await _context.SaveChangesAsync();

                // Complete transactions
                var txs = await _context.PaymentTransactions
                    .Where(t => t.PaymentId == payment.PaymentId)
                    .ToListAsync();

                foreach (var tx in txs)
                {
                    tx.Status = "Paid";
                    tx.ResponseCode = "00";
                    tx.ResponseMessage = "Paid";
                    _context.PaymentTransactions.Update(tx);
                }
                await _context.SaveChangesAsync();

                // Increment promo usage safely inside transaction
                var promoLink = await _context.BookingPromotions.FirstOrDefaultAsync(bp => bp.BookingId == booking.BookingId);
                if (promoLink != null)
                {
                    if (_context.Database.IsRelational())
                    {
                        var affected = await _context.Database.ExecuteSqlRawAsync(
                            "UPDATE Promotions SET CurrentUsage = CurrentUsage + 1 WHERE PromotionId = {0} AND (MaxUsage = 0 OR CurrentUsage < MaxUsage)",
                            promoLink.PromotionId);
                        if (affected == 0)
                        {
                            var promoCheck = await _context.Promotions.FindAsync(promoLink.PromotionId);
                            if (promoCheck != null && promoCheck.MaxUsage > 0 && promoCheck.CurrentUsage >= promoCheck.MaxUsage)
                            {
                                throw new InvalidOperationException("Chương trình khuyến mãi đã đạt giới hạn lượt sử dụng.");
                            }
                        }
                    }
                    else
                    {
                        var promo = await _context.Promotions.FindAsync(promoLink.PromotionId);
                        if (promo != null)
                        {
                            if (promo.MaxUsage > 0 && promo.CurrentUsage >= promo.MaxUsage)
                            {
                                throw new InvalidOperationException("Chương trình khuyến mãi đã đạt giới hạn lượt sử dụng.");
                            }
                            promo.CurrentUsage++;
                            _context.Promotions.Update(promo);
                            await _context.SaveChangesAsync();
                        }
                    }

                    // Record UserPromotion usage log
                    var userPromo = new UserPromotion
                    {
                        UserId = booking.UserId,
                        PromotionId = promoLink.PromotionId,
                        IsUsed = true,
                        UsedAt = DateTime.UtcNow
                    };
                    await _context.UserPromotions.AddAsync(userPromo);
                    await _context.SaveChangesAsync();
                }

                // Create pending earn loyalty points transaction
                var loyaltyService = _serviceProvider?.GetService(typeof(ILoyaltyService)) as ILoyaltyService;
                if (loyaltyService != null)
                {
                    await loyaltyService.CreatePendingEarnPointsAsync(booking.UserId, booking.BookingId, booking.TotalAmount);
                }

                if (transaction != null)
                {
                    await transaction.CommitAsync();
                }

                _logger.LogInformation("VietQR Payment confirmed successfully. Booking Code: {BookingCode}", booking.BookingCode);
                await LogAuditAsync(booking.UserId, "ConfirmPayment", "Payments", payment.PaymentId);

                // Record completed hold in Anti Seat Holding Abuse engine
                var seatHoldPolicyService = _serviceProvider?.GetService(typeof(ISeatHoldPolicyService)) as ISeatHoldPolicyService;
                if (seatHoldPolicyService != null)
                {
                    await seatHoldPolicyService.RecordHoldCompletedAsync(booking.BookingId);
                }

                // Unlock seats on in-memory distributed cache and broadcast
                var seatLockService = _serviceProvider?.GetService(typeof(ISeatLockService)) as ISeatLockService;
                if (seatLockService != null)
                {
                    seatIds = booking.BookingSeats.Select(bs => bs.SeatId).ToList();
                    await seatLockService.UnlockBookingSeatsAsync(booking.BookingId, booking.ShowtimeId, seatIds);

                    var hubContext = _serviceProvider?.GetService(typeof(IHubContext<SeatHub>)) as IHubContext<SeatHub>;
                    if (hubContext != null)
                    {
                        await hubContext.Clients.All.SendAsync("BookingConfirmed", booking.ShowtimeId, seatIds);
                    }
                }

                return new PaymentResponseDto
                {
                    PaymentId = payment.PaymentId,
                    BookingId = bookingId,
                    Amount = payment.Amount,
                    PaymentStatus = payment.PaymentStatus,
                    PaymentDate = payment.PaymentDate
                };
            }
            catch (Exception ex)
            {
                if (transaction != null)
                {
                    await transaction.RollbackAsync();
                }
                _logger.LogError(ex, "Failed to confirm bank transfer VietQR for Booking ID {BookingId}", bookingId);
                throw;
            }
        }

        /// <summary>
        /// Sweeps expired VietQR payments and auto-releases locked seats (10-minute hold threshold).
        /// </summary>
        public async Task ExpirePendingPaymentsAsync()
        {
            var holdDuration = _configuration.GetValue<int>("SeatHoldPolicy:HoldDurationMinutes", 10);
            var threshold = DateTime.UtcNow.AddMinutes(-holdDuration);
            var now = DateTime.UtcNow;
            _logger.LogInformation("Running expired VietQR payments sweep for entries created before {Threshold}", threshold);

            using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                var expiredPayments = await _context.Payments
                    .Include(p => p.Booking).ThenInclude(b => b.BookingSeats)
                    .Where(p => p.PaymentStatus == "Pending" && 
                                (p.Booking != null 
                                    ? (p.Booking.ExpiresAt != null ? p.Booking.ExpiresAt <= now : p.Booking.CreatedAt < threshold)
                                    : p.PaymentDate < threshold))
                    .ToListAsync();

                if (!expiredPayments.Any()) return;

                var seatLockService = _serviceProvider.GetService(typeof(ISeatLockService)) as ISeatLockService;
                var seatHoldPolicyService = _serviceProvider.GetService(typeof(ISeatHoldPolicyService)) as ISeatHoldPolicyService;
                var loyaltyService = _serviceProvider.GetService(typeof(ILoyaltyService)) as ILoyaltyService;
                var hubContext = _serviceProvider.GetService(typeof(IHubContext<SeatHub>)) as IHubContext<SeatHub>;

                foreach (var payment in expiredPayments)
                {
                    payment.PaymentStatus = "Expired";
                    _context.Payments.Update(payment);

                    if (payment.Booking != null && payment.Booking.BookingStatus == "Pending")
                    {
                        payment.Booking.BookingStatus = "Expired";
                        _context.Bookings.Update(payment.Booking);

                        if (seatHoldPolicyService != null)
                        {
                            await seatHoldPolicyService.RecordHoldExpiredAsync(payment.Booking.BookingId);
                        }

                        if (loyaltyService != null)
                        {
                            await loyaltyService.RefundRedeemedPointsAsync(payment.Booking.BookingId);
                        }

                        if (seatLockService != null)
                        {
                            var seatIds = payment.Booking.BookingSeats.Select(bs => bs.SeatId).ToList();
                            await seatLockService.UnlockBookingSeatsAsync(payment.Booking.BookingId, payment.Booking.ShowtimeId, seatIds);
                        }
                    }

                    // Expire Transactions
                    var txs = await _context.PaymentTransactions.Where(t => t.PaymentId == payment.PaymentId).ToListAsync();
                    foreach (var tx in txs)
                    {
                        tx.Status = "Expired";
                        _context.PaymentTransactions.Update(tx);
                    }
                }

                await _context.SaveChangesAsync();
                await transaction.CommitAsync();

                _logger.LogInformation("Successfully expired {Count} pending payments.", expiredPayments.Count);
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error sweeping expired VietQR payments.");
                throw;
            }
        }

        #endregion

        #region Backward Compatibility Interfaces

        public async Task<string> CreateVietQRPaymentUrlAsync(int bookingId)
        {
            var res = await CreateVietQRPaymentAsync(bookingId);
            return res.QrImageUrl;
        }

        public async Task<string> CreateVNPayPaymentUrlAsync(int bookingId, string ipAddress)
        {
            var res = await CreateVietQRPaymentAsync(bookingId);
            return res.QrImageUrl;
        }

        public async Task<string> RetryPaymentUrlAsync(int bookingId, string gatewayName, string ipAddress)
        {
            var res = await CreateVietQRPaymentAsync(bookingId);
            return res.QrImageUrl;
        }

        public async Task<PaymentResponseDto> ProcessSePayWebhookAsync(SePayWebhookDto dto)
        {
            _logger.LogInformation("Processing SePay Webhook for transaction {Id}, type {Type}, amount {Amount}, content: {Content}", dto.Id, dto.TransferType, dto.TransferAmount, dto.Content);

            // Xử lý luồng tiền ra (Outgoing transfer - hoàn tiền / chi tiền)
            if (dto.TransferType != null && dto.TransferType.Equals("out", StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogInformation("Processing SePay outgoing transfer webhook for transaction {Id}, amount {Amount}, content: {Content}", dto.Id, dto.TransferAmount, dto.Content);

                // Trích xuất mã đơn vé đoàn từ nội dung hoàn tiền (VD: HOAN TIEN GB-20261013-0001 hoặc HOAN TIEN GB202610130001)
                var outGroupMatch = Regex.Match(dto.Content ?? "", @"(GB-\d{8}-\d{4}|GB\d{12}|PAY-GB-\d{8}-\d{4}-\d{2})", RegexOptions.IgnoreCase);
                if (outGroupMatch.Success)
                {
                    var groupCodeRaw = outGroupMatch.Value;
                    string groupCode = groupCodeRaw;
                    if (!groupCodeRaw.Contains("-") && groupCodeRaw.Length == 14)
                    {
                        groupCode = $"{groupCodeRaw.Substring(0, 2)}-{groupCodeRaw.Substring(2, 8)}-{groupCodeRaw.Substring(10, 4)}";
                    }
                    else if (groupCodeRaw.StartsWith("PAY-", StringComparison.OrdinalIgnoreCase))
                    {
                        var parts = groupCodeRaw.Split('-');
                        if (parts.Length >= 4) groupCode = $"{parts[1]}-{parts[2]}-{parts[3]}";
                    }

                    var groupRequest = await _context.GroupSaleRequests
                        .Include(g => g.Payments)
                        .FirstOrDefaultAsync(g => g.RequestCode.ToUpper() == groupCode.ToUpper());

                    if (groupRequest != null)
                    {
                        var txIdStr = dto.Id.ToString();
                        var alreadyRefunded = groupRequest.Payments.Any(p => p.PaymentType == "Refund" && (p.Status == "Refunded" || p.Status == "Paid") && p.TransactionReference == txIdStr);
                        if (alreadyRefunded || groupRequest.PaymentStatus == "Refunded")
                        {
                            _logger.LogWarning("SePay refund transaction {TxId} for group request {Code} was already refunded.", txIdStr, groupCode);
                            return new PaymentResponseDto
                            {
                                PaymentId = groupRequest.Id,
                                BookingId = groupRequest.Id,
                                Amount = dto.TransferAmount,
                                PaymentStatus = "Refunded",
                                PaymentDate = DateTime.UtcNow
                            };
                        }

                        var groupBookingService = _serviceProvider.GetService(typeof(IGroupBookingService)) as IGroupBookingService;
                        if (groupBookingService != null)
                        {
                            var confirmResult = await groupBookingService.ConfirmRefundAsync(groupRequest.Id, new GroupBookingConfirmRefundDto
                            {
                                TransactionReference = txIdStr,
                                Notes = $"Tự động đối soát hoàn tiền qua SePay Webhook tiền ra (GD #{txIdStr}, {dto.TransferAmount:N0}đ)"
                            }, groupRequest.UserId ?? 1);

                            if (confirmResult.IsSuccess)
                            {
                                _logger.LogInformation("Successfully confirmed refund for group booking {Code} via SePay outgoing webhook #{TxId}", groupCode, txIdStr);
                                return new PaymentResponseDto
                                {
                                    PaymentId = groupRequest.Id,
                                    BookingId = groupRequest.Id,
                                    Amount = dto.TransferAmount,
                                    PaymentStatus = "Refunded",
                                    PaymentDate = DateTime.UtcNow
                                };
                            }
                            else
                            {
                                _logger.LogWarning("ConfirmRefundAsync failed via SePay webhook for {Code}: {Msg}", groupCode, confirmResult.Message);
                            }
                        }
                    }
                }

                // Tiền chi ra không khớp mã vé đoàn nào hoặc là giao dịch chi khác của tài khoản rạp
                return new PaymentResponseDto
                {
                    PaymentId = 0,
                    BookingId = 0,
                    Amount = dto.TransferAmount,
                    PaymentStatus = "Ignored",
                    PaymentDate = DateTime.UtcNow
                };
            }

            if (dto.TransferType != null && !dto.TransferType.Equals("in", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Chỉ chấp nhận các giao dịch chuyển tiền vào (in) hoặc hoàn tiền ra (out).");
            }

            // Extract booking code or group booking code from transfer message content (e.g. BK-20260603-086362 or GB-20261013-0001 or GB202610130001)
            var groupMatch = Regex.Match(dto.Content ?? "", @"(GB-\d{8}-\d{4}|GB\d{12}|PAY-GB-\d{8}-\d{4}-\d{2})", RegexOptions.IgnoreCase);
            if (groupMatch.Success)
            {
                var groupCodeRaw = groupMatch.Value;
                // Normalize code (e.g. GB202610130001 -> GB-20261013-0001)
                string groupCode = groupCodeRaw;
                if (!groupCodeRaw.Contains("-") && groupCodeRaw.Length == 14)
                {
                    groupCode = $"{groupCodeRaw.Substring(0, 2)}-{groupCodeRaw.Substring(2, 8)}-{groupCodeRaw.Substring(10, 4)}";
                }
                else if (groupCodeRaw.StartsWith("PAY-", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = groupCodeRaw.Split('-');
                    if (parts.Length >= 4) groupCode = $"{parts[1]}-{parts[2]}-{parts[3]}";
                }

                var groupRequest = await _context.GroupSaleRequests
                    .Include(g => g.Payments)
                    .Include(g => g.Logs)
                    .FirstOrDefaultAsync(g => g.RequestCode.ToUpper() == groupCode.ToUpper());

                if (groupRequest == null)
                {
                    throw new KeyNotFoundException($"Không tìm thấy đơn vé đoàn với mã code: {groupCode}");
                }

                // Idempotency: verify if this SePay transaction was already processed
                var txIdStr = dto.Id.ToString();
                var alreadyProcessed = groupRequest.Payments.Any(p => p.TransactionReference == txIdStr && p.Status == "Paid");
                if (alreadyProcessed)
                {
                    _logger.LogWarning("SePay transaction {TxId} for group request {Code} was already processed.", txIdStr, groupCode);
                    return new PaymentResponseDto
                    {
                        PaymentId = groupRequest.Id,
                        BookingId = groupRequest.Id,
                        Amount = dto.TransferAmount,
                        PaymentStatus = "Paid",
                        PaymentDate = DateTime.UtcNow
                    };
                }

                // Find pending payment or create new
                var pendingPayment = groupRequest.Payments.FirstOrDefault(p => p.Status == "Pending");
                if (pendingPayment != null)
                {
                    pendingPayment.Status = "Paid";
                    pendingPayment.TransactionReference = txIdStr;
                    pendingPayment.ConfirmedAt = DateTime.UtcNow;
                    pendingPayment.Notes = $"Xác nhận tự động qua SePay Webhook. GD #{dto.Id}.";
                }
                else
                {
                    var pCount = groupRequest.Payments.Count + 1;
                    pendingPayment = new GroupBookingPayment
                    {
                        GroupSaleRequestId = groupRequest.Id,
                        PaymentCode = $"PAY-{groupRequest.RequestCode}-{pCount:D2}",
                        PaymentType = groupRequest.PaidAmount > 0 ? "Remaining" : "Deposit",
                        Amount = dto.TransferAmount,
                        PaymentMethod = "VietQR",
                        Status = "Paid",
                        TransactionReference = txIdStr,
                        Notes = $"Xác nhận tự động qua SePay Webhook. GD #{dto.Id}.",
                        ConfirmedAt = DateTime.UtcNow,
                        CreatedAt = DateTime.UtcNow
                    };
                    _context.GroupBookingPayments.Add(pendingPayment);
                }

                groupRequest.PaidAmount += dto.TransferAmount;
                groupRequest.RemainingAmount = Math.Max(0, (groupRequest.TotalAmount ?? 0) - groupRequest.PaidAmount);

                if (groupRequest.PaidAmount >= (groupRequest.TotalAmount ?? 0))
                {
                    groupRequest.PaymentStatus = "Paid";
                }
                else if (groupRequest.PaidAmount > 0)
                {
                    groupRequest.PaymentStatus = "PartiallyPaid";
                    groupRequest.TicketStatus = "Unissued";
                }

                // Auto-confirm reservation / hold seats if deposit requirement met and awaiting payment
                var requiredDeposit = groupRequest.DepositAmount ?? Math.Round((groupRequest.TotalAmount ?? 0) * 0.3m, 0);
                if (groupRequest.Status == "AwaitingPayment" && groupRequest.PaidAmount >= requiredDeposit)
                {
                    groupRequest.Status = "Confirmed";
                }

                // Auto-issue tickets ONLY when full 100% total amount has been collected
                if (groupRequest.PaidAmount >= (groupRequest.TotalAmount ?? 0) && groupRequest.TicketStatus == "Unissued")
                {
                    var groupBookingService = _serviceProvider.GetService(typeof(IGroupBookingService)) as IGroupBookingService;
                    if (groupBookingService != null)
                    {
                        await groupBookingService.IssueTicketsAsync(groupRequest.Id, groupRequest.UserId ?? 1);
                    }
                }

                groupRequest.UpdatedAt = DateTime.UtcNow;

                _context.GroupBookingLogs.Add(new GroupBookingLog
                {
                    GroupSaleRequestId = groupRequest.Id,
                    Action = "WebhookPaymentConfirmed",
                    PreviousStatus = groupRequest.Status,
                    NewStatus = groupRequest.Status,
                    Notes = (groupRequest.Status == "Expired" || groupRequest.Status == "Cancelled")
                        ? $"Cảnh báo: Nhận tiền chuyển khoản {dto.TransferAmount:N0}đ qua SePay (GD: {txIdStr}) khi đơn đã {groupRequest.Status}. Vui lòng liên hệ khách và hoàn tiền theo quy định."
                        : $"Hệ thống tự động xác nhận chuyển khoản {dto.TransferAmount:N0}đ qua SePay (Mã GD: {txIdStr}). Tổng đã thu: {groupRequest.PaidAmount:N0}đ.",
                    CreatedAt = DateTime.UtcNow
                });

                await _context.SaveChangesAsync();
                _logger.LogInformation("Successfully processed SePay payment {Amount} for group booking {Code}", dto.TransferAmount, groupCode);

                try
                {
                    var notifHub = _serviceProvider.GetService(typeof(IHubContext<NotificationHub>)) as IHubContext<NotificationHub>;
                    if (notifHub != null)
                    {
                        await notifHub.Clients.All.SendAsync("GroupBookingPaymentUpdated", new
                        {
                            groupBookingId = groupRequest.Id,
                            requestCode = groupRequest.RequestCode,
                            paidAmount = groupRequest.PaidAmount,
                            remainingAmount = groupRequest.RemainingAmount,
                            paymentStatus = groupRequest.PaymentStatus,
                            status = groupRequest.Status,
                            ticketStatus = groupRequest.TicketStatus,
                            amountReceived = dto.TransferAmount
                        });
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to broadcast GroupBookingPaymentUpdated via NotificationHub");
                }

                return new PaymentResponseDto
                {
                    PaymentId = pendingPayment.Id,
                    BookingId = groupRequest.Id,
                    Amount = dto.TransferAmount,
                    PaymentStatus = "Paid",
                    PaymentDate = DateTime.UtcNow
                };
            }

            // Extract regular booking code from transfer message content (e.g. sepayXXXXXX or BK-20260603-086362)
            var match = Regex.Match(dto.Content ?? "", @"(sepay[a-zA-Z0-9]+|BK-\d{8}-[A-Z0-9]{6})", RegexOptions.IgnoreCase);
            if (!match.Success)
            {
                throw new ArgumentException("Nội dung chuyển khoản không chứa mã đặt vé hợp lệ.");
            }

            var bookingCode = match.Value;
            var booking = await _context.Bookings
                .FirstOrDefaultAsync(b => b.BookingCode.ToLower() == bookingCode.ToLower());

            if (booking == null)
            {
                throw new KeyNotFoundException($"Không tìm thấy đơn đặt vé với mã code: {bookingCode}");
            }

            var regBookingTxId = dto.Id.ToString();

            // Idempotency: verify if this SePay transaction was already processed for regular booking
            var alreadyProcessedTx = await _context.PaymentTransactions
                .FirstOrDefaultAsync(pt => pt.TransactionReference == regBookingTxId && pt.Status == "Paid");
            if (alreadyProcessedTx != null)
            {
                _logger.LogWarning("SePay transaction {TxId} for booking {Code} was already processed.", regBookingTxId, bookingCode);
                var existingPayment = await _context.Payments.FirstOrDefaultAsync(p => p.BookingId == booking.BookingId);
                return new PaymentResponseDto
                {
                    PaymentId = existingPayment?.PaymentId ?? 0,
                    BookingId = booking.BookingId,
                    Amount = booking.TotalAmount,
                    PaymentStatus = "Paid",
                    PaymentDate = existingPayment?.PaymentDate ?? DateTime.UtcNow
                };
            }

            if (booking.BookingStatus == "Confirmed" || booking.BookingStatus == "Paid")
            {
                _logger.LogWarning("Booking {BookingCode} has already been paid/confirmed.", bookingCode);
                var existingPayment = await _context.Payments.FirstOrDefaultAsync(p => p.BookingId == booking.BookingId);
                return new PaymentResponseDto
                {
                    PaymentId = existingPayment?.PaymentId ?? 0,
                    BookingId = booking.BookingId,
                    Amount = booking.TotalAmount,
                    PaymentStatus = "Paid",
                    PaymentDate = existingPayment?.PaymentDate ?? DateTime.UtcNow
                };
            }

            if (dto.TransferAmount < booking.TotalAmount)
            {
                throw new InvalidOperationException($"Số tiền chuyển khoản ({dto.TransferAmount} VND) không đủ so với tổng tiền vé ({booking.TotalAmount} VND).");
            }

            var now = DateTime.UtcNow;
            bool isExpired = booking.BookingStatus == "Expired" || (booking.ExpiresAt != null && booking.ExpiresAt <= now);
            bool isCancelled = booking.BookingStatus == "Cancelled";

            // Handle late webhook where booking expired or was cancelled before webhook arrived
            if (isExpired || isCancelled)
            {
                _logger.LogWarning("Received legitimate payment for {Status} booking {BookingCode} via SePay #{TxId}. Routing to review/refund without reviving booking.",
                    booking.BookingStatus, bookingCode, regBookingTxId);

                // Never resurrect expired bookings with new locks. Record as RequiresReview for refund reconciliation.
                var refundPayment = await _context.Payments.FirstOrDefaultAsync(p => p.BookingId == booking.BookingId);
                if (refundPayment == null)
                {
                    refundPayment = new Payment
                    {
                        BookingId = booking.BookingId,
                        Amount = dto.TransferAmount,
                        PaymentMethod = "VietQR",
                        PaymentStatus = "RequiresReview",
                        PaymentDate = DateTime.UtcNow
                    };
                    await _context.Payments.AddAsync(refundPayment);
                }
                else
                {
                    refundPayment.PaymentStatus = "RequiresReview";
                    refundPayment.PaymentDate = DateTime.UtcNow;
                    _context.Payments.Update(refundPayment);
                }

                var tx = await _context.PaymentTransactions
                    .FirstOrDefaultAsync(t => t.TransactionReference == regBookingTxId && t.PaymentId == refundPayment.PaymentId);
                if (tx == null)
                {
                    tx = new PaymentTransaction
                    {
                        PaymentId = refundPayment.PaymentId,
                        TransactionReference = regBookingTxId,
                        GatewayName = "VietQR",
                        Amount = dto.TransferAmount,
                        Status = "RequiresReview",
                        ResponseCode = "LATE_PAYMENT",
                        ResponseMessage = $"Thanh toán nhận sau khi đơn đã {(isCancelled ? "bị hủy" : "hết hạn")}. Chuyển sang hàng đợi đối soát hoàn tiền.",
                        CreatedAt = DateTime.UtcNow
                    };
                    await _context.PaymentTransactions.AddAsync(tx);
                }
                else
                {
                    tx.Status = "RequiresReview";
                    tx.ResponseCode = "LATE_PAYMENT";
                    tx.ResponseMessage = $"Thanh toán nhận sau khi đơn đã {(isCancelled ? "bị hủy" : "hết hạn")}.";
                    _context.PaymentTransactions.Update(tx);
                }

                await _context.SaveChangesAsync();

                // Clear any violation penalty so the customer is not unfairly penalized
                var holdPolicyService = _serviceProvider.GetService(typeof(ISeatHoldPolicyService)) as ISeatHoldPolicyService;
                if (holdPolicyService != null)
                {
                    await holdPolicyService.RecordHoldCompletedAsync(booking.BookingId);
                }

                await LogAuditAsync(booking.UserId, "LatePaymentRequiresReview", "Bookings", booking.BookingId);

                return new PaymentResponseDto
                {
                    PaymentId = refundPayment.PaymentId,
                    BookingId = booking.BookingId,
                    Amount = dto.TransferAmount,
                    PaymentStatus = "RequiresReview",
                    PaymentDate = DateTime.UtcNow
                };
            }

            // Normal pending booking payment: confirm payment and associate transaction reference
            var confirmed = await ConfirmPaymentAsync(booking.BookingId);

            var pendingTx = await _context.PaymentTransactions
                .FirstOrDefaultAsync(t => t.PaymentId == confirmed.PaymentId && (t.TransactionReference == booking.BookingCode || t.TransactionReference == regBookingTxId));
            if (pendingTx != null)
            {
                pendingTx.TransactionReference = regBookingTxId;
                pendingTx.Status = "Paid";
                pendingTx.ResponseCode = "00";
                pendingTx.ResponseMessage = "Paid via SePay Webhook";
                _context.PaymentTransactions.Update(pendingTx);
                await _context.SaveChangesAsync();
            }

            return confirmed;
        }

        #endregion

        #region Private Audit Helper

        private async Task LogAuditAsync(int? userId, string action, string tableName, int recordId)
        {
            try
            {
                var log = new AuditLog
                {
                    UserId = userId,
                    Action = action,
                    TableName = tableName,
                    RecordId = recordId,
                    CreatedAt = DateTime.UtcNow
                };
                await _paymentRepository.AddAuditLogAsync(log);
                await _paymentRepository.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to write audit log entry.");
            }
        }

        #endregion
    }
}
