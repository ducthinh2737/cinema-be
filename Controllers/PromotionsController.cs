using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using CinemaBooking.API.DTOs.Promotions;
using CinemaBooking.API.Services.Interfaces;

namespace CinemaBooking.API.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class PromotionsController : ControllerBase
    {
        private readonly IPromotionService _promotionService;

        public PromotionsController(IPromotionService promotionService)
        {
            _promotionService = promotionService;
        }

        [HttpGet]
        public async Task<IActionResult> GetPromotions([FromQuery] PromotionQueryParameters queryParams)
        {
            var result = await _promotionService.GetPagedPromotionsAsync(queryParams);
            return Ok(result);
        }

        [HttpGet("statistics")]
        public async Task<IActionResult> GetStatistics()
        {
            var stats = await _promotionService.GetStatisticsAsync();
            return Ok(stats);
        }

        [HttpGet("{id:int}")]
        public async Task<IActionResult> GetPromotionById(int id)
        {
            var promotion = await _promotionService.GetPromotionByIdAsync(id);
            if (promotion == null)
            {
                return NotFound(new { Message = $"Promotion with ID {id} not found." });
            }
            return Ok(promotion);
        }

        [Authorize(Roles = "Admin")]
        [HttpPost]
        public async Task<IActionResult> CreatePromotion([FromBody] PromotionCreateDto createDto)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            var promotion = await _promotionService.CreatePromotionAsync(createDto);
            return CreatedAtAction(nameof(GetPromotionById), new { id = promotion.PromotionId }, promotion);
        }

        [Authorize(Roles = "Admin")]
        [HttpPut("{id:int}")]
        public async Task<IActionResult> UpdatePromotion(int id, [FromBody] PromotionUpdateDto updateDto)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            var updatedPromo = await _promotionService.UpdatePromotionAsync(id, updateDto);
            if (updatedPromo == null)
            {
                return NotFound(new { Message = $"Promotion with ID {id} not found." });
            }
            return Ok(updatedPromo);
        }

        [Authorize(Roles = "Admin")]
        [HttpPost("{id:int}/duplicate")]
        public async Task<IActionResult> DuplicatePromotion(int id)
        {
            var duplicatedPromo = await _promotionService.DuplicatePromotionAsync(id);
            if (duplicatedPromo == null)
            {
                return NotFound(new { Message = $"Promotion with ID {id} not found." });
            }
            return Ok(duplicatedPromo);
        }

        [Authorize(Roles = "Admin")]
        [HttpPatch("{id:int}/toggle-status")]
        public async Task<IActionResult> ToggleStatus(int id)
        {
            try
            {
                var updatedPromo = await _promotionService.TogglePromotionStatusAsync(id);
                if (updatedPromo == null)
                {
                    return NotFound(new { Message = $"Promotion with ID {id} not found." });
                }
                return Ok(updatedPromo);
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { Message = ex.Message });
            }
        }

        [Authorize(Roles = "Admin")]
        [HttpDelete("{id:int}")]
        public async Task<IActionResult> DeletePromotion(int id)
        {
            var success = await _promotionService.DeletePromotionAsync(id);
            if (!success)
            {
                return NotFound(new { Message = $"Promotion with ID {id} not found or already deleted." });
            }
            return Ok(new { Message = "Promotion has been successfully soft deleted." });
        }

        [HttpPost("validate")]
        public async Task<IActionResult> ValidatePromotion([FromBody] PromotionValidateDto validateDto)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            var result = await _promotionService.ValidatePromotionAsync(validateDto);
            if (!result.IsValid)
            {
                return BadRequest(new { Message = result.Message });
            }
            return Ok(result);
        }

        [Authorize]
        [HttpPost("apply")]
        public async Task<IActionResult> ApplyPromotion([FromBody] PromotionApplyDto applyDto)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            var result = await _promotionService.ApplyPromotionAsync(applyDto);
            if (!result.IsSuccess)
            {
                return BadRequest(result);
            }
            return Ok(result);
        }
    }
}
