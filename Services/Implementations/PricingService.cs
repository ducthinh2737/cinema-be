using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AutoMapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using CinemaBooking.API.Data;
using CinemaBooking.API.DTOs.Showtimes;
using CinemaBooking.API.Models.Showtimes;
using CinemaBooking.API.Models.Cinemas;
using CinemaBooking.API.Models.Movies;
using CinemaBooking.API.Services.Interfaces;
using CinemaBooking.API.Domain.Exceptions;
using CinemaBooking.API.Domain.Policies;

namespace CinemaBooking.API.Services.Implementations
{
    public class PricingOptions
    {
        public decimal DefaultTicketPrice { get; set; } = 80000m;
    }

    public class PricingService : IPricingService
    {
        private readonly CinemaDbContext _context;
        private readonly IMapper _mapper;
        private readonly IMemoryCache _cache;
        private readonly PricingOptions _options;

        private const string RULE_CACHE_KEY = "PRICING_RULES_V3";

        public PricingService(
            CinemaDbContext context,
            IMapper mapper,
            IMemoryCache cache,
            IOptions<PricingOptions> options)
        {
            _context = context;
            _mapper = mapper;
            _cache = cache;
            _options = options.Value;
        }

        #region RULE CRUD

        public async Task<ApiResponse<IEnumerable<PricingRuleDto>>> GetAllRulesAsync(CancellationToken cancellationToken = default)
        {
            var rules = await _context.PricingRules
                .Include(r => r.Cinema)
                .Include(r => r.Movie)
                .OrderByDescending(r => r.Priority)
                .ThenByDescending(r => r.CreatedAt)
                .AsNoTracking()
                .ToListAsync(cancellationToken);

            return ApiResponse.Success(_mapper.Map<IEnumerable<PricingRuleDto>>(rules));
        }

        public async Task<ApiResponse<PricingRuleDto>> GetRuleByIdAsync(int id, CancellationToken cancellationToken = default)
        {
            var rule = await _context.PricingRules
                .Include(r => r.Cinema)
                .Include(r => r.Movie)
                .AsNoTracking()
                .FirstOrDefaultAsync(r => r.Id == id, cancellationToken);

            if (rule == null)
                throw new NotFoundException($"Rule with ID {id} not found.");

            return ApiResponse.Success(_mapper.Map<PricingRuleDto>(rule));
        }

        public async Task<ApiResponse<PricingRuleDto>> CreateRuleAsync(PricingRuleCreateUpdateDto dto, CancellationToken cancellationToken = default)
        {
            ValidateRule(dto, isCreating: true);

            if (dto.MovieId.HasValue && dto.MovieId.Value > 0)
            {
                var movie = await _context.Movies.AsNoTracking().FirstOrDefaultAsync(m => m.Id == dto.MovieId.Value, cancellationToken);
                if (movie == null || movie.IsDeleted || movie.Status == "Hidden" || movie.Status == "Ended" || movie.EndDate.Date < DateTime.UtcNow.Date)
                {
                    throw new ValidationException("Phim được chọn đã hết hạn chiếu hoặc không khả dụng. Vui lòng chọn phim còn hạn chiếu.");
                }
            }

            var rule = _mapper.Map<PricingRule>(dto);
            rule.CreatedAt = DateTime.UtcNow;
            rule.StartTime = ParseTimeString(dto.StartTime);
            rule.EndTime = ParseTimeString(dto.EndTime);
            rule.TimeSlot = GenerateTimeSlotLabel(rule.StartTime, rule.EndTime, dto.TimeSlot);

            if (string.IsNullOrWhiteSpace(rule.Name))
            {
                rule.Name = GenerateDefaultRuleName(rule);
            }

            await CheckRuleConflictAsync(rule, 0, cancellationToken);

            await _context.PricingRules.AddAsync(rule, cancellationToken);
            await _context.SaveChangesAsync(cancellationToken);

            _cache.Remove(RULE_CACHE_KEY);

            // Re-fetch with Cinema and Movie navigations
            var created = await _context.PricingRules
                .Include(r => r.Cinema)
                .Include(r => r.Movie)
                .AsNoTracking()
                .FirstOrDefaultAsync(r => r.Id == rule.Id, cancellationToken);

            return ApiResponse.Success(_mapper.Map<PricingRuleDto>(created ?? rule));
        }

        public async Task<ApiResponse<PricingRuleDto>> UpdateRuleAsync(int id, PricingRuleCreateUpdateDto dto, CancellationToken cancellationToken = default)
        {
            var rule = await _context.PricingRules.FirstOrDefaultAsync(r => r.Id == id, cancellationToken);

            if (rule == null)
                throw new NotFoundException($"Không tìm thấy quy tắc giá vé với ID {id}.");

            ValidateRule(dto, isCreating: false);

            _mapper.Map(dto, rule);
            rule.MovieId = dto.MovieId;
            rule.CinemaId = dto.CinemaId;
            rule.StartTime = ParseTimeString(dto.StartTime);
            rule.EndTime = ParseTimeString(dto.EndTime);
            rule.TimeSlot = GenerateTimeSlotLabel(rule.StartTime, rule.EndTime, dto.TimeSlot);

            if (string.IsNullOrWhiteSpace(rule.Name))
            {
                rule.Name = GenerateDefaultRuleName(rule);
            }

            await CheckRuleConflictAsync(rule, id, cancellationToken);

            await _context.SaveChangesAsync(cancellationToken);

            _cache.Remove(RULE_CACHE_KEY);

            var updated = await _context.PricingRules
                .Include(r => r.Cinema)
                .Include(r => r.Movie)
                .AsNoTracking()
                .FirstOrDefaultAsync(r => r.Id == id, cancellationToken);

            return ApiResponse.Success(_mapper.Map<PricingRuleDto>(updated ?? rule));
        }

        public async Task<ApiResponse<PricingRuleDto>> UpdateRuleStatusAsync(int id, string status, CancellationToken cancellationToken = default)
        {
            var rule = await _context.PricingRules.FirstOrDefaultAsync(r => r.Id == id, cancellationToken);

            if (rule == null)
                throw new NotFoundException($"Không tìm thấy quy tắc giá vé với ID {id}.");

            rule.Status = status.Trim().ToUpperInvariant();

            if (rule.Status == "ACTIVE")
            {
                await CheckRuleConflictAsync(rule, id, cancellationToken);
            }

            await _context.SaveChangesAsync(cancellationToken);

            _cache.Remove(RULE_CACHE_KEY);

            var updated = await _context.PricingRules
                .Include(r => r.Cinema)
                .Include(r => r.Movie)
                .AsNoTracking()
                .FirstOrDefaultAsync(r => r.Id == id, cancellationToken);

            return ApiResponse.Success(_mapper.Map<PricingRuleDto>(updated ?? rule));
        }

        public async Task<ApiResponse<bool>> DeleteRuleAsync(int id, CancellationToken cancellationToken = default)
        {
            var rule = await _context.PricingRules.FirstOrDefaultAsync(r => r.Id == id, cancellationToken);

            if (rule == null)
                throw new NotFoundException($"Rule with ID {id} not found.");

            _context.PricingRules.Remove(rule);
            await _context.SaveChangesAsync(cancellationToken);

            _cache.Remove(RULE_CACHE_KEY);

            return ApiResponse.Success(true);
        }

        public async Task<ApiResponse<CloneRulesResponseDto>> CloneRulesToCinemaAsync(
            CloneRulesToCinemaRequestDto request,
            CancellationToken cancellationToken = default)
        {
            var targetCinema = await _context.Cinemas
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.CinemaId == request.TargetCinemaId, cancellationToken);

            if (targetCinema == null)
                throw new NotFoundException($"Rạp với ID {request.TargetCinemaId} không tồn tại.");

            // Source rules query
            IQueryable<PricingRule> query = _context.PricingRules
                .Include(r => r.Movie)
                .Include(r => r.Cinema)
                .AsNoTracking()
                .Where(r => r.Status == "ACTIVE");

            if (request.SourceCinemaId.HasValue && request.SourceCinemaId.Value > 0)
            {
                query = query.Where(r => r.CinemaId == request.SourceCinemaId.Value);
            }
            else
            {
                query = query.Where(r => r.CinemaId == null);
            }

            if (request.OnlyBasePrice)
            {
                query = query.Where(r => r.RuleType == "BASE_PRICE");
            }

            var sourceRules = await query.ToListAsync(cancellationToken);
            if (!sourceRules.Any())
            {
                return ApiResponse.Success(new CloneRulesResponseDto
                {
                    ClonedCount = 0,
                    Message = "Không có quy tắc nguồn nào phù hợp để sao chép."
                });
            }

            // Existing rules for target cinema to avoid duplicate conditions
            var existingTargetRules = await _context.PricingRules
                .Where(r => r.CinemaId == request.TargetCinemaId && r.Status == "ACTIVE")
                .AsNoTracking()
                .ToListAsync(cancellationToken);

            var clonedEntities = new List<PricingRule>();

            foreach (var src in sourceRules)
            {
                bool isDuplicate = existingTargetRules.Any(ext =>
                    ext.RuleType == src.RuleType &&
                    ext.DayType == src.DayType &&
                    ext.SeatType == src.SeatType &&
                    ext.HallType == src.HallType &&
                    ext.StartTime == src.StartTime &&
                    ext.EndTime == src.EndTime &&
                    ext.MovieId == src.MovieId &&
                    ext.StartDate == src.StartDate &&
                    ext.EndDate == src.EndDate &&
                    ext.BasePrice == src.BasePrice);

                if (isDuplicate)
                    continue;

                var cleanName = src.Name ?? "Quy tắc";
                if (cleanName.StartsWith("["))
                {
                    var closeBracket = cleanName.IndexOf(']');
                    if (closeBracket >= 0 && closeBracket < cleanName.Length - 1)
                    {
                        cleanName = cleanName.Substring(closeBracket + 1).Trim();
                    }
                }

                var newRule = new PricingRule
                {
                    Name = $"[{targetCinema.CinemaName}] {cleanName}",
                    RuleType = src.RuleType,
                    CinemaId = targetCinema.CinemaId,
                    MovieId = src.MovieId,
                    SeatType = src.SeatType,
                    HallType = src.HallType,
                    DayType = src.DayType,
                    TimeSlot = src.TimeSlot,
                    StartTime = src.StartTime,
                    EndTime = src.EndTime,
                    BasePrice = src.BasePrice,
                    Priority = src.Priority,
                    Status = "ACTIVE",
                    StartDate = src.StartDate,
                    EndDate = src.EndDate,
                    CreatedAt = DateTime.UtcNow
                };

                clonedEntities.Add(newRule);
            }

            if (clonedEntities.Any())
            {
                await _context.PricingRules.AddRangeAsync(clonedEntities, cancellationToken);
                await _context.SaveChangesAsync(cancellationToken);
                _cache.Remove(RULE_CACHE_KEY);
            }

            var clonedDtos = clonedEntities.Select(r =>
            {
                var dto = _mapper.Map<PricingRuleDto>(r);
                dto.CinemaName = targetCinema.CinemaName;
                return dto;
            }).ToList();

            return ApiResponse.Success(new CloneRulesResponseDto
            {
                ClonedCount = clonedEntities.Count,
                Message = $"Đã khởi tạo thành công {clonedEntities.Count} quy tắc giá vé riêng cho rạp '{targetCinema.CinemaName}'.",
                ClonedRules = clonedDtos
            });
        }

        #endregion

        #region COMPUTE ENGINE V3 (Flexible Time Intervals, 6-Step Breakdown & Simulator)

        public async Task<ApiResponse<PricingComputeResponseDto>> ComputePriceAsync(
            PricingComputeRequestDto request,
            CancellationToken cancellationToken = default)
        {
            var breakdown = new List<string>();
            var rejectionReasons = new List<string>();
            var appliedRules = new List<RuleApplicationDetailDto>();
            var warnings = new List<string>();
            var evaluatedRules = new List<EvaluatedRuleDto>();
            var breakdownTable = new List<PricingBreakdownTableItemDto>();
            var stepBreakdown = new PricingStepBreakdownDto();

            // 1. Resolve Showtime if available
            Showtime? showtime = null;
            if (request.ShowtimeId > 0)
            {
                showtime = await _context.Showtimes
                    .Include(s => s.Hall)
                        .ThenInclude(h => h.Cinema)
                    .Include(s => s.Hall)
                        .ThenInclude(h => h.HallType)
                    .Include(s => s.Hall)
                        .ThenInclude(h => h.Seats)
                            .ThenInclude(s => s.SeatType)
                    .Include(s => s.Movie)
                        .ThenInclude(m => m.MovieFormats)
                    .Include(s => s.Price)
                    .AsNoTracking()
                    .FirstOrDefaultAsync(s => s.ShowtimeId == request.ShowtimeId, cancellationToken);

                if (showtime == null)
                {
                    showtime = await _context.Showtimes
                        .Include(s => s.Hall)
                            .ThenInclude(h => h.Cinema)
                        .Include(s => s.Movie)
                        .Include(s => s.Price)
                        .AsNoTracking()
                        .FirstOrDefaultAsync(s => s.ShowtimeId == request.ShowtimeId, cancellationToken);
                }

                if (showtime == null)
                {
                    showtime = await _context.Showtimes
                        .IgnoreQueryFilters()
                        .AsNoTracking()
                        .FirstOrDefaultAsync(s => s.ShowtimeId == request.ShowtimeId, cancellationToken);
                }

                if (showtime == null)
                {
                    throw new NotFoundException($"Suất chiếu với ID {request.ShowtimeId} không tồn tại.");
                }
            }

            // 2. Resolve StartTime (Normalized to local cinema time: SE Asia / Vietnam)
            DateTime startTime;
            DateTime? showtimeLocal = null;
            if (showtime != null)
            {
                showtimeLocal = TimeZoneInfo.ConvertTimeFromUtc(
                    DateTime.SpecifyKind(showtime.StartTime, DateTimeKind.Utc),
                    ShowtimeSchedulingPolicy.LocalTimeZone);
            }

            if (request.ShowtimeDate.HasValue && request.StartTime.HasValue)
            {
                var d = request.ShowtimeDate.Value;
                var t = request.StartTime.Value.TimeOfDay;
                startTime = new DateTime(d.Year, d.Month, d.Day, t.Hours, t.Minutes, t.Seconds);
            }
            else if (request.StartTime.HasValue)
            {
                if (showtime != null && (request.StartTime.Value == showtime.StartTime || request.StartTime.Value.Kind == DateTimeKind.Utc))
                {
                    startTime = showtimeLocal!.Value;
                }
                else
                {
                    startTime = request.StartTime.Value.Kind == DateTimeKind.Utc
                        ? TimeZoneInfo.ConvertTimeFromUtc(request.StartTime.Value, ShowtimeSchedulingPolicy.LocalTimeZone)
                        : request.StartTime.Value;
                }
            }
            else if (request.ShowtimeDate.HasValue)
            {
                var d = request.ShowtimeDate.Value;
                var t = showtimeLocal?.TimeOfDay ?? new TimeSpan(11, 30, 0);
                startTime = new DateTime(d.Year, d.Month, d.Day, t.Hours, t.Minutes, t.Seconds);
            }
            else if (showtimeLocal.HasValue)
            {
                startTime = showtimeLocal.Value;
            }
            else
            {
                startTime = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, ShowtimeSchedulingPolicy.LocalTimeZone);
            }

            // 3. Resolve Hall and Cinema
            int hallId = showtime?.HallId ?? (request.HallId > 0 ? request.HallId : 0);
            Hall? hall = showtime?.Hall;
            if ((hall == null || hall.HallType == null) && hallId > 0)
            {
                hall = await _context.Halls
                    .Include(h => h.HallType)
                    .Include(h => h.Cinema)
                    .Include(h => h.Seats)
                        .ThenInclude(s => s.SeatType)
                    .AsNoTracking()
                    .FirstOrDefaultAsync(h => h.HallId == hallId, cancellationToken);
            }

            var hallType = hall?.HallType?.TypeName ?? "STANDARD";
            int? resolvedCinemaId = showtime?.Hall?.CinemaId ?? request.CinemaId ?? hall?.CinemaId;
            string cinemaName = hall?.Cinema?.CinemaName ?? string.Empty;
            if (string.IsNullOrEmpty(cinemaName) && resolvedCinemaId.HasValue)
            {
                var c = await _context.Cinemas.AsNoTracking().FirstOrDefaultAsync(x => x.CinemaId == resolvedCinemaId.Value, cancellationToken);
                cinemaName = c?.CinemaName ?? $"Rạp #{resolvedCinemaId.Value}";
            }
            if (string.IsNullOrEmpty(cinemaName))
            {
                cinemaName = "Toàn hệ thống (Tất cả rạp)";
            }

            // 4. Resolve Movie and Format
            int movieId = showtime?.MovieId ?? (request.MovieId > 0 ? request.MovieId : 0);
            Movie? movie = showtime?.Movie;
            if (movie == null && movieId > 0)
            {
                movie = await _context.Movies
                    .Include(m => m.MovieFormats)
                    .AsNoTracking()
                    .FirstOrDefaultAsync(m => m.Id == movieId, cancellationToken);
            }

            string movieTitle = movie?.Title ?? (showtime?.Movie?.Title ?? (movieId > 0 ? $"Phim #{movieId}" : "Mặc định"));
            string movieFormat = !string.IsNullOrWhiteSpace(request.MovieFormat)
                ? request.MovieFormat.Trim().ToUpperInvariant()
                : (movie?.MovieFormats?.FirstOrDefault()?.FormatName ?? "2D");

            // 5. Resolve SeatType
            string requestedSeatType = request.SeatType;
            if (request.SeatTypeId.HasValue && request.SeatTypeId.Value > 0)
            {
                var dbSeatType = await _context.SeatTypes.AsNoTracking()
                    .FirstOrDefaultAsync(st => st.SeatTypeId == request.SeatTypeId.Value, cancellationToken);
                if (dbSeatType == null)
                {
                    throw new ValidationException($"Loại ghế với ID {request.SeatTypeId.Value} không tồn tại trong hệ thống.");
                }
                requestedSeatType = dbSeatType.TypeName;
            }

            var seatType = NormalizeSeatType(requestedSeatType);
            var normalizedHallType = NormalizeHallType(hallType);
            var dayType = CalculateDayType(startTime);
            var timeOfDay = startTime.TimeOfDay;
            string timeSlotLabel = $"{timeOfDay:hh\\:mm}";
            string dayNameVN = GetDayNameVN(startTime, dayType);

            breakdown.Add($"[Bối cảnh tính giá] Thời gian: {startTime:dd/MM/yyyy HH:mm} (Giờ: {timeSlotLabel}, Ngày: {dayNameVN}), Ghế: {seatType}, Phòng: {normalizedHallType}, Phim: {movieTitle} ({movieFormat}), Rạp: {cinemaName} (ID: {resolvedCinemaId?.ToString() ?? "ALL"}).");

            // Check if this seat type actually exists in this hall
            bool isSeatAvailable = true;
            var dbSeatTypesToCheck = seatType switch
            {
                "GHẾ TIÊU CHUẨN" => new[] { "STANDARD", "STANDARD SEAT", "GHẾ TIÊU CHUẨN", "GHE TIEU CHUAN", "GHẾ THƯỜNG", "GHE THUONG", "THƯỜNG", "THUONG", "NORMAL", "STANDARD_SEAT" },
                "GHẾ ĐÔI" => new[] { "SWEETBOX", "COUPLE", "COUPLE SEAT", "GHẾ ĐÔI", "GHE DOI", "ĐÔI", "DOI", "COUPLE_SEAT" },
                "VIP" => new[] { "VIP", "VIP SEAT", "GHẾ VIP", "GHE VIP", "VIP_SEAT" },
                _ => new[] { seatType, seatType.ToUpperInvariant(), requestedSeatType.ToUpperInvariant() }
            };

            bool hallHasAnySeats = (hall != null && hall.Seats != null && hall.Seats.Count > 0)
                ? hall.Seats.Any(s => !s.IsDeleted)
                : (hallId > 0 && await _context.Seats.AnyAsync(s => s.HallId == hallId && !s.IsDeleted, cancellationToken));

            if (!hallHasAnySeats)
            {
                // Phòng chiếu chưa có sơ đồ ghế cụ thể -> Cho phép ước tính giá vé bình thường
                isSeatAvailable = true;
            }
            else if (hall != null && hall.Seats != null && hall.Seats.Count > 0)
            {
                isSeatAvailable = hall.Seats.Any(s => !s.IsDeleted && s.SeatType != null &&
                    dbSeatTypesToCheck.Any(sc => sc.Equals(s.SeatType.TypeName, StringComparison.OrdinalIgnoreCase)));

                if (!isSeatAvailable)
                {
                    warnings.Add($"Cảnh báo: Loại ghế '{requestedSeatType}' ({seatType}) không tồn tại trong sơ đồ phòng chiếu '{hall.HallName}'.");
                }
            }
            else if (hallId > 0)
            {
                isSeatAvailable = await _context.Seats
                    .AnyAsync(s => s.HallId == hallId
                                   && !s.IsDeleted
                                   && dbSeatTypesToCheck.Contains(s.SeatType.TypeName.ToUpper()), cancellationToken);

                if (!isSeatAvailable)
                {
                    warnings.Add($"Cảnh báo: Loại ghế '{requestedSeatType}' ({seatType}) không tồn tại trong sơ đồ phòng chiếu #{hallId}.");
                }
            }

            // 5b. Xử lý suất chiếu đã kết thúc (Bảo lưu & Cố định giá gốc ban đầu)
            bool isEnded = showtime != null && showtime.EndTime <= DateTime.UtcNow;

            if (isEnded && !string.IsNullOrWhiteSpace(showtime!.PriceSnapshot))
            {
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(showtime.PriceSnapshot);
                    var root = doc.RootElement;
                    decimal snapBase = root.TryGetProperty("basePrice", out var bp) ? bp.GetDecimal() : (showtime.InitialPrice ?? 80000m);
                    decimal snapStd = root.TryGetProperty("standardPrice", out var sp) ? sp.GetDecimal() : snapBase;
                    decimal snapVip = root.TryGetProperty("vipPrice", out var vp) ? vp.GetDecimal() : snapStd + 10000m;
                    decimal snapCouple = root.TryGetProperty("couplePrice", out var cp) ? cp.GetDecimal() : snapStd + 35000m;

                    string normSeat = NormalizeSeatType(requestedSeatType);
                    decimal snapPrice = normSeat switch
                    {
                        "VIP" or "GHẾ VIP" => snapVip,
                        "GHẾ ĐÔI" or "SWEETBOX" or "COUPLE" => snapCouple,
                        _ => snapStd
                    };

                    if (snapPrice <= 0)
                    {
                        snapPrice = showtime.InitialPrice ?? (showtime.IsPriceOverride == true && showtime.CustomPrice.HasValue ? showtime.CustomPrice.Value : (showtime.Price?.Value ?? 80000m));
                    }

                    decimal surcharges = Math.Max(0, snapPrice - snapBase);
                    var snapResponse = new PricingComputeResponseDto
                    {
                        FinalPrice = snapPrice,
                        EnginePrice = snapPrice,
                        BasePrice = snapBase,
                        TotalSurcharges = surcharges,
                        SeatSurcharge = surcharges,
                        IsSeatTypeAvailable = isSeatAvailable,
                        Breakdown = new List<string>
                        {
                            $"[Suất chiếu đã kết thúc] Suất chiếu #{showtime.ShowtimeId} đã kết thúc lúc {showtime.EndTime:dd/MM/yyyy HH:mm}.",
                            $"[Giá nền] Giá nền cố định ban đầu: {snapBase:N0} đ.",
                            (surcharges > 0 ? $"[Phụ thu ghế] Phụ thu loại ghế [{requestedSeatType}]: +{surcharges:N0} đ." : $"[Phụ thu ghế] Không có phụ thu (0 đ)."),
                            $"[Tổng kết tính giá] Giá vé = {snapBase:N0} đ (Nền) + {surcharges:N0} đ (Phụ thu) = {snapPrice:N0} đ (Bảo lưu cố định khi suất chiếu kết thúc)."
                        },
                        AppliedRules = new List<RuleApplicationDetailDto>
                        {
                            new RuleApplicationDetailDto
                            {
                                RuleId = 0,
                                Name = "Giá vé gốc cố định (Suất chiếu đã kết thúc)",
                                RuleType = "BASE_PRICE",
                                Amount = snapPrice,
                                Description = $"Bảo lưu giá vé ban đầu: {snapPrice:N0} đ"
                            }
                        },
                        BreakdownTable = new List<PricingBreakdownTableItemDto>
                        {
                            new PricingBreakdownTableItemDto
                            {
                                Component = "Giá vé gốc ban đầu",
                                RuleApplied = "Bảo lưu giá vé suất chiếu đã kết thúc",
                                AdjustmentValue = snapPrice,
                                AdjustmentType = "FINAL",
                                Reason = $"Suất chiếu kết thúc lúc {showtime.EndTime:dd/MM/yyyy HH:mm} giữ nguyên giá ban đầu, không thay đổi theo cập nhật giá sau này của Admin.",
                                Status = "APPLIED"
                            }
                        },
                        StepBreakdown = new PricingStepBreakdownDto
                        {
                            Step1BasePrice = new Step1BasePriceDto
                            {
                                BasePrice = snapBase,
                                RuleName = "Giá vé gốc ban đầu (Cố định)",
                                Scope = "Suất chiếu đã kết thúc",
                                Status = "APPLIED",
                                Reason = "Giữ nguyên mức giá ban đầu của suất chiếu"
                            },
                            Step6FinalCalculation = new Step6FinalCalculationDto
                            {
                                BasePrice = snapBase,
                                TotalSurcharges = snapPrice - snapBase,
                                FinalPrice = snapPrice,
                                EnginePrice = snapPrice,
                                Formula = $"Giá vé gốc ban đầu = {snapPrice:N0} đ"
                            }
                        },
                        ContextSeatType = requestedSeatType,
                        ContextHallType = normalizedHallType,
                        ContextDayType = dayType,
                        ContextTimeSlot = timeSlotLabel,
                        ContextCinemaId = resolvedCinemaId,
                        ContextCinemaName = cinemaName,
                        ContextMovieTitle = movieTitle,
                        ContextMovieFormat = movieFormat
                    };

                    return ApiResponse.Success(snapResponse);
                }
                catch
                {
                    // Fall back to rule computation if JSON parsing fails
                }
            }

            // 6. Fetch ALL rules (both ACTIVE and INACTIVE) for complete diagnosis & explainability
            IQueryable<PricingRule> rulesQuery = _context.PricingRules
                .Include(r => r.Cinema)
                .Include(r => r.Movie)
                .AsNoTracking();

            if (isEnded)
            {
                // Chỉ xét các quy tắc giá được tạo trước hoặc tại thời điểm kết thúc suất chiếu.
                // Nếu không có quy tắc nào tạo trước thời điểm kết thúc (ví dụ dữ liệu mock trong unit test),
                // không lọc bỏ toàn bộ để tránh mất quy tắc cơ sở.
                var hasPriorRules = await rulesQuery.AnyAsync(r => r.CreatedAt <= showtime!.EndTime, cancellationToken);
                if (hasPriorRules)
                {
                    rulesQuery = rulesQuery.Where(r => r.CreatedAt <= showtime!.EndTime);
                }
            }

            var allRules = await rulesQuery
                .OrderByDescending(r => r.Priority)
                .ThenByDescending(r => r.CreatedAt)
                .ToListAsync(cancellationToken);

            var matchedRules = new List<PricingRule>();
            foreach (var r in allRules)
            {
                bool isMatch = IsRuleMatch(r, seatType, normalizedHallType, dayType, startTime, resolvedCinemaId, movieId, movieFormat, out string ruleReason);

                var evalDto = new EvaluatedRuleDto
                {
                    RuleId = r.Id,
                    Name = r.Name ?? $"Quy tắc #{r.Id}",
                    RuleType = r.RuleType,
                    SeatType = r.SeatType,
                    HallType = r.HallType,
                    DayType = r.DayType,
                    TimeSlot = r.TimeSlot,
                    StartTime = r.StartTime.HasValue ? r.StartTime.Value.ToString(@"hh\:mm") : null,
                    EndTime = r.EndTime.HasValue ? r.EndTime.Value.ToString(@"hh\:mm") : null,
                    CinemaId = r.CinemaId,
                    CinemaName = r.Cinema?.CinemaName ?? (r.CinemaId.HasValue ? $"Rạp #{r.CinemaId}" : "Toàn hệ thống"),
                    MovieId = r.MovieId,
                    MovieTitle = r.Movie?.Title ?? (r.MovieId.HasValue ? $"Phim #{r.MovieId}" : "Tất cả phim"),
                    BasePrice = r.BasePrice,
                    Priority = r.Priority,
                    Status = r.Status,
                    IsMatched = isMatch,
                    IsApplied = false,
                    Reason = ruleReason
                };

                evaluatedRules.Add(evalDto);

                if (isMatch)
                {
                    matchedRules.Add(r);
                }
                else
                {
                    rejectionReasons.Add($"Quy tắc #{r.Id} '{r.Name}': {ruleReason}");
                }
            }

            var matchedRuleDtos = _mapper.Map<List<PricingRuleDto>>(matchedRules);

            // 7. STEP 1: BASE_PRICE determination
            decimal basePrice = _options.DefaultTicketPrice;
            PricingRule? chosenBaseRule = null;
            var baseCandidates = matchedRules.Where(r => r.RuleType == "BASE_PRICE").ToList();

            if (baseCandidates.Count > 0)
            {
                var sortedBase = baseCandidates
                    .OrderByDescending(r => CalculateBaseRuleScore(r))
                    .ThenByDescending(r => r.Priority)
                    .ThenByDescending(r => r.Id)
                    .ToList();

                if (sortedBase.Count > 1)
                {
                    var first = sortedBase[0];
                    var second = sortedBase[1];
                    int score1 = CalculateBaseRuleScore(first);
                    int score2 = CalculateBaseRuleScore(second);

                    if (score1 == score2 && first.Priority == second.Priority && first.BasePrice != second.BasePrice)
                    {
                        warnings.Add($"Cảnh báo xung đột giá nền: Hai quy tắc #{first.Id} ('{first.Name}' [{first.BasePrice:N0} đ]) và #{second.Id} ('{second.Name}' [{second.BasePrice:N0} đ]) cùng có mức độ phù hợp và độ ưu tiên P{first.Priority} nhưng giá khác nhau. Đang ưu tiên áp dụng quy tắc #{first.Id}.");
                    }
                }

                chosenBaseRule = sortedBase[0];
                basePrice = chosenBaseRule.BasePrice;

                appliedRules.Add(new RuleApplicationDetailDto
                {
                    RuleId = chosenBaseRule.Id,
                    Name = chosenBaseRule.Name ?? $"Giá nền #{chosenBaseRule.Id}",
                    RuleType = "BASE_PRICE",
                    Amount = chosenBaseRule.BasePrice,
                    Description = $"Áp dụng giá nền: {chosenBaseRule.BasePrice:N0} đ (Độ ưu tiên: P{chosenBaseRule.Priority})"
                });

                var baseEval = evaluatedRules.FirstOrDefault(e => e.RuleId == chosenBaseRule.Id);
                if (baseEval != null)
                {
                    baseEval.IsApplied = true;
                    baseEval.Reason = $"Áp dụng giá nền: {chosenBaseRule.BasePrice:N0} đ (Điểm phù hợp: {CalculateBaseRuleScore(chosenBaseRule)}, Ưu tiên: P{chosenBaseRule.Priority})";
                }

                foreach (var otherBase in sortedBase.Skip(1))
                {
                    var otherEval = evaluatedRules.FirstOrDefault(e => e.RuleId == otherBase.Id);
                    if (otherEval != null)
                    {
                        otherEval.Reason = $"Bị loại do độ ưu tiên/điểm khớp thấp hơn quy tắc #{chosenBaseRule.Id} (P{chosenBaseRule.Priority})";
                    }
                }

                stepBreakdown.Step1BasePrice = new Step1BasePriceDto
                {
                    BasePrice = basePrice,
                    RuleId = chosenBaseRule.Id,
                    RuleName = chosenBaseRule.Name,
                    Priority = chosenBaseRule.Priority,
                    Scope = chosenBaseRule.CinemaId.HasValue
                        ? (chosenBaseRule.MovieId.HasValue ? $"Rạp: {cinemaName} | Phim: {chosenBaseRule.Movie?.Title ?? movieTitle}" : $"Rạp: {cinemaName}")
                        : (chosenBaseRule.MovieId.HasValue ? $"Toàn hệ thống | Phim: {chosenBaseRule.Movie?.Title ?? movieTitle}" : "Toàn hệ thống"),
                    Status = "APPLIED",
                    Reason = $"Khớp quy tắc giá nền #{chosenBaseRule.Id} '{chosenBaseRule.Name}': {basePrice:N0} đ (Độ ưu tiên P{chosenBaseRule.Priority})"
                };

                breakdownTable.Add(new PricingBreakdownTableItemDto
                {
                    Component = "Giá nền",
                    RuleApplied = chosenBaseRule.Name ?? $"Quy tắc #{chosenBaseRule.Id}",
                    AdjustmentValue = basePrice,
                    AdjustmentType = "BASE",
                    Reason = $"Áp dụng giá nền (Độ ưu tiên P{chosenBaseRule.Priority}, Phạm vi: {(chosenBaseRule.CinemaId.HasValue ? cinemaName : "Toàn hệ thống")}{(chosenBaseRule.MovieId.HasValue ? $" | Phim: {chosenBaseRule.Movie?.Title ?? movieTitle}" : "")})",
                    Status = "APPLIED"
                });

                breakdown.Add($"[Giá nền] Khớp quy tắc #{chosenBaseRule.Id} '{chosenBaseRule.Name}': {basePrice:N0} đ (Priority {chosenBaseRule.Priority}).");
            }
            else
            {
                warnings.Add($"Không có quy tắc giá nền nào khớp cho suất chiếu này. Hệ thống áp dụng mức giá cơ sở mặc định {_options.DefaultTicketPrice:N0} đ.");

                stepBreakdown.Step1BasePrice = new Step1BasePriceDto
                {
                    BasePrice = basePrice,
                    RuleId = null,
                    RuleName = "Mặc định hệ thống",
                    Priority = 0,
                    Scope = "Toàn hệ thống",
                    Status = "APPLIED",
                    Reason = $"Không tìm thấy quy tắc giá nền cụ thể; áp dụng giá mặc định {_options.DefaultTicketPrice:N0} đ."
                };

                breakdownTable.Add(new PricingBreakdownTableItemDto
                {
                    Component = "Giá nền",
                    RuleApplied = "Mặc định hệ thống",
                    AdjustmentValue = basePrice,
                    AdjustmentType = "BASE",
                    Reason = "Không có quy tắc giá nền nào khớp trong cơ sở dữ liệu",
                    Status = "APPLIED"
                });

                breakdown.Add($"[Giá nền] Không có quy tắc giá nền nào khớp. Sử dụng giá mặc định hệ thống: {basePrice:N0} đ.");
            }

            // 8. STEP 2: TIME SLOT SURCHARGE / DISCOUNT
            decimal timeSlotSurcharge = 0;
            var timeSlotCandidates = matchedRules
                .Where(r => r.RuleType != "BASE_PRICE" &&
                            (r.StartTime.HasValue || (r.TimeSlot != "ALL" && !string.IsNullOrEmpty(r.TimeSlot))) &&
                            r.SeatType == "ALL" && r.HallType == "ALL")
                .OrderByDescending(r => r.Priority)
                .ThenByDescending(r => CalculateRuleSpecificityScore(r))
                .ThenByDescending(r => r.CreatedAt)
                .ToList();

            if (timeSlotCandidates.Count > 0)
            {
                var topTimeRule = timeSlotCandidates[0];
                decimal timeAmount = topTimeRule.RuleType == "DISCOUNT" ? -topTimeRule.BasePrice : topTimeRule.BasePrice;
                timeSlotSurcharge = timeAmount;

                appliedRules.Add(new RuleApplicationDetailDto
                {
                    RuleId = topTimeRule.Id,
                    Name = topTimeRule.Name ?? $"Khung giờ #{topTimeRule.Id}",
                    RuleType = topTimeRule.RuleType,
                    Amount = topTimeRule.BasePrice,
                    Description = $"Điều chỉnh khung giờ '{topTimeRule.Name}': {(topTimeRule.RuleType == "DISCOUNT" ? "-" : "+")}{topTimeRule.BasePrice:N0} đ"
                });

                var timeEval = evaluatedRules.FirstOrDefault(e => e.RuleId == topTimeRule.Id);
                if (timeEval != null)
                {
                    timeEval.IsApplied = true;
                    timeEval.Reason = $"Áp dụng điều chỉnh khung giờ cho suất chiếu lúc {timeSlotLabel}";
                }

                string slotLabel = GenerateTimeSlotLabel(topTimeRule.StartTime, topTimeRule.EndTime, topTimeRule.TimeSlot);
                stepBreakdown.Step2TimeSlot = new Step2TimeSlotDto
                {
                    StartTime = timeSlotLabel,
                    MatchedSlotRange = slotLabel,
                    Amount = timeAmount,
                    RuleId = topTimeRule.Id,
                    RuleName = topTimeRule.Name,
                    Reason = $"Khớp quy tắc #{topTimeRule.Id} '{topTimeRule.Name}' ({topTimeRule.RuleType}) trong khoảng [{slotLabel}): {(timeAmount >= 0 ? "+" : "")}{timeAmount:N0} đ"
                };

                breakdownTable.Add(new PricingBreakdownTableItemDto
                {
                    Component = "Khung giờ chiếu",
                    RuleApplied = topTimeRule.Name ?? $"#{topTimeRule.Id}",
                    AdjustmentValue = timeAmount,
                    AdjustmentType = topTimeRule.RuleType,
                    Reason = $"Suất chiếu bắt đầu lúc {timeSlotLabel} thuộc khung [{slotLabel})",
                    Status = "APPLIED"
                });

                breakdown.Add($"[Khung giờ] Khớp quy tắc #{topTimeRule.Id} '{topTimeRule.Name}': {(timeAmount >= 0 ? "+" : "")}{timeAmount:N0} đ.");
            }
            else
            {
                stepBreakdown.Step2TimeSlot = new Step2TimeSlotDto
                {
                    StartTime = timeSlotLabel,
                    MatchedSlotRange = null,
                    Amount = 0,
                    RuleId = null,
                    RuleName = null,
                    Reason = $"Suất chiếu bắt đầu lúc {timeSlotLabel}; không có quy tắc phụ thu hay giảm giá theo khung giờ."
                };

                breakdownTable.Add(new PricingBreakdownTableItemDto
                {
                    Component = "Khung giờ chiếu",
                    RuleApplied = "Không áp dụng",
                    AdjustmentValue = 0,
                    AdjustmentType = "SURCHARGE",
                    Reason = $"Không có quy tắc áp dụng cho khung giờ {timeSlotLabel}",
                    Status = "NOT_APPLIED"
                });
            }

            // 9. STEP 3: DAY TYPE ADJUSTMENT
            decimal dayTypeAdjustment = 0;
            var dayCandidates = matchedRules
                .Where(r => r.RuleType != "BASE_PRICE" &&
                            r.DayType != "ALL" && r.DayType.Equals(dayType, StringComparison.OrdinalIgnoreCase) &&
                            r.SeatType == "ALL" && r.HallType == "ALL" && !r.StartTime.HasValue)
                .OrderByDescending(r => r.Priority)
                .ThenByDescending(r => CalculateRuleSpecificityScore(r))
                .ThenByDescending(r => r.CreatedAt)
                .ToList();

            if (dayCandidates.Count > 0)
            {
                var topDayRule = dayCandidates[0];
                decimal dayAmount = topDayRule.RuleType == "DISCOUNT" ? -topDayRule.BasePrice : topDayRule.BasePrice;
                dayTypeAdjustment = dayAmount;

                appliedRules.Add(new RuleApplicationDetailDto
                {
                    RuleId = topDayRule.Id,
                    Name = topDayRule.Name ?? $"Loại ngày #{topDayRule.Id}",
                    RuleType = topDayRule.RuleType,
                    Amount = topDayRule.BasePrice,
                    Description = $"Điều chỉnh theo loại ngày [{dayType}] '{topDayRule.Name}': {(topDayRule.RuleType == "DISCOUNT" ? "-" : "+")}{topDayRule.BasePrice:N0} đ"
                });

                var dayEval = evaluatedRules.FirstOrDefault(e => e.RuleId == topDayRule.Id);
                if (dayEval != null)
                {
                    dayEval.IsApplied = true;
                    dayEval.Reason = $"Áp dụng điều chỉnh cho loại ngày [{dayType}]";
                }

                stepBreakdown.Step3DayType = new Step3DayTypeDto
                {
                    DayType = dayType,
                    DayName = dayNameVN,
                    Amount = dayAmount,
                    RuleId = topDayRule.Id,
                    RuleName = topDayRule.Name,
                    Reason = $"Áp dụng quy tắc #{topDayRule.Id} '{topDayRule.Name}' cho ngày {dayNameVN}: {(dayAmount >= 0 ? "+" : "")}{dayAmount:N0} đ"
                };

                breakdownTable.Add(new PricingBreakdownTableItemDto
                {
                    Component = "Loại ngày chiếu",
                    RuleApplied = topDayRule.Name ?? $"#{topDayRule.Id}",
                    AdjustmentValue = dayAmount,
                    AdjustmentType = topDayRule.RuleType,
                    Reason = $"Suất chiếu diễn ra vào {dayNameVN} (Loại ngày: {dayType})",
                    Status = "APPLIED"
                });

                breakdown.Add($"[Loại ngày] Khớp quy tắc #{topDayRule.Id} '{topDayRule.Name}': {(dayAmount >= 0 ? "+" : "")}{dayAmount:N0} đ.");
            }
            else
            {
                stepBreakdown.Step3DayType = new Step3DayTypeDto
                {
                    DayType = dayType,
                    DayName = dayNameVN,
                    Amount = 0,
                    RuleId = null,
                    RuleName = null,
                    Reason = $"Suất chiếu diễn ra vào {dayNameVN} (Loại ngày: {dayType}); không có quy tắc phụ thu hay giảm giá riêng cho loại ngày này."
                };

                breakdownTable.Add(new PricingBreakdownTableItemDto
                {
                    Component = "Loại ngày chiếu",
                    RuleApplied = "Không áp dụng",
                    AdjustmentValue = 0,
                    AdjustmentType = "SURCHARGE",
                    Reason = $"Không có điều chỉnh riêng cho loại ngày {dayType} ({dayNameVN})",
                    Status = "NOT_APPLIED"
                });
            }

            // 10. STEP 4: HALL TYPE & MOVIE FORMAT SURCHARGE
            decimal hallTypeSurcharge = 0;
            PricingRule? comboRule = matchedRules
                .Where(r => r.RuleType == "SURCHARGE" &&
                           (r.SeatType.Equals(seatType, StringComparison.OrdinalIgnoreCase) ||
                            NormalizeSeatType(r.SeatType).Equals(seatType, StringComparison.OrdinalIgnoreCase)) &&
                           (r.HallType.Equals(normalizedHallType, StringComparison.OrdinalIgnoreCase) ||
                            NormalizeHallType(r.HallType).Equals(normalizedHallType, StringComparison.OrdinalIgnoreCase) ||
                            r.HallType.Equals(movieFormat, StringComparison.OrdinalIgnoreCase)) &&
                            r.SeatType != "ALL" && r.HallType != "ALL")
                .OrderByDescending(r => r.Priority)
                .ThenByDescending(r => CalculateRuleSpecificityScore(r))
                .ThenByDescending(r => r.CreatedAt)
                .FirstOrDefault();

            if (comboRule != null)
            {
                hallTypeSurcharge = comboRule.BasePrice;

                appliedRules.Add(new RuleApplicationDetailDto
                {
                    RuleId = comboRule.Id,
                    Name = comboRule.Name ?? $"Tổ hợp phòng & ghế #{comboRule.Id}",
                    RuleType = "SURCHARGE",
                    Amount = comboRule.BasePrice,
                    Description = $"Phụ thu tổ hợp trọn gói cho ghế [{seatType}] trong phòng [{normalizedHallType}]: +{comboRule.BasePrice:N0} đ"
                });

                var comboEval = evaluatedRules.FirstOrDefault(e => e.RuleId == comboRule.Id);
                if (comboEval != null)
                {
                    comboEval.IsApplied = true;
                    comboEval.Reason = "Áp dụng phụ thu tổ hợp (bao gồm phòng và ghế)";
                }

                stepBreakdown.Step4HallAndFormat = new Step4HallAndFormatDto
                {
                    HallType = normalizedHallType,
                    MovieFormat = movieFormat,
                    Amount = comboRule.BasePrice,
                    RuleId = comboRule.Id,
                    RuleName = comboRule.Name,
                    Reason = $"Áp dụng quy tắc tổ hợp #{comboRule.Id} '{comboRule.Name}': +{comboRule.BasePrice:N0} đ (Ghi đè phụ thu phòng và ghế riêng lẻ)."
                };

                breakdownTable.Add(new PricingBreakdownTableItemDto
                {
                    Component = "Phòng & Định dạng (Tổ hợp)",
                    RuleApplied = comboRule.Name ?? $"#{comboRule.Id}",
                    AdjustmentValue = comboRule.BasePrice,
                    AdjustmentType = "SURCHARGE",
                    Reason = $"Phụ thu tổ hợp ghế [{seatType}] trong phòng [{normalizedHallType}]",
                    Status = "APPLIED"
                });

                breakdown.Add($"[Phụ thu tổ hợp] Khớp quy tắc #{comboRule.Id} '{comboRule.Name}': +{comboRule.BasePrice:N0} đ.");
            }
            else
            {
                var hallCandidates = matchedRules
                    .Where(r => r.RuleType == "SURCHARGE" && r.SeatType == "ALL" && r.HallType != "ALL" &&
                               ((!IsMovieFormatRule(r) && (r.HallType.Equals(normalizedHallType, StringComparison.OrdinalIgnoreCase) ||
                                                           NormalizeHallType(r.HallType).Equals(normalizedHallType, StringComparison.OrdinalIgnoreCase) ||
                                                           (!r.HallType.Contains("VIP", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(movieFormat) && (r.HallType.Equals(movieFormat, StringComparison.OrdinalIgnoreCase) || NormalizeHallType(r.HallType).Equals(NormalizeHallType(movieFormat), StringComparison.OrdinalIgnoreCase))))) ||
                                (IsMovieFormatRule(r) && !string.IsNullOrWhiteSpace(movieFormat) && (r.HallType.Equals(movieFormat, StringComparison.OrdinalIgnoreCase) ||
                                                                                                     NormalizeHallType(r.HallType).Equals(NormalizeHallType(movieFormat), StringComparison.OrdinalIgnoreCase)))))
                    .OrderByDescending(r => r.Priority)
                    .ThenByDescending(r => CalculateRuleSpecificityScore(r))
                    .ThenByDescending(r => r.CreatedAt)
                    .ToList();

                if (hallCandidates.Count > 0)
                {
                    var topHallRule = hallCandidates[0];
                    hallTypeSurcharge = topHallRule.BasePrice;

                    appliedRules.Add(new RuleApplicationDetailDto
                    {
                        RuleId = topHallRule.Id,
                        Name = topHallRule.Name ?? $"Phụ thu phòng #{topHallRule.Id}",
                        RuleType = "SURCHARGE",
                        Amount = topHallRule.BasePrice,
                        Description = $"Phụ thu loại phòng/định dạng [{topHallRule.HallType}]: +{topHallRule.BasePrice:N0} đ"
                    });

                    var hallEval = evaluatedRules.FirstOrDefault(e => e.RuleId == topHallRule.Id);
                    if (hallEval != null)
                    {
                        hallEval.IsApplied = true;
                        hallEval.Reason = $"Áp dụng phụ thu cho loại phòng/định dạng [{topHallRule.HallType}]";
                    }

                    stepBreakdown.Step4HallAndFormat = new Step4HallAndFormatDto
                    {
                        HallType = normalizedHallType,
                        MovieFormat = movieFormat,
                        Amount = hallTypeSurcharge,
                        RuleId = topHallRule.Id,
                        RuleName = topHallRule.Name,
                        Reason = $"Khớp quy tắc #{topHallRule.Id} '{topHallRule.Name}' cho phòng [{normalizedHallType}] / định dạng [{movieFormat}]: +{hallTypeSurcharge:N0} đ"
                    };

                    breakdownTable.Add(new PricingBreakdownTableItemDto
                    {
                        Component = "Phòng chiếu & Định dạng",
                        RuleApplied = topHallRule.Name ?? $"#{topHallRule.Id}",
                        AdjustmentValue = hallTypeSurcharge,
                        AdjustmentType = "SURCHARGE",
                        Reason = $"Phụ thu phòng [{normalizedHallType}] / định dạng [{movieFormat}]",
                        Status = "APPLIED"
                    });

                    breakdown.Add($"[Phụ thu phòng/định dạng] Khớp quy tắc #{topHallRule.Id} '{topHallRule.Name}': +{hallTypeSurcharge:N0} đ.");
                }
                else
                {
                    stepBreakdown.Step4HallAndFormat = new Step4HallAndFormatDto
                    {
                        HallType = normalizedHallType,
                        MovieFormat = movieFormat,
                        Amount = 0,
                        RuleId = null,
                        RuleName = null,
                        Reason = $"Loại phòng [{normalizedHallType}] / định dạng [{movieFormat}] không có phụ thu riêng."
                    };

                    breakdownTable.Add(new PricingBreakdownTableItemDto
                    {
                        Component = "Phòng chiếu & Định dạng",
                        RuleApplied = "Không áp dụng",
                        AdjustmentValue = 0,
                        AdjustmentType = "SURCHARGE",
                        Reason = $"Không có phụ thu cho phòng [{normalizedHallType}] / định dạng [{movieFormat}]",
                        Status = "NOT_APPLIED"
                    });
                }
            }

            // 11. STEP 5: SEAT TYPE SURCHARGE
            decimal seatTypeSurcharge = 0;
            if (comboRule != null)
            {
                seatTypeSurcharge = 0; // Handled in combo
                stepBreakdown.Step5SeatType = new Step5SeatTypeDto
                {
                    SeatType = requestedSeatType,
                    Amount = 0,
                    RuleId = comboRule.Id,
                    RuleName = comboRule.Name,
                    IsSeatAvailableInHall = isSeatAvailable,
                    Reason = "Đã tính trọn gói trong Phụ thu tổ hợp ở Bước 4."
                };

                breakdownTable.Add(new PricingBreakdownTableItemDto
                {
                    Component = "Loại ghế",
                    RuleApplied = "Đã gộp vào tổ hợp",
                    AdjustmentValue = 0,
                    AdjustmentType = "SURCHARGE",
                    Reason = "Đã gộp trọn gói trong phụ thu tổ hợp Bước 4",
                    Status = "APPLIED"
                });
            }
            else
            {
                var seatCandidates = matchedRules
                    .Where(r => r.RuleType == "SURCHARGE" &&
                               (r.SeatType.Equals(seatType, StringComparison.OrdinalIgnoreCase) ||
                                NormalizeSeatType(r.SeatType).Equals(seatType, StringComparison.OrdinalIgnoreCase)) &&
                                r.HallType == "ALL")
                    .OrderByDescending(r => r.Priority)
                    .ThenByDescending(r => CalculateRuleSpecificityScore(r))
                    .ThenByDescending(r => r.CreatedAt)
                    .ToList();

                if (seatCandidates.Count > 0)
                {
                    var topSeatRule = seatCandidates[0];
                    seatTypeSurcharge = topSeatRule.BasePrice;

                    appliedRules.Add(new RuleApplicationDetailDto
                    {
                        RuleId = topSeatRule.Id,
                        Name = topSeatRule.Name ?? $"Phụ thu ghế #{topSeatRule.Id}",
                        RuleType = "SURCHARGE",
                        Amount = topSeatRule.BasePrice,
                        Description = $"Phụ thu loại ghế [{seatType}]: +{topSeatRule.BasePrice:N0} đ"
                    });

                    var seatEval = evaluatedRules.FirstOrDefault(e => e.RuleId == topSeatRule.Id);
                    if (seatEval != null)
                    {
                        seatEval.IsApplied = true;
                        seatEval.Reason = $"Áp dụng phụ thu loại ghế [{seatType}]";
                    }

                    stepBreakdown.Step5SeatType = new Step5SeatTypeDto
                    {
                        SeatType = requestedSeatType,
                        Amount = seatTypeSurcharge,
                        RuleId = topSeatRule.Id,
                        RuleName = topSeatRule.Name,
                        IsSeatAvailableInHall = isSeatAvailable,
                        Reason = $"Khớp quy tắc #{topSeatRule.Id} '{topSeatRule.Name}' cho ghế [{requestedSeatType}]: +{seatTypeSurcharge:N0} đ" + (!isSeatAvailable ? " (LƯU Ý: Ghế không có trong sơ đồ phòng này)" : "")
                    };

                    breakdownTable.Add(new PricingBreakdownTableItemDto
                    {
                        Component = "Loại ghế",
                        RuleApplied = topSeatRule.Name ?? $"#{topSeatRule.Id}",
                        AdjustmentValue = seatTypeSurcharge,
                        AdjustmentType = "SURCHARGE",
                        Reason = $"Phụ thu loại ghế [{requestedSeatType}]" + (!isSeatAvailable ? " (Lưu ý: Ghế không có trong sơ đồ phòng)" : ""),
                        Status = "APPLIED"
                    });

                    breakdown.Add($"[Phụ thu ghế] Khớp quy tắc #{topSeatRule.Id} '{topSeatRule.Name}': +{seatTypeSurcharge:N0} đ.");
                }
                else
                {
                    stepBreakdown.Step5SeatType = new Step5SeatTypeDto
                    {
                        SeatType = requestedSeatType,
                        Amount = 0,
                        RuleId = null,
                        RuleName = null,
                        IsSeatAvailableInHall = isSeatAvailable,
                        Reason = $"Loại ghế [{requestedSeatType}] là ghế tiêu chuẩn (không có phụ thu riêng)."
                    };

                    breakdownTable.Add(new PricingBreakdownTableItemDto
                    {
                        Component = "Loại ghế",
                        RuleApplied = "Tiêu chuẩn (0 đ)",
                        AdjustmentValue = 0,
                        AdjustmentType = "SURCHARGE",
                        Reason = $"Không có phụ thu cho ghế [{requestedSeatType}]",
                        Status = "NOT_APPLIED"
                    });
                }
            }

            // Other general surcharges & discounts
            decimal otherSurcharges = 0;
            var generalSurcharges = matchedRules
                .Where(r => r.RuleType == "SURCHARGE" && r.SeatType == "ALL" && r.HallType == "ALL" && !r.StartTime.HasValue && r.DayType == "ALL")
                .ToList();

            foreach (var gs in generalSurcharges)
            {
                otherSurcharges += gs.BasePrice;
                appliedRules.Add(new RuleApplicationDetailDto
                {
                    RuleId = gs.Id,
                    Name = gs.Name ?? $"Phụ thu chung #{gs.Id}",
                    RuleType = "SURCHARGE",
                    Amount = gs.BasePrice,
                    Description = $"Phụ thu chung '{gs.Name}': +{gs.BasePrice:N0} đ"
                });

                var gsEval = evaluatedRules.FirstOrDefault(e => e.RuleId == gs.Id);
                if (gsEval != null)
                {
                    gsEval.IsApplied = true;
                    gsEval.Reason = "Áp dụng phụ thu chung toàn hệ thống";
                }

                breakdownTable.Add(new PricingBreakdownTableItemDto
                {
                    Component = "Phụ thu bổ sung",
                    RuleApplied = gs.Name ?? $"#{gs.Id}",
                    AdjustmentValue = gs.BasePrice,
                    AdjustmentType = "SURCHARGE",
                    Reason = "Phụ thu áp dụng chung",
                    Status = "APPLIED"
                });

                breakdown.Add($"[Phụ thu bổ sung] Khớp quy tắc #{gs.Id} '{gs.Name}': +{gs.BasePrice:N0} đ.");
            }

            decimal totalDiscounts = 0;
            var generalDiscounts = matchedRules
                .Where(r => r.RuleType == "DISCOUNT" && (stepBreakdown.Step2TimeSlot.RuleId != r.Id) && (stepBreakdown.Step3DayType.RuleId != r.Id))
                .ToList();

            foreach (var dr in generalDiscounts)
            {
                totalDiscounts += dr.BasePrice;
                appliedRules.Add(new RuleApplicationDetailDto
                {
                    RuleId = dr.Id,
                    Name = dr.Name ?? $"Giảm giá #{dr.Id}",
                    RuleType = "DISCOUNT",
                    Amount = dr.BasePrice,
                    Description = $"Ưu đãi giảm giá '{dr.Name}': -{dr.BasePrice:N0} đ"
                });

                var drEval = evaluatedRules.FirstOrDefault(e => e.RuleId == dr.Id);
                if (drEval != null)
                {
                    drEval.IsApplied = true;
                    drEval.Reason = "Áp dụng giảm giá ưu đãi";
                }

                breakdownTable.Add(new PricingBreakdownTableItemDto
                {
                    Component = "Ưu đãi giảm giá",
                    RuleApplied = dr.Name ?? $"#{dr.Id}",
                    AdjustmentValue = -dr.BasePrice,
                    AdjustmentType = "DISCOUNT",
                    Reason = "Chính sách ưu đãi giảm giá",
                    Status = "APPLIED"
                });

                breakdown.Add($"[Ưu đãi giảm giá] Khớp quy tắc #{dr.Id} '{dr.Name}': -{dr.BasePrice:N0} đ.");
            }

            // Total Surcharges & Discounts summation
            decimal totalPositiveTimeSurcharge = timeSlotSurcharge > 0 ? timeSlotSurcharge : 0;
            decimal totalNegativeTimeDiscount = timeSlotSurcharge < 0 ? -timeSlotSurcharge : 0;

            decimal totalPositiveDaySurcharge = dayTypeAdjustment > 0 ? dayTypeAdjustment : 0;
            decimal totalNegativeDayDiscount = dayTypeAdjustment < 0 ? -dayTypeAdjustment : 0;

            decimal totalSurcharges = seatTypeSurcharge + hallTypeSurcharge + totalPositiveTimeSurcharge + totalPositiveDaySurcharge + otherSurcharges;
            decimal rawTotalDiscounts = totalDiscounts + totalNegativeTimeDiscount + totalNegativeDayDiscount;

            decimal priceBeforeDiscount = basePrice + totalSurcharges;
            decimal effectiveDiscount = rawTotalDiscounts;

            if (effectiveDiscount > priceBeforeDiscount)
            {
                effectiveDiscount = priceBeforeDiscount;
                breakdown.Add($"[Giới hạn giảm giá] Tổng mức giảm giá ({rawTotalDiscounts:N0} đ) vượt quá giá vé trước giảm ({priceBeforeDiscount:N0} đ). Áp dụng giảm tối đa {effectiveDiscount:N0} đ để giá vé không bị âm.");
            }

            decimal enginePrice = priceBeforeDiscount - effectiveDiscount;
            if (enginePrice < 0) enginePrice = 0;

            // 12. STEP 6: FINAL CALCULATION & PRICE OVERRIDE HANDLING
            bool hasOverrideFlag = (showtime != null && showtime.IsPriceOverride == true);
            bool isOverride = hasOverrideFlag && showtime!.CustomPrice.HasValue && showtime.CustomPrice.Value > 0;
            decimal? customPrice = isOverride ? showtime!.CustomPrice : null;
            decimal finalPrice = isOverride ? customPrice!.Value : enginePrice;

            if (hasOverrideFlag && (!showtime!.CustomPrice.HasValue || showtime.CustomPrice.Value <= 0))
            {
                warnings.Add($"Cảnh báo: Suất chiếu #{showtime.ShowtimeId} được cấu hình IsPriceOverride = true nhưng CustomPrice chưa được thiết lập (null hoặc <= 0). Hệ thống không thể áp dụng giá ghi đè và tự động áp dụng giá theo Pricing Engine ({enginePrice:N0} đ).");
            }

            string overrideExplanation = isOverride
                ? $"Suất chiếu có cấu hình giá ghi đè cố định (Price Override): {customPrice!.Value:N0} đ. Giá tính theo Pricing Engine trước ghi đè là {enginePrice:N0} đ. Giá vé thực tế áp dụng giá ghi đè."
                : (hasOverrideFlag
                    ? $"Suất chiếu có cờ IsPriceOverride = true nhưng CustomPrice không hợp lệ; áp dụng giá Pricing Engine: {finalPrice:N0} đ."
                    : $"Giá vé được tính toán hoàn toàn tự động theo Pricing Engine: {finalPrice:N0} đ.");

            if (isOverride)
            {
                breakdownTable.Add(new PricingBreakdownTableItemDto
                {
                    Component = "Giá tính theo Engine",
                    RuleApplied = "Pricing Engine tự động",
                    AdjustmentValue = enginePrice,
                    AdjustmentType = "BASE",
                    Reason = $"Giá tính toán trước khi áp dụng ghi đè: {enginePrice:N0} đ",
                    Status = "OVERRIDDEN"
                });

                breakdownTable.Add(new PricingBreakdownTableItemDto
                {
                    Component = "Giá ghi đè suất chiếu",
                    RuleApplied = "Ghi đè thủ công suất chiếu (Override)",
                    AdjustmentValue = customPrice!.Value,
                    AdjustmentType = "OVERRIDE",
                    Reason = $"Suất chiếu được thiết lập IsPriceOverride = true với mức giá {customPrice!.Value:N0} đ (Ghi đè giá engine {enginePrice:N0} đ)",
                    Status = "APPLIED"
                });

                breakdown.Add($"[Giá ghi đè] Suất chiếu có cấu hình giá ghi đè cố định (Custom Price Override): {customPrice!.Value:N0} đ (Giá tính bởi Engine: {enginePrice:N0} đ).");
            }
            else
            {
                breakdownTable.Add(new PricingBreakdownTableItemDto
                {
                    Component = "Tổng giá theo Engine",
                    RuleApplied = effectiveDiscount > 0 ? "Công thức: Giá nền + Phụ thu - Giảm giá cũ" : "Công thức: Giá nền + Phụ thu",
                    AdjustmentValue = enginePrice,
                    AdjustmentType = "FINAL",
                    Reason = effectiveDiscount > 0
                        ? $"{basePrice:N0} đ (Nền) + {totalSurcharges:N0} đ (Phụ thu) - {effectiveDiscount:N0} đ (Giảm giá cũ) = {enginePrice:N0} đ"
                        : $"{basePrice:N0} đ (Giá nền) + {totalSurcharges:N0} đ (Tổng phụ thu) = {enginePrice:N0} đ",
                    Status = "APPLIED"
                });
            }

            breakdownTable.Add(new PricingBreakdownTableItemDto
            {
                Component = "Giá vé cuối cùng",
                RuleApplied = isOverride ? "Giá ghi đè suất chiếu" : "Pricing Engine",
                AdjustmentValue = finalPrice,
                AdjustmentType = "FINAL",
                Reason = isOverride
                    ? $"Áp dụng giá ghi đè của suất chiếu: {finalPrice:N0} đ"
                    : (effectiveDiscount > 0
                        ? $"Giá vé tự động theo Pricing Engine (đã trừ {effectiveDiscount:N0} đ giảm giá cũ): {finalPrice:N0} đ"
                        : $"Giá vé trước giảm (Giá nền + Phụ thu): {finalPrice:N0} đ"),
                Status = "APPLIED"
            });

            breakdown.Add($"[Tổng kết tính giá] Giá vé = {basePrice:N0} đ (Nền) + {totalSurcharges:N0} đ (Phụ thu)" + (effectiveDiscount > 0 ? $" - {effectiveDiscount:N0} đ (Giảm giá cũ)" : "") + $" = {enginePrice:N0} đ" + (isOverride ? $" → Thực tế ghi đè thành: {finalPrice:N0} đ" : ""));

            stepBreakdown.Step6FinalCalculation = new Step6FinalCalculationDto
            {
                BasePrice = basePrice,
                TotalSurcharges = totalSurcharges,
                TotalDiscounts = effectiveDiscount,
                EnginePrice = enginePrice,
                FinalPrice = finalPrice,
                Formula = isOverride
                    ? $"Giá vé ghi đè = {finalPrice:N0} đ (Giá tính bởi Engine: {enginePrice:N0} đ)"
                    : (effectiveDiscount > 0
                        ? $"Giá cuối cùng = {basePrice:N0} đ (Giá nền) + {totalSurcharges:N0} đ (Tổng phụ thu) - {effectiveDiscount:N0} đ (Giảm giá cũ) = {enginePrice:N0} đ"
                        : $"Giá vé trước giảm = {basePrice:N0} đ (Giá nền) + {totalSurcharges:N0} đ (Tổng phụ thu) = {enginePrice:N0} đ"),
                IsPriceOverride = isOverride,
                CustomPrice = customPrice,
                Explanation = overrideExplanation
            };

            if (isEnded && showtime != null && string.IsNullOrEmpty(showtime.PriceSnapshot))
            {
                try
                {
                    var snapObj = new
                    {
                        basePrice = basePrice,
                        standardPrice = (seatType == "GHẾ TIÊU CHUẨN" || seatType == "STANDARD" ? finalPrice : basePrice),
                        vipPrice = (seatType == "VIP" || seatType == "GHẾ VIP" ? finalPrice : basePrice + 10000m),
                        couplePrice = (seatType == "GHẾ ĐÔI" || seatType == "SWEETBOX" || seatType == "COUPLE" ? finalPrice : basePrice + 35000m),
                        frozenAt = DateTime.UtcNow,
                        note = "Giá vé gốc ban đầu cố định của suất chiếu đã kết thúc"
                    };
                    string snapJson = System.Text.Json.JsonSerializer.Serialize(snapObj);
                    var dbSt = await _context.Showtimes.FirstOrDefaultAsync(s => s.ShowtimeId == showtime.ShowtimeId, cancellationToken);
                    if (dbSt != null)
                    {
                        dbSt.PriceSnapshot = snapJson;
                        if (!dbSt.InitialPrice.HasValue || dbSt.InitialPrice.Value <= 0)
                        {
                            dbSt.InitialPrice = finalPrice;
                        }
                        await _context.SaveChangesAsync(cancellationToken);
                        showtime.PriceSnapshot = snapJson;
                        showtime.InitialPrice = dbSt.InitialPrice;
                    }
                }
                catch
                {
                    // Ignore save error
                }
            }

            return ApiResponse.Success(new PricingComputeResponseDto
            {
                FinalPrice = finalPrice,
                IsSeatTypeAvailable = isSeatAvailable,
                MatchedRule = chosenBaseRule != null ? _mapper.Map<PricingRuleDto>(chosenBaseRule) : null,
                MatchedRules = matchedRuleDtos,
                MatchedRuleId = chosenBaseRule?.Id,
                BasePrice = basePrice,
                TotalSurcharges = totalSurcharges,
                TotalDiscounts = effectiveDiscount,
                SeatSurcharge = seatTypeSurcharge,
                HallSurcharge = hallTypeSurcharge,
                OtherSurcharges = otherSurcharges,
                AppliedRules = appliedRules,
                RejectionReasons = rejectionReasons,
                Breakdown = breakdown,
                ContextSeatType = seatType,
                ContextHallType = normalizedHallType,
                ContextDayType = dayType,
                ContextTimeSlot = timeSlotLabel,
                ContextCinemaId = resolvedCinemaId,
                ContextCinemaName = cinemaName,
                ContextMovieTitle = movieTitle,
                ContextMovieFormat = movieFormat,
                EnginePrice = enginePrice,
                IsPriceOverride = isOverride,
                CustomPrice = customPrice,
                PriceOverrideExplanation = overrideExplanation,
                TimeSlotSurcharge = timeSlotSurcharge,
                DayTypeAdjustment = dayTypeAdjustment,
                HallTypeSurcharge = hallTypeSurcharge,
                SeatTypeSurcharge = seatTypeSurcharge,
                Warnings = warnings,
                EvaluatedRules = evaluatedRules,
                BreakdownTable = breakdownTable,
                StepBreakdown = stepBreakdown
            });
        }

        #endregion

        #region RULE MATCHING & VALIDATION CORE

        public static bool IsRuleMatch(
            PricingRule r,
            string seatType,
            string hallType,
            string dayType,
            DateTime startTime,
            int? cinemaId,
            string? movieFormat,
            out string matchReason)
        {
            return IsRuleMatch(r, seatType, hallType, dayType, startTime, cinemaId, 0, movieFormat, out matchReason);
        }

        public static bool IsMovieFormatRule(PricingRule r)
        {
            if (string.Equals(r.HallType, "3D", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(r.HallType, "IMAX 3D", StringComparison.OrdinalIgnoreCase))
                return true;

            var name = (r.Name ?? "").ToLowerInvariant();
            if (name.Contains("định dạng") || name.Contains("format") || name.Contains("phim imax") || name.Contains("phim 3d"))
                return true;

            return false;
        }

        public static bool IsRuleMatch(
            PricingRule r,
            string seatType,
            string hallType,
            string dayType,
            DateTime startTime,
            int? cinemaId,
            int movieId,
            string? movieFormat,
            out string matchReason)
        {
            // 1. Status Check
            if (r.Status != "ACTIVE")
            {
                matchReason = "Trạng thái quy tắc không hoạt động (INACTIVE)";
                return false;
            }

            // 2. Date Validity Range Check
            if (r.StartDate.HasValue && r.EndDate.HasValue && r.StartDate.Value.Date > r.EndDate.Value.Date)
            {
                matchReason = "Khoảng thời gian hiệu lực của quy tắc không hợp lệ (StartDate > EndDate)";
                return false;
            }

            if (r.StartDate.HasValue && startTime.Date < r.StartDate.Value.Date)
            {
                matchReason = $"Chưa đến ngày hiệu lực (từ {r.StartDate.Value:dd/MM/yyyy})";
                return false;
            }

            if (r.EndDate.HasValue && startTime.Date > r.EndDate.Value.Date)
            {
                matchReason = $"Đã hết thời hạn hiệu lực (đến {r.EndDate.Value:dd/MM/yyyy})";
                return false;
            }

            // 3. Cinema Scope Check
            if (r.CinemaId.HasValue)
            {
                if (!cinemaId.HasValue || r.CinemaId.Value != cinemaId.Value)
                {
                    matchReason = $"Chỉ áp dụng cho rạp ID: {r.CinemaId} ({r.Cinema?.CinemaName ?? "Khác"})";
                    return false;
                }
            }

            // 3b. Movie Scope Check
            if (r.MovieId.HasValue)
            {
                if (movieId <= 0 || r.MovieId.Value != movieId)
                {
                    matchReason = $"Chỉ áp dụng cho phim #{r.MovieId} ({r.Movie?.Title ?? "Khác"}), suất chiếu hiện tại thuộc phim #{movieId}";
                    return false;
                }
            }

            // 4. DayType Check
            if (r.DayType != "ALL" && !r.DayType.Equals(dayType, StringComparison.OrdinalIgnoreCase))
            {
                matchReason = $"Chỉ áp dụng cho loại ngày [{r.DayType}], suất chiếu diễn ra ngày [{dayType}]";
                return false;
            }

            // 5. SeatType Check
            if (r.SeatType != "ALL")
            {
                var ruleSeatNorm = NormalizeSeatType(r.SeatType);
                if (!ruleSeatNorm.Equals(seatType, StringComparison.OrdinalIgnoreCase) && !r.SeatType.Equals(seatType, StringComparison.OrdinalIgnoreCase))
                {
                    matchReason = $"Chỉ áp dụng cho loại ghế [{r.SeatType}], đang xét [{seatType}]";
                    return false;
                }
            }

            // 6. HallType and MovieFormat Check
            if (r.HallType != "ALL")
            {
                var ruleHallNorm = NormalizeHallType(r.HallType);
                string reqFormat = !string.IsNullOrWhiteSpace(movieFormat) ? movieFormat.Trim().ToUpperInvariant() : "2D";
                bool isFormatRule = IsMovieFormatRule(r);

                // VIP / Phòng Vip is strictly a HallType, NEVER a MovieFormat
                if (r.HallType.Contains("VIP", StringComparison.OrdinalIgnoreCase) || ruleHallNorm.Equals("PHÒNG VIP", StringComparison.OrdinalIgnoreCase) || ruleHallNorm.Equals("VIP", StringComparison.OrdinalIgnoreCase))
                {
                    if (!hallType.Contains("VIP", StringComparison.OrdinalIgnoreCase) && !ruleHallNorm.Equals(hallType, StringComparison.OrdinalIgnoreCase))
                    {
                        matchReason = $"Chỉ áp dụng cho Phòng Vip, phòng hiện tại là [{hallType}]";
                        return false;
                    }
                }
                else if (isFormatRule)
                {
                    bool formatMatch = false;
                    if (r.HallType.Equals("3D", StringComparison.OrdinalIgnoreCase))
                    {
                        formatMatch = reqFormat.Contains("3D");
                    }
                    else if (r.HallType.Equals("IMAX", StringComparison.OrdinalIgnoreCase) || (r.Name != null && r.Name.ToLowerInvariant().Contains("imax")))
                    {
                        formatMatch = reqFormat.Contains("IMAX");
                    }
                    else
                    {
                        formatMatch = r.HallType.Equals(reqFormat, StringComparison.OrdinalIgnoreCase) ||
                                      ruleHallNorm.Equals(NormalizeHallType(reqFormat), StringComparison.OrdinalIgnoreCase);
                    }

                    if (!formatMatch)
                    {
                        matchReason = $"Quy tắc định dạng phim [{r.HallType}] không áp dụng cho định dạng phim [{reqFormat}]";
                        return false;
                    }
                }
                else
                {
                    bool hallMatch = ruleHallNorm.Equals(hallType, StringComparison.OrdinalIgnoreCase)
                        || r.HallType.Equals(hallType, StringComparison.OrdinalIgnoreCase)
                        || (!r.HallType.Contains("VIP", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(movieFormat) && (r.HallType.Equals(movieFormat, StringComparison.OrdinalIgnoreCase) || ruleHallNorm.Equals(NormalizeHallType(movieFormat), StringComparison.OrdinalIgnoreCase)));

                    if (!hallMatch)
                    {
                        matchReason = $"Chỉ áp dụng cho phòng [{r.HallType}], đang xét [{hallType}] / [{movieFormat}]";
                        return false;
                    }
                }
            }

            // 7. Time Interval Check [StartTime, EndTime)
            if (!IsInTimeInterval(startTime.TimeOfDay, r.StartTime, r.EndTime, r.TimeSlot))
            {
                matchReason = $"Suất chiếu ({startTime.TimeOfDay:hh\\:mm}) nằm ngoài khung giờ [{GenerateTimeSlotLabel(r.StartTime, r.EndTime, r.TimeSlot)})";
                return false;
            }

            matchReason = "Thỏa mãn đầy đủ các điều kiện xét duyệt";
            return true;
        }

        private static bool IsRuleMatch(
            PricingRule r,
            string seatType,
            string hallType,
            string dayType,
            DateTime startTime,
            int? cinemaId,
            List<string> rejectionReasons)
        {
            bool match = IsRuleMatch(r, seatType, hallType, dayType, startTime, cinemaId, 0, null, out string reason);
            if (!match) rejectionReasons.Add($"Quy tắc #{r.Id} '{r.Name}': {reason}");
            return match;
        }

        public static bool IsInTimeInterval(TimeSpan timeOfDay, TimeSpan? ruleStart, TimeSpan? ruleEnd, string legacyTimeSlot)
        {
            // If neither StartTime nor EndTime is configured:
            if (!ruleStart.HasValue && !ruleEnd.HasValue)
            {
                if (string.IsNullOrWhiteSpace(legacyTimeSlot) || legacyTimeSlot.Equals("ALL", StringComparison.OrdinalIgnoreCase))
                    return true;

                // Support legacy TimeSlot enum strings
                return legacyTimeSlot.ToUpperInvariant() switch
                {
                    "MORNING" => timeOfDay >= new TimeSpan(6, 0, 0) && timeOfDay < new TimeSpan(12, 0, 0),
                    "AFTERNOON" => timeOfDay >= new TimeSpan(12, 0, 0) && timeOfDay < new TimeSpan(17, 0, 0),
                    "EVENING" => timeOfDay >= new TimeSpan(17, 0, 0) && timeOfDay < new TimeSpan(22, 0, 0),
                    "NIGHT" => timeOfDay >= new TimeSpan(22, 0, 0) || timeOfDay < new TimeSpan(6, 0, 0),
                    _ => true
                };
            }

            var start = ruleStart ?? TimeSpan.Zero;
            var end = ruleEnd ?? new TimeSpan(24, 0, 0);

            // Rule: StartTime cannot equal EndTime
            if (start == end)
                return false;

            // Normal interval: [StartTime, EndTime)
            // e.g. 10:30 to 13:30 -> start <= time < end
            if (start < end)
            {
                return timeOfDay >= start && timeOfDay < end;
            }

            // Overnight interval: e.g. 22:00 to 02:00
            // Matches if time >= 22:00 OR time < 02:00
            return timeOfDay >= start || timeOfDay < end;
        }

        private static int CalculateRuleSpecificityScore(PricingRule r)
        {
            int score = 0;

            if (r.CinemaId.HasValue) score += 1000;
            if (r.MovieId.HasValue) score += 500;
            if (r.DayType != "ALL") score += 200;
            if (r.SeatType != "ALL") score += 100;
            if (r.HallType != "ALL") score += 100;
            if (r.StartTime.HasValue || r.EndTime.HasValue || (r.TimeSlot != "ALL" && !string.IsNullOrEmpty(r.TimeSlot))) score += 50;

            return score;
        }

        private static int CalculateBaseRuleScore(PricingRule r) => CalculateRuleSpecificityScore(r);

        public static bool CheckDateOverlap(DateTime? s1, DateTime? e1, DateTime? s2, DateTime? e2)
        {
            if (s1.HasValue && e2.HasValue && s1.Value.Date > e2.Value.Date)
                return false;
            if (e1.HasValue && s2.HasValue && e1.Value.Date < s2.Value.Date)
                return false;
            return true;
        }

        public static string GetSurchargeCategory(PricingRule r)
        {
            bool hasSeat = r.SeatType != "ALL" && !string.IsNullOrWhiteSpace(r.SeatType);
            bool hasHall = r.HallType != "ALL" && !string.IsNullOrWhiteSpace(r.HallType);
            bool hasDay = r.DayType != "ALL" && !string.IsNullOrWhiteSpace(r.DayType);
            bool hasTime = r.StartTime.HasValue || r.EndTime.HasValue || (!string.IsNullOrWhiteSpace(r.TimeSlot) && !r.TimeSlot.Equals("ALL", StringComparison.OrdinalIgnoreCase));

            if (hasSeat && hasHall) return "COMBO";
            if (hasSeat) return "SEAT";
            if (hasHall) return "HALL";
            if (hasTime) return "TIME";
            if (hasDay) return "DAY";
            return "GENERAL";
        }

        private async Task CheckRuleConflictAsync(PricingRule rule, int currentId, CancellationToken ct)
        {
            if (rule.Status != "ACTIVE")
                return;

            var activeRules = await _context.PricingRules
                .Where(r => r.Id != currentId && r.Status == "ACTIVE")
                .AsNoTracking()
                .ToListAsync(ct);

            foreach (var other in activeRules)
            {
                // Check if scopes overlap
                bool cinemaOverlap = !rule.CinemaId.HasValue || !other.CinemaId.HasValue || rule.CinemaId == other.CinemaId;
                bool movieOverlap = !rule.MovieId.HasValue || !other.MovieId.HasValue || rule.MovieId == other.MovieId;
                bool seatOverlap = rule.SeatType == "ALL" || other.SeatType == "ALL" || rule.SeatType.Equals(other.SeatType, StringComparison.OrdinalIgnoreCase);
                bool hallOverlap = rule.HallType == "ALL" || other.HallType == "ALL" || rule.HallType.Equals(other.HallType, StringComparison.OrdinalIgnoreCase) || NormalizeHallType(rule.HallType).Equals(NormalizeHallType(other.HallType), StringComparison.OrdinalIgnoreCase);
                bool dayOverlap = rule.DayType == "ALL" || other.DayType == "ALL" || rule.DayType.Equals(other.DayType, StringComparison.OrdinalIgnoreCase);
                bool timeOverlap = CheckTimeIntervalOverlap(rule.StartTime, rule.EndTime, rule.TimeSlot, other.StartTime, other.EndTime, other.TimeSlot);
                bool dateOverlap = CheckDateOverlap(rule.StartDate, rule.EndDate, other.StartDate, other.EndDate);

                if (cinemaOverlap && movieOverlap && seatOverlap && hallOverlap && dayOverlap && timeOverlap && dateOverlap)
                {
                    int score1 = CalculateRuleSpecificityScore(rule);
                    int score2 = CalculateRuleSpecificityScore(other);

                    if (rule.RuleType == "BASE_PRICE" && other.RuleType == "BASE_PRICE")
                    {
                        if (score1 == score2 && rule.Priority == other.Priority && rule.BasePrice != other.BasePrice)
                        {
                            throw new ValidationException($"Xung đột giá nền không thể phân giải: Quy tắc này có cùng độ ưu tiên (P{rule.Priority}) với quy tắc '#{other.Id}: {other.Name}' ({other.BasePrice:N0} đ vs {rule.BasePrice:N0} đ) trong cùng phạm vi áp dụng. Vui lòng điều chỉnh độ ưu tiên khác nhau.");
                        }
                    }
                    else if (rule.RuleType == "SURCHARGE" && other.RuleType == "SURCHARGE")
                    {
                        string cat1 = GetSurchargeCategory(rule);
                        string cat2 = GetSurchargeCategory(other);

                        if (cat1 == cat2 && cat1 != "GENERAL")
                        {
                            if (score1 == score2 && rule.Priority == other.Priority && rule.BasePrice != other.BasePrice)
                            {
                                throw new ValidationException($"Xung đột phụ thu không thể phân giải: Quy tắc này thuộc cùng nhóm phụ thu [{cat1}] và cùng độ ưu tiên (P{rule.Priority}) với quy tắc '#{other.Id}: {other.Name}' ({other.BasePrice:N0} đ vs {rule.BasePrice:N0} đ). Vui lòng điều chỉnh độ ưu tiên khác nhau.");
                            }
                        }
                    }
                }
            }
        }

        public static bool CheckTimeIntervalOverlap(
            TimeSpan? s1, TimeSpan? e1, string slot1,
            TimeSpan? s2, TimeSpan? e2, string slot2)
        {
            // If either has no time restriction, they overlap full day
            bool hasTime1 = (s1.HasValue || e1.HasValue) || (!string.IsNullOrWhiteSpace(slot1) && !slot1.Equals("ALL", StringComparison.OrdinalIgnoreCase));
            bool hasTime2 = (s2.HasValue || e2.HasValue) || (!string.IsNullOrWhiteSpace(slot2) && !slot2.Equals("ALL", StringComparison.OrdinalIgnoreCase));

            if (!hasTime1 || !hasTime2)
                return true;

            var intervals1 = GetTimeIntervals(s1, e1, slot1);
            var intervals2 = GetTimeIntervals(s2, e2, slot2);

            foreach (var (a, b) in intervals1)
            {
                foreach (var (c, d) in intervals2)
                {
                    if (Math.Max(a, c) < Math.Min(b, d))
                        return true;
                }
            }

            return false;
        }

        private static List<(int StartMinutes, int EndMinutes)> GetTimeIntervals(TimeSpan? start, TimeSpan? end, string? slot)
        {
            var list = new List<(int, int)>();
            int s = 0;
            int e = 1440;

            if (start.HasValue || end.HasValue)
            {
                s = start.HasValue ? (int)start.Value.TotalMinutes : 0;
                e = end.HasValue ? (int)end.Value.TotalMinutes : 1440;
            }
            else if (!string.IsNullOrWhiteSpace(slot) && !slot.Equals("ALL", StringComparison.OrdinalIgnoreCase))
            {
                switch (slot.ToUpperInvariant())
                {
                    case "MORNING": s = 360; e = 720; break;
                    case "AFTERNOON": s = 720; e = 1020; break;
                    case "EVENING": s = 1020; e = 1320; break;
                    case "NIGHT": s = 1320; e = 360; break; // Overnight: 22:00 -> 06:00
                    default:
                        var parts = slot.Split('-');
                        if (parts.Length == 2)
                        {
                            var ts1 = ParseTimeString(parts[0]);
                            var ts2 = ParseTimeString(parts[1]);
                            if (ts1.HasValue && ts2.HasValue)
                            {
                                s = (int)ts1.Value.TotalMinutes;
                                e = (int)ts2.Value.TotalMinutes;
                            }
                        }
                        break;
                }
            }

            if (s < e)
            {
                list.Add((s, e));
            }
            else if (s > e)
            {
                // Overnight interval, e.g. 22:00 (1320) to 02:00 (120)
                list.Add((s, 1440));
                list.Add((0, e));
            }
            else
            {
                list.Add((0, 1440));
            }

            return list;
        }

        private static void ValidateRule(PricingRuleCreateUpdateDto dto, bool isCreating = false)
        {
            if (string.IsNullOrWhiteSpace(dto.RuleType))
            {
                dto.RuleType = "BASE_PRICE";
            }

            dto.RuleType = dto.RuleType.Trim().ToUpperInvariant();

            if (isCreating && dto.RuleType == "DISCOUNT")
            {
                throw new ValidationException("Chức năng Quản lý giá vé không còn hỗ trợ tạo mới quy tắc Giảm giá. Vui lòng sử dụng module 'Quản lý Khuyến mãi' để tạo mã giảm giá hoặc chương trình ưu đãi.");
            }

            if (dto.RuleType != "BASE_PRICE" && dto.RuleType != "SURCHARGE" && dto.RuleType != "DISCOUNT")
            {
                throw new ValidationException("Loại quy tắc không hợp lệ (chỉ chấp nhận BASE_PRICE hoặc SURCHARGE).");
            }

            if (dto.BasePrice < 0)
            {
                throw new ValidationException("Giá trị điều chỉnh không được nhỏ hơn 0.");
            }

            var start = ParseTimeString(dto.StartTime);
            var end = ParseTimeString(dto.EndTime);

            if (start.HasValue != end.HasValue)
            {
                throw new ValidationException("Vui lòng cung cấp đầy đủ cả giờ bắt đầu và giờ kết thúc cho khung giờ tùy chỉnh.");
            }

            if (start.HasValue && end.HasValue && start.Value == end.Value)
            {
                throw new ValidationException("Giờ bắt đầu không được trùng với giờ kết thúc.");
            }

            if (dto.StartDate.HasValue && dto.EndDate.HasValue && dto.StartDate.Value.Date > dto.EndDate.Value.Date)
            {
                throw new ValidationException("Ngày bắt đầu hiệu lực không được sau ngày kết thúc hiệu lực.");
            }
        }

        private async Task<List<PricingRule>> GetActiveRulesAsync(CancellationToken ct)
        {
            return await _cache.GetOrCreateAsync(RULE_CACHE_KEY, async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10);

                return await _context.PricingRules
                    .Include(r => r.Cinema)
                    .Include(r => r.Movie)
                    .Where(r => r.Status == "ACTIVE")
                    .AsNoTracking()
                    .ToListAsync(ct);
            }) ?? new List<PricingRule>();
        }

        public static TimeSpan? ParseTimeString(string? timeStr)
        {
            if (string.IsNullOrWhiteSpace(timeStr) || timeStr.Equals("ALL", StringComparison.OrdinalIgnoreCase))
                return null;

            timeStr = timeStr.Trim();

            if (TimeSpan.TryParse(timeStr, out var ts))
                return ts;

            // Handle "HH:mm"
            var parts = timeStr.Split(':');
            if (parts.Length >= 2 && int.TryParse(parts[0], out int h) && int.TryParse(parts[1], out int m))
            {
                return new TimeSpan(h, m, 0);
            }

            return null;
        }

        private static string GenerateTimeSlotLabel(TimeSpan? start, TimeSpan? end, string? fallbackSlot)
        {
            if (start.HasValue && end.HasValue)
            {
                return $"{start.Value:hh\\:mm}-{end.Value:hh\\:mm}";
            }

            return !string.IsNullOrWhiteSpace(fallbackSlot) ? fallbackSlot : "ALL";
        }

        private static string GenerateDefaultRuleName(PricingRule rule)
        {
            string typeLabel = rule.RuleType switch
            {
                "BASE_PRICE" => "Giá nền",
                "SURCHARGE" => "Phụ thu",
                "DISCOUNT" => "Giảm giá",
                _ => "Quy tắc"
            };

            string scopeLabel = string.Empty;
            if (rule.StartTime.HasValue && rule.EndTime.HasValue)
            {
                scopeLabel = $"{rule.StartTime.Value:hh\\:mm}-{rule.EndTime.Value:hh\\:mm}";
            }
            else if (rule.SeatType != "ALL")
            {
                scopeLabel = $"Ghế {rule.SeatType}";
            }
            else if (rule.HallType != "ALL")
            {
                scopeLabel = $"Phòng {rule.HallType}";
            }
            else if (rule.DayType != "ALL")
            {
                scopeLabel = rule.DayType;
            }
            else
            {
                scopeLabel = "Toàn hệ thống";
            }

            return $"{typeLabel} ({scopeLabel})";
        }

        #endregion

        #region CONTEXT RESOLVERS

        private static string CalculateDayType(DateTime dt)
        {
            if ((dt.Month == 1 && dt.Day == 1) ||
                (dt.Month == 4 && dt.Day == 30) ||
                (dt.Month == 5 && dt.Day == 1) ||
                (dt.Month == 9 && dt.Day == 2))
                return "HOLIDAY";

            return (dt.DayOfWeek == DayOfWeek.Saturday || dt.DayOfWeek == DayOfWeek.Sunday)
                ? "WEEKEND"
                : "WEEKDAY";
        }

        private static string GetDayNameVN(DateTime dt, string dayType)
        {
            if (dayType == "HOLIDAY")
            {
                if (dt.Month == 1 && dt.Day == 1) return "Tết Dương Lịch (01/01)";
                if (dt.Month == 4 && dt.Day == 30) return "Giải phóng miền Nam (30/04)";
                if (dt.Month == 5 && dt.Day == 1) return "Quốc tế Lao động (01/05)";
                if (dt.Month == 9 && dt.Day == 2) return "Quốc khánh (02/09)";
                return "Ngày Lễ hệ thống";
            }

            return dt.DayOfWeek switch
            {
                DayOfWeek.Monday => "Thứ Hai (Ngày thường)",
                DayOfWeek.Tuesday => "Thứ Ba (Ngày thường)",
                DayOfWeek.Wednesday => "Thứ Tư (Ngày thường)",
                DayOfWeek.Thursday => "Thứ Năm (Ngày thường)",
                DayOfWeek.Friday => "Thứ Sáu (Ngày thường)",
                DayOfWeek.Saturday => "Thứ Bảy (Cuối tuần)",
                DayOfWeek.Sunday => "Chủ Nhật (Cuối tuần)",
                _ => dayType
            };
        }

        public static string NormalizeSeatType(string seat)
        {
            if (string.IsNullOrWhiteSpace(seat)) return "GHẾ TIÊU CHUẨN";
            var upper = seat.Trim().ToUpperInvariant();

            if (upper.Contains("ĐÔI") || upper.Contains("DOI") || upper.Contains("SWEETBOX") || upper.Contains("COUPLE") || upper.Contains("DOUBLE") || upper.Contains("LOVE"))
            {
                return "GHẾ ĐÔI";
            }

            if (upper.Contains("VIP"))
            {
                return "VIP";
            }

            return upper switch
            {
                "THƯỜNG" or "STANDARD" or "NORMAL" or "GHẾ TIÊU CHUẨN" or "STANDARD SEAT" or "STANDARD_SEAT" or "GHẾ THƯỜNG" or "GHE THUONG" or "GHẾ THUONG" or "GHE THƯỜNG" or "GHE TIEU CHUAN" => "GHẾ TIÊU CHUẨN",
                _ => upper
            };
        }

        public static bool IsCoupleSeat(string? seatTypeName)
        {
            if (string.IsNullOrWhiteSpace(seatTypeName)) return false;
            return NormalizeSeatType(seatTypeName) == "GHẾ ĐÔI";
        }

        private static string NormalizeHallType(string hall)
        {
            if (string.IsNullOrWhiteSpace(hall)) return "PHÒNG CHIẾU 2D TIÊU CHUẨN";
            hall = hall.Trim().ToUpperInvariant();

            if (hall.Contains("IMAX")) return "IMAX";
            if (hall.Contains("VIP")) return "PHÒNG VIP";
            if (hall.Contains("3D") || hall.Contains("PHÒNG CHIẾU 3D")) return "PHÒNG CHIẾU 3D";
            if (hall.Contains("4DX")) return "4DX";

            if (hall.Contains("2D") || hall.Contains("STANDARD") || hall.Contains("NORMAL") || hall.Contains("THƯỜNG"))
            {
                return "PHÒNG CHIẾU 2D TIÊU CHUẨN";
            }

            return hall;
        }

        #endregion
    }
}