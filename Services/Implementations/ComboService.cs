using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AutoMapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using CinemaBooking.API.Data;
using CinemaBooking.API.DTOs.Bookings;
using CinemaBooking.API.DTOs.Combos;
using CinemaBooking.API.Models.Bookings;
using CinemaBooking.API.Models.Combos;
using CinemaBooking.API.Models.Payments;
using CinemaBooking.API.Models.Promotions;
using CinemaBooking.API.Repositories.Interfaces;
using CinemaBooking.API.Services.Interfaces;
using CinemaBooking.API.DTOs.Common;
using CinemaBooking.API.DTOs.Promotions;

namespace CinemaBooking.API.Services.Implementations
{
    public class ComboService : IComboService
    {
        private static int _comboCacheVersion = 1;
        private readonly IComboRepository _comboRepository;
        private readonly CinemaDbContext _context;
        private readonly IMapper _mapper;
        private readonly IServiceProvider _serviceProvider;
        private readonly IMemoryCache _cache;

        public ComboService(
            IComboRepository comboRepository, 
            CinemaDbContext context, 
            IMapper mapper, 
            IServiceProvider serviceProvider,
            IMemoryCache cache)
        {
            _comboRepository = comboRepository;
            _context = context;
            _mapper = mapper;
            _serviceProvider = serviceProvider;
            _cache = cache;
        }

        private static void InvalidateCache()
        {
            Interlocked.Increment(ref _comboCacheVersion);
        }

        #region Customer Combos

        public async Task<ApiResponse<PagedResultDto<ComboDto>>> GetActiveCombosAsync(ComboQueryParameters queryParams)
        {
            queryParams.IsActive = true;

            // Only cache standard queries without custom search terms
            string? cacheKey = string.IsNullOrEmpty(queryParams.SearchTerm)
                ? $"ActiveCombos_v{_comboCacheVersion}_P{queryParams.PageNumber}_S{queryParams.PageSize}_{queryParams.SortBy}_{queryParams.IsDescending}"
                : null;

            if (cacheKey != null && _cache.TryGetValue(cacheKey, out PagedResultDto<ComboDto>? cachedResult) && cachedResult != null)
            {
                return ApiResponse.Success(cachedResult);
            }

            var (combos, totalCount) = await _comboRepository.GetPagedCombosAsync(queryParams);
            var dtos = _mapper.Map<List<ComboDto>>(combos);

            var result = new PagedResultDto<ComboDto>
            {
                Items = dtos,
                PageNumber = queryParams.PageNumber,
                PageSize = queryParams.PageSize,
                TotalCount = totalCount
            };

            if (cacheKey != null)
            {
                _cache.Set(cacheKey, result, TimeSpan.FromMinutes(10));
            }

            return ApiResponse.Success(result);
        }

        public async Task<ApiResponse<ComboDto>> GetComboByIdAsync(int id)
        {
            var combo = await _comboRepository.GetComboByIdAsync(id);
            if (combo == null || combo.IsDeleted)
            {
                throw new NotFoundException($"Combo with ID {id} not found.");
            }

            var dto = _mapper.Map<ComboDto>(combo);
            return ApiResponse.Success(dto);
        }

        #endregion

        #region Booking Combos Mapping

        public async Task<ApiResponse<BookingResponseDto>> AddCombosToBookingAsync(int bookingId, List<OrderComboInputDto> combosDto, CancellationToken cancellationToken = default)
        {
            return await UpdateBookingCombosInternalAsync(bookingId, combosDto, cancellationToken);
        }

        public async Task<ApiResponse<BookingResponseDto>> UpdateBookingCombosAsync(int bookingId, List<OrderComboInputDto> combosDto, CancellationToken cancellationToken = default)
        {
            return await UpdateBookingCombosInternalAsync(bookingId, combosDto, cancellationToken);
        }

        public async Task<ApiResponse<BookingResponseDto>> DeleteCombosFromBookingAsync(int bookingId, CancellationToken cancellationToken = default)
        {
            return await UpdateBookingCombosInternalAsync(bookingId, new List<OrderComboInputDto>(), cancellationToken);
        }

        private async Task<ApiResponse<BookingResponseDto>> UpdateBookingCombosInternalAsync(int bookingId, List<OrderComboInputDto> combosDto, CancellationToken cancellationToken)
        {
            // 1. Get booking
            var booking = await _context.Bookings
                .Include(b => b.User)
                .Include(b => b.BookingSeats).ThenInclude(bs => bs.Seat)
                .Include(b => b.OrderCombos)
                .Include(b => b.Showtime).ThenInclude(s => s.Movie)
                .Include(b => b.Showtime).ThenInclude(s => s.Hall).ThenInclude(h => h.Cinema)
                .FirstOrDefaultAsync(b => b.BookingId == bookingId, cancellationToken);

            if (booking == null)
            {
                throw new NotFoundException($"Booking with ID {bookingId} not found.");
            }

            // 2. Business Check: Can only modify combos on pending bookings
            if (booking.BookingStatus != BookingStatus.Pending.ToString())
            {
                throw new BusinessException("Chỉ có thể thay đổi bắp nước cho đơn hàng ở trạng thái Chờ thanh toán.");
            }

            // 3. Clear existing combos
            _context.OrderCombos.RemoveRange(booking.OrderCombos);
            booking.OrderCombos.Clear();

            // 4. Add new combos
            foreach (var input in combosDto)
            {
                if (input.Quantity <= 0) continue;

                var combo = await _context.Combos.FirstOrDefaultAsync(c => c.Id == input.ComboId && c.IsActive && !c.IsDeleted, cancellationToken);
                if (combo == null)
                {
                    throw new BusinessException($"Combo ID {input.ComboId} không khả dụng.");
                }

                booking.OrderCombos.Add(new OrderCombo
                {
                    BookingId = booking.BookingId,
                    ComboId = combo.Id,
                    Quantity = input.Quantity,
                    Price = combo.Price
                });
            }

            // 5. Recalculate TotalAmount & Promo Discount
            decimal seatSubtotal = booking.BookingSeats.Sum(bs => bs.UnitPrice);
            decimal serviceFee = 0m;
            decimal promoDiscount = 0;
            decimal combosTotal = booking.OrderCombos.Sum(oc => oc.Price * oc.Quantity);
            decimal pointsDiscount = booking.PointsDiscountAmount ?? 0m;

            if (booking.PromotionId.HasValue)
            {
                var promoService = _serviceProvider.GetService(typeof(IPromotionService)) as IPromotionService;
                var promotion = await _context.Promotions
                    .Include(p => p.PromotionConditions)
                    .FirstOrDefaultAsync(p => p.PromotionId == booking.PromotionId.Value, cancellationToken);

                if (promotion != null && promoService != null)
                {
                    var validateDto = new PromotionValidateDto
                    {
                        PromoCode = promotion.PromoCode,
                        BookingId = booking.BookingId,
                        PointsDiscountAmount = booking.PointsDiscountAmount
                    };
                    var valRes = await promoService.ValidatePromotionAsync(validateDto);
                    if (valRes.IsValid)
                    {
                        promoDiscount = valRes.DiscountAmount;
                        booking.DiscountAmount = promoDiscount;
                    }
                    else
                    {
                        booking.PromotionId = null;
                        booking.DiscountAmount = 0;
                        promoDiscount = 0;
                        var oldLinks = await _context.BookingPromotions.Where(bp => bp.BookingId == booking.BookingId).ToListAsync(cancellationToken);
                        _context.BookingPromotions.RemoveRange(oldLinks);
                    }
                }
                else if (promotion != null)
                {
                    if (promotion.DiscountType == PromotionType.Percentage)
                    {
                        promoDiscount = seatSubtotal * (promotion.DiscountValue / 100m);
                    }
                    else
                    {
                        promoDiscount = Math.Min(promotion.DiscountValue, seatSubtotal);
                    }
                    booking.DiscountAmount = promoDiscount;
                }
            }
            else
            {
                booking.DiscountAmount = 0;
                promoDiscount = 0;
            }

            booking.TotalAmount = Math.Max(0, seatSubtotal + serviceFee + combosTotal - promoDiscount - pointsDiscount);

            // Update pending payment amount
            var payment = await _context.Payments.FirstOrDefaultAsync(p => p.BookingId == booking.BookingId && p.PaymentStatus == PaymentStatus.Pending.ToString(), cancellationToken);
            if (payment != null)
            {
                payment.Amount = booking.TotalAmount;
                _context.Payments.Update(payment);
            }

            // Regenerate VietQR URL if configured
            var config = _serviceProvider.GetService(typeof(Microsoft.Extensions.Configuration.IConfiguration)) as Microsoft.Extensions.Configuration.IConfiguration;
            var bankId = config?["VietQR:BankId"] ?? "MB";
            var accountNo = config?["VietQR:AccountNo"] ?? "0382300380";
            booking.QRCodeUrl = $"https://img.vietqr.io/image/{bankId}-{accountNo}-compact2.png?amount={Convert.ToInt64(booking.TotalAmount)}&addInfo={booking.BookingCode}";

            _context.Bookings.Update(booking);
            await _context.SaveChangesAsync(cancellationToken);

            // 6. Return updated booking details
            var bookingDto = _mapper.Map<BookingDto>(booking);
            
            // Map the QR URL dynamically
            var response = new BookingResponseDto();
            _mapper.Map(bookingDto, response);
            response.QRCodeUrl = booking.QRCodeUrl;

            // Check if payment URL needs to be updated
            var paymentService = _serviceProvider.GetService(typeof(IPaymentService)) as IPaymentService;
            string? paymentUrl = null;
            if (paymentService != null)
            {
                try
                {
                    paymentUrl = await paymentService.CreateVietQRPaymentUrlAsync(booking.BookingId);
                }
                catch
                {
                    // Fail silently, fallback
                }
            }
            
            response.PaymentUrl = paymentUrl ?? $"/api/payments/retry?bookingId={booking.BookingId}&gateway=VietQR";

            // Map combos list manually to ensure populated
            response.Combos = booking.OrderCombos.Select(oc => new OrderComboDto
            {
                ComboId = oc.ComboId,
                ComboName = oc.Combo != null ? oc.Combo.Name : _context.Combos.Find(oc.ComboId)?.Name ?? "Combo",
                Quantity = oc.Quantity,
                Price = oc.Price
            }).ToList();

            return ApiResponse.Success(response, "Cập nhật bắp nước thành công.");
        }

        #endregion

        #region Smart Recommendations

        public async Task<ApiResponse<IEnumerable<ComboRecommendationDto>>> GetRecommendedCombosAsync(int showtimeId, int ticketCount, CancellationToken cancellationToken = default)
        {
            var recommended = new List<ComboRecommendationDto>();

            // Load active combos
            var combos = await _context.Combos
                .Include(c => c.ComboItems)
                .ThenInclude(ci => ci.Product)
                .Where(c => c.IsActive && !c.IsDeleted)
                .OrderBy(c => c.DisplayOrder)
                .ToListAsync(cancellationToken);

            var showtime = await _context.Showtimes
                .Include(s => s.Movie)
                .FirstOrDefaultAsync(s => s.ShowtimeId == showtimeId, cancellationToken);

            var comboDtos = _mapper.Map<List<ComboDto>>(combos);

            // Recommendation 1: Base recommendations on ticket count (1-2 seats -> Couple Combo, 3-5 seats -> Family Combo)
            if (ticketCount >= 1 && ticketCount <= 2)
            {
                var coupleCombo = comboDtos.FirstOrDefault(c => c.Name.ToLower().Contains("couple"));
                if (coupleCombo != null)
                {
                    recommended.Add(new ComboRecommendationDto
                    {
                        Combo = coupleCombo,
                        Reason = "Phù hợp cho buổi xem phim 2 người, tiết kiệm hơn 11%!"
                    });
                }
            }
            else if (ticketCount >= 3 && ticketCount <= 5)
            {
                var familyCombo = comboDtos.FirstOrDefault(c => c.Name.ToLower().Contains("family"));
                if (familyCombo != null)
                {
                    recommended.Add(new ComboRecommendationDto
                    {
                        Combo = familyCombo,
                        Reason = "Phù hợp cho nhóm bạn & gia đình, siêu tiết kiệm 15%!"
                    });
                }
            }

            // Recommendation 2: Special limited movie edition combos (if movie is a campaign blockbuster like Doctor Strange or Minions)
            if (showtime?.Movie != null)
            {
                var movieTitle = showtime.Movie.Title.ToLower();
                if (movieTitle.Contains("strange") || movieTitle.Contains("marvel") || movieTitle.Contains("maverick") || movieTitle.Contains("minion"))
                {
                    var specialCombo = comboDtos.FirstOrDefault(c => c.Name.ToLower().Contains("special") || c.Name.ToLower().Contains("limited") || c.Name.ToLower().Contains("minion"));
                    if (specialCombo != null && recommended.All(r => r.Combo.Id != specialCombo.Id))
                    {
                        recommended.Add(new ComboRecommendationDto
                        {
                            Combo = specialCombo,
                            Reason = $"Combo độc quyền phiên bản giới hạn theo phim {showtime.Movie.Title}!"
                        });
                    }
                }
            }

            // Recommendation 3: Happy Hour/Promo Hours (Morning showtimes before 12:00 or Late Night after 22:00)
            if (showtime != null)
            {
                var hour = showtime.StartTime.Hour;
                if (hour < 12 || hour >= 22)
                {
                    var betaCombo = comboDtos.FirstOrDefault(c => c.Name.ToLower().Contains("beta"));
                    if (betaCombo != null && recommended.All(r => r.Combo.Id != betaCombo.Id))
                    {
                        recommended.Add(new ComboRecommendationDto
                        {
                            Combo = betaCombo,
                            Reason = "Suất chiếu khung giờ vàng - Ưu đãi bắp nước giá tốt nhất!"
                        });
                    }
                }
            }

            // Fallback: If no recommendations matching, return top 2 display order combos
            if (!recommended.Any() && comboDtos.Any())
            {
                var defaults = comboDtos.Take(2);
                foreach (var c in defaults)
                {
                    recommended.Add(new ComboRecommendationDto
                    {
                        Combo = c,
                        Reason = "Bắp nước bán chạy nhất tuần này tại rạp!"
                    });
                }
            }

            return ApiResponse.Success(recommended.AsEnumerable());
        }

        #endregion

        #region Admin Combos Management

        public async Task<ApiResponse<PagedResultDto<ComboDto>>> GetPagedCombosAdminAsync(ComboQueryParameters queryParams)
        {
            var (combos, totalCount) = await _comboRepository.GetPagedCombosAsync(queryParams);
            var dtos = _mapper.Map<List<ComboDto>>(combos);

            return ApiResponse.Success(new PagedResultDto<ComboDto>
            {
                Items = dtos,
                PageNumber = queryParams.PageNumber,
                PageSize = queryParams.PageSize,
                TotalCount = totalCount
            });
        }

        public async Task<ApiResponse<ComboDto>> CreateComboAsync(ComboCreateUpdateDto createDto)
        {
            // Validation
            ValidateComboInput(createDto);

            var combo = new Combo
            {
                Name = createDto.Name,
                Description = createDto.Description,
                ImageUrl = createDto.ImageUrl,
                Price = createDto.Price,
                OriginalPrice = createDto.OriginalPrice,
                DiscountBadge = createDto.DiscountBadge,
                IsActive = createDto.IsActive,
                DisplayOrder = createDto.DisplayOrder
            };

            var groupedItems = createDto.ComboItems
                .GroupBy(ci => ci.ProductId)
                .Select(g => new ComboItemInputDto
                {
                    ProductId = g.Key,
                    Quantity = g.Sum(x => x.Quantity)
                })
                .ToList();

            // Map items
            foreach (var item in groupedItems)
            {
                var product = await _context.Products.FindAsync(item.ProductId);
                if (product == null || product.IsDeleted)
                {
                    throw new BusinessException($"Sản phẩm nguyên liệu ID {item.ProductId} không tồn tại.");
                }

                combo.ComboItems.Add(new ComboItem
                {
                    ProductId = item.ProductId,
                    Quantity = item.Quantity
                });
            }

            await _comboRepository.AddComboAsync(combo);
            await _comboRepository.SaveChangesAsync();
            InvalidateCache();

            // Reload to get references mapped
            var dbCombo = await _comboRepository.GetComboByIdAsync(combo.Id);
            return ApiResponse.Success(_mapper.Map<ComboDto>(dbCombo));
        }

        public async Task<ApiResponse<ComboDto>> UpdateComboAsync(int id, ComboCreateUpdateDto updateDto)
        {
            // Validation
            ValidateComboInput(updateDto);

            var combo = await _context.Combos
                .Include(c => c.ComboItems)
                .FirstOrDefaultAsync(c => c.Id == id && !c.IsDeleted);

            if (combo == null)
            {
                throw new NotFoundException($"Combo với ID {id} không tồn tại.");
            }

            var groupedItems = updateDto.ComboItems
                .GroupBy(ci => ci.ProductId)
                .Select(g => new ComboItemInputDto
                {
                    ProductId = g.Key,
                    Quantity = g.Sum(x => x.Quantity)
                })
                .ToList();

            // Verify all products exist
            foreach (var item in groupedItems)
            {
                var product = await _context.Products.FindAsync(item.ProductId);
                if (product == null || product.IsDeleted)
                {
                    throw new BusinessException($"Sản phẩm nguyên liệu ID {item.ProductId} không tồn tại.");
                }
            }

            combo.Name = updateDto.Name;
            combo.Description = updateDto.Description;
            combo.ImageUrl = updateDto.ImageUrl;
            combo.Price = updateDto.Price;
            combo.OriginalPrice = updateDto.OriginalPrice;
            combo.DiscountBadge = updateDto.DiscountBadge;
            combo.IsActive = updateDto.IsActive;
            combo.DisplayOrder = updateDto.DisplayOrder;

            // Synchronize ComboItems properly without tracking conflicts
            var incomingProductIds = groupedItems.Select(ci => ci.ProductId).ToHashSet();

            // 1. Remove items no longer in updateDto
            var itemsToRemove = combo.ComboItems
                .Where(ci => !incomingProductIds.Contains(ci.ProductId))
                .ToList();

            foreach (var item in itemsToRemove)
            {
                _context.ComboItems.Remove(item);
            }

            // 2. Update existing items or add new ones
            foreach (var item in groupedItems)
            {
                var existingItem = combo.ComboItems.FirstOrDefault(ci => ci.ProductId == item.ProductId);
                if (existingItem != null)
                {
                    existingItem.Quantity = item.Quantity;
                }
                else
                {
                    combo.ComboItems.Add(new ComboItem
                    {
                        ComboId = combo.Id,
                        ProductId = item.ProductId,
                        Quantity = item.Quantity
                    });
                }
            }

            await _context.SaveChangesAsync();
            InvalidateCache();

            var dbCombo = await _comboRepository.GetComboByIdAsync(combo.Id);
            return ApiResponse.Success(_mapper.Map<ComboDto>(dbCombo));
        }

        public async Task<ApiResponse<bool>> DeleteComboAsync(int id)
        {
            var combo = await _comboRepository.GetComboByIdAsync(id);
            if (combo == null)
            {
                throw new NotFoundException($"Combo với ID {id} không tồn tại.");
            }

            await _comboRepository.DeleteComboAsync(combo);
            var result = await _comboRepository.SaveChangesAsync();
            InvalidateCache();
            return ApiResponse.Success(result);
        }

        public async Task<ApiResponse<bool>> ToggleComboStatusAsync(int id, bool isActive)
        {
            var combo = await _context.Combos.FindAsync(id);
            if (combo == null || combo.IsDeleted)
            {
                throw new NotFoundException($"Combo với ID {id} không tồn tại.");
            }

            combo.IsActive = isActive;
            _context.Entry(combo).Property(c => c.IsActive).IsModified = true;
            var result = await _context.SaveChangesAsync() > 0;
            InvalidateCache();
            return ApiResponse.Success(result);
        }

        public async Task<ApiResponse<bool>> UpdateComboDisplayOrderAsync(int id, int displayOrder)
        {
            var combo = await _context.Combos.FindAsync(id);
            if (combo == null || combo.IsDeleted)
            {
                throw new NotFoundException($"Combo với ID {id} không tồn tại.");
            }

            combo.DisplayOrder = displayOrder;
            _context.Entry(combo).Property(c => c.DisplayOrder).IsModified = true;
            var result = await _context.SaveChangesAsync() > 0;
            InvalidateCache();
            return ApiResponse.Success(result);
        }

        private void ValidateComboInput(ComboCreateUpdateDto dto)
        {
            if (string.IsNullOrWhiteSpace(dto.Name))
            {
                throw new ValidationException("Tên Combo không được để trống.");
            }

            if (dto.Price < 0)
            {
                throw new ValidationException("Giá bán Combo không được nhỏ hơn 0.");
            }

            if (dto.OriginalPrice.HasValue && dto.OriginalPrice.Value < dto.Price)
            {
                throw new ValidationException("Giá gốc không được nhỏ hơn giá bán.");
            }

            if (dto.ComboItems == null || !dto.ComboItems.Any())
            {
                throw new ValidationException("Combo phải chứa ít nhất một sản phẩm.");
            }

            foreach (var item in dto.ComboItems)
            {
                if (item.Quantity <= 0)
                {
                    throw new ValidationException("Số lượng sản phẩm trong Combo phải lớn hơn 0.");
                }
            }
        }

        #endregion

        #region Admin Products Management

        public async Task<ApiResponse<IEnumerable<ProductDto>>> GetAllProductsAsync()
        {
            var products = await _comboRepository.GetAllProductsAsync();
            var dtos = _mapper.Map<List<ProductDto>>(products);
            return ApiResponse.Success(dtos.AsEnumerable());
        }

        public async Task<ApiResponse<ProductDto>> CreateProductAsync(ProductCreateUpdateDto createDto)
        {
            if (string.IsNullOrWhiteSpace(createDto.Name))
            {
                throw new ValidationException("Tên sản phẩm không được rỗng.");
            }
            if (createDto.Price < 0)
            {
                throw new ValidationException("Giá sản phẩm không được âm.");
            }

            var product = _mapper.Map<Product>(createDto);
            await _comboRepository.AddProductAsync(product);
            await _comboRepository.SaveChangesAsync();

            return ApiResponse.Success(_mapper.Map<ProductDto>(product));
        }

        public async Task<ApiResponse<ProductDto>> UpdateProductAsync(int id, ProductCreateUpdateDto updateDto)
        {
            if (string.IsNullOrWhiteSpace(updateDto.Name))
            {
                throw new ValidationException("Tên sản phẩm không được rỗng.");
            }
            if (updateDto.Price < 0)
            {
                throw new ValidationException("Giá sản phẩm không được âm.");
            }

            var product = await _comboRepository.GetProductByIdAsync(id);
            if (product == null || product.IsDeleted)
            {
                throw new NotFoundException($"Sản phẩm với ID {id} không tồn tại.");
            }

            _mapper.Map(updateDto, product);
            await _comboRepository.UpdateProductAsync(product);
            await _comboRepository.SaveChangesAsync();

            return ApiResponse.Success(_mapper.Map<ProductDto>(product));
        }

        public async Task<ApiResponse<bool>> DeleteProductAsync(int id)
        {
            var product = await _comboRepository.GetProductByIdAsync(id);
            if (product == null)
            {
                throw new NotFoundException($"Sản phẩm với ID {id} không tồn tại.");
            }

            // Check if product is in use by active combos
            bool inUse = await _context.ComboItems.AnyAsync(ci => ci.ProductId == id && !ci.Combo.IsDeleted);
            if (inUse)
            {
                throw new BusinessException("Không thể xóa sản phẩm này vì đang được sử dụng trong các Combo hiện tại.");
            }

            await _comboRepository.DeleteProductAsync(product);
            var result = await _comboRepository.SaveChangesAsync();
            return ApiResponse.Success(result);
        }

        #endregion
    }
}
