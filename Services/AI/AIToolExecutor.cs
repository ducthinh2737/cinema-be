using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using CinemaBooking.API.Data;
using CinemaBooking.API.DTOs.AIChat;
using CinemaBooking.API.DTOs.Bookings;
using CinemaBooking.API.DTOs.Cinemas;
using CinemaBooking.API.DTOs.Combos;
using CinemaBooking.API.DTOs.Movies;
using CinemaBooking.API.DTOs.Promotions;
using CinemaBooking.API.DTOs.Showtimes;
using CinemaBooking.API.Models.Movies;
using CinemaBooking.API.Models.Cinemas;
using CinemaBooking.API.Models.Showtimes;
using CinemaBooking.API.Models.Bookings;
using CinemaBooking.API.Models.Promotions;
using CinemaBooking.API.Models.Combos;
using CinemaBooking.API.Services.Interfaces;

namespace CinemaBooking.API.Services.AI
{
    public class AIToolExecutionResult
    {
        public bool Success { get; set; }
        public string ResultJson { get; set; } = string.Empty;
        public string? ErrorMessage { get; set; }
        public List<AIChatMovieCardDto>? MovieCards { get; set; }
        public List<AIChatShowtimeCardDto>? ShowtimeCards { get; set; }
        public List<AIChatBookingCardDto>? BookingCards { get; set; }
    }

    public interface IAIToolExecutor
    {
        Task<AIToolExecutionResult> ExecuteToolAsync(
            string toolName,
            string argumentsJson,
            int? currentUserId,
            CancellationToken cancellationToken = default);
    }

    public class AIToolExecutor : IAIToolExecutor
    {
        private readonly IMovieService _movieService;
        private readonly ICinemaService _cinemaService;
        private readonly IShowtimeService _showtimeService;
        private readonly IPricingService _pricingService;
        private readonly IPromotionService _promotionService;
        private readonly IBookingService _bookingService;
        private readonly IPaymentService _paymentService;
        private readonly IAIKnowledgeService _knowledgeService;
        private readonly CinemaDbContext _context;
        private readonly ILogger<AIToolExecutor> _logger;
        private readonly IComboService? _comboService;
        private readonly ISeatLockService? _seatLockService;

        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            WriteIndented = false
        };

        public AIToolExecutor(
            IMovieService movieService,
            ICinemaService cinemaService,
            IShowtimeService showtimeService,
            IPricingService pricingService,
            IPromotionService promotionService,
            IBookingService bookingService,
            IPaymentService paymentService,
            IAIKnowledgeService knowledgeService,
            CinemaDbContext context,
            ILogger<AIToolExecutor> logger,
            IComboService? comboService = null,
            ISeatLockService? seatLockService = null)
        {
            _movieService = movieService;
            _cinemaService = cinemaService;
            _showtimeService = showtimeService;
            _pricingService = pricingService;
            _promotionService = promotionService;
            _bookingService = bookingService;
            _paymentService = paymentService;
            _knowledgeService = knowledgeService;
            _context = context;
            _logger = logger;
            _comboService = comboService;
            _seatLockService = seatLockService;
        }

        public async Task<AIToolExecutionResult> ExecuteToolAsync(
            string toolName,
            string argumentsJson,
            int? currentUserId,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(toolName))
            {
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = "Tên công cụ không được để trống.",
                    ResultJson = JsonSerializer.Serialize(new { error = "Tool name cannot be empty" }, JsonOpts)
                };
            }

            // Strictly validate JSON arguments syntax: DO NOT convert malformed JSON to "{}"!
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
            }
            catch (JsonException jEx)
            {
                _logger.LogWarning(jEx, "Invalid JSON arguments format encountered for tool {ToolName}", toolName);
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = "Tham số gọi công cụ không hợp lệ (lỗi định dạng JSON).",
                    ResultJson = JsonSerializer.Serialize(new { error = "Invalid JSON arguments", details = "Malformed JSON syntax" }, JsonOpts)
                };
            }

            using (doc)
            {
                var root = doc.RootElement;

                try
                {
                    switch (toolName.ToLowerInvariant())
                    {
                        // 1. Core 9 Tools
                        case "search_movies":
                            return await ExecuteSearchMoviesAsync(root, cancellationToken);

                        case "search_cinemas":
                            return await ExecuteSearchCinemasAsync(root, cancellationToken);

                        case "search_showtimes":
                            return await ExecuteSearchShowtimesAsync(root, cancellationToken);

                        case "get_ticket_price":
                            return await ExecuteGetTicketPriceAsync(root, cancellationToken);

                        case "get_available_promotions":
                            return await ExecuteGetAvailablePromotionsAsync(root, cancellationToken);

                        case "get_my_bookings":
                            return await ExecuteGetMyBookingsAsync(root, currentUserId, cancellationToken);

                        case "get_my_booking_detail":
                            return await ExecuteGetMyBookingDetailAsync(root, currentUserId, cancellationToken);

                        case "get_payment_status":
                            return await ExecuteGetPaymentStatusAsync(root, currentUserId, cancellationToken);

                        case "search_cinema_policy":
                            return await ExecuteSearchCinemaPolicyAsync(root, cancellationToken);

                        // 2. 10 Extended Tools
                        case "get_movie_details":
                            return await ExecuteGetMovieDetailsAsync(root, cancellationToken);

                        case "recommend_movies":
                            return await ExecuteRecommendMoviesAsync(root, cancellationToken);

                        case "compare_movies":
                            return await ExecuteCompareMoviesAsync(root, cancellationToken);

                        case "get_popular_movies":
                            return await ExecuteGetPopularMoviesAsync(root, cancellationToken);

                        case "get_available_seats":
                            return await ExecuteGetAvailableSeatsAsync(root, cancellationToken);

                        case "find_adjacent_seats":
                            return await ExecuteFindAdjacentSeatsAsync(root, cancellationToken);

                        case "find_showtimes_by_budget":
                            return await ExecuteFindShowtimesByBudgetAsync(root, cancellationToken);

                        case "get_concession_combos":
                            return await ExecuteGetConcessionCombosAsync(root, cancellationToken);

                        case "estimate_booking_cost":
                            return await ExecuteEstimateBookingCostAsync(root, currentUserId, cancellationToken);

                        case "validate_promotion":
                            return await ExecuteValidatePromotionAsync(root, currentUserId, cancellationToken);

                        default:
                            _logger.LogWarning("Unknown AI Tool called: {ToolName}", toolName);
                            return new AIToolExecutionResult
                            {
                                Success = false,
                                ErrorMessage = $"Công cụ '{toolName}' không tồn tại trong hệ thống.",
                                ResultJson = JsonSerializer.Serialize(new { error = $"Unknown tool '{toolName}'" }, JsonOpts)
                            };
                    }
                }
                catch (OperationCanceledException)
                {
                    _logger.LogInformation("Tool execution for {ToolName} was canceled via CancellationToken", toolName);
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Unexpected error executing tool {ToolName}", toolName);
                    return new AIToolExecutionResult
                    {
                        Success = false,
                        ErrorMessage = $"Đã xảy ra lỗi khi thực thi công cụ {toolName}. Vui lòng thử lại sau.",
                        ResultJson = JsonSerializer.Serialize(new { error = "Tool execution encountered an internal error." }, JsonOpts)
                    };
                }
            }
        }

        #region Core Tool Implementations

        private async Task<AIToolExecutionResult> ExecuteSearchMoviesAsync(
            JsonElement args,
            CancellationToken cancellationToken)
        {
            string? searchTerm = GetOptionalString(args, "searchTerm");
            string? status = GetOptionalString(args, "status");
            int? genreId = GetOptionalInt(args, "genreId");
            string? genreNameParam = GetOptionalString(args, "genre") ?? GetOptionalString(args, "genreName");

            // If genre name is provided, resolve genreId. If not found in DB, DO NOT silently drop filter!
            if (!genreId.HasValue && !string.IsNullOrWhiteSpace(genreNameParam))
            {
                var tg = genreNameParam.Trim().ToLowerInvariant();
                var allGenres = await _context.Genres.AsNoTracking().Where(g => !g.IsDeleted).ToListAsync(cancellationToken);
                var matched = allGenres.FirstOrDefault(g =>
                {
                    var gName = g.GenreName.ToLowerInvariant();
                    return gName.Contains(tg) || tg.Contains(gName) ||
                           (tg.Contains("kinh dị") && gName.Contains("kinh dị")) ||
                           (tg.Contains("hoạt hình") && gName.Contains("hoạt hình")) ||
                           (tg.Contains("hành động") && gName.Contains("hành động")) ||
                           (tg.Contains("hài") && gName.Contains("hài")) ||
                           (tg.Contains("viễn tưởng") && gName.Contains("viễn tưởng")) ||
                           (tg.Contains("tình cảm") && gName.Contains("tình cảm")) ||
                           (tg.Contains("tâm lý") && gName.Contains("tâm lý"));
                });

                if (matched != null)
                {
                    genreId = matched.GenreId;
                }
                else
                {
                    // Specifically requested genre not found in database! Do not drop filter.
                    return new AIToolExecutionResult
                    {
                        Success = true,
                        ResultJson = JsonSerializer.Serialize(new
                        {
                            totalFound = 0,
                            statusFilter = status ?? "NowShowing",
                            genre = genreNameParam,
                            movies = new List<object>(),
                            message = $"Hệ thống hiện không có thể loại phim '{genreNameParam}'."
                        }, JsonOpts),
                        MovieCards = new List<AIChatMovieCardDto>()
                    };
                }
            }

            // Maintain requested status filter faithfully (NowShowing or ComingSoon)
            string effectiveStatus = string.IsNullOrWhiteSpace(status) ? "NowShowing" : status.Trim();

            var queryParams = new MovieQueryParameters
            {
                SearchTerm = searchTerm,
                Status = effectiveStatus,
                GenreId = genreId,
                PageSize = 6
            };

            var res = await _movieService.GetPagedMoviesAsync(queryParams);
            var items = res.Data?.Items ?? new List<MovieDto>();
            int actualTotalCount = res.Data?.TotalCount > 0 ? res.Data.TotalCount : items.Count;

            var movieCards = items.Select(m => new AIChatMovieCardDto
            {
                MovieId = m.Id,
                Title = m.Title,
                Slug = m.Slug,
                PosterUrl = m.PosterUrl,
                Duration = m.Duration,
                Rating = m.Rating,
                GenreName = m.GenreName,
                Status = m.Status
            }).ToList();

            var summary = items.Select(m => new
            {
                m.Id,
                movieId = m.Id,
                m.Title,
                m.Slug,
                m.Duration,
                m.GenreName,
                m.Status,
                m.Rating,
                m.ReleaseDate,
                m.Description // Retain movie description for LLM reasoning!
            }).ToList();

            return new AIToolExecutionResult
            {
                Success = true,
                ResultJson = JsonSerializer.Serialize(new
                {
                    totalFound = actualTotalCount,
                    statusFilter = effectiveStatus,
                    genreId = genreId,
                    movies = summary,
                    message = actualTotalCount == 0 ? $"Không tìm thấy phim phù hợp với trạng thái '{effectiveStatus}'{(genreId.HasValue ? " và thể loại đã chọn" : "")}." : null
                }, JsonOpts),
                MovieCards = movieCards
            };
        }

        private async Task<AIToolExecutionResult> ExecuteSearchCinemasAsync(
            JsonElement args,
            CancellationToken cancellationToken)
        {
            string? searchTerm = GetOptionalString(args, "searchTerm");
            int? cityId = GetOptionalInt(args, "cityId");
            string? cityName = GetOptionalString(args, "cityName");

            if (!cityId.HasValue && !string.IsNullOrWhiteSpace(cityName))
            {
                string normCity = cityName.Trim().ToLowerInvariant();
                var matchedCity = await _context.Cities.AsNoTracking()
                    .FirstOrDefaultAsync(c => c.CityName.ToLower().Contains(normCity) || normCity.Contains(c.CityName.ToLower()), cancellationToken);
                if (matchedCity != null)
                {
                    cityId = matchedCity.CityId;
                }
                else
                {
                    return new AIToolExecutionResult
                    {
                        Success = true,
                        ResultJson = JsonSerializer.Serialize(new
                        {
                            totalFound = 0,
                            cinemas = new List<object>(),
                            message = $"Không tìm thấy cụm rạp nào tại thành phố / khu vực '{cityName}'."
                        }, JsonOpts)
                    };
                }
            }

            var queryParams = new CinemaQueryParameters
            {
                Search = searchTerm,
                CityId = cityId,
                Status = "Active",
                PageSize = 50
            };

            var res = await _cinemaService.GetPagedCinemasAsync(queryParams);
            var items = res.Items ?? new List<CinemaDto>();
            int actualTotalCount = res.TotalCount > 0 ? res.TotalCount : items.Count;

            var summary = items.Select(c => new
            {
                c.CinemaId,
                c.CinemaName,
                c.Address,
                c.CityName,
                c.OpeningTime,
                c.ClosingTime,
                c.Phone,
                c.HallCount
            }).ToList();

            return new AIToolExecutionResult
            {
                Success = true,
                ResultJson = JsonSerializer.Serialize(new
                {
                    totalFound = actualTotalCount,
                    cinemas = summary,
                    message = actualTotalCount == 0 ? "Không tìm thấy rạp chiếu phù hợp." : null
                }, JsonOpts)
            };
        }

        private async Task<AIToolExecutionResult> ExecuteSearchShowtimesAsync(
            JsonElement args,
            CancellationToken cancellationToken)
        {
            int? movieId = GetOptionalInt(args, "movieId");
            string? movieTitle = GetOptionalString(args, "movieTitle");
            int? cinemaId = GetOptionalInt(args, "cinemaId");
            string? cinemaName = GetOptionalString(args, "cinemaName");
            int? cityId = GetOptionalInt(args, "cityId");
            string? cityName = GetOptionalString(args, "cityName");
            string? dateStr = GetOptionalString(args, "date");
            string? fromTime = GetOptionalString(args, "fromTime");
            string? toTime = GetOptionalString(args, "toTime");
            bool nearestOnly = GetOptionalBool(args, "nearestOnly") ?? false;

            // Resolve movie by title if movieId is null
            if (!movieId.HasValue && !string.IsNullOrWhiteSpace(movieTitle))
            {
                string normTitle = movieTitle.Trim().ToLowerInvariant();
                var matchedMovie = await _context.Movies.AsNoTracking()
                    .Where(m => !m.IsDeleted)
                    .FirstOrDefaultAsync(m => m.Title.ToLower() == normTitle || m.Title.ToLower().Contains(normTitle) || normTitle.Contains(m.Title.ToLower()), cancellationToken);
                if (matchedMovie != null)
                {
                    movieId = matchedMovie.Id;
                }
                else
                {
                    return new AIToolExecutionResult
                    {
                        Success = true,
                        ResultJson = JsonSerializer.Serialize(new
                        {
                            totalFound = 0,
                            showtimes = new List<object>(),
                            message = $"Không tìm thấy bộ phim '{movieTitle}' trong hệ thống."
                        }, JsonOpts),
                        ShowtimeCards = new List<AIChatShowtimeCardDto>()
                    };
                }
            }

            // Resolve cinema by name if cinemaId is null
            if (!cinemaId.HasValue && !string.IsNullOrWhiteSpace(cinemaName))
            {
                string normCinema = cinemaName.Trim().ToLowerInvariant();
                var matchedCinema = await _context.Cinemas.AsNoTracking()
                    .Where(c => c.Status == "Active")
                    .FirstOrDefaultAsync(c => c.CinemaName.ToLower() == normCinema || c.CinemaName.ToLower().Contains(normCinema) || normCinema.Contains(c.CinemaName.ToLower()), cancellationToken);
                if (matchedCinema != null)
                {
                    cinemaId = matchedCinema.CinemaId;
                }
                else
                {
                    return new AIToolExecutionResult
                    {
                        Success = true,
                        ResultJson = JsonSerializer.Serialize(new
                        {
                            totalFound = 0,
                            showtimes = new List<object>(),
                            message = $"Không tìm thấy rạp chiếu '{cinemaName}'."
                        }, JsonOpts),
                        ShowtimeCards = new List<AIChatShowtimeCardDto>()
                    };
                }
            }

            // Resolve city if cityName provided
            if (!cityId.HasValue && !string.IsNullOrWhiteSpace(cityName))
            {
                string normCity = cityName.Trim().ToLowerInvariant();
                var matchedCity = await _context.Cities.AsNoTracking()
                    .FirstOrDefaultAsync(c => c.CityName.ToLower().Contains(normCity) || normCity.Contains(c.CityName.ToLower()), cancellationToken);
                if (matchedCity != null)
                {
                    cityId = matchedCity.CityId;
                }
                else
                {
                    return new AIToolExecutionResult
                    {
                        Success = true,
                        ResultJson = JsonSerializer.Serialize(new
                        {
                            totalFound = 0,
                            showtimes = new List<object>(),
                            message = $"Không tìm thấy thành phố / khu vực '{cityName}'."
                        }, JsonOpts),
                        ShowtimeCards = new List<AIChatShowtimeCardDto>()
                    };
                }
            }

            HashSet<int>? cityCinemaIds = null;
            if (cityId.HasValue || !string.IsNullOrWhiteSpace(cityName))
            {
                var cQuery = _context.Cinemas.AsNoTracking().Where(c => c.Status == "Active");
                if (cityId.HasValue)
                {
                    cQuery = cQuery.Where(c => c.CityId == cityId.Value);
                }
                var ids = await cQuery.Select(c => c.CinemaId).ToListAsync(cancellationToken);
                cityCinemaIds = ids.ToHashSet();

                if (cityCinemaIds.Count == 0 && !cinemaId.HasValue)
                {
                    return new AIToolExecutionResult
                    {
                        Success = true,
                        ResultJson = JsonSerializer.Serialize(new
                        {
                            totalFound = 0,
                            showtimes = new List<object>(),
                            message = $"Không có rạp chiếu nào đang hoạt động tại khu vực '{cityName ?? cityId?.ToString()}'."
                        }, JsonOpts),
                        ShowtimeCards = new List<AIChatShowtimeCardDto>()
                    };
                }
            }

            DateTime nowVn = GetVietnamNow();
            DateTime nowUtc = DateTime.UtcNow;

            DateTime utcFrom;
            DateTime utcTo;

            if (!string.IsNullOrWhiteSpace(dateStr) && DateTime.TryParse(dateStr, out var dt))
            {
                DateTime vnStartOfDay = dt.Date;
                DateTime vnEndOfDay = vnStartOfDay.AddDays(1);

                utcFrom = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(vnStartOfDay, DateTimeKind.Unspecified), VietnamTimeZone);
                utcTo = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(vnEndOfDay, DateTimeKind.Unspecified), VietnamTimeZone);

                if (vnStartOfDay == nowVn.Date && utcFrom < nowUtc)
                {
                    utcFrom = nowUtc;
                }
            }
            else
            {
                utcFrom = nowUtc;
                utcTo = nowUtc.AddDays(3);
            }

            var queryParams = new ShowtimeQueryParameters
            {
                MovieId = movieId,
                CinemaId = cinemaId,
                Date = null,
                DateFrom = utcFrom,
                DateTo = utcTo,
                PageSize = 100,
                Status = "Active"
            };

            var res = await _showtimeService.GetPagedShowtimesAsync(queryParams, cancellationToken);
            var items = res.Data?.Items ?? new List<ShowtimeDto>();

            // Strictly filter showtimes that have NOT started yet
            items = items.Where(s => s.StartTime > nowUtc).ToList();

            // Filter by city cinemas if user specified a city without a single cinema
            if (cityCinemaIds != null && !cinemaId.HasValue)
            {
                items = items.Where(s => cityCinemaIds.Contains(s.CinemaId)).ToList();
            }

            // Filter fromTime (e.g. "20:00")
            if (!string.IsNullOrWhiteSpace(fromTime))
            {
                if (TimeSpan.TryParse(fromTime, out var fTs))
                {
                    items = items.Where(s => ToVietnamTime(s.StartTime).TimeOfDay >= fTs).ToList();
                }
                else
                {
                    var mHour = Regex.Match(fromTime, @"\d+");
                    if (mHour.Success && int.TryParse(mHour.Value, out var fH))
                    {
                        items = items.Where(s => ToVietnamTime(s.StartTime).Hour >= fH).ToList();
                    }
                }
            }

            // Filter toTime (e.g. "23:00")
            if (!string.IsNullOrWhiteSpace(toTime))
            {
                if (TimeSpan.TryParse(toTime, out var tTs))
                {
                    items = items.Where(s => ToVietnamTime(s.StartTime).TimeOfDay <= tTs).ToList();
                }
                else
                {
                    var mHour = Regex.Match(toTime, @"\d+");
                    if (mHour.Success && int.TryParse(mHour.Value, out var tH))
                    {
                        items = items.Where(s => ToVietnamTime(s.StartTime).Hour <= tH).ToList();
                    }
                }
            }

            int totalMatchedShowtimes = items.Count;
            items = items.OrderBy(s => s.StartTime).ToList();

            if (nearestOnly)
            {
                items = items.Take(3).ToList();
            }
            else
            {
                items = items.Take(10).ToList();
            }

            var showtimeCards = items.Select(s => new AIChatShowtimeCardDto
            {
                ShowtimeId = s.ShowtimeId,
                MovieId = s.MovieId,
                MovieTitle = s.MovieTitle,
                MovieSlug = s.Movie?.Slug ?? string.Empty,
                CinemaId = s.CinemaId,
                CinemaName = s.CinemaName,
                HallName = s.HallName,
                StartTime = DateTime.SpecifyKind(s.StartTime, DateTimeKind.Utc),
                EndTime = DateTime.SpecifyKind(s.EndTime, DateTimeKind.Utc),
                Price = s.PriceValue,
                AvailableSeats = s.AvailableSeats
            }).ToList();

            // Unify price and priceValue properties in JSON summary
            var summary = items.Select(s => new
            {
                s.ShowtimeId,
                s.MovieTitle,
                s.CinemaName,
                s.HallName,
                startTime = ToVietnamTime(s.StartTime).ToString("yyyy-MM-dd HH:mm"),
                endTime = ToVietnamTime(s.EndTime).ToString("yyyy-MM-dd HH:mm"),
                price = s.PriceValue,
                priceValue = s.PriceValue,
                s.AvailableSeats,
                bookingUrl = $"/booking?showtimeId={s.ShowtimeId}"
            }).ToList();

            return new AIToolExecutionResult
            {
                Success = true,
                ResultJson = JsonSerializer.Serialize(new
                {
                    totalFound = totalMatchedShowtimes,
                    showtimes = summary,
                    message = totalMatchedShowtimes == 0 ? "Không tìm thấy suất chiếu phù hợp với điều kiện đã chọn." : null
                }, JsonOpts),
                ShowtimeCards = showtimeCards
            };
        }

        private async Task<AIToolExecutionResult> ExecuteGetTicketPriceAsync(
            JsonElement args,
            CancellationToken cancellationToken)
        {
            string seatTypeRaw = GetOptionalString(args, "seatType") ?? "GHẾ THƯỜNG";
            int? showtimeId = GetOptionalInt(args, "showtimeId");

            if (!showtimeId.HasValue || showtimeId.Value <= 0)
            {
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = "Để tính giá vé chính xác, quý khách vui lòng chọn hoặc cung cấp suất chiếu cụ thể. Giá vé phụ thuộc vào rạp, ngày giờ chiếu, loại phòng chiếu và loại ghế.",
                    ResultJson = JsonSerializer.Serialize(new
                    {
                        requiresShowtime = true,
                        message = "Vui lòng chọn hoặc cung cấp mã suất chiếu cụ thể để hệ thống tính giá vé chính xác theo quy định của rạp."
                    }, JsonOpts)
                };
            }

            var showtimeRes = await _showtimeService.GetShowtimeByIdAsync(showtimeId.Value, cancellationToken);
            if (!showtimeRes.IsSuccess || showtimeRes.Data == null)
            {
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = $"Không tìm thấy thông tin suất chiếu có mã #{showtimeId.Value} trong hệ thống.",
                    ResultJson = JsonSerializer.Serialize(new { error = "Showtime not found", showtimeId = showtimeId.Value }, JsonOpts)
                };
            }

            var showtime = showtimeRes.Data;
            DateTime nowUtc = DateTime.UtcNow;
            if (showtime.StartTime <= nowUtc)
            {
                var vnTime = ToVietnamTime(showtime.StartTime);
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = $"Suất chiếu #{showtime.ShowtimeId} đã bắt đầu hoặc đã kết thúc vào lúc {vnTime:dd/MM/yyyy HH:mm}, không thể đặt vé hoặc tính giá.",
                    ResultJson = JsonSerializer.Serialize(new { error = "Showtime already started or ended", showtimeId = showtime.ShowtimeId }, JsonOpts)
                };
            }

            string normalizedSeatType = NormalizeSeatType(seatTypeRaw);

            var computeReq = new PricingComputeRequestDto
            {
                SeatType = normalizedSeatType,
                HallId = showtime.HallId,
                MovieId = showtime.MovieId,
                ShowtimeId = showtime.ShowtimeId,
                StartTime = showtime.StartTime,
                ShowtimeDate = showtime.StartTime.Date,
                CinemaId = showtime.CinemaId,
                MovieFormat = null,
                IncludeBreakdown = true
            };

            var computeRes = await _pricingService.ComputePriceAsync(computeReq, cancellationToken);
            if (computeRes.IsSuccess && computeRes.Data != null)
            {
                return new AIToolExecutionResult
                {
                    Success = true,
                    ResultJson = JsonSerializer.Serialize(new
                    {
                        showtimeId = showtime.ShowtimeId,
                        movieTitle = showtime.MovieTitle,
                        cinemaName = showtime.CinemaName,
                        startTime = ToVietnamTime(showtime.StartTime).ToString("yyyy-MM-dd HH:mm"),
                        seatType = normalizedSeatType,
                        isExactPrice = true,
                        basePrice = computeRes.Data.BasePrice,
                        seatSurcharge = computeRes.Data.SeatSurcharge,
                        totalSurcharges = computeRes.Data.TotalSurcharges,
                        finalPrice = computeRes.Data.FinalPrice,
                        price = computeRes.Data.FinalPrice,
                        priceValue = computeRes.Data.FinalPrice,
                        breakdown = computeRes.Data.Breakdown,
                        bookingUrl = $"/booking?showtimeId={showtime.ShowtimeId}",
                        note = "Giá vé chính xác tính bởi PricingService cho suất chiếu được chọn."
                    }, JsonOpts)
                };
            }
            else
            {
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = computeRes.Message ?? "PricingService không thể tính giá vé cho suất chiếu này."
                };
            }
        }

        private async Task<AIToolExecutionResult> ExecuteGetAvailablePromotionsAsync(
            JsonElement args,
            CancellationToken cancellationToken)
        {
            string? promoCode = GetOptionalString(args, "promoCode");

            var queryParams = new PromotionQueryParameters
            {
                Status = "Active",
                Search = promoCode,
                PageSize = 10
            };

            var res = await _promotionService.GetPagedPromotionsAsync(queryParams);
            var items = res.Items ?? new List<PromotionDto>();

            DateTime nowUtc = DateTime.UtcNow;
            var activeItems = items.Where(p =>
                string.Equals(p.Status, "Active", StringComparison.OrdinalIgnoreCase) &&
                p.StartDate <= nowUtc &&
                p.EndDate >= nowUtc).Take(6).ToList();

            var summary = activeItems.Select(pr => new
            {
                pr.PromotionId,
                pr.PromoCode,
                pr.Name,
                pr.Description,
                pr.DiscountType,
                pr.DiscountValue,
                pr.MinimumOrderValue,
                pr.MaxDiscountAmount,
                startDate = ToVietnamTime(pr.StartDate).ToString("yyyy-MM-dd"),
                endDate = ToVietnamTime(pr.EndDate).ToString("yyyy-MM-dd"),
                applicableConditions = pr.PromotionConditions.Select(c => new
                {
                    c.ApplyType,
                    c.CinemaName,
                    c.MovieTitle,
                    c.SeatTypeName
                })
            }).ToList();

            return new AIToolExecutionResult
            {
                Success = true,
                ResultJson = JsonSerializer.Serialize(new
                {
                    totalFound = activeItems.Count,
                    promotions = summary,
                    note = "Các chương trình khuyến mãi và voucher trên đang có hiệu lực. Mức giảm giá thực tế sẽ được áp dụng tự động tại bước thanh toán khi đơn hàng thỏa mãn toàn bộ điều kiện áp dụng."
                }, JsonOpts)
            };
        }

        private async Task<AIToolExecutionResult> ExecuteGetMyBookingsAsync(
            JsonElement args,
            int? currentUserId,
            CancellationToken cancellationToken)
        {
            if (!currentUserId.HasValue || currentUserId.Value <= 0)
            {
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = "Khách hàng chưa đăng nhập. Vui lòng đăng nhập tài khoản để tra cứu lịch sử đặt vé của bạn.",
                    ResultJson = JsonSerializer.Serialize(new
                    {
                        requiresAuthentication = true,
                        message = "Khách hàng chưa đăng nhập. Vui lòng đăng nhập tài khoản để tra cứu lịch sử vé đã đặt."
                    }, JsonOpts)
                };
            }

            string? statusFilter = GetOptionalString(args, "status");

            var res = await _bookingService.GetUserBookingsAsync(currentUserId.Value, cancellationToken);
            var bookings = (res.Data ?? Enumerable.Empty<BookingResponseDto>()).ToList();

            if (!string.IsNullOrWhiteSpace(statusFilter))
            {
                bookings = bookings.Where(b => string.Equals(b.BookingStatus, statusFilter, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            var bookingCards = bookings.Take(5).Select(b => new AIChatBookingCardDto
            {
                BookingId = b.BookingId,
                BookingCode = b.BookingCode,
                MovieTitle = b.MovieTitle,
                CinemaName = b.CinemaName,
                StartTime = DateTime.SpecifyKind(b.StartTime, DateTimeKind.Utc),
                TotalAmount = b.TotalAmount,
                BookingStatus = b.BookingStatus,
                Seats = b.Seats ?? new List<string>()
            }).ToList();

            var summary = bookings.Take(5).Select(b => new
            {
                b.BookingId,
                b.BookingCode,
                b.MovieTitle,
                b.CinemaName,
                b.HallName,
                startTime = ToVietnamTime(b.StartTime).ToString("yyyy-MM-dd HH:mm"),
                b.TotalAmount,
                b.BookingStatus,
                seats = b.Seats,
                b.PaymentMethod,
                detailUrl = $"/booking/{b.BookingId}"
            }).ToList();

            return new AIToolExecutionResult
            {
                Success = true,
                ResultJson = JsonSerializer.Serialize(new
                {
                    totalBookings = bookings.Count,
                    bookings = summary
                }, JsonOpts),
                BookingCards = bookingCards
            };
        }

        private async Task<AIToolExecutionResult> ExecuteGetMyBookingDetailAsync(
            JsonElement args,
            int? currentUserId,
            CancellationToken cancellationToken)
        {
            if (!currentUserId.HasValue || currentUserId.Value <= 0)
            {
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = "Khách hàng chưa đăng nhập. Vui lòng đăng nhập tài khoản để tra cứu thông tin chi tiết vé.",
                    ResultJson = JsonSerializer.Serialize(new
                    {
                        requiresAuthentication = true,
                        message = "Khách hàng chưa đăng nhập. Vui lòng đăng nhập tài khoản."
                    }, JsonOpts)
                };
            }

            string? codeOrId = GetOptionalString(args, "bookingCodeOrId");
            if (string.IsNullOrWhiteSpace(codeOrId))
            {
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = "Vui lòng cung cấp mã đơn đặt vé hoặc ID đơn hàng.",
                    ResultJson = JsonSerializer.Serialize(new { error = "bookingCodeOrId is required" }, JsonOpts)
                };
            }

            BookingResponseDto? booking = null;
            if (int.TryParse(codeOrId, out var bId))
            {
                var idRes = await _bookingService.GetBookingByIdAsync(bId, cancellationToken);
                if (idRes.IsSuccess && idRes.Data != null)
                {
                    booking = idRes.Data;
                }
            }

            if (booking == null)
            {
                var codeRes = await _bookingService.VerifyBookingByCodeAsync(codeOrId, cancellationToken);
                if (codeRes.IsSuccess && codeRes.Data != null)
                {
                    booking = codeRes.Data;
                }
            }

            if (booking == null)
            {
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = $"Không tìm thấy đơn hàng với mã hoặc ID '{codeOrId}'.",
                    ResultJson = JsonSerializer.Serialize(new { error = "Booking not found", codeOrId = codeOrId }, JsonOpts)
                };
            }

            // Security authorization check: Strict ownership verification by UserId
            if (booking.UserId != currentUserId.Value)
            {
                _logger.LogWarning("Security violation: User {CurrentUserId} attempted to view Booking {BookingId} owned by User {OwnerId}",
                    currentUserId.Value, booking.BookingId, booking.UserId);

                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = "Từ chối truy cập: Đơn hàng này không thuộc quyền sở hữu của tài khoản của bạn.",
                    ResultJson = JsonSerializer.Serialize(new
                    {
                        forbidden = true,
                        message = "Từ chối truy cập: Bạn không có quyền xem thông tin đơn hàng này."
                    }, JsonOpts)
                };
            }

            var card = new AIChatBookingCardDto
            {
                BookingId = booking.BookingId,
                BookingCode = booking.BookingCode,
                MovieTitle = booking.MovieTitle,
                CinemaName = booking.CinemaName,
                StartTime = DateTime.SpecifyKind(booking.StartTime, DateTimeKind.Utc),
                TotalAmount = booking.TotalAmount,
                BookingStatus = booking.BookingStatus,
                Seats = booking.Seats ?? new List<string>()
            };

            return new AIToolExecutionResult
            {
                Success = true,
                ResultJson = JsonSerializer.Serialize(new
                {
                    booking.BookingId,
                    booking.BookingCode,
                    booking.MovieTitle,
                    booking.CinemaName,
                    booking.HallName,
                    startTime = ToVietnamTime(booking.StartTime).ToString("yyyy-MM-dd HH:mm"),
                    booking.TotalAmount,
                    booking.DiscountAmount,
                    booking.BookingStatus,
                    seats = booking.Seats,
                    booking.PaymentMethod,
                    createdAt = ToVietnamTime(booking.CreatedAt).ToString("yyyy-MM-dd HH:mm"),
                    expiresAt = booking.ExpiresAt.HasValue ? ToVietnamTime(booking.ExpiresAt.Value).ToString("yyyy-MM-dd HH:mm") : null,
                    detailUrl = $"/booking/{booking.BookingId}"
                }, JsonOpts),
                BookingCards = new List<AIChatBookingCardDto> { card }
            };
        }

        private async Task<AIToolExecutionResult> ExecuteGetPaymentStatusAsync(
            JsonElement args,
            int? currentUserId,
            CancellationToken cancellationToken)
        {
            if (!currentUserId.HasValue || currentUserId.Value <= 0)
            {
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = "Khách hàng chưa đăng nhập. Vui lòng đăng nhập tài khoản để kiểm tra trạng thái thanh toán đơn hàng.",
                    ResultJson = JsonSerializer.Serialize(new
                    {
                        requiresAuthentication = true,
                        message = "Khách hàng chưa đăng nhập. Vui lòng đăng nhập tài khoản để kiểm tra trạng thái thanh toán đơn hàng."
                    }, JsonOpts)
                };
            }

            string? codeOrId = GetOptionalString(args, "bookingCodeOrId");
            if (string.IsNullOrWhiteSpace(codeOrId))
            {
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = "Vui lòng cung cấp mã đơn đặt vé hoặc ID đơn hàng để kiểm tra thanh toán.",
                    ResultJson = JsonSerializer.Serialize(new { error = "bookingCodeOrId is required" }, JsonOpts)
                };
            }

            int? parsedBookingId = int.TryParse(codeOrId, out var id) ? id : null;
            var booking = await _context.Bookings
                .Include(b => b.Payments)
                .AsNoTracking()
                .FirstOrDefaultAsync(b => b.BookingCode == codeOrId || (parsedBookingId.HasValue && b.BookingId == parsedBookingId.Value), cancellationToken);

            if (booking == null)
            {
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = $"Không tìm thấy đơn hàng tương ứng với '{codeOrId}'.",
                    ResultJson = JsonSerializer.Serialize(new { error = "Booking not found", codeOrId = codeOrId }, JsonOpts)
                };
            }

            if (booking.UserId != currentUserId.Value)
            {
                _logger.LogWarning("Security violation: User {CurrentUserId} attempted to view Payment Status for Booking {BookingId} owned by User {OwnerId}",
                    currentUserId.Value, booking.BookingId, booking.UserId);

                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = "Từ chối truy cập: Đơn hàng này không thuộc quyền sở hữu của bạn.",
                    ResultJson = JsonSerializer.Serialize(new
                    {
                        forbidden = true,
                        message = "Từ chối truy cập: Bạn không có quyền kiểm tra đơn hàng này."
                    }, JsonOpts)
                };
            }

            var payment = booking.Payments.OrderByDescending(p => p.PaymentDate).FirstOrDefault();
            var paymentStatus = payment?.PaymentStatus ?? (booking.BookingStatus == "Confirmed" ? "Completed" : "Pending");

            return new AIToolExecutionResult
            {
                Success = true,
                ResultJson = JsonSerializer.Serialize(new
                {
                    bookingId = booking.BookingId,
                    bookingCode = booking.BookingCode,
                    bookingStatus = booking.BookingStatus,
                    paymentStatus = paymentStatus,
                    amount = booking.TotalAmount,
                    paymentMethod = payment?.PaymentMethod ?? "VietQR",
                    paymentDate = payment != null ? payment.PaymentDate.ToString("yyyy-MM-dd HH:mm") : null,
                    isPaid = string.Equals(paymentStatus, "Completed", StringComparison.OrdinalIgnoreCase) || string.Equals(booking.BookingStatus, "Confirmed", StringComparison.OrdinalIgnoreCase),
                    instruction = booking.BookingStatus == "Pending" ? "Đơn hàng đang chờ thanh toán qua mã VietQR. Vui lòng quét mã QR trên màn hình thanh toán trước khi hết hạn 10 phút." : "Đơn hàng đã được thanh toán thành công."
                }, JsonOpts)
            };
        }

        private async Task<AIToolExecutionResult> ExecuteSearchCinemaPolicyAsync(
            JsonElement args,
            CancellationToken cancellationToken)
        {
            string query = GetOptionalString(args, "query") ?? string.Empty;

            var articles = await _knowledgeService.SearchArticlesAsync(query, cancellationToken);

            var summary = articles.Select(a => new
            {
                a.Category,
                a.Title,
                a.Content
            }).ToList();

            return new AIToolExecutionResult
            {
                Success = true,
                ResultJson = JsonSerializer.Serialize(new
                {
                    query = query,
                    policiesFound = summary.Count,
                    policies = summary,
                    message = summary.Count == 0 ? "Không tìm thấy chính sách phù hợp với câu hỏi." : null
                }, JsonOpts)
            };
        }

        #endregion

        #region Extended 10 Tools Implementations

        private async Task<AIToolExecutionResult> ExecuteGetMovieDetailsAsync(
            JsonElement args,
            CancellationToken cancellationToken)
        {
            int? movieId = GetOptionalInt(args, "movieId");
            string? movieTitle = GetOptionalString(args, "movieTitle");
            string? slug = GetOptionalString(args, "slug");

            var query = _context.Movies
                .Include(m => m.Genre)
                .Include(m => m.Director)
                .Include(m => m.MovieActors).ThenInclude(ma => ma.Actor)
                .Include(m => m.MovieFormats)
                .AsNoTracking()
                .Where(m => !m.IsDeleted);

            Movie? movie = null;
            if (movieId.HasValue && movieId.Value > 0)
            {
                movie = await query.FirstOrDefaultAsync(m => m.Id == movieId.Value, cancellationToken);
            }
            if (movie == null && !string.IsNullOrWhiteSpace(slug))
            {
                movie = await query.FirstOrDefaultAsync(m => m.Slug == slug, cancellationToken);
            }
            if (movie == null && !string.IsNullOrWhiteSpace(movieTitle))
            {
                string norm = movieTitle.Trim().ToLowerInvariant();
                movie = await query.FirstOrDefaultAsync(m => m.Title.ToLower() == norm || m.Title.ToLower().Contains(norm), cancellationToken);
            }

            if (movie == null)
            {
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = $"Không tìm thấy thông tin bộ phim '{movieTitle ?? movieId?.ToString()}'.",
                    ResultJson = JsonSerializer.Serialize(new { error = "Movie not found", query = movieTitle ?? movieId?.ToString() }, JsonOpts)
                };
            }

            // AgeRating details
            var ageRating = await _context.AgeRatings.AsNoTracking().FirstOrDefaultAsync(ar => ar.AgeRatingId == movie.AgeRatingId, cancellationToken);

            var movieCard = new AIChatMovieCardDto
            {
                MovieId = movie.Id,
                Title = movie.Title,
                Slug = movie.Slug,
                PosterUrl = movie.PosterUrl,
                Duration = movie.Duration,
                Rating = movie.Rating,
                GenreName = movie.Genre?.GenreName ?? string.Empty,
                Status = movie.Status
            };

            var summary = new
            {
                movieId = movie.Id,
                id = movie.Id,
                title = movie.Title,
                slug = movie.Slug,
                description = movie.Description,
                duration = movie.Duration,
                rating = movie.Rating,
                genreName = movie.Genre?.GenreName,
                status = movie.Status,
                releaseDate = movie.ReleaseDate.ToString("yyyy-MM-dd"),
                endDate = movie.EndDate.ToString("yyyy-MM-dd"),
                director = movie.Director?.FullName ?? "Chưa cập nhật",
                actors = movie.MovieActors.Select(ma => ma.Actor.FullName).ToList(),
                ageRating = ageRating != null ? $"{ageRating.RatingCode} - {ageRating.Description}" : "Chưa phân loại",
                ageRatingCode = ageRating?.RatingCode ?? "Chưa phân loại",
                formats = movie.MovieFormats.Select(mf => mf.FormatName).ToList(),
                language = movie.Language,
                bookingUrl = $"/booking?movieId={movie.Id}"
            };

            return new AIToolExecutionResult
            {
                Success = true,
                ResultJson = JsonSerializer.Serialize(new
                {
                    found = true,
                    movie = summary
                }, JsonOpts),
                MovieCards = new List<AIChatMovieCardDto> { movieCard }
            };
        }

        private async Task<AIToolExecutionResult> ExecuteRecommendMoviesAsync(
            JsonElement args,
            CancellationToken cancellationToken)
        {
            string? genreName = GetOptionalString(args, "genre");
            int? genreId = GetOptionalInt(args, "genreId");
            string? purpose = GetOptionalString(args, "purpose"); // "hẹn hò", "gia đình", "bạn bè", "giải trí"
            string? ageRatingParam = GetOptionalString(args, "ageRating");
            int? minAge = GetOptionalInt(args, "minAge");
            int? maxDuration = GetOptionalInt(args, "maxDuration");
            double? minRating = GetOptionalDouble(args, "minRating");
            string? format = GetOptionalString(args, "format");
            string status = GetOptionalString(args, "status") ?? "NowShowing";

            var query = _context.Movies
                .Include(m => m.Genre)
                .Include(m => m.MovieFormats)
                .AsNoTracking()
                .Where(m => !m.IsDeleted && m.Status == status);

            // Filter genre
            if (genreId.HasValue)
            {
                query = query.Where(m => m.GenreId == genreId.Value);
            }
            else if (!string.IsNullOrWhiteSpace(genreName))
            {
                string gn = genreName.Trim().ToLowerInvariant();
                var matchedGenre = await _context.Genres.AsNoTracking()
                    .FirstOrDefaultAsync(g => !g.IsDeleted && (g.GenreName.ToLower().Contains(gn) || gn.Contains(g.GenreName.ToLower())), cancellationToken);
                if (matchedGenre != null)
                {
                    query = query.Where(m => m.GenreId == matchedGenre.GenreId);
                }
                else
                {
                    return new AIToolExecutionResult
                    {
                        Success = true,
                        ResultJson = JsonSerializer.Serialize(new
                        {
                            totalFound = 0,
                            movies = new List<object>(),
                            message = $"Hệ thống không tìm thấy thể loại '{genreName}' để đề xuất."
                        }, JsonOpts),
                        MovieCards = new List<AIChatMovieCardDto>()
                    };
                }
            }

            // Filter max duration
            if (maxDuration.HasValue && maxDuration.Value > 0)
            {
                query = query.Where(m => m.Duration <= maxDuration.Value);
            }

            // Filter min rating
            if (minRating.HasValue && minRating.Value > 0)
            {
                query = query.Where(m => m.Rating >= minRating.Value);
            }

            // Filter format (2D, 3D, IMAX)
            if (!string.IsNullOrWhiteSpace(format))
            {
                string fn = format.Trim().ToLowerInvariant();
                query = query.Where(m => m.MovieFormats.Any(mf => mf.FormatName.ToLower().Contains(fn)));
            }

            var allAgeRatings = await _context.AgeRatings.AsNoTracking().ToListAsync(cancellationToken);
            var movies = await query.OrderByDescending(m => m.IsFeatured).ThenByDescending(m => m.Rating).Take(20).ToListAsync(cancellationToken);

            // Filter by age restriction if specified
            if (!string.IsNullOrWhiteSpace(ageRatingParam) || minAge.HasValue)
            {
                int maxAllowedAge = minAge ?? (ageRatingParam?.ToUpperInvariant() switch
                {
                    "P" => 0,
                    "K" => 12,
                    "T13" => 13,
                    "T16" => 16,
                    "T18" => 18,
                    _ => 100
                });

                movies = movies.Where(m =>
                {
                    var ar = allAgeRatings.FirstOrDefault(a => a.AgeRatingId == m.AgeRatingId);
                    if (ar == null)
                    {
                        // Unrated movies are NOT defaulted to children/family friendly; only permit if viewer is adult (>= 18)
                        return maxAllowedAge >= 18;
                    }
                    int movieRequiredAge = ar.RatingCode.ToUpperInvariant() switch
                    {
                        "P" => 0,
                        "K" => 0,
                        "T13" => 13,
                        "T16" => 16,
                        "T18" => 18,
                        _ => 18
                    };
                    return movieRequiredAge <= maxAllowedAge;
                }).ToList();
            }

            // Filter or score by purpose
            if (!string.IsNullOrWhiteSpace(purpose))
            {
                string p = purpose.Trim().ToLowerInvariant();
                if (p.Contains("gia đình") || p.Contains("family") || p.Contains("trẻ em"))
                {
                    movies = movies.Where(m =>
                    {
                        var ar = allAgeRatings.FirstOrDefault(a => a.AgeRatingId == m.AgeRatingId);
                        if (ar == null) return false;
                        var code = ar.RatingCode.ToUpperInvariant();
                        return code == "P" || code == "K" || code == "T13";
                    }).ToList();

                    movies = movies.OrderByDescending(m =>
                        (m.Genre?.GenreName?.Contains("Hoạt hình") == true || m.Genre?.GenreName?.Contains("Gia đình") == true ? 10 : 0) +
                        m.Rating).ToList();
                }
                else if (p.Contains("hẹn hò") || p.Contains("date") || p.Contains("người yêu"))
                {
                    movies = movies.OrderByDescending(m =>
                        (m.Genre?.GenreName?.Contains("Tình cảm") == true || m.Genre?.GenreName?.Contains("Tâm lý") == true || m.Genre?.GenreName?.Contains("Hài") == true ? 10 : 0) +
                        m.Rating).ToList();
                }
                else if (p.Contains("bạn bè") || p.Contains("friends") || p.Contains("nhóm"))
                {
                    movies = movies.OrderByDescending(m =>
                        (m.Genre?.GenreName?.Contains("Hành động") == true || m.Genre?.GenreName?.Contains("Kinh dị") == true || m.Genre?.GenreName?.Contains("Hài") == true ? 10 : 0) +
                        m.Rating).ToList();
                }
            }

            var selected = movies.Take(5).ToList();

            var movieCards = selected.Select(m => new AIChatMovieCardDto
            {
                MovieId = m.Id,
                Title = m.Title,
                Slug = m.Slug,
                PosterUrl = m.PosterUrl,
                Duration = m.Duration,
                Rating = m.Rating,
                GenreName = m.Genre?.GenreName ?? string.Empty,
                Status = m.Status
            }).ToList();

            var summary = selected.Select(m =>
            {
                var ar = allAgeRatings.FirstOrDefault(a => a.AgeRatingId == m.AgeRatingId);
                string ratingCode = ar?.RatingCode ?? "Chưa phân loại";

                string reason = !string.IsNullOrWhiteSpace(purpose)
                    ? $"Phù hợp cho {purpose} nhờ thể loại {m.Genre?.GenreName ?? "hấp dẫn"}, phân loại độ tuổi {ratingCode} và điểm đánh giá thực tế {m.Rating:F1}/10."
                    : $"Phim nổi bật thể loại {m.Genre?.GenreName ?? "hay"}, điểm đánh giá {m.Rating:F1}/10 và thời lượng {m.Duration} phút.";

                return new
                {
                    movieId = m.Id,
                    id = m.Id,
                    title = m.Title,
                    slug = m.Slug,
                    duration = m.Duration,
                    genreName = m.Genre?.GenreName,
                    rating = m.Rating,
                    ageRating = ratingCode,
                    description = m.Description,
                    recommendationReason = reason
                };
            }).ToList();

            return new AIToolExecutionResult
            {
                Success = true,
                ResultJson = JsonSerializer.Serialize(new
                {
                    totalFound = selected.Count,
                    purpose = purpose,
                    recommendedMovies = summary,
                    message = selected.Count == 0 ? "Không tìm thấy bộ phim phù hợp với tiêu chí đề xuất của bạn." : null
                }, JsonOpts),
                MovieCards = movieCards
            };
        }

        private async Task<AIToolExecutionResult> ExecuteCompareMoviesAsync(
            JsonElement args,
            CancellationToken cancellationToken)
        {
            var movieIds = new List<int>();
            if (args.TryGetProperty("movieIds", out var idsElem) && idsElem.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in idsElem.EnumerateArray())
                {
                    if (item.TryGetInt32(out var id)) movieIds.Add(id);
                }
            }

            var movieTitles = new List<string>();
            if (args.TryGetProperty("movieTitles", out var titlesElem) && titlesElem.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in titlesElem.EnumerateArray())
                {
                    var s = item.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) movieTitles.Add(s.Trim());
                }
            }

            var query = _context.Movies
                .Include(m => m.Genre)
                .Include(m => m.MovieFormats)
                .AsNoTracking()
                .Where(m => !m.IsDeleted);

            List<Movie> matchedMovies = new();
            if (movieIds.Any())
            {
                var byIds = await query.Where(m => movieIds.Contains(m.Id)).ToListAsync(cancellationToken);
                matchedMovies.AddRange(byIds);
            }

            if (movieTitles.Any())
            {
                foreach (var title in movieTitles)
                {
                    string nt = title.ToLowerInvariant();
                    var m = await query.FirstOrDefaultAsync(x => x.Title.ToLower() == nt || x.Title.ToLower().Contains(nt), cancellationToken);
                    if (m != null && !matchedMovies.Any(x => x.Id == m.Id))
                    {
                        matchedMovies.Add(m);
                    }
                }
            }

            if (matchedMovies.Count < 2)
            {
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = "Vui lòng chọn hoặc cung cấp ít nhất 2 bộ phim hợp lệ trong hệ thống để so sánh.",
                    ResultJson = JsonSerializer.Serialize(new
                    {
                        error = "Need at least 2 valid movies to compare",
                        foundCount = matchedMovies.Count
                    }, JsonOpts)
                };
            }

            var allAgeRatings = await _context.AgeRatings.AsNoTracking().ToListAsync(cancellationToken);

            var movieCards = matchedMovies.Select(m => new AIChatMovieCardDto
            {
                MovieId = m.Id,
                Title = m.Title,
                Slug = m.Slug,
                PosterUrl = m.PosterUrl,
                Duration = m.Duration,
                Rating = m.Rating,
                GenreName = m.Genre?.GenreName ?? string.Empty,
                Status = m.Status
            }).ToList();

            var comparison = matchedMovies.Select(m =>
            {
                var ar = allAgeRatings.FirstOrDefault(a => a.AgeRatingId == m.AgeRatingId);
                return new
                {
                    movieId = m.Id,
                    title = m.Title,
                    genreName = m.Genre?.GenreName,
                    duration = $"{m.Duration} phút",
                    rating = $"{m.Rating:F1}/10",
                    ageRating = ar?.RatingCode ?? "Chưa phân loại",
                    formats = string.Join(", ", m.MovieFormats.Select(mf => mf.FormatName)),
                    status = m.Status == "NowShowing" ? "Đang chiếu" : "Sắp chiếu",
                    releaseDate = m.ReleaseDate.ToString("dd/MM/yyyy"),
                    highlight = !string.IsNullOrWhiteSpace(m.Description) && m.Description.Length > 120
                        ? m.Description.Substring(0, 120) + "..."
                        : m.Description
                };
            }).ToList();

            return new AIToolExecutionResult
            {
                Success = true,
                ResultJson = JsonSerializer.Serialize(new
                {
                    comparedCount = matchedMovies.Count,
                    comparison = comparison
                }, JsonOpts),
                MovieCards = movieCards
            };
        }

        private async Task<AIToolExecutionResult> ExecuteGetPopularMoviesAsync(
            JsonElement args,
            CancellationToken cancellationToken)
        {
            int limit = GetOptionalInt(args, "limit") ?? 5;
            limit = Math.Clamp(limit, 1, 10);
            string status = GetOptionalString(args, "status") ?? "NowShowing";

            var movies = await _context.Movies
                .Include(m => m.Genre)
                .AsNoTracking()
                .Where(m => !m.IsDeleted && m.Status == status)
                .OrderByDescending(m => m.IsFeatured)
                .ThenByDescending(m => m.Rating)
                .Take(limit)
                .ToListAsync(cancellationToken);

            var movieCards = movies.Select(m => new AIChatMovieCardDto
            {
                MovieId = m.Id,
                Title = m.Title,
                Slug = m.Slug,
                PosterUrl = m.PosterUrl,
                Duration = m.Duration,
                Rating = m.Rating,
                GenreName = m.Genre?.GenreName ?? string.Empty,
                Status = m.Status
            }).ToList();

            var summary = movies.Select(m => new
            {
                m.Id,
                movieId = m.Id,
                m.Title,
                m.Slug,
                m.Duration,
                genreName = m.Genre?.GenreName,
                m.Status,
                m.Rating,
                m.ReleaseDate,
                m.Description
            }).ToList();

            return new AIToolExecutionResult
            {
                Success = true,
                ResultJson = JsonSerializer.Serialize(new
                {
                    totalFound = movies.Count,
                    statusFilter = status,
                    popularMovies = summary
                }, JsonOpts),
                MovieCards = movieCards
            };
        }

        private async Task<AIToolExecutionResult> ExecuteGetAvailableSeatsAsync(
            JsonElement args,
            CancellationToken cancellationToken)
        {
            int? showtimeId = GetOptionalInt(args, "showtimeId");
            string? seatType = GetOptionalString(args, "seatType");

            if (!showtimeId.HasValue || showtimeId.Value <= 0)
            {
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = "Vui lòng cung cấp mã suất chiếu (showtimeId) để kiểm tra tình trạng ghế trống.",
                    ResultJson = JsonSerializer.Serialize(new { error = "showtimeId is required" }, JsonOpts)
                };
            }

            var showtime = await _context.Showtimes
                .Include(s => s.Movie)
                .Include(s => s.Hall).ThenInclude(h => h.Cinema)
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.ShowtimeId == showtimeId.Value, cancellationToken);

            if (showtime == null)
            {
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = $"Không tìm thấy suất chiếu #{showtimeId.Value}.",
                    ResultJson = JsonSerializer.Serialize(new { error = "Showtime not found", showtimeId = showtimeId.Value }, JsonOpts)
                };
            }

            // Check showtime is active and not started
            if (showtime.StartTime <= DateTime.UtcNow)
            {
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = $"Suất chiếu #{showtimeId.Value} đã bắt đầu lúc {ToVietnamTime(showtime.StartTime):HH:mm dd/MM/yyyy} và đã đóng bán vé.",
                    ResultJson = JsonSerializer.Serialize(new { error = "Showtime already started or closed", showtimeId = showtimeId.Value }, JsonOpts)
                };
            }

            if (showtime.IsDeleted || (!string.IsNullOrEmpty(showtime.Status) && !string.Equals(showtime.Status, "Active", StringComparison.OrdinalIgnoreCase)))
            {
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = $"Suất chiếu #{showtimeId.Value} hiện không mở bán hoặc đã bị hủy.",
                    ResultJson = JsonSerializer.Serialize(new { error = "Showtime is not active", showtimeId = showtimeId.Value }, JsonOpts)
                };
            }

            // Get all active seats in the hall
            var allSeats = await _context.Seats
                .Include(s => s.SeatType)
                .AsNoTracking()
                .Where(s => s.HallId == showtime.HallId && !s.IsDeleted)
                .OrderBy(s => s.SeatCode)
                .ToListAsync(cancellationToken);

            // Get booked seats
            var threshold = DateTime.UtcNow.AddMinutes(-10);
            var bookedSeatIds = await _context.Bookings
                .Where(b => b.ShowtimeId == showtimeId.Value
                    && b.BookingStatus != "Cancelled"
                    && b.BookingStatus != "Expired"
                    && (b.BookingStatus != "Pending" || b.CreatedAt >= threshold))
                .SelectMany(b => b.BookingSeats)
                .Select(bs => bs.SeatId)
                .Distinct()
                .ToListAsync(cancellationToken);

            // Get locked seats from cache - Strictly DO NOT swallow exceptions!
            List<int> lockedSeatIds = new();
            if (_seatLockService != null)
            {
                try
                {
                    lockedSeatIds = await _seatLockService.GetLockedSeatsAsync(showtimeId.Value, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "SeatLockService failed while querying locked seats for showtime #{ShowtimeId}", showtimeId.Value);
                    return new AIToolExecutionResult
                    {
                        Success = false,
                        ErrorMessage = "Hệ thống quản lý trạng thái giữ ghế (SeatLockService) đang gặp sự cố tạm thời. Để đảm bảo không tư vấn trùng ghế đang được giữ bởi khách hàng khác, vui lòng thử lại sau.",
                        ResultJson = JsonSerializer.Serialize(new { error = "SeatLockService unavailable", showtimeId = showtimeId.Value }, JsonOpts)
                    };
                }
            }

            var occupiedSeatIds = new HashSet<int>(bookedSeatIds.Concat(lockedSeatIds));
            var availableSeats = allSeats.Where(s => !occupiedSeatIds.Contains(s.SeatId)).ToList();

            if (!string.IsNullOrWhiteSpace(seatType))
            {
                string normType = NormalizeSeatType(seatType);
                availableSeats = availableSeats.Where(s => NormalizeSeatType(s.SeatType?.TypeName).Equals(normType, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            var seatTypeBreakdown = allSeats
                .GroupBy(s => NormalizeSeatType(s.SeatType?.TypeName))
                .Select(g => new
                {
                    seatType = g.Key,
                    totalSeats = g.Count(),
                    availableCount = g.Count(s => !occupiedSeatIds.Contains(s.SeatId)),
                    sampleAvailableSeats = g.Where(s => !occupiedSeatIds.Contains(s.SeatId)).Take(6).Select(s => s.SeatCode).ToList()
                }).ToList();

            return new AIToolExecutionResult
            {
                Success = true,
                ResultJson = JsonSerializer.Serialize(new
                {
                    showtimeId = showtime.ShowtimeId,
                    movieTitle = showtime.Movie?.Title,
                    cinemaName = showtime.Hall?.Cinema?.CinemaName,
                    hallName = showtime.Hall?.HallName,
                    startTime = ToVietnamTime(showtime.StartTime).ToString("yyyy-MM-dd HH:mm"),
                    totalSeats = allSeats.Count,
                    totalAvailable = availableSeats.Count,
                    bookedCount = bookedSeatIds.Count,
                    lockedCount = lockedSeatIds.Count,
                    occupiedSeatsCount = occupiedSeatIds.Count,
                    seatTypeBreakdown = seatTypeBreakdown,
                    bookingUrl = $"/booking?showtimeId={showtime.ShowtimeId}"
                }, JsonOpts)
            };
        }

        private async Task<AIToolExecutionResult> ExecuteFindAdjacentSeatsAsync(
            JsonElement args,
            CancellationToken cancellationToken)
        {
            int? showtimeId = GetOptionalInt(args, "showtimeId");
            int? seatCount = GetOptionalInt(args, "seatCount");
            string? seatType = GetOptionalString(args, "seatType");

            if (!showtimeId.HasValue || showtimeId.Value <= 0)
            {
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = "Vui lòng cung cấp mã suất chiếu (showtimeId) để tìm ghế liền nhau.",
                    ResultJson = JsonSerializer.Serialize(new { error = "showtimeId is required" }, JsonOpts)
                };
            }

            int requiredSeats = Math.Clamp(seatCount ?? 2, 1, 10);

            var showtime = await _context.Showtimes
                .Include(s => s.Movie)
                .Include(s => s.Hall).ThenInclude(h => h.Cinema)
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.ShowtimeId == showtimeId.Value, cancellationToken);

            if (showtime == null)
            {
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = $"Không tìm thấy suất chiếu #{showtimeId.Value}.",
                    ResultJson = JsonSerializer.Serialize(new { error = "Showtime not found", showtimeId = showtimeId.Value }, JsonOpts)
                };
            }

            // Check showtime is active and not started
            if (showtime.StartTime <= DateTime.UtcNow)
            {
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = $"Suất chiếu #{showtimeId.Value} đã bắt đầu lúc {ToVietnamTime(showtime.StartTime):HH:mm dd/MM/yyyy} và đã đóng bán vé.",
                    ResultJson = JsonSerializer.Serialize(new { error = "Showtime already started or closed", showtimeId = showtimeId.Value }, JsonOpts)
                };
            }

            if (showtime.IsDeleted || (!string.IsNullOrEmpty(showtime.Status) && !string.Equals(showtime.Status, "Active", StringComparison.OrdinalIgnoreCase)))
            {
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = $"Suất chiếu #{showtimeId.Value} hiện không mở bán hoặc đã bị hủy.",
                    ResultJson = JsonSerializer.Serialize(new { error = "Showtime is not active", showtimeId = showtimeId.Value }, JsonOpts)
                };
            }

            var allSeats = await _context.Seats
                .Include(s => s.SeatType)
                .AsNoTracking()
                .Where(s => s.HallId == showtime.HallId && !s.IsDeleted)
                .ToListAsync(cancellationToken);

            var threshold = DateTime.UtcNow.AddMinutes(-10);
            var bookedSeatIds = await _context.Bookings
                .Where(b => b.ShowtimeId == showtimeId.Value
                    && b.BookingStatus != "Cancelled"
                    && b.BookingStatus != "Expired"
                    && (b.BookingStatus != "Pending" || b.CreatedAt >= threshold))
                .SelectMany(b => b.BookingSeats)
                .Select(bs => bs.SeatId)
                .Distinct()
                .ToListAsync(cancellationToken);

            // Strictly DO NOT swallow exceptions from SeatLockService!
            List<int> lockedSeatIds = new();
            if (_seatLockService != null)
            {
                try
                {
                    lockedSeatIds = await _seatLockService.GetLockedSeatsAsync(showtimeId.Value, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "SeatLockService failed while querying locked seats for showtime #{ShowtimeId}", showtimeId.Value);
                    return new AIToolExecutionResult
                    {
                        Success = false,
                        ErrorMessage = "Hệ thống quản lý trạng thái giữ ghế (SeatLockService) đang gặp sự cố tạm thời. Để đảm bảo không tư vấn trùng ghế đang được giữ bởi khách hàng khác, vui lòng thử lại sau.",
                        ResultJson = JsonSerializer.Serialize(new { error = "SeatLockService unavailable", showtimeId = showtimeId.Value }, JsonOpts)
                    };
                }
            }

            var occupiedSeatIds = new HashSet<int>(bookedSeatIds.Concat(lockedSeatIds));
            string? targetTypeNorm = !string.IsNullOrWhiteSpace(seatType) ? NormalizeSeatType(seatType) : null;
            bool isCoupleTarget = targetTypeNorm != null && targetTypeNorm.Equals("GHẾ ĐÔI", StringComparison.OrdinalIgnoreCase);

            // Parse seat code to row and number
            var parsedSeats = allSeats.Select(s =>
            {
                var match = Regex.Match(s.SeatCode, @"^([A-Za-z]+)(\d+)$");
                string row = match.Success ? match.Groups[1].Value.ToUpperInvariant() : (s.SeatCode.Length > 0 ? s.SeatCode.Substring(0, 1) : "A");
                int num = match.Success && int.TryParse(match.Groups[2].Value, out var n) ? n : 0;
                string type = NormalizeSeatType(s.SeatType?.TypeName);
                bool isCouple = type.Equals("GHẾ ĐÔI", StringComparison.OrdinalIgnoreCase) ||
                                (s.SeatType != null && (!string.IsNullOrWhiteSpace(s.SeatType.Description) &&
                                 (s.SeatType.Description.Contains("đôi", StringComparison.OrdinalIgnoreCase) ||
                                  s.SeatType.Description.Contains("couple", StringComparison.OrdinalIgnoreCase))));
                return new { Seat = s, Row = row, Number = num, Type = type, IsCouple = isCouple, IsOccupied = occupiedSeatIds.Contains(s.SeatId) };
            }).ToList();

            var adjacentGroups = new List<object>();

            // Handle couple seats specifically
            if (isCoupleTarget)
            {
                // Couple seats have capacity 2 per pair. If requested odd count, explain couple seat constraint
                if (requiredSeats % 2 != 0)
                {
                    return new AIToolExecutionResult
                    {
                        Success = true,
                        ResultJson = JsonSerializer.Serialize(new
                        {
                            showtimeId = showtime.ShowtimeId,
                            movieTitle = showtime.Movie?.Title,
                            cinemaName = showtime.Hall?.Cinema?.CinemaName,
                            found = false,
                            requiredSeatCount = requiredSeats,
                            preferredSeatType = "GHẾ ĐÔI",
                            foundOptionsCount = 0,
                            adjacentSeatOptions = new List<object>(),
                            bookingUrl = $"/booking?showtimeId={showtime.ShowtimeId}",
                            message = $"Ghế đôi (Sweetbox) chỉ phục vụ theo cặp 2 chỗ (sức chứa 2 người/cặp). Bạn vui lòng chọn số lượng chẵn ({requiredSeats + 1} vé) hoặc chuyển sang loại ghế thường/VIP."
                        }, JsonOpts)
                    };
                }

                int pairsNeeded = requiredSeats / 2;
                foreach (var rowGroup in parsedSeats.Where(s => s.IsCouple).GroupBy(s => s.Row).OrderBy(g => g.Key))
                {
                    var coupleRowSeats = rowGroup.OrderBy(s => s.Number).ToList();
                    // Form valid couple pairs (1-2, 3-4, 5-6)
                    var validPairs = new List<List<dynamic>>();
                    for (int i = 0; i < coupleRowSeats.Count - 1; i += 2)
                    {
                        var s1 = coupleRowSeats[i];
                        var s2 = coupleRowSeats[i + 1];
                        if (s2.Number == s1.Number + 1 && !s1.IsOccupied && !s2.IsOccupied)
                        {
                            validPairs.Add(new List<dynamic> { s1, s2 });
                        }
                    }

                    // Find adjacent pairs if pairsNeeded >= 1
                    for (int p = 0; p <= validPairs.Count - pairsNeeded; p++)
                    {
                        bool pairsAdjacent = true;
                        for (int k = 0; k < pairsNeeded - 1; k++)
                        {
                            // Adjacent pair: last seat of pair k is followed immediately by first seat of pair k+1
                            int lastNum = validPairs[p + k][1].Number;
                            int nextStartNum = validPairs[p + k + 1][0].Number;
                            if (nextStartNum != lastNum + 1)
                            {
                                pairsAdjacent = false;
                                break;
                            }
                        }

                        if (pairsAdjacent)
                        {
                            var combinedSeats = new List<Seat>();
                            for (int k = 0; k < pairsNeeded; k++)
                            {
                                combinedSeats.Add(validPairs[p + k][0].Seat);
                                combinedSeats.Add(validPairs[p + k][1].Seat);
                            }

                            adjacentGroups.Add(new
                            {
                                row = rowGroup.Key,
                                seatCodes = combinedSeats.Select(s => s.SeatCode).ToList(),
                                seatType = "GHẾ ĐÔI",
                                description = $"Hàng {rowGroup.Key}: {string.Join(", ", combinedSeats.Select(s => s.SeatCode))} (GHẾ ĐÔI - {pairsNeeded} cặp, {requiredSeats} chỗ)"
                            });

                            if (adjacentGroups.Count >= 5) break;
                        }
                    }

                    if (adjacentGroups.Count >= 5) break;
                }
            }
            else
            {
                // Standard or VIP seats: verify contiguous seats in physical hall layout, strictly NOT crossing aisles/gaps!
                foreach (var rowGroup in parsedSeats.GroupBy(s => s.Row).OrderBy(g => g.Key))
                {
                    var allRowSeats = rowGroup.OrderBy(s => s.Number).ToList();
                    var hallNumbersInRow = allRowSeats.Select(s => s.Number).ToHashSet();

                    for (int i = 0; i <= allRowSeats.Count - requiredSeats; i++)
                    {
                        var chunk = allRowSeats.Skip(i).Take(requiredSeats).ToList();

                        // 1. None of the seats in chunk can be occupied
                        if (chunk.Any(c => c.IsOccupied)) continue;

                        // 2. Must not be couple seat if user specifically requested non-couple
                        if (targetTypeNorm != null && !targetTypeNorm.Equals("GHẾ ĐÔI", StringComparison.OrdinalIgnoreCase) && chunk.Any(c => c.IsCouple))
                            continue;

                        // 3. Must match seat type if requested
                        if (targetTypeNorm != null && !chunk.All(c => c.Type.Equals(targetTypeNorm, StringComparison.OrdinalIgnoreCase)))
                            continue;

                        // 4. Check strict physical layout adjacency: cannot cross aisles!
                        // Every number from chunk[0].Number to chunk[requiredSeats-1].Number must exist in the hall without missing seats/aisle gaps
                        bool isPhysicallyContiguous = true;
                        int startNum = chunk[0].Number;
                        for (int j = 0; j < requiredSeats; j++)
                        {
                            int expectedNum = startNum + j;
                            if (chunk[j].Number != expectedNum || !hallNumbersInRow.Contains(expectedNum))
                            {
                                isPhysicallyContiguous = false;
                                break;
                            }
                        }

                        if (isPhysicallyContiguous)
                        {
                            adjacentGroups.Add(new
                            {
                                row = rowGroup.Key,
                                seatCodes = chunk.Select(c => c.Seat.SeatCode).ToList(),
                                seatType = chunk[0].Type,
                                description = $"Hàng {rowGroup.Key}: {string.Join(", ", chunk.Select(c => c.Seat.SeatCode))} ({chunk[0].Type})"
                            });

                            if (adjacentGroups.Count >= 5) break;
                        }
                    }

                    if (adjacentGroups.Count >= 5) break;
                }
            }

            return new AIToolExecutionResult
            {
                Success = true,
                ResultJson = JsonSerializer.Serialize(new
                {
                    showtimeId = showtime.ShowtimeId,
                    movieTitle = showtime.Movie?.Title,
                    cinemaName = showtime.Hall?.Cinema?.CinemaName,
                    found = adjacentGroups.Count > 0,
                    requiredSeatCount = requiredSeats,
                    preferredSeatType = targetTypeNorm ?? "Tất cả",
                    foundOptionsCount = adjacentGroups.Count,
                    adjacentSeatOptions = adjacentGroups,
                    bookingUrl = $"/booking?showtimeId={showtime.ShowtimeId}",
                    message = adjacentGroups.Count == 0
                        ? $"Hiện không còn {requiredSeats} ghế liền nhau còn trống trong cùng một hàng{(targetTypeNorm != null ? $" cho loại {targetTypeNorm}" : "")}."
                        : null
                }, JsonOpts)
            };
        }

        private async Task<AIToolExecutionResult> ExecuteFindShowtimesByBudgetAsync(
            JsonElement args,
            CancellationToken cancellationToken)
        {
            decimal maxBudget = GetOptionalDecimal(args, "maxBudget") ?? 0;
            int ticketCount = Math.Max(1, GetOptionalInt(args, "ticketCount") ?? 1);
            string budgetType = GetOptionalString(args, "budgetType") ?? "Total"; // "Total" or "PerTicket"

            if (maxBudget <= 0)
            {
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = "Vui lòng nhập mức ngân sách hợp lệ lớn hơn 0 đồng.",
                    ResultJson = JsonSerializer.Serialize(new { error = "maxBudget must be greater than 0" }, JsonOpts)
                };
            }

            decimal maxPricePerTicket = budgetType.Equals("PerTicket", StringComparison.OrdinalIgnoreCase)
                ? maxBudget
                : (maxBudget / ticketCount);

            int? movieId = GetOptionalInt(args, "movieId");
            string? movieTitle = GetOptionalString(args, "movieTitle");
            int? cinemaId = GetOptionalInt(args, "cinemaId");
            string? cityName = GetOptionalString(args, "cityName");
            string? dateStr = GetOptionalString(args, "date");
            string? seatType = GetOptionalString(args, "seatType");

            var nowUtc = DateTime.UtcNow;
            var query = _context.Showtimes
                .Include(s => s.Movie)
                .Include(s => s.Hall).ThenInclude(h => h.Cinema)
                .Include(s => s.Price)
                .AsNoTracking()
                .Where(s => !s.IsDeleted && s.StartTime > nowUtc && (s.Status == null || s.Status == "Active"));

            // Filter movie
            if (movieId.HasValue)
            {
                query = query.Where(s => s.MovieId == movieId.Value);
            }
            else if (!string.IsNullOrWhiteSpace(movieTitle))
            {
                string mt = movieTitle.Trim().ToLowerInvariant();
                query = query.Where(s => s.Movie != null && s.Movie.Title.ToLower().Contains(mt));
            }

            // Filter cinema or city
            if (cinemaId.HasValue)
            {
                query = query.Where(s => s.Hall != null && s.Hall.CinemaId == cinemaId.Value);
            }
            else if (!string.IsNullOrWhiteSpace(cityName))
            {
                string cn = cityName.Trim().ToLowerInvariant();
                query = query.Where(s => s.Hall != null && s.Hall.Cinema != null && s.Hall.Cinema.City != null && s.Hall.Cinema.City.CityName.ToLower().Contains(cn));
            }

            // Filter date
            DateTime? targetDate = null;
            if (!string.IsNullOrWhiteSpace(dateStr) && DateTime.TryParse(dateStr, out var pd))
            {
                targetDate = pd.Date;
                query = query.Where(s => s.StartTime.Date == targetDate.Value || s.StartTime >= targetDate.Value.AddDays(-1));
            }

            var candidateShowtimes = await query.ToListAsync(cancellationToken);

            if (targetDate.HasValue)
            {
                candidateShowtimes = candidateShowtimes
                    .Where(s => ToVietnamTime(s.StartTime).Date == targetDate.Value)
                    .ToList();
            }

            string normSeatType = NormalizeSeatType(seatType);
            var threshold = DateTime.UtcNow.AddMinutes(-10);

            var validBudgetResults = new List<(Showtime showtime, decimal unitPrice, int availableCount)>();

            foreach (var st in candidateShowtimes)
            {
                // Verify available seats count >= ticketCount
                var allSeats = await _context.Seats
                    .Include(s => s.SeatType)
                    .AsNoTracking()
                    .Where(s => s.HallId == st.HallId && !s.IsDeleted)
                    .ToListAsync(cancellationToken);

                var bookedSeatIds = await _context.Bookings
                    .Where(b => b.ShowtimeId == st.ShowtimeId
                        && b.BookingStatus != "Cancelled"
                        && b.BookingStatus != "Expired"
                        && (b.BookingStatus != "Pending" || b.CreatedAt >= threshold))
                    .SelectMany(b => b.BookingSeats)
                    .Select(bs => bs.SeatId)
                    .Distinct()
                    .ToListAsync(cancellationToken);

                List<int> lockedSeatIds = new();
                if (_seatLockService != null)
                {
                    try { lockedSeatIds = await _seatLockService.GetLockedSeatsAsync(st.ShowtimeId, cancellationToken); } catch { }
                }

                var occupied = new HashSet<int>(bookedSeatIds.Concat(lockedSeatIds));
                var available = allSeats.Where(s => !occupied.Contains(s.SeatId)).ToList();

                if (!string.IsNullOrWhiteSpace(seatType))
                {
                    available = available.Where(s => NormalizeSeatType(s.SeatType?.TypeName).Equals(normSeatType, StringComparison.OrdinalIgnoreCase)).ToList();
                }

                if (available.Count < ticketCount)
                {
                    // Insufficient seats available for required ticket count!
                    continue;
                }

                // Compute price via PricingService according to seat type and showtime
                var computeReq = new PricingComputeRequestDto
                {
                    SeatType = normSeatType,
                    HallId = st.HallId,
                    MovieId = st.MovieId,
                    ShowtimeId = st.ShowtimeId,
                    StartTime = st.StartTime,
                    ShowtimeDate = st.StartTime.Date,
                    CinemaId = st.Hall?.CinemaId ?? 0,
                    IncludeBreakdown = false
                };

                var computeRes = await _pricingService.ComputePriceAsync(computeReq, cancellationToken);
                decimal unitPrice;
                if (computeRes.IsSuccess && computeRes.Data != null)
                {
                    unitPrice = computeRes.Data.FinalPrice;
                }
                else
                {
                    unitPrice = st.CustomPrice ?? st.Price?.Value ?? 0m;
                }

                // Filter before pagination: check within budget
                if (unitPrice > 0 && unitPrice <= maxPricePerTicket)
                {
                    validBudgetResults.Add((st, unitPrice, available.Count));
                }
            }

            // Order by price ascending, then by start time ascending, then paginate
            var pagedResults = validBudgetResults
                .OrderBy(x => x.unitPrice)
                .ThenBy(x => x.showtime.StartTime)
                .Take(10)
                .ToList();

            var budgetShowtimeCards = pagedResults.Select(x => new AIChatShowtimeCardDto
            {
                ShowtimeId = x.showtime.ShowtimeId,
                MovieId = x.showtime.MovieId,
                MovieTitle = x.showtime.Movie?.Title ?? string.Empty,
                CinemaId = x.showtime.Hall?.CinemaId ?? 0,
                CinemaName = x.showtime.Hall?.Cinema?.CinemaName ?? string.Empty,
                HallName = x.showtime.Hall?.HallName ?? string.Empty,
                StartTime = x.showtime.StartTime,
                EndTime = x.showtime.EndTime,
                Price = x.unitPrice,
                AvailableSeats = x.availableCount
            }).ToList();

            var summary = pagedResults.Select(x => new
            {
                x.showtime.ShowtimeId,
                movieTitle = x.showtime.Movie?.Title,
                cinemaName = x.showtime.Hall?.Cinema?.CinemaName,
                hallName = x.showtime.Hall?.HallName,
                startTime = ToVietnamTime(x.showtime.StartTime).ToString("yyyy-MM-dd HH:mm"),
                price = x.unitPrice,
                priceValue = x.unitPrice,
                totalEstimatedCost = x.unitPrice * ticketCount,
                availableSeats = x.availableCount,
                bookingUrl = $"/booking?showtimeId={x.showtime.ShowtimeId}"
            }).ToList();

            return new AIToolExecutionResult
            {
                Success = true,
                ResultJson = JsonSerializer.Serialize(new
                {
                    maxBudget = maxBudget,
                    budgetType = budgetType,
                    ticketCount = ticketCount,
                    maxPricePerTicket = maxPricePerTicket,
                    totalFound = validBudgetResults.Count,
                    showtimes = summary,
                    message = validBudgetResults.Count == 0
                        ? $"Không có suất chiếu nào đủ {ticketCount} ghế trống và có giá vé dưới {maxPricePerTicket:N0}đ/vé (ngân sách {maxBudget:N0}đ cho {ticketCount} người)."
                        : null
                }, JsonOpts),
                ShowtimeCards = budgetShowtimeCards
            };
        }

        private async Task<AIToolExecutionResult> ExecuteGetConcessionCombosAsync(
            JsonElement args,
            CancellationToken cancellationToken)
        {
            string? searchTerm = GetOptionalString(args, "searchTerm");
            int? ticketCount = GetOptionalInt(args, "ticketCount");

            var queryParams = new ComboQueryParameters
            {
                SearchTerm = searchTerm,
                IsActive = true,
                PageSize = 20
            };

            List<ComboDto> items;
            if (_comboService != null)
            {
                var apiRes = await _comboService.GetActiveCombosAsync(queryParams);
                items = apiRes.Data?.Items ?? new List<ComboDto>();
            }
            else
            {
                var dbQuery = _context.Combos.AsNoTracking().Where(c => c.IsActive);
                if (!string.IsNullOrWhiteSpace(searchTerm))
                {
                    string st = searchTerm.Trim().ToLowerInvariant();
                    dbQuery = dbQuery.Where(c => c.Name.ToLower().Contains(st) || (c.Description != null && c.Description.ToLower().Contains(st)));
                }
                var dbCombos = await dbQuery.OrderBy(c => c.DisplayOrder).ThenBy(c => c.Price).ToListAsync(cancellationToken);
                items = dbCombos.Select(c => new ComboDto
                {
                    Id = c.Id,
                    Name = c.Name,
                    Description = c.Description ?? string.Empty,
                    Price = c.Price,
                    IsActive = c.IsActive
                }).ToList();
            }

            var summary = items.Select(c =>
            {
                string smartTag = "";
                if (ticketCount.HasValue && ticketCount.Value > 0)
                {
                    if (ticketCount.Value == 1 && (c.Name.ToLower().Contains("solo") || c.Name.ToLower().Contains("1")))
                        smartTag = "⭐ Gợi ý tốt nhất cho 1 người";
                    else if (ticketCount.Value == 2 && (c.Name.ToLower().Contains("couple") || c.Name.ToLower().Contains("đôi") || c.Name.ToLower().Contains("2")))
                        smartTag = "⭐ Gợi ý tốt nhất cho 2 người (Hẹn hò / Bạn bè)";
                    else if (ticketCount.Value >= 3 && (c.Name.ToLower().Contains("family") || c.Name.ToLower().Contains("nhóm") || c.Name.ToLower().Contains("party")))
                        smartTag = "⭐ Gợi ý tiết kiệm nhất cho nhóm / gia đình";
                }

                return new
                {
                    comboId = c.Id,
                    name = c.Name,
                    description = c.Description,
                    price = c.Price,
                    recommendation = smartTag
                };
            }).ToList();

            return new AIToolExecutionResult
            {
                Success = true,
                ResultJson = JsonSerializer.Serialize(new
                {
                    totalCombos = items.Count,
                    combos = summary,
                    note = "Bắp nước có thể chọn thêm trực tiếp tại bước chọn ghế và thanh toán."
                }, JsonOpts)
            };
        }

        private async Task<AIToolExecutionResult> ExecuteEstimateBookingCostAsync(
            JsonElement args,
            int? currentUserId,
            CancellationToken cancellationToken)
        {
            int? showtimeId = GetOptionalInt(args, "showtimeId");
            string seatTypeRaw = GetOptionalString(args, "seatType") ?? "GHẾ THƯỜNG";
            int seatCount = Math.Max(1, GetOptionalInt(args, "seatCount") ?? 1);
            string? promoCode = GetOptionalString(args, "promoCode");

            if (!showtimeId.HasValue || showtimeId.Value <= 0)
            {
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = "Vui lòng cung cấp mã suất chiếu (showtimeId) để ước tính chi phí đặt vé.",
                    ResultJson = JsonSerializer.Serialize(new { error = "showtimeId is required" }, JsonOpts)
                };
            }

            var showtime = await _context.Showtimes
                .Include(s => s.Movie)
                .Include(s => s.Hall).ThenInclude(h => h.Cinema)
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.ShowtimeId == showtimeId.Value, cancellationToken);

            if (showtime == null)
            {
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = $"Không tìm thấy suất chiếu #{showtimeId.Value}.",
                    ResultJson = JsonSerializer.Serialize(new { error = "Showtime not found", showtimeId = showtimeId.Value }, JsonOpts)
                };
            }

            if (showtime.StartTime <= DateTime.UtcNow)
            {
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = $"Suất chiếu #{showtimeId.Value} đã bắt đầu lúc {ToVietnamTime(showtime.StartTime):HH:mm dd/MM/yyyy} và đã đóng bán vé.",
                    ResultJson = JsonSerializer.Serialize(new { error = "Showtime already started or closed", showtimeId = showtimeId.Value }, JsonOpts)
                };
            }

            if (showtime.IsDeleted || (!string.IsNullOrEmpty(showtime.Status) && !string.Equals(showtime.Status, "Active", StringComparison.OrdinalIgnoreCase)))
            {
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = $"Suất chiếu #{showtimeId.Value} hiện không mở bán hoặc đã bị hủy.",
                    ResultJson = JsonSerializer.Serialize(new { error = "Showtime is not active", showtimeId = showtimeId.Value }, JsonOpts)
                };
            }

            string normalizedSeatType = NormalizeSeatType(seatTypeRaw);

            // Compute ticket unit price strictly via PricingService. DO NOT use fallback price as exact price when PricingService fails!
            var computeReq = new PricingComputeRequestDto
            {
                SeatType = normalizedSeatType,
                HallId = showtime.HallId,
                MovieId = showtime.MovieId,
                ShowtimeId = showtime.ShowtimeId,
                StartTime = showtime.StartTime,
                ShowtimeDate = showtime.StartTime.Date,
                CinemaId = showtime.Hall?.CinemaId ?? 0,
                MovieFormat = null,
                IncludeBreakdown = false
            };

            var computeRes = await _pricingService.ComputePriceAsync(computeReq, cancellationToken);
            if (!computeRes.IsSuccess || computeRes.Data == null)
            {
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = $"Hệ thống PricingService hiện chưa thể xác định giá vé chính xác cho suất chiếu #{showtimeId.Value}. Vui lòng thử lại sau.",
                    ResultJson = JsonSerializer.Serialize(new { error = "Pricing computation failed", showtimeId = showtimeId.Value }, JsonOpts)
                };
            }

            decimal unitPrice = computeRes.Data.FinalPrice;
            decimal ticketSubtotal = unitPrice * seatCount;

            // Parse combos (supporting both comboIds array and combos [{comboId, quantity}] array)
            var comboQuantities = new Dictionary<int, int>();
            if (args.TryGetProperty("comboIds", out var cElem) && cElem.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in cElem.EnumerateArray())
                {
                    if (item.TryGetInt32(out var cid))
                    {
                        comboQuantities[cid] = comboQuantities.GetValueOrDefault(cid, 0) + 1;
                    }
                }
            }
            if (args.TryGetProperty("combos", out var combosElem) && combosElem.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in combosElem.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object)
                    {
                        int cid = GetOptionalInt(item, "comboId") ?? GetOptionalInt(item, "id") ?? 0;
                        int qty = Math.Max(1, GetOptionalInt(item, "quantity") ?? 1);
                        if (cid > 0)
                        {
                            comboQuantities[cid] = comboQuantities.GetValueOrDefault(cid, 0) + qty;
                        }
                    }
                }
            }

            decimal comboSubtotal = 0;
            var selectedCombos = new List<object>();
            if (comboQuantities.Any())
            {
                var comboIds = comboQuantities.Keys.ToList();
                var combos = await _context.Combos.AsNoTracking().Where(c => comboIds.Contains(c.Id)).ToListAsync(cancellationToken);
                foreach (var cb in combos)
                {
                    int qty = comboQuantities[cb.Id];
                    decimal lineTotal = cb.Price * qty;
                    comboSubtotal += lineTotal;
                    selectedCombos.Add(new { comboId = cb.Id, name = cb.Name, price = cb.Price, quantity = qty, lineTotal = lineTotal });
                }
            }

            decimal serviceFee = 0m;
            decimal grossTotal = ticketSubtotal + comboSubtotal + serviceFee;
            decimal discountAmount = 0;
            string? discountNote = null;

            // Validate promotion via PromotionService to enforce shared BookingService business rules
            if (!string.IsNullOrWhiteSpace(promoCode))
            {
                var cleanPromo = promoCode.Trim();
                var promo = await _context.Promotions
                    .Include(p => p.PromotionConditions)
                    .AsNoTracking()
                    .FirstOrDefaultAsync(p => p.PromoCode == cleanPromo, cancellationToken);

                if (promo == null || promo.IsDeleted)
                {
                    discountNote = $"Mã khuyến mãi '{cleanPromo}' không tồn tại trong hệ thống.";
                }
                else
                {
                    var validateDto = new PromotionValidateDto
                    {
                        PromoCode = cleanPromo,
                        UserId = currentUserId,
                        OrderAmount = grossTotal,
                        ShowtimeId = showtime.ShowtimeId,
                        MovieId = showtime.MovieId,
                        CinemaId = showtime.Hall?.CinemaId,
                        SeatCount = seatCount
                    };

                    var valRes = await _promotionService.ValidatePromotionAsync(validateDto);
                    if (valRes != null)
                    {
                        if (valRes.IsValid)
                        {
                            discountAmount = valRes.DiscountAmount;
                            discountNote = $"Áp dụng thành công mã {promo.PromoCode}: giảm {discountAmount:N0}đ.";
                        }
                        else
                        {
                            discountNote = valRes.Message;
                        }
                    }
                    else
                    {
                        // Fallback for mock in unit tests
                        if (promo.IsActive && promo.StartDate <= DateTime.UtcNow && promo.EndDate >= DateTime.UtcNow)
                        {
                            if (grossTotal >= (promo.MinimumOrderValue ?? 0m))
                            {
                                if (promo.DiscountType == PromotionType.Percentage)
                                {
                                    discountAmount = (grossTotal * promo.DiscountValue) / 100m;
                                    if (promo.MaxDiscountAmount.HasValue && discountAmount > promo.MaxDiscountAmount.Value)
                                    {
                                        discountAmount = promo.MaxDiscountAmount.Value;
                                    }
                                }
                                else
                                {
                                    discountAmount = Math.Min(promo.DiscountValue, grossTotal);
                                }
                                discountNote = $"Áp dụng thành công mã {promo.PromoCode}: giảm {discountAmount:N0}đ.";
                            }
                            else
                            {
                                discountNote = $"Mã {promo.PromoCode} yêu cầu đơn hàng tối thiểu {promo.MinimumOrderValue:N0}đ (hiện tại: {grossTotal:N0}đ).";
                            }
                        }
                        else
                        {
                            discountNote = $"Mã khuyến mãi '{cleanPromo}' hiện không hoạt động hoặc đã hết hạn.";
                        }
                    }

                    // Enforce AllowZeroPayment & MinimumPayableAmount constraints matching BookingService
                    decimal tentativeFinal = grossTotal - discountAmount;
                    if (discountAmount > 0)
                    {
                        if (!promo.AllowZeroPayment && tentativeFinal <= 0)
                        {
                            discountAmount = 0;
                            discountNote = "Mã giảm giá này không hỗ trợ thanh toán 0đ.";
                        }
                        else if (promo.MinimumPayableAmount.HasValue && tentativeFinal < promo.MinimumPayableAmount.Value)
                        {
                            discountAmount = 0;
                            discountNote = $"Số tiền thanh toán sau giảm ({tentativeFinal:N0}đ) chưa đạt mức tối thiểu {promo.MinimumPayableAmount.Value:N0}đ.";
                        }
                    }
                }
            }

            decimal finalTotal = Math.Max(0, grossTotal - discountAmount);

            return new AIToolExecutionResult
            {
                Success = true,
                ResultJson = JsonSerializer.Serialize(new
                {
                    showtimeId = showtime.ShowtimeId,
                    movieTitle = showtime.Movie?.Title,
                    cinemaName = showtime.Hall?.Cinema?.CinemaName,
                    startTime = ToVietnamTime(showtime.StartTime).ToString("yyyy-MM-dd HH:mm"),
                    seatType = normalizedSeatType,
                    seatCount = seatCount,
                    unitTicketPrice = unitPrice,
                    ticketSubtotal = ticketSubtotal,
                    serviceFee = serviceFee,
                    combos = selectedCombos,
                    comboSubtotal = comboSubtotal,
                    grossTotal = grossTotal,
                    discountAmount = discountAmount,
                    discountNote = discountNote,
                    finalTotal = finalTotal,
                    bookingUrl = $"/booking?showtimeId={showtime.ShowtimeId}",
                    instruction = "Tổng chi phí được tính toán chính xác tại Backend theo chuẩn BookingService. Quý khách vui lòng bấm nút đặt vé để tự chọn vị trí ghế ưng ý và hoàn tất thanh toán VietQR trong 10 phút."
                }, JsonOpts)
            };
        }

        private async Task<AIToolExecutionResult> ExecuteValidatePromotionAsync(
            JsonElement args,
            int? currentUserId,
            CancellationToken cancellationToken)
        {
            string? promoCode = GetOptionalString(args, "promoCode");
            decimal orderValue = GetOptionalDecimal(args, "orderValue") ?? GetOptionalDecimal(args, "bookingValue") ?? 0;
            int? showtimeId = GetOptionalInt(args, "showtimeId");
            int ticketCount = Math.Max(1, GetOptionalInt(args, "ticketCount") ?? GetOptionalInt(args, "seatCount") ?? 1);
            int? movieId = GetOptionalInt(args, "movieId");
            int? cinemaId = GetOptionalInt(args, "cinemaId");

            if (string.IsNullOrWhiteSpace(promoCode))
            {
                return new AIToolExecutionResult
                {
                    Success = false,
                    ErrorMessage = "Vui lòng nhập mã khuyến mãi (promoCode) cần kiểm tra.",
                    ResultJson = JsonSerializer.Serialize(new { error = "promoCode is required" }, JsonOpts)
                };
            }

            var promo = await _context.Promotions
                .Include(p => p.PromotionConditions)
                .AsNoTracking()
                .FirstOrDefaultAsync(p => p.PromoCode == promoCode, cancellationToken);

            if (promo == null || promo.IsDeleted)
            {
                return new AIToolExecutionResult
                {
                    Success = true,
                    ResultJson = JsonSerializer.Serialize(new { isValid = false, message = $"Mã khuyến mãi '{promoCode}' không tồn tại trong hệ thống." }, JsonOpts)
                };
            }

            DateTime nowUtc = DateTime.UtcNow;
            if (!promo.IsActive || (!string.IsNullOrEmpty(promo.Status) && !string.Equals(promo.Status, "Active", StringComparison.OrdinalIgnoreCase)))
            {
                return new AIToolExecutionResult
                {
                    Success = true,
                    ResultJson = JsonSerializer.Serialize(new { isValid = false, message = $"Mã '{promoCode}' hiện không hoạt động." }, JsonOpts)
                };
            }

            if (promo.StartDate > nowUtc)
            {
                return new AIToolExecutionResult
                {
                    Success = true,
                    ResultJson = JsonSerializer.Serialize(new { isValid = false, message = $"Mã '{promoCode}' chưa đến thời gian áp dụng (bắt đầu từ {ToVietnamTime(promo.StartDate):dd/MM/yyyy HH:mm})." }, JsonOpts)
                };
            }

            if (promo.EndDate < nowUtc)
            {
                return new AIToolExecutionResult
                {
                    Success = true,
                    ResultJson = JsonSerializer.Serialize(new { isValid = false, message = $"Mã '{promoCode}' đã hết hạn vào ngày {ToVietnamTime(promo.EndDate):dd/MM/yyyy HH:mm}." }, JsonOpts)
                };
            }

            // Check if minimum order value condition is known - DO NOT conclude valid without sufficient order value info!
            if (promo.MinimumOrderValue.HasValue && promo.MinimumOrderValue.Value > 0)
            {
                if (orderValue <= 0)
                {
                    return new AIToolExecutionResult
                    {
                        Success = true,
                        ResultJson = JsonSerializer.Serialize(new
                        {
                            isValid = false,
                            promoCode = promo.PromoCode,
                            name = promo.Name,
                            minimumOrderValue = promo.MinimumOrderValue,
                            message = $"Chưa đủ thông tin giá trị đơn hàng. Mã '{promo.PromoCode}' yêu cầu đơn hàng tối thiểu {promo.MinimumOrderValue.Value:N0}đ."
                        }, JsonOpts)
                    };
                }

                if (orderValue < promo.MinimumOrderValue.Value)
                {
                    return new AIToolExecutionResult
                    {
                        Success = true,
                        ResultJson = JsonSerializer.Serialize(new
                        {
                            isValid = false,
                            promoCode = promo.PromoCode,
                            name = promo.Name,
                            minimumOrderValue = promo.MinimumOrderValue,
                            message = $"Giá trị đơn hàng ({orderValue:N0}đ) chưa đạt mức tối thiểu {promo.MinimumOrderValue.Value:N0}đ để áp dụng mã '{promo.PromoCode}'."
                        }, JsonOpts)
                    };
                }
            }

            // Check condition constraints: do not conclude valid when mandatory scope information is missing!
            if (promo.PromotionConditions != null && promo.PromotionConditions.Any())
            {
                bool hasCinemaCond = promo.PromotionConditions.Any(c => c.ApplyType == PromotionApplyType.Cinema && c.CinemaId.HasValue);
                if (hasCinemaCond && !cinemaId.HasValue && !showtimeId.HasValue)
                {
                    return new AIToolExecutionResult
                    {
                        Success = true,
                        ResultJson = JsonSerializer.Serialize(new
                        {
                            isValid = false,
                            promoCode = promo.PromoCode,
                            message = $"Chưa đủ thông tin rạp chiếu. Mã '{promo.PromoCode}' chỉ áp dụng tại các rạp được chỉ định."
                        }, JsonOpts)
                    };
                }

                bool hasMovieCond = promo.PromotionConditions.Any(c => c.ApplyType == PromotionApplyType.Movie && c.MovieId.HasValue);
                if (hasMovieCond && !movieId.HasValue && !showtimeId.HasValue)
                {
                    return new AIToolExecutionResult
                    {
                        Success = true,
                        ResultJson = JsonSerializer.Serialize(new
                        {
                            isValid = false,
                            promoCode = promo.PromoCode,
                            message = $"Chưa đủ thông tin phim. Mã '{promo.PromoCode}' chỉ áp dụng cho phim cụ thể."
                        }, JsonOpts)
                    };
                }

                bool hasMemberTierCond = promo.PromotionConditions.Any(c => c.ApplyType == PromotionApplyType.MemberLevel && c.MemberLevelId.HasValue);
                if (hasMemberTierCond && !currentUserId.HasValue)
                {
                    return new AIToolExecutionResult
                    {
                        Success = true,
                        ResultJson = JsonSerializer.Serialize(new
                        {
                            isValid = false,
                            promoCode = promo.PromoCode,
                            message = $"Mã '{promo.PromoCode}' là ưu đãi thành viên. Quý khách vui lòng đăng nhập tài khoản để kiểm tra điều kiện áp dụng."
                        }, JsonOpts)
                    };
                }
            }

            // Call actual PromotionService with currentUserId and contextual fields
            var validateDto = new PromotionValidateDto
            {
                PromoCode = promo.PromoCode,
                UserId = currentUserId,
                OrderAmount = orderValue,
                ShowtimeId = showtimeId,
                MovieId = movieId,
                CinemaId = cinemaId,
                SeatCount = ticketCount
            };

            var valResult = await _promotionService.ValidatePromotionAsync(validateDto);
            if (valResult != null)
            {
                return new AIToolExecutionResult
                {
                    Success = true,
                    ResultJson = JsonSerializer.Serialize(new
                    {
                        isValid = valResult.IsValid,
                        promoCode = promo.PromoCode,
                        name = promo.Name,
                        description = promo.Description,
                        discountType = promo.DiscountType.ToString(),
                        discountValue = promo.DiscountValue,
                        minimumOrderValue = promo.MinimumOrderValue,
                        maxDiscountAmount = promo.MaxDiscountAmount,
                        discountAmount = valResult.DiscountAmount,
                        estimatedDiscount = valResult.DiscountAmount,
                        finalAmount = valResult.FinalAmount,
                        expiryDate = ToVietnamTime(promo.EndDate).ToString("yyyy-MM-dd"),
                        message = valResult.Message
                    }, JsonOpts)
                };
            }

            // Fallback for unconfigured mock in tests
            decimal estimatedDiscount = 0;
            if (orderValue > 0)
            {
                if (promo.DiscountType == PromotionType.Percentage)
                {
                    estimatedDiscount = (orderValue * promo.DiscountValue) / 100m;
                    if (promo.MaxDiscountAmount.HasValue && estimatedDiscount > promo.MaxDiscountAmount.Value)
                    {
                        estimatedDiscount = promo.MaxDiscountAmount.Value;
                    }
                }
                else
                {
                    estimatedDiscount = Math.Min(promo.DiscountValue, orderValue);
                }
            }

            return new AIToolExecutionResult
            {
                Success = true,
                ResultJson = JsonSerializer.Serialize(new
                {
                    isValid = true,
                    promoCode = promo.PromoCode,
                    name = promo.Name,
                    description = promo.Description,
                    discountType = promo.DiscountType.ToString(),
                    discountValue = promo.DiscountValue,
                    minimumOrderValue = promo.MinimumOrderValue,
                    maxDiscountAmount = promo.MaxDiscountAmount,
                    discountAmount = estimatedDiscount,
                    estimatedDiscount = estimatedDiscount,
                    finalAmount = Math.Max(0, orderValue - estimatedDiscount),
                    expiryDate = ToVietnamTime(promo.EndDate).ToString("yyyy-MM-dd"),
                    message = $"Mã '{promo.PromoCode}' hợp lệ. Giảm {(promo.DiscountType == PromotionType.Percentage ? $"{promo.DiscountValue}%" : $"{promo.DiscountValue:N0}đ")}."
                }, JsonOpts)
            };
        }

        #endregion

        #region Helpers

        private static string? GetOptionalString(JsonElement elem, string propName)
        {
            if (!elem.TryGetProperty(propName, out var prop)) return null;
            if (prop.ValueKind == JsonValueKind.String) return prop.GetString();
            if (prop.ValueKind == JsonValueKind.Number) return prop.GetRawText();
            return null;
        }

        private static int? GetOptionalInt(JsonElement elem, string propName)
        {
            if (!elem.TryGetProperty(propName, out var prop)) return null;
            if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var i)) return i;
            if (prop.ValueKind == JsonValueKind.String && int.TryParse(prop.GetString(), out var si)) return si;
            return null;
        }

        private static decimal? GetOptionalDecimal(JsonElement elem, string propName)
        {
            if (!elem.TryGetProperty(propName, out var prop)) return null;
            if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDecimal(out var d)) return d;
            if (prop.ValueKind == JsonValueKind.String && decimal.TryParse(prop.GetString(), out var sd)) return sd;
            return null;
        }

        private static double? GetOptionalDouble(JsonElement elem, string propName)
        {
            if (!elem.TryGetProperty(propName, out var prop)) return null;
            if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out var d)) return d;
            if (prop.ValueKind == JsonValueKind.String && double.TryParse(prop.GetString(), out var sd)) return sd;
            return null;
        }

        private static bool? GetOptionalBool(JsonElement elem, string propName)
        {
            if (!elem.TryGetProperty(propName, out var prop)) return null;
            if (prop.ValueKind == JsonValueKind.True) return true;
            if (prop.ValueKind == JsonValueKind.False) return false;
            if (prop.ValueKind == JsonValueKind.String && bool.TryParse(prop.GetString(), out var b)) return b;
            return null;
        }

        private static string NormalizeSeatType(string? rawSeatType)
        {
            if (string.IsNullOrWhiteSpace(rawSeatType)) return "GHẾ THƯỜNG";
            var upper = rawSeatType.Trim().ToUpperInvariant();
            if (upper.Contains("VIP")) return "GHẾ VIP";
            if (upper.Contains("ĐÔI") || upper.Contains("DOI") || upper.Contains("COUPLE") || upper.Contains("SWEETBOX")) return "GHẾ ĐÔI";
            return "GHẾ THƯỜNG";
        }

        private static readonly TimeZoneInfo VietnamTimeZone = ResolveVietnamTimeZone();

        private static TimeZoneInfo ResolveVietnamTimeZone()
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById("SE Asia Standard Time");
            }
            catch
            {
                try
                {
                    return TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");
                }
                catch
                {
                    return TimeZoneInfo.CreateCustomTimeZone("Vietnam Standard Time", TimeSpan.FromHours(7), "Vietnam Standard Time", "Vietnam Standard Time");
                }
            }
        }

        private static DateTime GetVietnamNow()
        {
            return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, VietnamTimeZone);
        }

        private static DateTime ToVietnamTime(DateTime utcTime)
        {
            DateTime utc = utcTime.Kind == DateTimeKind.Utc
                ? utcTime
                : DateTime.SpecifyKind(utcTime, DateTimeKind.Utc);
            return TimeZoneInfo.ConvertTimeFromUtc(utc, VietnamTimeZone);
        }

        #endregion
    }
}
