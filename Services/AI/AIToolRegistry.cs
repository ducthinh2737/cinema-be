using System.Collections.Generic;
using System.Linq;

namespace CinemaBooking.API.Services.AI
{
    public static class AIToolRegistry
    {
        private static readonly string[] RegisteredToolNames = new[]
        {
            "search_movies",
            "search_cinemas",
            "search_showtimes",
            "get_ticket_price",
            "get_available_promotions",
            "get_my_bookings",
            "get_my_booking_detail",
            "get_payment_status",
            "search_cinema_policy",
            "get_movie_details",
            "recommend_movies",
            "compare_movies",
            "get_popular_movies",
            "get_available_seats",
            "find_adjacent_seats",
            "find_showtimes_by_budget",
            "get_concession_combos",
            "estimate_booking_cost",
            "validate_promotion"
        };

        public static IReadOnlyCollection<string> GetToolNames() => RegisteredToolNames;

        public static List<AIToolDefinition> GetAllTools()
        {
            return new List<AIToolDefinition>
            {
                new AIToolDefinition
                {
                    Type = "function",
                    Function = new AIFunctionDefinition
                    {
                        Name = "search_movies",
                        Description = "Tìm kiếm danh sách phim đang chiếu hoặc sắp chiếu theo từ khóa, thể loại hoặc trạng thái.",
                        Parameters = new
                        {
                            type = "object",
                            properties = new
                            {
                                searchTerm = new { type = "string", description = "Tên phim hoặc từ khóa tìm kiếm (ví dụ: 'Mai', 'Dune', 'Avengers')" },
                                status = new { type = "string", description = "Trạng thái phim: 'NowShowing' (đang chiếu) hoặc 'ComingSoon' (sắp chiếu). Giữ nguyên bộ lọc trạng thái được yêu cầu." },
                                genre = new { type = "string", description = "Tên thể loại phim (ví dụ: 'Kinh dị', 'Hành động', 'Hoạt hình', 'Hài kịch', 'Khoa học viễn tưởng', 'Tâm lý, Tình cảm')." },
                                genreId = new { type = "integer", description = "Mã ID thể loại phim nếu có." }
                            },
                            required = new string[] { }
                        }
                    }
                },
                new AIToolDefinition
                {
                    Type = "function",
                    Function = new AIFunctionDefinition
                    {
                        Name = "search_cinemas",
                        Description = "Tìm kiếm danh sách cụm rạp chiếu phim trong hệ thống theo tên rạp, khu vực hoặc thành phố.",
                        Parameters = new
                        {
                            type = "object",
                            properties = new
                            {
                                searchTerm = new { type = "string", description = "Tên rạp hoặc quận/huyện (ví dụ: 'Vincom', 'Thủ Đức', 'Hà Nội')" },
                                cityId = new { type = "integer", description = "Mã ID thành phố nếu có." },
                                cityName = new { type = "string", description = "Tên thành phố (ví dụ: 'Hà Nội', 'Hồ Chí Minh', 'TP.HCM', 'Đà Nẵng')." }
                            },
                            required = new string[] { }
                        }
                    }
                },
                new AIToolDefinition
                {
                    Type = "function",
                    Function = new AIFunctionDefinition
                    {
                        Name = "search_showtimes",
                        Description = "Tìm kiếm lịch chiếu / suất chiếu phim hợp lệ (chưa bắt đầu và còn đặt được) theo phim, rạp, thành phố, ngày xem và khoảng thời gian.",
                        Parameters = new
                        {
                            type = "object",
                            properties = new
                            {
                                movieId = new { type = "integer", description = "Mã ID phim (lấy từ search_movies hoặc ngữ cảnh trước)" },
                                movieTitle = new { type = "string", description = "Tên bộ phim nếu chưa có movieId (ví dụ: 'Mai', 'Dune')" },
                                cinemaId = new { type = "integer", description = "Mã ID rạp chiếu (lấy từ search_cinemas hoặc ngữ cảnh trước)" },
                                cinemaName = new { type = "string", description = "Tên rạp chiếu nếu chưa có cinemaId (ví dụ: 'Landmark', 'Thủ Đức')" },
                                cityId = new { type = "integer", description = "Mã ID thành phố nếu có" },
                                cityName = new { type = "string", description = "Tên thành phố (ví dụ: 'Hà Nội', 'Hồ Chí Minh', 'TP.HCM', 'Đà Nẵng'). Nếu khách chỉ chọn thành phố, hệ thống tìm kiếm trên tất cả các rạp thuộc thành phố đó." },
                                date = new { type = "string", description = "Ngày chiếu theo định dạng YYYY-MM-DD. Chỉ hiển thị suất chiếu chưa bắt đầu." },
                                fromTime = new { type = "string", description = "Giờ bắt đầu từ (định dạng HH:mm, ví dụ: '20:00' khi yêu cầu 'sau 20 giờ' hoặc 'sau 8h tối')" },
                                toTime = new { type = "string", description = "Giờ bắt đầu đến (định dạng HH:mm, ví dụ: '23:00')" },
                                nearestOnly = new { type = "boolean", description = "Đặt là true khi khách yêu cầu 'suất chiếu gần nhất' hoặc 'suất sớm nhất'" }
                            },
                            required = new string[] { }
                        }
                    }
                },
                new AIToolDefinition
                {
                    Type = "function",
                    Function = new AIFunctionDefinition
                    {
                        Name = "get_ticket_price",
                        Description = "Tính giá vé chính xác theo suất chiếu thực tế và loại ghế thông qua PricingService. Yêu cầu có mã suất chiếu cụ thể.",
                        Parameters = new
                        {
                            type = "object",
                            properties = new
                            {
                                showtimeId = new { type = "integer", description = "Mã ID của suất chiếu cụ thể cần tính giá vé (Bắt buộc để tính giá chính xác)." },
                                seatType = new { type = "string", description = "Loại ghế: 'GHẾ THƯỜNG', 'GHẾ VIP', hoặc 'GHẾ ĐÔI' (mặc định: 'GHẾ THƯỜNG')." }
                            },
                            required = new string[] { "showtimeId" }
                        }
                    }
                },
                new AIToolDefinition
                {
                    Type = "function",
                    Function = new AIFunctionDefinition
                    {
                        Name = "get_available_promotions",
                        Description = "Tra cứu các chương trình khuyến mãi, voucher giảm giá hiện đang trong thời gian hiệu lực và hoạt động (Active).",
                        Parameters = new
                        {
                            type = "object",
                            properties = new
                            {
                                promoCode = new { type = "string", description = "Mã voucher cụ thể nếu khách hàng cung cấp (ví dụ: 'SUMMER2026', 'VIP10')" }
                            },
                            required = new string[] { }
                        }
                    }
                },
                new AIToolDefinition
                {
                    Type = "function",
                    Function = new AIFunctionDefinition
                    {
                        Name = "get_my_bookings",
                        Description = "Tra cứu danh sách vé / đơn hàng của chính khách hàng hiện tại (Bắt buộc khách hàng phải đăng nhập tài khoản).",
                        Parameters = new
                        {
                            type = "object",
                            properties = new
                            {
                                status = new { type = "string", description = "Trạng thái đơn hàng: 'Pending', 'Confirmed', 'Cancelled' hoặc 'Expired'" }
                            },
                            required = new string[] { }
                        }
                    }
                },
                new AIToolDefinition
                {
                    Type = "function",
                    Function = new AIFunctionDefinition
                    {
                        Name = "get_my_booking_detail",
                        Description = "Tra cứu chi tiết một đơn đặt vé của chính khách hàng (Bắt buộc đăng nhập, kiểm tra quyền sở hữu nghiêm ngặt theo UserId).",
                        Parameters = new
                        {
                            type = "object",
                            properties = new
                            {
                                bookingCodeOrId = new { type = "string", description = "Mã đặt vé (ví dụ: 'CB-2026-XXXX') hoặc ID số của đơn đặt vé" }
                            },
                            required = new string[] { "bookingCodeOrId" }
                        }
                    }
                },
                new AIToolDefinition
                {
                    Type = "function",
                    Function = new AIFunctionDefinition
                    {
                        Name = "get_payment_status",
                        Description = "Kiểm tra trạng thái thanh toán VietQR của đơn hàng thuộc về chính khách hàng (Bắt buộc đăng nhập, kiểm tra quyền sở hữu theo UserId).",
                        Parameters = new
                        {
                            type = "object",
                            properties = new
                            {
                                bookingCodeOrId = new { type = "string", description = "Mã đơn hàng hoặc ID đặt vé cần kiểm tra trạng thái thanh toán" }
                            },
                            required = new string[] { "bookingCodeOrId" }
                        }
                    }
                },
                new AIToolDefinition
                {
                    Type = "function",
                    Function = new AIFunctionDefinition
                    {
                        Name = "search_cinema_policy",
                        Description = "Tra cứu quy định, chính sách chính thức của rạp CinemaBooking: đổi trả hoàn vé, quy định độ tuổi (P, K, T13, T16, T18), mang đồ ăn ngoài, giá vé HSSV/trẻ em, vé đoàn & sự kiện riêng.",
                        Parameters = new
                        {
                            type = "object",
                            properties = new
                            {
                                query = new { type = "string", description = "Chủ đề quy định cần hỏi: 'đổi trả vé', 'độ tuổi', 'đồ ăn ngoài', 'trẻ em', 'vé đoàn', 'thời gian giữ ghế'" }
                            },
                            required = new string[] { "query" }
                        }
                    }
                },
                new AIToolDefinition
                {
                    Type = "function",
                    Function = new AIFunctionDefinition
                    {
                        Name = "get_movie_details",
                        Description = "Tra cứu thông tin chi tiết đầy đủ của một bộ phim: nội dung tóm tắt, thời lượng, phân loại độ tuổi (P, K, T13, T16, T18), đạo diễn, diễn viên, định dạng chiếu (2D/3D/IMAX), điểm đánh giá và lịch khởi chiếu.",
                        Parameters = new
                        {
                            type = "object",
                            properties = new
                            {
                                movieId = new { type = "integer", description = "Mã ID của bộ phim." },
                                movieTitle = new { type = "string", description = "Tên phim nếu chưa có movieId (ví dụ: 'Mai', 'Dune')." },
                                slug = new { type = "string", description = "Slug định danh phim nếu có." }
                            },
                            required = new string[] { }
                        }
                    }
                },
                new AIToolDefinition
                {
                    Type = "function",
                    Function = new AIFunctionDefinition
                    {
                        Name = "recommend_movies",
                        Description = "Đề xuất các bộ phim đang hoặc sắp chiếu dựa trên sở thích thể loại, mục đích xem phim (hẹn hò, gia đình, bạn bè, giải trí), giới hạn độ tuổi, thời lượng mong muốn, định dạng hoặc điểm đánh giá. Kèm lý do giải thích chi tiết.",
                        Parameters = new
                        {
                            type = "object",
                            properties = new
                            {
                                genre = new { type = "string", description = "Thể loại phim yêu thích (ví dụ: 'Kinh dị', 'Hành động', 'Hoạt hình', 'Hài kịch', 'Tình cảm')." },
                                genreId = new { type = "integer", description = "Mã ID thể loại nếu có." },
                                purpose = new { type = "string", description = "Mục đích xem phim: 'hẹn hò' (date), 'gia đình' (family), 'bạn bè' (friends), hoặc 'giải trí' (entertainment)." },
                                ageRating = new { type = "string", description = "Phân loại độ tuổi tối đa: 'P' (mọi lứa tuổi), 'K' (có người lớn đi kèm), 'T13', 'T16', 'T18'." },
                                minAge = new { type = "integer", description = "Độ tuổi của người xem nhỏ tuổi nhất trong nhóm." },
                                maxDuration = new { type = "integer", description = "Thời lượng phim tối đa (phút), ví dụ: 120." },
                                format = new { type = "string", description = "Định dạng phim mong muốn: '2D', '3D', 'IMAX'." },
                                minRating = new { type = "number", description = "Điểm đánh giá tối thiểu (ví dụ: 7.0 hoặc 8.0)." },
                                status = new { type = "string", description = "Trạng thái: 'NowShowing' (mặc định) hoặc 'ComingSoon'." }
                            },
                            required = new string[] { }
                        }
                    }
                },
                new AIToolDefinition
                {
                    Type = "function",
                    Function = new AIFunctionDefinition
                    {
                        Name = "compare_movies",
                        Description = "So sánh trực quan giữa 2 hoặc nhiều bộ phim về thể loại, thời lượng, phân loại độ tuổi, điểm đánh giá thực tế, định dạng và điểm nổi bật.",
                        Parameters = new
                        {
                            type = "object",
                            properties = new
                            {
                                movieIds = new { type = "array", items = new { type = "integer" }, description = "Danh sách mã ID các bộ phim cần so sánh." },
                                movieTitles = new { type = "array", items = new { type = "string" }, description = "Danh sách tên các bộ phim cần so sánh (ví dụ: ['Mai', 'Đào, Phở và Piano'])." }
                            },
                            required = new string[] { }
                        }
                    }
                },
                new AIToolDefinition
                {
                    Type = "function",
                    Function = new AIFunctionDefinition
                    {
                        Name = "get_popular_movies",
                        Description = "Lấy danh sách các bộ phim hot nhất, nổi bật nhất và được đánh giá cao nhất hiện đang chiếu hoặc sắp chiếu.",
                        Parameters = new
                        {
                            type = "object",
                            properties = new
                            {
                                limit = new { type = "integer", description = "Số lượng phim cần lấy (mặc định: 5)." },
                                status = new { type = "string", description = "Trạng thái: 'NowShowing' (mặc định) hoặc 'ComingSoon'." }
                            },
                            required = new string[] { }
                        }
                    }
                },
                new AIToolDefinition
                {
                    Type = "function",
                    Function = new AIFunctionDefinition
                    {
                        Name = "get_available_seats",
                        Description = "Tra cứu số lượng và danh sách ghế còn trống thực tế cho một suất chiếu cụ thể, phân nhóm theo loại ghế (Thường, VIP, Đôi) dựa trên ghế đã bán và ghế đang giữ.",
                        Parameters = new
                        {
                            type = "object",
                            properties = new
                            {
                                showtimeId = new { type = "integer", description = "Mã ID suất chiếu cụ thể (bắt buộc)." },
                                seatType = new { type = "string", description = "Lọc theo loại ghế: 'GHẾ THƯỜNG', 'GHẾ VIP', 'GHẾ ĐÔI' (tùy chọn)." }
                            },
                            required = new string[] { "showtimeId" }
                        }
                    }
                },
                new AIToolDefinition
                {
                    Type = "function",
                    Function = new AIFunctionDefinition
                    {
                        Name = "find_adjacent_seats",
                        Description = "Tìm các cụm ghế trống liền nhau trong cùng một hàng (ví dụ: tìm 2, 3, 4 ghế sát nhau) cho một suất chiếu cụ thể.",
                        Parameters = new
                        {
                            type = "object",
                            properties = new
                            {
                                showtimeId = new { type = "integer", description = "Mã ID suất chiếu cụ thể (bắt buộc)." },
                                seatCount = new { type = "integer", description = "Số lượng ghế liền nhau cần tìm (ví dụ: 2, 3, 4)." },
                                seatType = new { type = "string", description = "Loại ghế ưu tiên: 'GHẾ THƯỜNG', 'GHẾ VIP', 'GHẾ ĐÔI' hoặc để trống cho bất kỳ loại nào." }
                            },
                            required = new string[] { "showtimeId", "seatCount" }
                        }
                    }
                },
                new AIToolDefinition
                {
                    Type = "function",
                    Function = new AIFunctionDefinition
                    {
                        Name = "find_showtimes_by_budget",
                        Description = "Tìm kiếm các suất chiếu phù hợp với ngân sách của khách hàng (theo tổng ngân sách hoặc giá vé mỗi người).",
                        Parameters = new
                        {
                            type = "object",
                            properties = new
                            {
                                maxBudget = new { type = "number", description = "Mức ngân sách tối đa bằng VNĐ (bắt buộc, ví dụ: 200000)." },
                                ticketCount = new { type = "integer", description = "Số lượng vé dự kiến mua (mặc định: 1)." },
                                budgetType = new { type = "string", description = "Loại ngân sách: 'Total' (tổng chi phí cho cả nhóm) hoặc 'PerTicket' (ngân sách cho mỗi vé). Mặc định là 'Total'." },
                                movieId = new { type = "integer", description = "Mã ID phim (tùy chọn)." },
                                movieTitle = new { type = "string", description = "Tên phim nếu chưa có ID." },
                                cinemaId = new { type = "integer", description = "Mã ID rạp (tùy chọn)." },
                                cinemaName = new { type = "string", description = "Tên rạp chiếu nếu có." },
                                cityName = new { type = "string", description = "Thành phố hoặc khu vực." },
                                date = new { type = "string", description = "Ngày xem theo định dạng YYYY-MM-DD." },
                                seatType = new { type = "string", description = "Loại ghế: 'GHẾ THƯỜNG', 'GHẾ VIP', 'GHẾ ĐÔI'." }
                            },
                            required = new string[] { "maxBudget" }
                        }
                    }
                },
                new AIToolDefinition
                {
                    Type = "function",
                    Function = new AIFunctionDefinition
                    {
                        Name = "get_concession_combos",
                        Description = "Tra cứu menu bắp rang bơ, nước ngọt và các combo snack bắp nước đang bán tại rạp, cùng gợi ý combo phù hợp với số người xem.",
                        Parameters = new
                        {
                            type = "object",
                            properties = new
                            {
                                searchTerm = new { type = "string", description = "Từ khóa tìm kiếm (ví dụ: 'combo 2 người', 'bắp phô mai', 'nước ngọt')." },
                                showtimeId = new { type = "integer", description = "Mã suất chiếu nếu có để lấy gợi ý thông minh." },
                                ticketCount = new { type = "integer", description = "Số lượng vé hoặc số người xem để đề xuất combo phù hợp." }
                            },
                            required = new string[] { }
                        }
                    }
                },
                new AIToolDefinition
                {
                    Type = "function",
                    Function = new AIFunctionDefinition
                    {
                        Name = "estimate_booking_cost",
                        Description = "Tính toán chính xác tổng chi phí dự kiến cho đơn đặt vé tại Backend: giá vé theo PricingService, combo bắp nước và áp dụng voucher giảm giá (nếu có).",
                        Parameters = new
                        {
                            type = "object",
                            properties = new
                            {
                                showtimeId = new { type = "integer", description = "Mã ID suất chiếu cụ thể (bắt buộc)." },
                                seatType = new { type = "string", description = "Loại ghế: 'GHẾ THƯỜNG', 'GHẾ VIP', 'GHẾ ĐÔI' (mặc định: 'GHẾ THƯỜNG')." },
                                seatCount = new { type = "integer", description = "Số lượng vé cần đặt (mặc định: 1)." },
                                comboIds = new { type = "array", items = new { type = "integer" }, description = "Danh sách mã ID combo bắp nước muốn mua thêm." },
                                promoCode = new { type = "string", description = "Mã khuyến mãi / voucher giảm giá muốn áp dụng (nếu có)." }
                            },
                            required = new string[] { "showtimeId" }
                        }
                    }
                },
                new AIToolDefinition
                {
                    Type = "function",
                    Function = new AIFunctionDefinition
                    {
                        Name = "validate_promotion",
                        Description = "Kiểm tra tính hợp lệ, điều kiện áp dụng và số tiền giảm giá thực tế của một mã khuyến mãi / voucher cụ thể qua PromotionService.",
                        Parameters = new
                        {
                            type = "object",
                            properties = new
                            {
                                promoCode = new { type = "string", description = "Mã voucher khuyến mãi cần kiểm tra (bắt buộc)." },
                                orderValue = new { type = "number", description = "Tổng giá trị đơn hàng dự kiến để kiểm tra điều kiện đơn tối thiểu." },
                                showtimeId = new { type = "integer", description = "Mã ID suất chiếu nếu có để kiểm tra điều kiện rạp/phim áp dụng." },
                                ticketCount = new { type = "integer", description = "Số lượng vé đặt để kiểm tra điều kiện áp dụng." }
                            },
                            required = new string[] { "promoCode" }
                        }
                    }
                }
            };
        }
    }
}
