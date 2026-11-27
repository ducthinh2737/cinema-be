using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using CinemaBooking.API.Data;
using CinemaBooking.API.Models.News;
using CinemaBooking.API.DTOs.News;

namespace CinemaBooking.API.Controllers
{
    [ApiController]
    public class NewsController : ControllerBase
    {
        private readonly CinemaDbContext _context;
        private readonly IWebHostEnvironment _env;

        public NewsController(CinemaDbContext context, IWebHostEnvironment env)
        {
            _context = context;
            _env = env;
        }

        // GET: api/news
        [HttpGet("api/news")]
        public async Task<IActionResult> GetNews([FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 10, [FromQuery] string? search = null)
        {
            var query = _context.NewsItems
                .Where(n => !n.IsDeleted && n.IsActive && n.Category == "news");

            if (!string.IsNullOrWhiteSpace(search))
            {
                var lowerSearch = search.ToLower();
                query = query.Where(n => n.Title.ToLower().Contains(lowerSearch) || (n.ShortDesc != null && n.ShortDesc.ToLower().Contains(lowerSearch)));
            }

            var totalCount = await query.CountAsync();
            var items = await query
                .OrderByDescending(n => n.CreatedAt)
                .Skip((pageNumber - 1) * pageSize)
                .Take(pageSize)
                .Select(n => new NewsDto
                {
                    Id = n.Id,
                    Title = n.Title,
                    ShortDesc = n.ShortDesc,
                    Content = n.Content,
                    Image = n.Image,
                    Category = n.Category,
                    CategoryLabel = n.CategoryLabel,
                    Slug = n.Slug,
                    Trending = n.Trending,
                    Tag = n.Tag,
                    EventDate = n.EventDate,
                    IsActive = n.IsActive,
                    CreatedAt = n.CreatedAt
                })
                .ToListAsync();

            return Ok(new
            {
                TotalCount = totalCount,
                PageNumber = pageNumber,
                PageSize = pageSize,
                Items = items
            });
        }

        // GET: api/events
        [HttpGet("api/events")]
        public async Task<IActionResult> GetEvents([FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 10, [FromQuery] string? search = null)
        {
            var query = _context.NewsItems
                .Where(n => !n.IsDeleted && n.IsActive && n.Category == "events");

            if (!string.IsNullOrWhiteSpace(search))
            {
                var lowerSearch = search.ToLower();
                query = query.Where(n => n.Title.ToLower().Contains(lowerSearch) || (n.ShortDesc != null && n.ShortDesc.ToLower().Contains(lowerSearch)));
            }

            var totalCount = await query.CountAsync();
            var items = await query
                .OrderByDescending(n => n.CreatedAt)
                .Skip((pageNumber - 1) * pageSize)
                .Take(pageSize)
                .Select(n => new NewsDto
                {
                    Id = n.Id,
                    Title = n.Title,
                    ShortDesc = n.ShortDesc,
                    Content = n.Content,
                    Image = n.Image,
                    Category = n.Category,
                    CategoryLabel = n.CategoryLabel,
                    Slug = n.Slug,
                    Trending = n.Trending,
                    Tag = n.Tag,
                    EventDate = n.EventDate,
                    IsActive = n.IsActive,
                    CreatedAt = n.CreatedAt
                })
                .ToListAsync();

            return Ok(new
            {
                TotalCount = totalCount,
                PageNumber = pageNumber,
                PageSize = pageSize,
                Items = items
            });
        }

        // GET: api/news/admin
        [Authorize(Roles = "Admin")]
        [HttpGet("api/news/admin")]
        public async Task<IActionResult> GetAdminNews([FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 10, [FromQuery] string? search = null, [FromQuery] string? category = null)
        {
            var query = _context.NewsItems.Where(n => !n.IsDeleted);

            if (!string.IsNullOrWhiteSpace(search))
            {
                var lowerSearch = search.ToLower();
                query = query.Where(n => n.Title.ToLower().Contains(lowerSearch) || (n.ShortDesc != null && n.ShortDesc.ToLower().Contains(lowerSearch)) || n.Slug.ToLower().Contains(lowerSearch));
            }

            if (!string.IsNullOrWhiteSpace(category))
            {
                query = query.Where(n => n.Category == category);
            }

            var totalCount = await query.CountAsync();
            var items = await query
                .OrderByDescending(n => n.CreatedAt)
                .Skip((pageNumber - 1) * pageSize)
                .Take(pageSize)
                .Select(n => new NewsDto
                {
                    Id = n.Id,
                    Title = n.Title,
                    ShortDesc = n.ShortDesc,
                    Content = n.Content,
                    Image = n.Image,
                    Category = n.Category,
                    CategoryLabel = n.CategoryLabel,
                    Slug = n.Slug,
                    Trending = n.Trending,
                    Tag = n.Tag,
                    EventDate = n.EventDate,
                    IsActive = n.IsActive,
                    CreatedAt = n.CreatedAt
                })
                .ToListAsync();

            return Ok(new
            {
                TotalCount = totalCount,
                PageNumber = pageNumber,
                PageSize = pageSize,
                Items = items
            });
        }

        // GET: api/news/{id}
        [HttpGet("api/news/{id:int}")]
        public async Task<IActionResult> GetNewsById(int id)
        {
            var n = await _context.NewsItems
                .FirstOrDefaultAsync(item => item.Id == id && !item.IsDeleted);

            if (n == null)
            {
                return NotFound(new { Message = $"News item with ID {id} not found." });
            }

            return Ok(new NewsDto
            {
                Id = n.Id,
                Title = n.Title,
                ShortDesc = n.ShortDesc,
                Content = n.Content,
                Image = n.Image,
                Category = n.Category,
                CategoryLabel = n.CategoryLabel,
                Slug = n.Slug,
                Trending = n.Trending,
                Tag = n.Tag,
                EventDate = n.EventDate,
                IsActive = n.IsActive,
                CreatedAt = n.CreatedAt
            });
        }

        // GET: api/news/by-slug/{slug}
        [HttpGet("api/news/by-slug/{slug}")]
        public async Task<IActionResult> GetNewsBySlug(string slug)
        {
            var lowerSlug = slug.Trim().ToLower();
            var n = await _context.NewsItems
                .FirstOrDefaultAsync(item => item.Slug.ToLower() == lowerSlug && !item.IsDeleted);

            if (n == null)
            {
                return NotFound(new { Message = $"News item with slug '{slug}' not found." });
            }

            return Ok(new NewsDto
            {
                Id = n.Id,
                Title = n.Title,
                ShortDesc = n.ShortDesc,
                Content = n.Content,
                Image = n.Image,
                Category = n.Category,
                CategoryLabel = n.CategoryLabel,
                Slug = n.Slug,
                Trending = n.Trending,
                Tag = n.Tag,
                EventDate = n.EventDate,
                IsActive = n.IsActive,
                CreatedAt = n.CreatedAt
            });
        }

        // POST: api/news
        [Authorize(Roles = "Admin")]
        [HttpPost("api/news")]
        public async Task<IActionResult> CreateNews([FromBody] NewsCreateDto createDto)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            // Generate slug if not provided
            var slug = string.IsNullOrWhiteSpace(createDto.Slug) 
                ? GenerateSlug(createDto.Title) 
                : createDto.Slug.Trim().ToLower();

            var newsItem = new NewsItem
                {
                    Title = createDto.Title.Trim(),
                    ShortDesc = createDto.ShortDesc?.Trim(),
                    Content = createDto.Content?.Trim(),
                    Image = createDto.Image?.Trim(),
                    Category = createDto.Category,
                    CategoryLabel = createDto.Category == "events" ? "Sự kiện" : "Tin điện ảnh",
                    Slug = slug,
                    Trending = createDto.Trending,
                    Tag = createDto.Tag?.Trim(),
                    EventDate = createDto.EventDate?.Trim(),
                    IsActive = createDto.IsActive,
                    CreatedAt = DateTime.UtcNow
                };

            _context.NewsItems.Add(newsItem);
            await _context.SaveChangesAsync();

            var resultDto = new NewsDto
            {
                Id = newsItem.Id,
                Title = newsItem.Title,
                ShortDesc = newsItem.ShortDesc,
                Content = newsItem.Content,
                Image = newsItem.Image,
                Category = newsItem.Category,
                CategoryLabel = newsItem.CategoryLabel,
                Slug = newsItem.Slug,
                Trending = newsItem.Trending,
                Tag = newsItem.Tag,
                EventDate = newsItem.EventDate,
                IsActive = newsItem.IsActive,
                CreatedAt = newsItem.CreatedAt
            };

            return CreatedAtAction(nameof(GetNewsById), new { id = newsItem.Id }, resultDto);
        }

        // PUT: api/news/{id}
        [Authorize(Roles = "Admin")]
        [HttpPut("api/news/{id:int}")]
        public async Task<IActionResult> UpdateNews(int id, [FromBody] NewsUpdateDto updateDto)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            var newsItem = await _context.NewsItems
                .FirstOrDefaultAsync(n => n.Id == id && !n.IsDeleted);

            if (newsItem == null)
            {
                return NotFound(new { Message = $"News item with ID {id} not found." });
            }

            var slug = string.IsNullOrWhiteSpace(updateDto.Slug) 
                ? GenerateSlug(updateDto.Title) 
                : updateDto.Slug.Trim().ToLower();

            newsItem.Title = updateDto.Title.Trim();
            newsItem.ShortDesc = updateDto.ShortDesc?.Trim();
            newsItem.Content = updateDto.Content?.Trim();
            newsItem.Image = updateDto.Image?.Trim();
            newsItem.Category = updateDto.Category;
            newsItem.CategoryLabel = updateDto.Category == "events" ? "Sự kiện" : "Tin điện ảnh";
            newsItem.Slug = slug;
            newsItem.Trending = updateDto.Trending;
            newsItem.Tag = updateDto.Tag?.Trim();
            newsItem.EventDate = updateDto.EventDate?.Trim();
            newsItem.IsActive = updateDto.IsActive;
            newsItem.LastModifiedAt = DateTime.UtcNow;

            await _context.SaveChangesAsync();

            var resultDto = new NewsDto
            {
                Id = newsItem.Id,
                Title = newsItem.Title,
                ShortDesc = newsItem.ShortDesc,
                Content = newsItem.Content,
                Image = newsItem.Image,
                Category = newsItem.Category,
                CategoryLabel = newsItem.CategoryLabel,
                Slug = newsItem.Slug,
                Trending = newsItem.Trending,
                Tag = newsItem.Tag,
                EventDate = newsItem.EventDate,
                IsActive = newsItem.IsActive,
                CreatedAt = newsItem.CreatedAt
            };

            return Ok(resultDto);
        }

        // DELETE: api/news/{id}
        [Authorize(Roles = "Admin")]
        [HttpDelete("api/news/{id:int}")]
        public async Task<IActionResult> DeleteNews(int id)
        {
            var newsItem = await _context.NewsItems
                .FirstOrDefaultAsync(n => n.Id == id && !n.IsDeleted);

            if (newsItem == null)
            {
                return NotFound(new { Message = $"News item with ID {id} not found or already deleted." });
            }

            newsItem.IsDeleted = true;
            newsItem.DeletedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();

            return Ok(new { Message = "News item has been successfully deleted." });
        }

        // POST: api/news/upload-image
        [Authorize(Roles = "Admin")]
        [HttpPost("api/news/upload-image")]
        public async Task<IActionResult> UploadNewsImage(IFormFile file)
        {
            if (file == null || file.Length == 0)
            {
                return BadRequest(new { Message = "Vui lòng chọn tệp ảnh cần tải lên." });
            }

            if (file.Length > 5 * 1024 * 1024)
            {
                return BadRequest(new { Message = "Dung lượng ảnh không được vượt quá 5MB." });
            }

            var allowedExtensions = new[] { ".jpg", ".jpeg", ".png", ".webp", ".gif" };
            var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (!allowedExtensions.Contains(ext))
            {
                return BadRequest(new { Message = "Định dạng ảnh không hợp lệ. Chỉ chấp nhận .jpg, .jpeg, .png, .webp, .gif." });
            }

            var uploadsFolder = Path.Combine(_env.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot"), "uploads", "news");
            if (!Directory.Exists(uploadsFolder))
            {
                Directory.CreateDirectory(uploadsFolder);
            }

            var fileName = $"{Guid.NewGuid():N}{ext}";
            var filePath = Path.Combine(uploadsFolder, fileName);
            using (var stream = new FileStream(filePath, FileMode.Create))
            {
                await file.CopyToAsync(stream);
            }

            var fileUrl = $"/uploads/news/{fileName}";
            return Ok(new { url = fileUrl, message = "Tải ảnh lên thành công." });
        }

        private string GenerateSlug(string phrase)
        {
            if (string.IsNullOrWhiteSpace(phrase)) return Guid.NewGuid().ToString("N")[..8];

            string str = phrase.Trim().ToLowerInvariant();

            // Map Vietnamese characters
            str = System.Text.RegularExpressions.Regex.Replace(str, "[áàảãạăắằẳẵặâấầẩẫậ]", "a");
            str = System.Text.RegularExpressions.Regex.Replace(str, "[éèẻẽẹêếềểễệ]", "e");
            str = System.Text.RegularExpressions.Regex.Replace(str, "[íìỉĩị]", "i");
            str = System.Text.RegularExpressions.Regex.Replace(str, "[óòỏõọôốồổỗộơớờởỡợ]", "o");
            str = System.Text.RegularExpressions.Regex.Replace(str, "[úùủũụưứừửữự]", "u");
            str = System.Text.RegularExpressions.Regex.Replace(str, "[ýỳỷỹỵ]", "y");
            str = System.Text.RegularExpressions.Regex.Replace(str, "đ", "d");

            // Normalize and remove non-spacing diacritics
            str = str.Normalize(System.Text.NormalizationForm.FormD);
            var sb = new System.Text.StringBuilder();
            foreach (char c in str)
            {
                var unicodeCategory = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c);
                if (unicodeCategory != System.Globalization.UnicodeCategory.NonSpacingMark)
                {
                    sb.Append(c);
                }
            }
            str = sb.ToString().Normalize(System.Text.NormalizationForm.FormC);

            // Replace invalid chars
            str = System.Text.RegularExpressions.Regex.Replace(str, @"[^a-z0-9\s-]", "");
            // Convert multiple spaces/hyphens into one hyphen
            str = System.Text.RegularExpressions.Regex.Replace(str, @"[\s-]+", " ").Trim();
            str = System.Text.RegularExpressions.Regex.Replace(str, @"\s", "-");

            // Cut string to max 80 chars
            if (str.Length > 80)
            {
                str = str.Substring(0, 80).TrimEnd('-');
            }

            if (string.IsNullOrWhiteSpace(str))
            {
                str = "bai-viet-" + Guid.NewGuid().ToString("N")[..8];
            }

            return str;
        }
    }
}
