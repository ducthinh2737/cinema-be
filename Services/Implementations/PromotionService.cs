using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using AutoMapper;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using CinemaBooking.API.Models.Promotions;
using CinemaBooking.API.Models.Bookings;
using CinemaBooking.API.Models.Showtimes;
using CinemaBooking.API.Models.Users;
using CinemaBooking.API.DTOs.Promotions;
using CinemaBooking.API.DTOs.Common;
using CinemaBooking.API.Repositories.Interfaces;
using CinemaBooking.API.Services.Interfaces;
using CinemaBooking.API.Domain.Policies;

namespace CinemaBooking.API.Services.Implementations
{
    public class PromotionService : IPromotionService
    {
        private readonly IPromotionRepository _promotionRepository;
        private readonly IMapper _mapper;
        private readonly ICurrentUserService? _currentUserService;
        private readonly IConfiguration? _configuration;
        private readonly IHttpContextAccessor? _httpContextAccessor;
        private static readonly ConcurrentDictionary<int, SemaphoreSlim> _promoLocks = new();

        public PromotionService(
            IPromotionRepository promotionRepository, 
            IMapper mapper,
            ICurrentUserService? currentUserService = null,
            IConfiguration? configuration = null,
            IHttpContextAccessor? httpContextAccessor = null)
        {
            _promotionRepository = promotionRepository;
            _mapper = mapper;
            _currentUserService = currentUserService;
            _configuration = configuration;
            _httpContextAccessor = httpContextAccessor;
        }

        public async Task<PagedResultDto<PromotionDto>> GetPagedPromotionsAsync(PromotionQueryParameters queryParams)
        {
            var (promotions, totalCount) = await _promotionRepository.GetPagedPromotionsAsync(queryParams);
            var dtos = _mapper.Map<List<PromotionDto>>(promotions);

            return new PagedResultDto<PromotionDto>
            {
                Items = dtos,
                PageNumber = queryParams.PageNumber,
                PageSize = queryParams.PageSize,
                TotalCount = totalCount
            };
        }

        public async Task<PromotionDto?> GetPromotionByIdAsync(int id)
        {
            var promotion = await _promotionRepository.GetPromotionByIdAsync(id);
            return _mapper.Map<PromotionDto>(promotion);
        }

        public async Task<PromotionDto> CreatePromotionAsync(PromotionCreateDto createDto)
        {
            if (string.IsNullOrWhiteSpace(createDto.PromoCode))
            {
                throw new ArgumentException("Mã khuyến mãi (PromoCode) không được để trống.");
            }

            var cleanCode = createDto.PromoCode.Trim();
            if (await _promotionRepository.PromoCodeExistsAsync(cleanCode))
            {
                throw new ArgumentException($"Mã khuyến mãi '{cleanCode}' đã tồn tại trong hệ thống (không phân biệt chữ hoa/thường).");
            }

            if (string.IsNullOrWhiteSpace(createDto.Name))
            {
                throw new ArgumentException("Tên chương trình khuyến mãi không được để trống.");
            }

            if (createDto.StartDate >= createDto.EndDate)
            {
                throw new ArgumentException("Thời gian kết thúc phải sau thời gian bắt đầu.");
            }

            if (!Enum.TryParse<PromotionType>(createDto.DiscountType, true, out var discountType))
            {
                throw new ArgumentException("Loại giảm giá không hợp lệ. Chỉ chấp nhận Percentage, FixedAmount, SpecialPrice, hoặc Combo.");
            }

            if (createDto.MaxUsage < 0)
            {
                throw new ArgumentException("Giới hạn lượt sử dụng không được âm (0 là không giới hạn).");
            }

            if (createDto.MaxUsagePerUser <= 0)
            {
                throw new ArgumentException("Giới hạn lượt sử dụng trên mỗi khách hàng phải lớn hơn 0.");
            }

            // Validate business rules
            bool isDraft = string.Equals(createDto.Status?.Trim(), "Draft", StringComparison.OrdinalIgnoreCase);
            bool isActivePublishing = !isDraft && createDto.IsActive;
            ValidatePromotionBusinessRules(
                discountType,
                createDto.DiscountValue,
                createDto.MaxDiscountAmount,
                createDto.MinimumOrderValue,
                createDto.MaxDiscountPercentOfOrder,
                createDto.MinimumPayableAmount,
                createDto.AllowZeroPayment,
                isActivePublishing);

            // Validate foreign key constraints in conditions
            if (createDto.PromotionConditions != null && createDto.PromotionConditions.Any())
            {
                foreach (var cond in createDto.PromotionConditions)
                {
                    await ValidateConditionForeignKeyAsync(cond);
                }
            }

            var promotion = _mapper.Map<Promotion>(createDto);
            promotion.PromoCode = cleanCode;
            promotion.DiscountType = discountType;
            promotion.CurrentUsage = 0;
            promotion.CreatedAt = DateTime.UtcNow;

            var requestedStatus = createDto.Status?.Trim();
            if (isDraft)
            {
                promotion.Status = "Draft";
                promotion.IsActive = false;
            }
            else if (string.Equals(requestedStatus, "Paused", StringComparison.OrdinalIgnoreCase))
            {
                promotion.Status = "Paused";
                promotion.IsActive = false;
            }
            else
            {
                if (DateTime.UtcNow > promotion.EndDate)
                {
                    throw new ArgumentException("Không thể tạo chương trình khuyến mãi ở trạng thái hoạt động khi thời gian kết thúc đã qua.");
                }
                promotion.IsActive = createDto.IsActive;
                promotion.Status = promotion.IsActive ? promotion.GetEffectiveStatus() : "Paused";
            }

            await _promotionRepository.AddPromotionAsync(promotion);
            await _promotionRepository.SaveChangesAsync();

            return _mapper.Map<PromotionDto>(promotion);
        }

        public async Task<PromotionDto?> UpdatePromotionAsync(int id, PromotionUpdateDto updateDto)
        {
            var promotion = await _promotionRepository.GetPromotionByIdAsync(id);
            if (promotion == null || promotion.IsDeleted) return null;

            if (string.IsNullOrWhiteSpace(updateDto.PromoCode))
            {
                throw new ArgumentException("Mã khuyến mãi (PromoCode) không được để trống.");
            }

            var cleanCode = updateDto.PromoCode.Trim();
            if (await _promotionRepository.PromoCodeExistsAsync(cleanCode, id))
            {
                throw new ArgumentException($"Mã khuyến mãi '{cleanCode}' đã tồn tại trong hệ thống (không phân biệt chữ hoa/thường).");
            }

            if (string.IsNullOrWhiteSpace(updateDto.Name))
            {
                throw new ArgumentException("Tên chương trình khuyến mãi không được để trống.");
            }

            if (updateDto.StartDate >= updateDto.EndDate)
            {
                throw new ArgumentException("Thời gian kết thúc phải sau thời gian bắt đầu.");
            }

            if (!Enum.TryParse<PromotionType>(updateDto.DiscountType, true, out var discountType))
            {
                throw new ArgumentException("Loại giảm giá không hợp lệ. Chỉ chấp nhận Percentage, FixedAmount, SpecialPrice, hoặc Combo.");
            }

            if (updateDto.MaxUsage < 0)
            {
                throw new ArgumentException("Giới hạn lượt sử dụng không được âm (0 là không giới hạn).");
            }

            if (updateDto.MaxUsage > 0 && promotion.CurrentUsage > 0 && updateDto.MaxUsage < promotion.CurrentUsage)
            {
                throw new InvalidOperationException($"Không thể giảm giới hạn lượt sử dụng ({updateDto.MaxUsage}) xuống thấp hơn số lượt đã sử dụng thực tế ({promotion.CurrentUsage}).");
            }

            if (updateDto.MaxUsagePerUser <= 0)
            {
                throw new ArgumentException("Giới hạn lượt sử dụng trên mỗi khách hàng phải lớn hơn 0.");
            }

            // If promotion was already used in confirmed bookings, forbid altering financial conditions
            var hasUsage = await _promotionRepository.HasBookingUsageAsync(id);
            if (hasUsage)
            {
                if (promotion.DiscountType != discountType ||
                    promotion.DiscountValue != updateDto.DiscountValue ||
                    promotion.MaxDiscountAmount != updateDto.MaxDiscountAmount ||
                    promotion.MinimumOrderValue != updateDto.MinimumOrderValue ||
                    promotion.MaxDiscountPercentOfOrder != updateDto.MaxDiscountPercentOfOrder ||
                    promotion.MinimumPayableAmount != updateDto.MinimumPayableAmount ||
                    promotion.AllowZeroPayment != updateDto.AllowZeroPayment)
                {
                    throw new InvalidOperationException("Không thể thay đổi loại hoặc các điều kiện tài chính (giá trị giảm, mức giảm tối đa, đơn tối thiểu, giới hạn % đơn, mức thanh toán tối thiểu, quyền thanh toán 0đ) của chương trình khuyến mãi đã được áp dụng trong các đơn đặt vé.");
                }
            }

            // Validate business rules
            var requestedStatus = updateDto.Status?.Trim();
            bool isDraft = string.Equals(requestedStatus, "Draft", StringComparison.OrdinalIgnoreCase) || 
                (string.IsNullOrEmpty(requestedStatus) && string.Equals(promotion.Status, "Draft", StringComparison.OrdinalIgnoreCase));
            bool isActivePublishing = !isDraft && (updateDto.IsActive || string.Equals(requestedStatus, "Active", StringComparison.OrdinalIgnoreCase));
            ValidatePromotionBusinessRules(
                discountType,
                updateDto.DiscountValue,
                updateDto.MaxDiscountAmount,
                updateDto.MinimumOrderValue,
                updateDto.MaxDiscountPercentOfOrder,
                updateDto.MinimumPayableAmount,
                updateDto.AllowZeroPayment,
                isActivePublishing);

            // Validate foreign key constraints in conditions BEFORE mutating existing conditions
            if (updateDto.PromotionConditions != null && updateDto.PromotionConditions.Any())
            {
                foreach (var cond in updateDto.PromotionConditions)
                {
                    await ValidateConditionForeignKeyAsync(cond);
                }
            }

            // Update properties
            promotion.PromoCode = cleanCode;
            promotion.Name = updateDto.Name.Trim();
            promotion.Description = updateDto.Description;
            promotion.DiscountType = discountType;
            promotion.DiscountValue = updateDto.DiscountValue;
            promotion.MaxDiscountAmount = updateDto.MaxDiscountAmount;
            promotion.MinimumOrderValue = updateDto.MinimumOrderValue;
            promotion.MaxDiscountPercentOfOrder = updateDto.MaxDiscountPercentOfOrder;
            promotion.MinimumPayableAmount = updateDto.MinimumPayableAmount;
            promotion.AllowZeroPayment = updateDto.AllowZeroPayment;
            promotion.StartDate = updateDto.StartDate;
            promotion.EndDate = updateDto.EndDate;
            promotion.MaxUsage = updateDto.MaxUsage;
            promotion.MaxUsagePerUser = updateDto.MaxUsagePerUser;
            promotion.ImageUrl = updateDto.ImageUrl;
            promotion.IsAutoApply = updateDto.IsAutoApply;

            requestedStatus = updateDto.Status?.Trim();
            if (!string.IsNullOrEmpty(requestedStatus))
            {
                if (string.Equals(requestedStatus, "Draft", StringComparison.OrdinalIgnoreCase))
                {
                    promotion.Status = "Draft";
                    promotion.IsActive = false;
                }
                else if (string.Equals(requestedStatus, "Paused", StringComparison.OrdinalIgnoreCase))
                {
                    promotion.Status = "Paused";
                    promotion.IsActive = false;
                }
                else if (string.Equals(requestedStatus, "Active", StringComparison.OrdinalIgnoreCase))
                {
                    if (DateTime.UtcNow > promotion.EndDate)
                    {
                        throw new InvalidOperationException("Không thể chuyển sang trạng thái Hoạt động khi ngày kết thúc đã qua.");
                    }
                    promotion.IsActive = true;
                    promotion.Status = promotion.GetEffectiveStatus();
                }
            }

            // Update conditions only if provided in update payload
            if (updateDto.PromotionConditions != null)
            {
                promotion.PromotionConditions.Clear();
                foreach (var condDto in updateDto.PromotionConditions)
                {
                    var cond = _mapper.Map<PromotionCondition>(condDto);
                    promotion.PromotionConditions.Add(cond);
                }
            }

            await _promotionRepository.UpdatePromotionAsync(promotion);
            await _promotionRepository.SaveChangesAsync();

            return _mapper.Map<PromotionDto>(promotion);
        }

        public async Task<bool> DeletePromotionAsync(int id)
        {
            var promotion = await _promotionRepository.GetPromotionByIdAsync(id);
            if (promotion == null || promotion.IsDeleted) return false;

            // Soft delete to protect financial audit and booking history
            await _promotionRepository.DeletePromotionAsync(promotion);
            return await _promotionRepository.SaveChangesAsync();
        }

        public async Task<PromotionDto?> TogglePromotionStatusAsync(int id)
        {
            var promotion = await _promotionRepository.GetPromotionByIdAsync(id);
            if (promotion == null || promotion.IsDeleted) return null;

            if (string.Equals(promotion.Status, "Draft", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Chương trình khuyến mãi đang ở trạng thái Nháp (Draft). Vui lòng cập nhật trạng thái chương trình để phát hành thay vì bật/tắt nhanh.");
            }

            var effective = promotion.GetEffectiveStatus();
            if (effective == "Expired")
            {
                throw new InvalidOperationException("Chương trình khuyến mãi này đã hết hạn hoặc đã đạt giới hạn lượt sử dụng, không thể kích hoạt lại.");
            }

            if (!promotion.IsActive)
            {
                ValidatePromotionBusinessRules(
                    promotion.DiscountType,
                    promotion.DiscountValue,
                    promotion.MaxDiscountAmount,
                    promotion.MinimumOrderValue,
                    promotion.MaxDiscountPercentOfOrder,
                    promotion.MinimumPayableAmount,
                    promotion.AllowZeroPayment,
                    isActivePublishing: true);
            }

            promotion.IsActive = !promotion.IsActive;
            promotion.Status = promotion.IsActive ? promotion.GetEffectiveStatus() : "Paused";

            await _promotionRepository.UpdatePromotionAsync(promotion);
            await _promotionRepository.SaveChangesAsync();

            return _mapper.Map<PromotionDto>(promotion);
        }

        public async Task<PromotionDto?> DuplicatePromotionAsync(int id)
        {
            var original = await _promotionRepository.GetPromotionByIdAsync(id);
            if (original == null || original.IsDeleted) return null;

            // Generate unique promo code within 50 chars column limit
            var baseCode = original.PromoCode;
            if (baseCode.Length > 40)
            {
                baseCode = baseCode.Substring(0, 40);
            }
            var newCode = $"{baseCode}_COPY";
            int copyIndex = 1;
            while (await _promotionRepository.PromoCodeExistsAsync(newCode))
            {
                var suffix = $"_COPY{copyIndex++}";
                var availableBaseLen = Math.Min(baseCode.Length, 50 - suffix.Length);
                newCode = $"{baseCode.Substring(0, availableBaseLen)}{suffix}";
            }

            var duration = original.EndDate > original.StartDate
                ? original.EndDate - original.StartDate
                : TimeSpan.FromDays(30);

            var duplicate = new Promotion
            {
                PromoCode = newCode,
                Name = $"{original.Name} (Bản sao)",
                Description = original.Description,
                DiscountType = original.DiscountType,
                DiscountValue = original.DiscountValue,
                MaxDiscountAmount = original.MaxDiscountAmount,
                MinimumOrderValue = original.MinimumOrderValue,
                MaxDiscountPercentOfOrder = original.MaxDiscountPercentOfOrder,
                MinimumPayableAmount = original.MinimumPayableAmount,
                AllowZeroPayment = original.AllowZeroPayment,
                StartDate = DateTime.UtcNow,
                EndDate = DateTime.UtcNow.Add(duration),
                MaxUsage = original.MaxUsage,
                CurrentUsage = 0,
                MaxUsagePerUser = original.MaxUsagePerUser,
                ImageUrl = original.ImageUrl,
                Status = "Draft",
                IsAutoApply = original.IsAutoApply,
                IsActive = false,
                CreatedAt = DateTime.UtcNow,
                PromotionConditions = original.PromotionConditions.Select(c => new PromotionCondition
                {
                    ApplyType = c.ApplyType,
                    MovieId = c.MovieId,
                    ShowtimeId = c.ShowtimeId,
                    MemberLevelId = c.MemberLevelId,
                    CinemaId = c.CinemaId,
                    SeatTypeId = c.SeatTypeId,
                    HallTypeId = c.HallTypeId,
                    StartHour = c.StartHour,
                    EndHour = c.EndHour,
                    DaysOfWeek = c.DaysOfWeek
                }).ToList()
            };

            await _promotionRepository.AddPromotionAsync(duplicate);
            await _promotionRepository.SaveChangesAsync();

            return _mapper.Map<PromotionDto>(duplicate);
        }

        public async Task<PromotionStatisticsDto> GetStatisticsAsync()
        {
            return await _promotionRepository.GetStatisticsAsync();
        }

        public async Task<PromotionValidateResultDto> ValidatePromotionAsync(PromotionValidateDto validateDto)
        {
            if (string.IsNullOrWhiteSpace(validateDto.PromoCode))
            {
                return new PromotionValidateResultDto
                {
                    IsValid = false,
                    Message = "Mã khuyến mãi không được để trống.",
                    DiscountAmount = 0,
                    FinalAmount = validateDto.OrderAmount
                };
            }

            var promotion = await _promotionRepository.GetPromotionByCodeAsync(validateDto.PromoCode);
            if (promotion == null || promotion.IsDeleted)
            {
                return new PromotionValidateResultDto
                {
                    IsValid = false,
                    Message = "Mã khuyến mãi không tồn tại.",
                    DiscountAmount = 0,
                    FinalAmount = validateDto.OrderAmount
                };
            }

            List<decimal>? ticketPrices = null;
            decimal pointsDiscount = validateDto.PointsDiscountAmount ?? 0;
            if (validateDto.BookingId.HasValue && validateDto.BookingId.Value > 0)
            {
                var booking = await _promotionRepository.GetBookingByIdAsync(validateDto.BookingId.Value);
                if (booking != null)
                {
                    // Security check: verify booking ownership if user context available
                    if (_currentUserService != null && !string.IsNullOrEmpty(_currentUserService.UserId))
                    {
                        if (int.TryParse(_currentUserService.UserId, out int currentUserId))
                        {
                            bool isStaffOrAdmin = _httpContextAccessor?.HttpContext?.User?.IsInRole("Admin") == true 
                                || _httpContextAccessor?.HttpContext?.User?.IsInRole("Staff") == true;

                            if (!isStaffOrAdmin && booking.UserId != currentUserId)
                            {
                                return new PromotionValidateResultDto
                                {
                                    IsValid = false,
                                    Message = "Bạn không có quyền kiểm tra mã khuyến mãi cho đơn đặt vé của người khác.",
                                    DiscountAmount = 0,
                                    FinalAmount = validateDto.OrderAmount
                                };
                            }
                        }
                    }

                    validateDto.UserId = booking.UserId;
                    validateDto.ShowtimeId = booking.ShowtimeId;
                    validateDto.CinemaId = booking.Showtime?.Hall?.CinemaId;
                    validateDto.MovieId = booking.Showtime?.MovieId;
                    validateDto.HallTypeId = booking.Showtime?.Hall?.HallTypeId;
                    validateDto.SeatCount = booking.BookingSeats.Count;
                    validateDto.SeatTypeIds = booking.BookingSeats.Where(bs => bs.Seat != null).Select(bs => bs.Seat.SeatTypeId).Distinct().ToList();
                    validateDto.MemberLevelId = booking.User?.MemberTierId;

                    decimal seatSubtotal = booking.BookingSeats.Sum(bs => bs.UnitPrice);
                    decimal combosSubtotal = booking.OrderCombos.Sum(oc => oc.Price * oc.Quantity);
                    decimal serviceFee = booking.ServiceFee;

                    // Always overwrite OrderAmount with trusted server calculation
                    validateDto.OrderAmount = seatSubtotal + combosSubtotal + serviceFee;

                    if (!validateDto.PointsDiscountAmount.HasValue && booking.PointsDiscountAmount.HasValue)
                    {
                        pointsDiscount = booking.PointsDiscountAmount.Value;
                    }

                    var allowedSeatTypes = promotion.PromotionConditions
                        .Where(c => c.ApplyType == PromotionApplyType.SeatType && c.SeatTypeId.HasValue)
                        .Select(c => c.SeatTypeId.Value)
                        .ToList();

                    var eligibleSeats = allowedSeatTypes.Any()
                        ? booking.BookingSeats.Where(bs => bs.Seat != null && allowedSeatTypes.Contains(bs.Seat.SeatTypeId)).ToList()
                        : booking.BookingSeats.ToList();

                    ticketPrices = eligibleSeats.Select(s => s.UnitPrice).ToList();

                    decimal eligibleBaseAmount;
                    if (promotion.DiscountType == PromotionType.Combo)
                    {
                        eligibleBaseAmount = combosSubtotal;
                    }
                    else if (promotion.DiscountType == PromotionType.SpecialPrice)
                    {
                        eligibleBaseAmount = eligibleSeats.Sum(s => s.UnitPrice);
                    }
                    else if (promotion.PromotionConditions.Any(c => c.ApplyType == PromotionApplyType.All))
                    {
                        eligibleBaseAmount = seatSubtotal + combosSubtotal;
                    }
                    else
                    {
                        eligibleBaseAmount = allowedSeatTypes.Any() ? eligibleSeats.Sum(s => s.UnitPrice) : seatSubtotal;
                    }

                    return await ValidatePromotionInternalAsync(
                        validateDto, 
                        promotion, 
                        currentBookingId: validateDto.BookingId, 
                        eligibleAmount: eligibleBaseAmount,
                        individualTicketPrices: ticketPrices,
                        pointsDiscountAmount: pointsDiscount);
                }
            }

            return await ValidatePromotionInternalAsync(
                validateDto, 
                promotion, 
                currentBookingId: validateDto.BookingId,
                pointsDiscountAmount: pointsDiscount);
        }

        public async Task<PromotionApplyResultDto> ApplyPromotionAsync(PromotionApplyDto applyDto)
        {
            if (string.IsNullOrWhiteSpace(applyDto.PromoCode))
            {
                return new PromotionApplyResultDto
                {
                    IsSuccess = false,
                    Message = "Mã khuyến mãi không được để trống.",
                    DiscountAmount = 0,
                    NewTotalAmount = 0
                };
            }

            var booking = await _promotionRepository.GetBookingByIdAsync(applyDto.BookingId);
            if (booking == null)
            {
                return new PromotionApplyResultDto
                {
                    IsSuccess = false,
                    Message = "Không tìm thấy giao dịch đặt vé tương ứng.",
                    DiscountAmount = 0,
                    NewTotalAmount = 0
                };
            }

            // Verify booking ownership (P0: Security check against user identity in token)
            if (_currentUserService != null && !string.IsNullOrEmpty(_currentUserService.UserId))
            {
                if (int.TryParse(_currentUserService.UserId, out int currentUserId))
                {
                    bool isStaffOrAdmin = _httpContextAccessor?.HttpContext?.User?.IsInRole("Admin") == true 
                        || _httpContextAccessor?.HttpContext?.User?.IsInRole("Staff") == true;

                    if (!isStaffOrAdmin && booking.UserId != currentUserId)
                    {
                        return new PromotionApplyResultDto
                        {
                            IsSuccess = false,
                            Message = "Bạn không có quyền áp dụng mã khuyến mãi cho đơn đặt vé của người khác.",
                            DiscountAmount = booking.DiscountAmount,
                            NewTotalAmount = booking.TotalAmount
                        };
                    }
                }
            }

            if (booking.BookingStatus != "Pending")
            {
                return new PromotionApplyResultDto
                {
                    IsSuccess = false,
                    Message = $"Giao dịch đặt vé đang ở trạng thái '{booking.BookingStatus}'. Chỉ các đơn hàng Chờ thanh toán (Pending) mới có thể áp dụng mã khuyến mãi.",
                    DiscountAmount = booking.DiscountAmount,
                    NewTotalAmount = booking.TotalAmount
                };
            }

            // Validate 5-minute timeout hold limit
            if (booking.CreatedAt < DateTime.UtcNow.AddMinutes(-5))
            {
                return new PromotionApplyResultDto
                {
                    IsSuccess = false,
                    Message = "Giao dịch đặt vé đã hết thời hạn thanh toán (5 phút). Ghế đang được giải phóng.",
                    DiscountAmount = booking.DiscountAmount,
                    NewTotalAmount = booking.TotalAmount
                };
            }

            var promotion = await _promotionRepository.GetPromotionByCodeAsync(applyDto.PromoCode);
            if (promotion == null || promotion.IsDeleted)
            {
                return new PromotionApplyResultDto
                {
                    IsSuccess = false,
                    Message = "Mã khuyến mãi không tồn tại.",
                    DiscountAmount = booking.DiscountAmount,
                    NewTotalAmount = booking.TotalAmount
                };
            }

            // Calculate true base amount from reliable DB relations
            decimal seatSubtotal = booking.BookingSeats.Sum(bs => bs.UnitPrice);
            decimal combosSubtotal = booking.OrderCombos.Sum(oc => oc.Price * oc.Quantity);
            decimal serviceFee = booking.ServiceFee;
            decimal originalPreDiscountTotal = seatSubtotal + combosSubtotal + serviceFee;

            // Determine eligible base amount and scope (P1: Ticket vs Combo vs EntireOrder)
            decimal eligibleAmount = 0;
            List<decimal> eligibleTicketPrices = new();

            var allowedSeatTypes = promotion.PromotionConditions
                .Where(c => c.ApplyType == PromotionApplyType.SeatType && c.SeatTypeId.HasValue)
                .Select(c => c.SeatTypeId.Value)
                .ToList();

            var eligibleSeats = allowedSeatTypes.Any()
                ? booking.BookingSeats.Where(bs => bs.Seat != null && allowedSeatTypes.Contains(bs.Seat.SeatTypeId)).ToList()
                : booking.BookingSeats.ToList();

            if (promotion.DiscountType == PromotionType.Combo)
            {
                if (!booking.OrderCombos.Any())
                {
                    return new PromotionApplyResultDto
                    {
                        IsSuccess = false,
                        Message = "Đơn đặt vé không có sản phẩm bắp nước (Combo) để áp dụng mã khuyến mãi này.",
                        DiscountAmount = booking.DiscountAmount,
                        NewTotalAmount = booking.TotalAmount
                    };
                }
                eligibleAmount = combosSubtotal;
            }
            else if (promotion.DiscountType == PromotionType.SpecialPrice)
            {
                if (!eligibleSeats.Any())
                {
                    return new PromotionApplyResultDto
                    {
                        IsSuccess = false,
                        Message = "Không có ghế nào trong đơn hàng đủ điều kiện áp dụng chương trình đồng giá.",
                        DiscountAmount = booking.DiscountAmount,
                        NewTotalAmount = booking.TotalAmount
                    };
                }

                eligibleAmount = eligibleSeats.Sum(s => s.UnitPrice);
                eligibleTicketPrices = eligibleSeats.Select(s => s.UnitPrice).ToList();
            }
            else // Percentage or FixedAmount
            {
                bool isEntireOrder = promotion.PromotionConditions.Any(c => c.ApplyType == PromotionApplyType.All);
                if (isEntireOrder)
                {
                    // Entire Order scope: Tickets + Combos (ServiceFee is never discountable)
                    eligibleAmount = seatSubtotal + combosSubtotal;
                }
                else
                {
                    // Ticket only scope: Only eligible tickets (Combos and ServiceFee are never discounted)
                    if (allowedSeatTypes.Any())
                    {
                        if (!eligibleSeats.Any())
                        {
                            return new PromotionApplyResultDto
                            {
                                IsSuccess = false,
                                Message = "Không có ghế nào trong đơn hàng thuộc loại ghế đủ điều kiện áp dụng khuyến mãi.",
                                DiscountAmount = booking.DiscountAmount,
                                NewTotalAmount = booking.TotalAmount
                            };
                        }
                        eligibleAmount = eligibleSeats.Sum(s => s.UnitPrice);
                        eligibleTicketPrices = eligibleSeats.Select(s => s.UnitPrice).ToList();
                    }
                    else
                    {
                        eligibleAmount = seatSubtotal;
                        eligibleTicketPrices = booking.BookingSeats.Select(s => s.UnitPrice).ToList();
                    }
                }
            }

            // Prepare validation DTO using exclusively server-verified entity properties
            var validateDto = new PromotionValidateDto
            {
                PromoCode = applyDto.PromoCode,
                UserId = booking.UserId,
                OrderAmount = originalPreDiscountTotal,
                ShowtimeId = booking.ShowtimeId,
                CinemaId = booking.Showtime?.Hall?.CinemaId,
                MovieId = booking.Showtime?.MovieId,
                HallTypeId = booking.Showtime?.Hall?.HallTypeId,
                SeatCount = booking.BookingSeats.Count,
                SeatTypeIds = booking.BookingSeats.Where(bs => bs.Seat != null).Select(bs => bs.Seat.SeatTypeId).Distinct().ToList(),
                MemberLevelId = booking.User?.MemberTierId,
                BookingId = booking.BookingId
            };

            decimal pointsDiscount = booking.PointsDiscountAmount ?? 0;
            var validateResult = await ValidatePromotionInternalAsync(
                validateDto, 
                promotion, 
                currentBookingId: booking.BookingId,
                eligibleAmount: eligibleAmount,
                individualTicketPrices: eligibleTicketPrices,
                pointsDiscountAmount: pointsDiscount);

            if (!validateResult.IsValid)
            {
                // If invalid, keep the existing booking and promotions completely unchanged
                return new PromotionApplyResultDto
                {
                    IsSuccess = false,
                    Message = validateResult.Message,
                    DiscountAmount = booking.DiscountAmount,
                    NewTotalAmount = booking.TotalAmount
                };
            }

            decimal calculatedDiscount = validateResult.DiscountAmount;
            calculatedDiscount = Math.Min(calculatedDiscount, eligibleAmount);
            calculatedDiscount = Math.Min(calculatedDiscount, originalPreDiscountTotal);

            // Concurrency Lock & Transactional reservation to ensure atomic consistency (P0: Concurrency safety)
            var promoLock = _promoLocks.GetOrAdd(promotion.PromotionId, _ => new SemaphoreSlim(1, 1));
            await promoLock.WaitAsync();
            try
            {
                using var transaction = await _promotionRepository.BeginTransactionAsync();
                try
                {
                    // 1. Acquire row-level update lock in SQL Server to serialize concurrent reservation requests
                    await _promotionRepository.LockPromotionForUpdateAsync(promotion.PromotionId);

                    // 2. Re-verify MaxUsage considering active reservations under lock
                    if (promotion.MaxUsage > 0)
                    {
                        var activeReservations = await _promotionRepository.GetActiveReservationsCountAsync(promotion.PromotionId, booking.BookingId);
                        if (promotion.CurrentUsage + activeReservations >= promotion.MaxUsage)
                        {
                            return new PromotionApplyResultDto
                            {
                                IsSuccess = false,
                                Message = "Chương trình khuyến mãi đã đạt giới hạn lượt sử dụng.",
                                DiscountAmount = booking.DiscountAmount,
                                NewTotalAmount = booking.TotalAmount
                            };
                        }
                    }

                    // 3. Re-verify MaxUsagePerUser considering active reservations under lock
                    if (booking.UserId > 0)
                    {
                        var allowedPerUser = promotion.MaxUsagePerUser > 0 ? promotion.MaxUsagePerUser : 1;
                        var userConfirmed = await _promotionRepository.GetUserPromotionUsageCountAsync(booking.UserId, promotion.PromotionId);
                        var userReservations = await _promotionRepository.GetUserActiveReservationsCountAsync(booking.UserId, promotion.PromotionId, booking.BookingId);
                        if (userConfirmed + userReservations >= allowedPerUser)
                        {
                            return new PromotionApplyResultDto
                            {
                                IsSuccess = false,
                                Message = $"Bạn đã sử dụng hết lượt áp dụng cho mã khuyến mãi này (tối đa {allowedPerUser} lần/tài khoản).",
                                DiscountAmount = booking.DiscountAmount,
                                NewTotalAmount = booking.TotalAmount
                            };
                        }
                    }

                    // 4. Validate final payable amount against zero-payment policy
                    decimal finalPayable = originalPreDiscountTotal - calculatedDiscount - pointsDiscount;

                    if (!promotion.AllowZeroPayment && finalPayable <= 0)
                    {
                        return new PromotionApplyResultDto
                        {
                            IsSuccess = false,
                            Message = "Mã giảm giá này không hỗ trợ thanh toán 0đ.",
                            DiscountAmount = booking.DiscountAmount,
                            NewTotalAmount = booking.TotalAmount
                        };
                    }

                    if (promotion.MinimumPayableAmount.HasValue && finalPayable < promotion.MinimumPayableAmount.Value)
                    {
                        return new PromotionApplyResultDto
                        {
                            IsSuccess = false,
                            Message = $"Số tiền thanh toán sau giảm ({finalPayable:N0}đ) chưa đạt mức tối thiểu {promotion.MinimumPayableAmount.Value:N0}đ.",
                            DiscountAmount = booking.DiscountAmount,
                            NewTotalAmount = booking.TotalAmount
                        };
                    }

                    // 5. Update booking amounts
                    booking.DiscountAmount = calculatedDiscount;
                    booking.TotalAmount = Math.Max(0, finalPayable);
                    booking.PromotionId = promotion.PromotionId;
                    await _promotionRepository.UpdateBookingAsync(booking);

                    // 6. Replace old BookingPromotion links
                    await _promotionRepository.RemoveBookingPromotionsByBookingIdAsync(booking.BookingId);
                    var bookingPromotion = new BookingPromotion
                    {
                        BookingId = booking.BookingId,
                        PromotionId = promotion.PromotionId
                    };
                    await _promotionRepository.AddBookingPromotionAsync(bookingPromotion);

                    // 7. Invalidate old VietQR payment requests and synchronize pending Payment amount & QRCodeUrl (P0: VietQR sync)
                    var pendingPayment = booking.Payments.FirstOrDefault(p => p.PaymentStatus == "Pending");
                    if (booking.TotalAmount <= 0)
                    {
                        // 0đ order after discount: no VietQR payment link required
                        booking.QRCodeUrl = null;
                        if (pendingPayment != null)
                        {
                            await _promotionRepository.CancelPendingPaymentTransactionsAsync(booking.BookingId);
                            pendingPayment.Amount = 0;
                            pendingPayment.PaymentMethod = "Promotion";
                        }
                    }
                    else
                    {
                        if (pendingPayment != null)
                        {
                            await _promotionRepository.CancelPendingPaymentTransactionsAsync(booking.BookingId);
                            pendingPayment.Amount = booking.TotalAmount;
                            pendingPayment.PaymentMethod = "VietQR";
                        }

                        var bankId = _configuration?["VietQR:BankId"] ?? "MB";
                        var accountNo = _configuration?["VietQR:AccountNo"] ?? "0382300380";
                        booking.QRCodeUrl = $"https://img.vietqr.io/image/{bankId}-{accountNo}-compact2.png?amount={Convert.ToInt64(booking.TotalAmount)}&addInfo={booking.BookingCode}";
                    }

                    await _promotionRepository.SaveChangesAsync();
                    if (transaction != null)
                    {
                        await transaction.CommitAsync();
                    }

                    return new PromotionApplyResultDto
                    {
                        IsSuccess = true,
                        Message = "Áp dụng khuyến mãi thành công.",
                        DiscountAmount = booking.DiscountAmount,
                        NewTotalAmount = booking.TotalAmount
                    };
                }
                catch (Exception)
                {
                    if (transaction != null)
                    {
                        await transaction.RollbackAsync();
                    }
                    throw;
                }
            }
            finally
            {
                promoLock.Release();
            }
        }

        #region Internal Validation & Calculation Helpers

        private async Task<PromotionValidateResultDto> ValidatePromotionInternalAsync(
            PromotionValidateDto validateDto,
            Promotion promotion,
            int? currentBookingId,
            decimal? eligibleAmount = null,
            IEnumerable<decimal>? individualTicketPrices = null,
            decimal? pointsDiscountAmount = null)
        {
            var effectiveStatus = promotion.GetEffectiveStatus();
            if (string.Equals(promotion.Status, "Draft", StringComparison.OrdinalIgnoreCase))
            {
                return new PromotionValidateResultDto
                {
                    IsValid = false,
                    Message = "Chương trình khuyến mãi đang ở trạng thái Nháp (Draft), chưa thể áp dụng.",
                    DiscountAmount = 0,
                    FinalAmount = validateDto.OrderAmount
                };
            }

            if (effectiveStatus == "Paused")
            {
                return new PromotionValidateResultDto
                {
                    IsValid = false,
                    Message = "Chương trình khuyến mãi này đã tạm ngưng hoặc chưa kích hoạt.",
                    DiscountAmount = 0,
                    FinalAmount = validateDto.OrderAmount
                };
            }

            var now = DateTime.UtcNow;
            if (now < promotion.StartDate || effectiveStatus == "Scheduled")
            {
                var localStart = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(promotion.StartDate, DateTimeKind.Utc), ShowtimeSchedulingPolicy.LocalTimeZone);
                return new PromotionValidateResultDto
                {
                    IsValid = false,
                    Message = $"Chương trình chưa bắt đầu. Thời gian áp dụng từ: {localStart:dd/MM/yyyy HH:mm}.",
                    DiscountAmount = 0,
                    FinalAmount = validateDto.OrderAmount
                };
            }

            if (now > promotion.EndDate || effectiveStatus == "Expired")
            {
                if (now > promotion.EndDate)
                {
                    return new PromotionValidateResultDto
                    {
                        IsValid = false,
                        Message = "Mã khuyến mãi này đã hết hạn sử dụng.",
                        DiscountAmount = 0,
                        FinalAmount = validateDto.OrderAmount
                    };
                }
                else
                {
                    return new PromotionValidateResultDto
                    {
                        IsValid = false,
                        Message = "Chương trình khuyến mãi đã đạt giới hạn lượt sử dụng.",
                        DiscountAmount = 0,
                        FinalAmount = validateDto.OrderAmount
                    };
                }
            }

            // Check MaxUsage limit considering concurrent reservations
            if (promotion.MaxUsage > 0)
            {
                var activeReservations = await _promotionRepository.GetActiveReservationsCountAsync(promotion.PromotionId, currentBookingId);
                if (promotion.CurrentUsage + activeReservations >= promotion.MaxUsage)
                {
                    return new PromotionValidateResultDto
                    {
                        IsValid = false,
                        Message = "Chương trình khuyến mãi đã đạt giới hạn lượt sử dụng.",
                        DiscountAmount = 0,
                        FinalAmount = validateDto.OrderAmount
                    };
                }
            }

            // Minimum order value validation
            if (promotion.MinimumOrderValue.HasValue && validateDto.OrderAmount < promotion.MinimumOrderValue.Value)
            {
                return new PromotionValidateResultDto
                {
                    IsValid = false,
                    Message = $"Giá trị đơn hàng chưa đạt tối thiểu {promotion.MinimumOrderValue.Value:N0}đ để áp dụng mã.",
                    DiscountAmount = 0,
                    FinalAmount = validateDto.OrderAmount
                };
            }

            // Check per-user usage limits considering reservations
            if (validateDto.UserId.HasValue && validateDto.UserId.Value > 0)
            {
                var userConfirmedCount = await _promotionRepository.GetUserPromotionUsageCountAsync(validateDto.UserId.Value, promotion.PromotionId);
                var userReservations = await _promotionRepository.GetUserActiveReservationsCountAsync(validateDto.UserId.Value, promotion.PromotionId, currentBookingId);
                var allowedPerUser = promotion.MaxUsagePerUser > 0 ? promotion.MaxUsagePerUser : 1;

                if (userConfirmedCount + userReservations >= allowedPerUser)
                {
                    return new PromotionValidateResultDto
                    {
                        IsValid = false,
                        Message = $"Bạn đã sử dụng hết lượt áp dụng cho mã khuyến mãi này (tối đa {allowedPerUser} lần/tài khoản).",
                        DiscountAmount = 0,
                        FinalAmount = validateDto.OrderAmount
                    };
                }
            }

            // Evaluate promotion conditions (AND between different types, OR within same type)
            if (promotion.PromotionConditions != null && promotion.PromotionConditions.Any())
            {
                Showtime? showtime = null;
                if (validateDto.ShowtimeId.HasValue && validateDto.ShowtimeId.Value > 0)
                {
                    showtime = await _promotionRepository.GetShowtimeByIdAsync(validateDto.ShowtimeId.Value);
                }

                var conditionError = await EvaluateConditionsAsync(promotion, validateDto, showtime);
                if (conditionError != null)
                {
                    return new PromotionValidateResultDto
                    {
                        IsValid = false,
                        Message = conditionError,
                        DiscountAmount = 0,
                        FinalAmount = validateDto.OrderAmount
                    };
                }
            }

            // Calculate standard discount
            decimal calculationBase = eligibleAmount ?? validateDto.OrderAmount;
            decimal discountAmount = CalculatePromotionDiscount(
                promotion, 
                calculationBase, 
                validateDto.SeatCount.GetValueOrDefault(1),
                individualTicketPrices,
                validateDto.OrderAmount);

            decimal pointsDiscount = pointsDiscountAmount ?? validateDto.PointsDiscountAmount ?? 0;
            decimal totalDiscount = discountAmount + pointsDiscount;
            decimal finalAmount = validateDto.OrderAmount - totalDiscount;

            // Enforce AllowZeroPayment constraint
            if (!promotion.AllowZeroPayment && finalAmount <= 0)
            {
                return new PromotionValidateResultDto
                {
                    IsValid = false,
                    Message = "Mã giảm giá này không hỗ trợ thanh toán 0đ.",
                    DiscountAmount = 0,
                    FinalAmount = validateDto.OrderAmount
                };
            }

            // Enforce MinimumPayableAmount constraint
            if (promotion.MinimumPayableAmount.HasValue && finalAmount < promotion.MinimumPayableAmount.Value)
            {
                return new PromotionValidateResultDto
                {
                    IsValid = false,
                    Message = $"Đơn hàng sau giảm giá ({finalAmount:N0}đ) phải đạt số tiền thanh toán tối thiểu {promotion.MinimumPayableAmount.Value:N0}đ.",
                    DiscountAmount = 0,
                    FinalAmount = validateDto.OrderAmount
                };
            }

            return new PromotionValidateResultDto
            {
                IsValid = true,
                Message = "Áp dụng mã khuyến mãi thành công.",
                DiscountAmount = discountAmount,
                FinalAmount = Math.Max(0, finalAmount)
            };
        }

        private async Task<string?> EvaluateConditionsAsync(
            Promotion promotion,
            PromotionValidateDto validateDto,
            Showtime? showtime)
        {
            var groups = promotion.PromotionConditions.GroupBy(c => c.ApplyType);

            foreach (var group in groups)
            {
                switch (group.Key)
                {
                    case PromotionApplyType.Cinema:
                        var allowedCinemaIds = group.Where(c => c.CinemaId.HasValue).Select(c => c.CinemaId.Value).ToList();
                        if (allowedCinemaIds.Any())
                        {
                            int currentCinemaId = validateDto.CinemaId ?? showtime?.Hall?.CinemaId ?? 0;
                            if (currentCinemaId == 0 || !allowedCinemaIds.Contains(currentCinemaId))
                            {
                                return "Khuyến mãi này chỉ áp dụng tại các rạp được chỉ định.";
                            }
                        }
                        break;

                    case PromotionApplyType.Movie:
                        var allowedMovieIds = group.Where(c => c.MovieId.HasValue).Select(c => c.MovieId.Value).ToList();
                        if (allowedMovieIds.Any())
                        {
                            int currentMovieId = validateDto.MovieId ?? showtime?.MovieId ?? 0;
                            if (currentMovieId == 0 || !allowedMovieIds.Contains(currentMovieId))
                            {
                                return "Khuyến mãi này chỉ áp dụng cho phim cụ thể được chỉ định.";
                            }
                        }
                        break;

                    case PromotionApplyType.Showtime:
                        var allowedShowtimeIds = group.Where(c => c.ShowtimeId.HasValue).Select(c => c.ShowtimeId.Value).ToList();
                        if (allowedShowtimeIds.Any())
                        {
                            int currentShowtimeId = validateDto.ShowtimeId ?? 0;
                            if (currentShowtimeId == 0 || !allowedShowtimeIds.Contains(currentShowtimeId))
                            {
                                return "Khuyến mãi này chỉ áp dụng cho suất chiếu được chỉ định.";
                            }
                        }
                        break;

                    case PromotionApplyType.MemberLevel:
                        var allowedTierIds = group.Where(c => c.MemberLevelId.HasValue).Select(c => c.MemberLevelId.Value).ToList();
                        if (allowedTierIds.Any())
                        {
                            int userMemberTierId = 0;
                            if (validateDto.MemberLevelId.HasValue)
                            {
                                userMemberTierId = validateDto.MemberLevelId.Value;
                            }
                            else if (validateDto.UserId.HasValue)
                            {
                                var user = await _promotionRepository.GetUserByIdWithTierAsync(validateDto.UserId.Value);
                                userMemberTierId = user?.MemberTierId ?? 0;
                            }

                            if (userMemberTierId == 0 || !allowedTierIds.Contains(userMemberTierId))
                            {
                                return "Hạng thành viên của bạn chưa đủ điều kiện áp dụng khuyến mãi này.";
                            }
                        }
                        break;

                    case PromotionApplyType.HallType:
                        var allowedHallTypeIds = group.Where(c => c.HallTypeId.HasValue).Select(c => c.HallTypeId.Value).ToList();
                        if (allowedHallTypeIds.Any())
                        {
                            int currentHallTypeId = validateDto.HallTypeId ?? showtime?.Hall?.HallTypeId ?? 0;
                            if (currentHallTypeId == 0 || !allowedHallTypeIds.Contains(currentHallTypeId))
                            {
                                return "Khuyến mãi này chỉ áp dụng cho loại phòng chiếu được chỉ định.";
                            }
                        }
                        break;

                    case PromotionApplyType.SeatType:
                        var allowedSeatTypeIds = group.Where(c => c.SeatTypeId.HasValue).Select(c => c.SeatTypeId.Value).ToList();
                        if (allowedSeatTypeIds.Any())
                        {
                            if (validateDto.SeatTypeIds == null || !validateDto.SeatTypeIds.Any())
                            {
                                return "Khuyến mãi chỉ áp dụng cho loại ghế được chỉ định nhưng không xác định được loại ghế trong đơn hàng.";
                            }

                            // Match if any seat matches any allowed seat type in the group
                            if (!validateDto.SeatTypeIds.Any(st => allowedSeatTypeIds.Contains(st)))
                            {
                                return "Khuyến mãi này chỉ áp dụng cho loại ghế được chỉ định.";
                            }
                        }
                        break;

                    case PromotionApplyType.GoldenHour:
                        if (showtime == null)
                        {
                            return "Chương trình khuyến mãi áp dụng theo khung giờ vàng nhưng không xác định được thời gian suất chiếu của đơn hàng.";
                        }

                        var refTimeUtc = showtime.StartTime;
                        var localTime = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(refTimeUtc, DateTimeKind.Utc), ShowtimeSchedulingPolicy.LocalTimeZone);
                        var timeOfDay = localTime.TimeOfDay;
                        var dayOfWeek = localTime.DayOfWeek;

                        bool anyGoldenHourMatched = false;
                        foreach (var cond in group)
                        {
                            bool hourMatch = true;
                            bool isOvernight = cond.StartHour.HasValue && cond.EndHour.HasValue && cond.StartHour.Value > cond.EndHour.Value;

                            if (cond.StartHour.HasValue && cond.EndHour.HasValue)
                            {
                                if (!isOvernight)
                                {
                                    hourMatch = timeOfDay >= cond.StartHour.Value && timeOfDay <= cond.EndHour.Value;
                                }
                                else
                                {
                                    // Overnight crossover (e.g. 22:00 - 02:00)
                                    hourMatch = timeOfDay >= cond.StartHour.Value || timeOfDay <= cond.EndHour.Value;
                                }
                            }

                            bool dayMatch = true;
                            if (!string.IsNullOrWhiteSpace(cond.DaysOfWeek))
                            {
                                var allowedDays = cond.DaysOfWeek
                                    .Split(',', StringSplitOptions.RemoveEmptyEntries)
                                    .Select(d => d.Trim().ToLowerInvariant())
                                    .ToList();

                                bool normalDayMatch = allowedDays.Contains(dayOfWeek.ToString().ToLowerInvariant());
                                bool operationalPrevDayMatch = false;
                                if (isOvernight && timeOfDay <= cond.EndHour!.Value)
                                {
                                    var operationalPrevDay = localTime.AddDays(-1).DayOfWeek;
                                    operationalPrevDayMatch = allowedDays.Contains(operationalPrevDay.ToString().ToLowerInvariant());
                                }

                                dayMatch = normalDayMatch || operationalPrevDayMatch;
                            }

                            if (hourMatch && dayMatch)
                            {
                                anyGoldenHourMatched = true;
                                break;
                            }
                        }

                        if (!anyGoldenHourMatched)
                        {
                            return "Suất chiếu không thuộc khung giờ vàng hoặc ngày áp dụng của chương trình.";
                        }
                        break;
                }
            }

            return null; // All conditions satisfied
        }

        private decimal CalculatePromotionDiscount(
            Promotion promotion, 
            decimal eligibleAmount, 
            int seatCount, 
            IEnumerable<decimal>? individualTicketPrices = null,
            decimal? orderAmount = null)
        {
            decimal discount = 0;
            switch (promotion.DiscountType)
            {
                case PromotionType.Percentage:
                    discount = eligibleAmount * (promotion.DiscountValue / 100m);
                    if (promotion.MaxDiscountAmount.HasValue && discount > promotion.MaxDiscountAmount.Value)
                    {
                        discount = promotion.MaxDiscountAmount.Value;
                    }
                    break;

                case PromotionType.FixedAmount:
                    discount = Math.Min(promotion.DiscountValue, eligibleAmount);
                    break;

                case PromotionType.SpecialPrice:
                    int validSeats = seatCount > 0 ? seatCount : 1;
                    if (individualTicketPrices != null && individualTicketPrices.Any())
                    {
                        // Calculate per individual eligible ticket: discount = sum(max(0, ticketPrice - specialPrice))
                        discount = individualTicketPrices.Sum(price => Math.Max(0, price - promotion.DiscountValue));
                    }
                    else
                    {
                        // Fallback when individual ticket prices are not provided (e.g. abstract preview with only OrderAmount and SeatCount)
                        decimal avgTicketPrice = eligibleAmount / validSeats;
                        if (avgTicketPrice > promotion.DiscountValue)
                        {
                            discount = (avgTicketPrice - promotion.DiscountValue) * validSeats;
                        }
                        else
                        {
                            discount = 0;
                        }
                    }

                    if (promotion.MaxDiscountAmount.HasValue && discount > promotion.MaxDiscountAmount.Value)
                    {
                        discount = promotion.MaxDiscountAmount.Value;
                    }
                    break;

                case PromotionType.Combo:
                    discount = Math.Min(promotion.DiscountValue, eligibleAmount);
                    if (promotion.MaxDiscountAmount.HasValue && discount > promotion.MaxDiscountAmount.Value)
                    {
                        discount = promotion.MaxDiscountAmount.Value;
                    }
                    break;
            }

            // Apply MaxDiscountPercentOfOrder constraint if configured (order cap applies to total order amount)
            if (promotion.MaxDiscountPercentOfOrder.HasValue && promotion.MaxDiscountPercentOfOrder.Value > 0)
            {
                decimal baseForOrderCap = (orderAmount.HasValue && orderAmount.Value > 0) ? orderAmount.Value : eligibleAmount;
                decimal maxAllowedByPercent = baseForOrderCap * (promotion.MaxDiscountPercentOfOrder.Value / 100m);
                if (discount > maxAllowedByPercent)
                {
                    discount = maxAllowedByPercent;
                }
            }

            discount = Math.Min(discount, eligibleAmount);
            return Math.Round(discount, MidpointRounding.AwayFromZero);
        }

        private void ValidatePromotionBusinessRules(
            PromotionType discountType,
            decimal discountValue,
            decimal? maxDiscountAmount,
            decimal? minimumOrderValue,
            decimal? maxDiscountPercentOfOrder,
            decimal? minimumPayableAmount,
            bool allowZeroPayment,
            bool isActivePublishing)
        {
            if (discountValue <= 0)
            {
                throw new ArgumentException("Giá trị giảm giá phải lớn hơn 0.");
            }

            if (maxDiscountPercentOfOrder.HasValue && (maxDiscountPercentOfOrder.Value <= 0 || maxDiscountPercentOfOrder.Value > 100))
            {
                throw new ArgumentException("Giới hạn phần trăm giảm trên đơn hàng phải lớn hơn 0 và không vượt quá 100%.");
            }

            if (minimumPayableAmount.HasValue && minimumPayableAmount.Value < 0)
            {
                throw new ArgumentException("Số tiền thanh toán tối thiểu không được âm.");
            }

            if (allowZeroPayment)
            {
                var httpContext = _httpContextAccessor?.HttpContext;
                if (httpContext?.User?.Identity?.IsAuthenticated == true && !httpContext.User.IsInRole("Admin"))
                {
                    throw new UnauthorizedAccessException("Chỉ có quản trị viên (Admin) mới có quyền tạo hoặc kích hoạt chương trình cho phép thanh toán 0đ.");
                }
            }

            switch (discountType)
            {
                case PromotionType.FixedAmount:
                    if (!allowZeroPayment)
                    {
                        if (!minimumOrderValue.HasValue)
                        {
                            throw new ArgumentException("Mã giảm tiền cố định thông thường bắt buộc phải cấu hình đơn hàng tối thiểu.");
                        }
                        if (minimumOrderValue.Value <= discountValue)
                        {
                            throw new ArgumentException($"Đơn hàng tối thiểu ({minimumOrderValue.Value:N0}đ) phải lớn hơn số tiền giảm ({discountValue:N0}đ).");
                        }
                    }
                    else
                    {
                        if (minimumOrderValue.HasValue && minimumOrderValue.Value < 0)
                        {
                            throw new ArgumentException("Đơn hàng tối thiểu không được âm.");
                        }
                    }
                    break;

                case PromotionType.Percentage:
                    if (discountValue > 100)
                    {
                        throw new ArgumentException("Tỷ lệ giảm giá theo phần trăm không được vượt quá 100%.");
                    }
                    if (maxDiscountAmount.HasValue && maxDiscountAmount.Value <= 0)
                    {
                        throw new ArgumentException("Mức giảm tối đa phải lớn hơn 0.");
                    }
                    if (discountValue == 100 && !allowZeroPayment && (!minimumPayableAmount.HasValue || minimumPayableAmount.Value <= 0) && !maxDiscountAmount.HasValue)
                    {
                        throw new ArgumentException("Chương trình giảm 100% bắt buộc phải có mức giảm tối đa lớn hơn 0 hoặc cho phép thanh toán 0đ.");
                    }
                    break;

                case PromotionType.SpecialPrice:
                    if (discountValue <= 0)
                    {
                        throw new ArgumentException("Giá vé đồng giá phải lớn hơn 0.");
                    }
                    if (maxDiscountAmount.HasValue && maxDiscountAmount.Value <= 0)
                    {
                        throw new ArgumentException("Mức giảm tối đa phải lớn hơn 0.");
                    }
                    if (minimumOrderValue.HasValue && minimumOrderValue.Value < 0)
                    {
                        throw new ArgumentException("Đơn hàng tối thiểu không được âm.");
                    }
                    break;

                case PromotionType.Combo:
                    if (discountValue <= 0)
                    {
                        throw new ArgumentException("Giá trị giảm bắp nước (Combo) phải lớn hơn 0.");
                    }
                    if (maxDiscountAmount.HasValue && maxDiscountAmount.Value <= 0)
                    {
                        throw new ArgumentException("Mức giảm tối đa phải lớn hơn 0.");
                    }
                    if (minimumOrderValue.HasValue && minimumOrderValue.Value < 0)
                    {
                        throw new ArgumentException("Đơn hàng tối thiểu không được âm.");
                    }
                    break;
            }
        }

        private async Task ValidateConditionForeignKeyAsync(PromotionConditionCreateDto cond)
        {
            if (cond.CinemaId.HasValue && !await _promotionRepository.CinemaExistsAsync(cond.CinemaId.Value))
            {
                throw new ArgumentException($"Rạp chiếu phim với ID {cond.CinemaId.Value} không tồn tại hoặc đã bị xóa.");
            }

            if (cond.MovieId.HasValue && !await _promotionRepository.MovieExistsAsync(cond.MovieId.Value))
            {
                throw new ArgumentException($"Phim với ID {cond.MovieId.Value} không tồn tại hoặc đã bị xóa.");
            }

            if (cond.ShowtimeId.HasValue && !await _promotionRepository.ShowtimeExistsAsync(cond.ShowtimeId.Value))
            {
                throw new ArgumentException($"Suất chiếu với ID {cond.ShowtimeId.Value} không tồn tại.");
            }

            if (cond.SeatTypeId.HasValue && !await _promotionRepository.SeatTypeExistsAsync(cond.SeatTypeId.Value))
            {
                throw new ArgumentException($"Loại ghế với ID {cond.SeatTypeId.Value} không tồn tại.");
            }

            if (cond.HallTypeId.HasValue && !await _promotionRepository.HallTypeExistsAsync(cond.HallTypeId.Value))
            {
                throw new ArgumentException($"Loại phòng chiếu với ID {cond.HallTypeId.Value} không tồn tại.");
            }

            if (cond.MemberLevelId.HasValue && !await _promotionRepository.MemberTierExistsAsync(cond.MemberLevelId.Value))
            {
                throw new ArgumentException($"Hạng thành viên với ID {cond.MemberLevelId.Value} không tồn tại.");
            }
        }

        #endregion
    }
}
