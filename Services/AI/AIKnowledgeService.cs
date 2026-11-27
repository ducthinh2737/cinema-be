using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using CinemaBooking.API.Data;
using CinemaBooking.API.Models.AIChat;

namespace CinemaBooking.API.Services.AI
{
    public interface IAIKnowledgeService
    {
        Task<List<AIKnowledgeArticle>> SearchArticlesAsync(string query, CancellationToken cancellationToken = default);
        Task<List<AIKnowledgeArticle>> GetAllActiveArticlesAsync(CancellationToken cancellationToken = default);
        Task SeedDefaultArticlesAsync(CancellationToken cancellationToken = default);
    }

    public class AIKnowledgeService : IAIKnowledgeService
    {
        private readonly CinemaDbContext _context;
        private readonly ILogger<AIKnowledgeService> _logger;

        private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
        {
            "là", "và", "của", "cho", "với", "các", "những", "được", "thì", "ở", "tại", "có", "không",
            "thế", "nào", "như", "ra", "sao", "gì", "bao", "nhiêu", "rạp", "cinema", "phim", "xin",
            "hỏi", "em", "mình", "ad", "bên", "ơi", "ạ", "nhỉ", "hả", "vậy", "về", "trong", "đến",
            "la", "va", "cua", "nhung", "duoc", "thi", "o", "tai", "co", "khong", "the", "nao", "nhu",
            "ra", "sao", "gi", "nhieu", "rap", "hoi", "minh", "ben", "oi", "a", "nhi", "ha", "vay", "ve"
        };

        private static readonly Dictionary<string, string[]> SynonymGroups = new(StringComparer.OrdinalIgnoreCase)
        {
            ["refund"] = new[] { "hoàn vé", "đổi vé", "trả vé", "hủy vé", "hoàn tiền", "hủy đơn", "refund", "cancel", "hoan ve", "doi ve", "tra ve", "huy ve", "hoan tien" },
            ["age_rating"] = new[] { "độ tuổi", "giới hạn tuổi", "18+", "16+", "13+", "trẻ em", "người lớn", "cccd", "thẻ học sinh", "p", "k", "t13", "t16", "t18", "do tuoi", "tre em" },
            ["food"] = new[] { "đồ ăn ngoài", "mang nước", "thức ăn bên ngoài", "bắp nước", "sầu riêng", "nước ngọt", "concession", "do an ngoai", "mang nuoc", "thuc an" },
            ["discount"] = new[] { "học sinh", "sinh viên", "u22", "trẻ em", "người cao tuổi", "giảm giá vé", "miễn phí vé", "hoc sinh", "sinh vien", "giam gia" },
            ["seat_hold"] = new[] { "giữ ghế", "khóa ghế", "10 phút", "15 phút", "cấm giữ ghế", "hết hạn", "anti-abuse", "giu ghe", "khoa ghe", "het han" },
            ["group_booking"] = new[] { "vé đoàn", "đặt vé nhóm", "mua vé số lượng lớn", "group sale", "chiết khấu đoàn", "bao phòng", "sự kiện riêng", "đổi lịch vé đoàn", "hủy vé đoàn", "ve doan", "dat ve nhom", "chiet khau doan" }
        };

        public AIKnowledgeService(CinemaDbContext context, ILogger<AIKnowledgeService> logger)
        {
            _context = context;
            _logger = logger;
        }

        public async Task<List<AIKnowledgeArticle>> SearchArticlesAsync(
            string query,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                return new List<AIKnowledgeArticle>();
            }

            var cleanQuery = query.Trim().ToLowerInvariant();
            var unaccentedQuery = RemoveDiacritics(cleanQuery);

            // Tokenize and remove stop words
            var rawTokens = cleanQuery
                .Split(new[] { ' ', ',', '.', ';', '?', '!', ':', '-', '\t', '\r', '\n', '/', '\\', '(', ')' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(t => t.Length >= 2 && !StopWords.Contains(t))
                .Distinct()
                .ToList();

            if (!rawTokens.Any())
            {
                return new List<AIKnowledgeArticle>();
            }

            // Identify matching synonym categories using strict word boundaries to avoid false substring matches (e.g. "p" or "k")
            var matchedCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in SynonymGroups)
            {
                bool matches = false;
                foreach (var syn in kvp.Value)
                {
                    string pattern = $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(syn)}(?![\p{{L}}\p{{N}}])";
                    if (Regex.IsMatch(cleanQuery, pattern, RegexOptions.IgnoreCase))
                    {
                        matches = true;
                        break;
                    }
                    string unaccentedSyn = RemoveDiacritics(syn);
                    string unaccPattern = $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(unaccentedSyn)}(?![\p{{L}}\p{{N}}])";
                    if (!string.IsNullOrEmpty(unaccentedQuery) && Regex.IsMatch(unaccentedQuery, unaccPattern, RegexOptions.IgnoreCase))
                    {
                        matches = true;
                        break;
                    }
                }
                if (matches)
                {
                    matchedCategories.Add(kvp.Key);
                }
            }

            var articles = await _context.AIKnowledgeArticles
                .Where(a => a.IsActive)
                .AsNoTracking()
                .ToListAsync(cancellationToken);

            bool isGroupQuery = matchedCategories.Contains("group_booking") ||
                                cleanQuery.Contains("đoàn") ||
                                unaccentedQuery.Contains("doan") ||
                                cleanQuery.Contains("nhóm") ||
                                unaccentedQuery.Contains("nhom") ||
                                cleanQuery.Contains("bao phòng");

            var scoredList = articles
                .Select(a =>
                {
                    var titleLower = a.Title?.ToLowerInvariant() ?? string.Empty;
                    var titleUnaccented = RemoveDiacritics(titleLower);
                    var contentLower = a.Content?.ToLowerInvariant() ?? string.Empty;
                    var contentUnaccented = RemoveDiacritics(contentLower);
                    var keywordsLower = a.Keywords?.ToLowerInvariant() ?? string.Empty;
                    var keywordsUnaccented = RemoveDiacritics(keywordsLower);
                    var categoryLower = a.Category?.ToLowerInvariant() ?? string.Empty;

                    int score = 0;

                    // Exact phrase match in title
                    if (titleLower.Contains(cleanQuery) || (!string.IsNullOrEmpty(unaccentedQuery) && titleUnaccented.Contains(unaccentedQuery)))
                    {
                        score += 30;
                    }

                    // Exact phrase match in keywords
                    if (keywordsLower.Contains(cleanQuery) || (!string.IsNullOrEmpty(unaccentedQuery) && keywordsUnaccented.Contains(unaccentedQuery)))
                    {
                        score += 25;
                    }

                    // Category semantic match: distinguish group bookings from standard individual ticket policies
                    if (isGroupQuery)
                    {
                        if (categoryLower.Contains("group") || keywordsLower.Contains("vé đoàn") || titleLower.Contains("vé đoàn"))
                        {
                            score += 40;
                        }
                    }
                    else
                    {
                        if (matchedCategories.Contains("refund") && (categoryLower.Contains("refund") || titleLower.Contains("đổi/trả") || titleLower.Contains("hoàn tiền")))
                        {
                            score += 35;
                        }
                    }

                    if (matchedCategories.Contains("age_rating") && (categoryLower.Contains("age") || titleLower.Contains("độ tuổi")))
                    {
                        score += 25;
                    }
                    if (matchedCategories.Contains("food") && (categoryLower.Contains("concession") || titleLower.Contains("đồ ăn")))
                    {
                        score += 25;
                    }
                    if (matchedCategories.Contains("discount") && (categoryLower.Contains("discount") || titleLower.Contains("ưu đãi")))
                    {
                        score += 25;
                    }
                    if (matchedCategories.Contains("seat_hold") && (categoryLower.Contains("seathold") || titleLower.Contains("giữ ghế")))
                    {
                        score += 25;
                    }

                    // Keyword matching with weights
                    int titleKeywordMatches = rawTokens.Count(k => titleLower.Contains(k) || titleUnaccented.Contains(RemoveDiacritics(k)));
                    int tagKeywordMatches = rawTokens.Count(k => keywordsLower.Contains(k) || keywordsUnaccented.Contains(RemoveDiacritics(k)));
                    int contentKeywordMatches = rawTokens.Count(k => contentLower.Contains(k) || contentUnaccented.Contains(RemoveDiacritics(k)));

                    score += (titleKeywordMatches * 8) + (tagKeywordMatches * 6) + (contentKeywordMatches * 2);

                    return new
                    {
                        Article = a,
                        Score = score
                    };
                })
                .Where(x => x.Score >= 6) // Minimum threshold to prevent false positives
                .OrderByDescending(x => x.Score)
                .ToList();

            if (!scoredList.Any())
            {
                return new List<AIKnowledgeArticle>();
            }

            int topScore = scoredList[0].Score;
            int relativeThreshold = Math.Max(8, (int)(topScore * 0.60));

            var matched = scoredList
                .Where(x => x.Score >= relativeThreshold)
                .Take(3)
                .Select(x => x.Article)
                .ToList();

            return matched;
        }

        public async Task<List<AIKnowledgeArticle>> GetAllActiveArticlesAsync(CancellationToken cancellationToken = default)
        {
            return await _context.AIKnowledgeArticles
                .Where(a => a.IsActive)
                .AsNoTracking()
                .ToListAsync(cancellationToken);
        }

        public async Task SeedDefaultArticlesAsync(CancellationToken cancellationToken = default)
        {
            var existingCategories = await _context.AIKnowledgeArticles
                .Select(a => a.Category)
                .Distinct()
                .ToListAsync(cancellationToken);

            var defaultArticles = new List<AIKnowledgeArticle>();

            if (!existingCategories.Contains("RefundPolicy"))
            {
                defaultArticles.Add(new AIKnowledgeArticle
                {
                    Category = "RefundPolicy",
                    Title = "Quy định đổi/trả vé và hoàn tiền vé",
                    Content = @"1. **Quy định chung:** Vé xem phim đã thanh toán trực tuyến thành công KHÔNG thể hủy, đổi hoặc trả lại tiền mặt, nhằm bảo đảm quyền lợi ghế ngồi cho các khán giả khác theo tiêu chuẩn chung của các cụm rạp.
2. **Trường hợp bất khả kháng / Lỗi kỹ thuật từ rạp:** Nếu suất chiếu bị hủy vì lý do kỹ thuật (mất điện, sự cố phòng chiếu), rạp sẽ hoàn lại 100% số tiền đã thanh toán qua tài khoản/thẻ ban đầu hoặc cấp vé xem phim tương đương cho suất chiếu khác.
3. **Vé chưa thanh toán:** Đơn đặt vé ở trạng thái 'Chờ thanh toán' (Pending) sẽ tự động bị hủy sau 10 phút nếu khách hàng không hoàn tất chuyển khoản VietQR.",
                    Keywords = "hoàn vé, đổi vé, trả vé, hủy vé, hoàn tiền, hủy đơn, refund",
                    IsActive = true
                });
            }

            if (!existingCategories.Contains("AgeRating"))
            {
                defaultArticles.Add(new AIKnowledgeArticle
                {
                    Category = "AgeRating",
                    Title = "Quy định phân loại độ tuổi khán giả xem phim",
                    Content = @"Rạp áp dụng tiêu chuẩn phân loại độ tuổi theo quy định của Cục Điện ảnh - Bộ Văn hóa, Thể thao và Du lịch:
- **P (Mọi lứa tuổi):** Phim được phép phổ biến đến người xem ở mọi độ tuổi.
- **K (Dưới 13 tuổi có người lớn):** Khán giả dưới 13 tuổi được xem phim nhưng phải có cha mẹ hoặc người giám hộ đi cùng.
- **T13 (Từ 13 tuổi trở lên):** Khán giả từ đủ 13 tuổi trở lên. Nhân viên có thể yêu cầu xuất trình CCCD hoặc Thẻ học sinh khi soát vé.
- **T16 (Từ 16 tuổi trở lên):** Khán giả từ đủ 16 tuổi trở lên.
- **T18 (Từ 18 tuổi trở lên):** Khán giả từ đủ 18 tuổi trở lên. Bắt buộc xuất trình CCCD tại cửa soát vé. Rạp có quyền từ chối khán giả không đủ tuổi và không hoàn tiền vé.",
                    Keywords = "độ tuổi, giới hạn tuổi, 18+, 16+, 13+, trẻ em, cccd, thẻ học sinh",
                    IsActive = true
                });
            }

            if (!existingCategories.Contains("ConcessionPolicy"))
            {
                defaultArticles.Add(new AIKnowledgeArticle
                {
                    Category = "ConcessionPolicy",
                    Title = "Quy định mang đồ ăn, thức uống ngoài vào rạp",
                    Content = @"1. Khách hàng **không được phép** mang đồ ăn, thức uống từ bên ngoài vào khuôn viên phòng chiếu.
2. Chỉ được sử dụng bắp rang bơ, nước ngọt, snack và combo được mua trực tiếp tại quầy Bắp Nước (Concession) của CinemaBooking.
3. Tuyệt đối nghiêm cấm mang các loại thực phẩm có mùi nồng nặng (như sầu riêng, mít, bún mắm, bún đậu...), kẹo cao su, chất cấm hoặc đồ uống có nồng độ cồn cao vào rạp để đảm bảo vệ sinh và trải nghiệm chung.",
                    Keywords = "đồ ăn ngoài, mang nước, thức ăn bên ngoài, bắp nước, sầu riêng",
                    IsActive = true
                });
            }

            if (!existingCategories.Contains("TicketDiscount"))
            {
                defaultArticles.Add(new AIKnowledgeArticle
                {
                    Category = "TicketDiscount",
                    Title = "Quy định vé ưu đãi Học sinh - Sinh viên (U22), Trẻ em & Người cao tuổi",
                    Content = @"1. **Trẻ em:** Trẻ em có chiều cao dưới 0.7m được miễn phí vé khi ngồi chung ghế với người lớn đi kèm (mỗi người lớn được kèm tối đa 01 trẻ em).
2. **Học sinh - Sinh viên (U22):** Áp dụng mức giá vé đồng giá ưu đãi cho học sinh, sinh viên từ Thứ 2 đến Thứ 6. Khách hàng cần xuất trình Thẻ học sinh / sinh viên còn hiệu lực tại quầy soát vé.
3. **Người cao tuổi (Từ 60 tuổi):** Áp dụng mức giá vé ưu đãi khi xuất trình Căn cước công dân.",
                    Keywords = "học sinh, sinh viên, u22, trẻ em, người cao tuổi, giảm giá vé, miễn phí vé",
                    IsActive = true
                });
            }

            if (!existingCategories.Contains("SeatHoldPolicy"))
            {
                defaultArticles.Add(new AIKnowledgeArticle
                {
                    Category = "SeatHoldPolicy",
                    Title = "Quy định giữ ghế và chống giữ chỗ ảo (Anti-Abuse)",
                    Content = @"1. Thời gian giữ ghế tạm thời khi tạo đơn đặt vé là **10 phút** để quét mã VietQR và thanh toán.
2. Quá thời gian 10 phút, đơn hàng sẽ tự động hủy và ghế được mở lại cho khách hàng khác.
3. Để đảm bảo công bằng cho mọi khách hàng, nếu một tài khoản để hết hạn giữ ghế quá 3 lần trong vòng 30 phút, hệ thống sẽ **tạm ngừng cấp quyền giữ ghế mới trong 15 phút**.",
                    Keywords = "giữ ghế, khóa ghế, 10 phút, 15 phút, cấm giữ ghế, hết hạn",
                    IsActive = true
                });
            }

            if (!existingCategories.Contains("GroupBookingPolicy"))
            {
                defaultArticles.Add(new AIKnowledgeArticle
                {
                    Category = "GroupBookingPolicy",
                    Title = "Quy định đặt vé đoàn, bao trọn phòng chiếu & sự kiện riêng",
                    Content = @"1. **Điều kiện vé đoàn:** Áp dụng cho các cơ quan, đoàn thể, trường học hoặc nhóm khách hàng đặt từ 20 vé trở lên hoặc có nhu cầu bao trọn phòng chiếu riêng biệt.
2. **Chính sách chiết khấu:** Mức chiết khấu vé và combo bắp nước được áp dụng lũy tiến theo số lượng người xem và thỏa thuận trong hợp đồng đặt vé đoàn.
3. **Quy định đổi lịch chiếu vé đoàn:** Yêu cầu đổi lịch chiếu phải được gửi trước giờ chiếu tối thiểu 24 giờ. Rạp không hỗ trợ đổi lịch nếu thông báo dưới 24 giờ.
4. **Quy định hủy đơn & hoàn cọc vé đoàn:** Khách hàng được hoàn lại 100% tiền đặt cọc nếu gửi yêu cầu hủy hợp lệ trong vòng 01 giờ kể từ thời điểm thanh toán cọc thành công (tiền cọc được hoàn về tài khoản nguồn trong 3 - 5 ngày làm việc). Sau 01 giờ, tiền cọc sẽ không được hoàn trả.",
                    Keywords = "vé đoàn, đặt vé nhóm, group sale, chiết khấu đoàn, bao phòng, sự kiện riêng, đổi lịch 24h, hoàn cọc 1 giờ",
                    IsActive = true
                });
            }

            if (defaultArticles.Any())
            {
                await _context.AIKnowledgeArticles.AddRangeAsync(defaultArticles, cancellationToken);
                await _context.SaveChangesAsync(cancellationToken);
                _logger.LogInformation("Successfully seeded {Count} default cinema knowledge articles (preserving existing admin articles)", defaultArticles.Count);
            }
        }

        public static string RemoveDiacritics(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;

            var normalizedString = text.Normalize(NormalizationForm.FormD);
            var stringBuilder = new StringBuilder();

            foreach (var c in normalizedString)
            {
                var unicodeCategory = CharUnicodeInfo.GetUnicodeCategory(c);
                if (unicodeCategory != UnicodeCategory.NonSpacingMark)
                {
                    stringBuilder.Append(c);
                }
            }

            return stringBuilder.ToString().Normalize(NormalizationForm.FormC).Replace('đ', 'd').Replace('Đ', 'D');
        }
    }
}
