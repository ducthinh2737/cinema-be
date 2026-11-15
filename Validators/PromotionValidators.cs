using System;
using FluentValidation;
using CinemaBooking.API.DTOs.Promotions;

namespace CinemaBooking.API.Validators
{
    public class PromotionCreateDtoValidator : AbstractValidator<PromotionCreateDto>
    {
        public PromotionCreateDtoValidator()
        {
            RuleFor(x => x.PromoCode).NotEmpty().WithMessage("Promo code is required.").MaximumLength(50);
            RuleFor(x => x.Name).NotEmpty().WithMessage("Name is required.").MaximumLength(150);
            RuleFor(x => x.DiscountType).NotEmpty().Must(type => 
                type == "Percentage" || type == "FixedAmount" || type == "SpecialPrice" || type == "Combo")
                .WithMessage("Discount type must be 'Percentage', 'FixedAmount', 'SpecialPrice', or 'Combo'.");
            RuleFor(x => x.DiscountValue).GreaterThan(0).WithMessage("Discount value must be greater than 0.");
            RuleFor(x => x.DiscountValue).LessThanOrEqualTo(100)
                .When(x => x.DiscountType == "Percentage")
                .WithMessage("Percentage discount value must not exceed 100.");
            RuleFor(x => x.MaxDiscountAmount).GreaterThan(0)
                .When(x => x.MaxDiscountAmount.HasValue)
                .WithMessage("Max discount amount must be greater than 0.");
            RuleFor(x => x.MinimumOrderValue).GreaterThanOrEqualTo(0)
                .When(x => x.MinimumOrderValue.HasValue)
                .WithMessage("Minimum order value must be greater than or equal to 0.");
            RuleFor(x => x.MinimumOrderValue)
                .NotNull()
                .WithMessage("Minimum order value is required for fixed amount promotion when zero payment is not allowed.")
                .GreaterThan(x => x.DiscountValue)
                .WithMessage("Minimum order value must be greater than discount value for fixed amount promotion.")
                .When(x => x.DiscountType == "FixedAmount" && !x.AllowZeroPayment);
            RuleFor(x => x.MaxDiscountPercentOfOrder)
                .GreaterThan(0).LessThanOrEqualTo(100)
                .When(x => x.MaxDiscountPercentOfOrder.HasValue)
                .WithMessage("Max discount percent of order must be greater than 0 and not exceed 100.");
            RuleFor(x => x.MinimumPayableAmount)
                .GreaterThanOrEqualTo(0)
                .When(x => x.MinimumPayableAmount.HasValue)
                .WithMessage("Minimum payable amount must be greater than or equal to 0.");
            RuleFor(x => x.StartDate).NotEmpty().WithMessage("Start date is required.");
            RuleFor(x => x.EndDate).NotEmpty().WithMessage("End date is required.")
                .GreaterThan(x => x.StartDate).WithMessage("End date must be after start date.");
            RuleFor(x => x.MaxUsage).GreaterThanOrEqualTo(0).WithMessage("Max usage limit must be greater than or equal to 0.");
            RuleFor(x => x.MaxUsagePerUser).GreaterThan(0).WithMessage("Max usage per user must be greater than 0.");
        }
    }

    public class PromotionUpdateDtoValidator : AbstractValidator<PromotionUpdateDto>
    {
        public PromotionUpdateDtoValidator()
        {
            RuleFor(x => x.PromoCode).NotEmpty().WithMessage("Promo code is required.").MaximumLength(50);
            RuleFor(x => x.Name).NotEmpty().WithMessage("Name is required.").MaximumLength(150);
            RuleFor(x => x.DiscountType).NotEmpty().Must(type => 
                type == "Percentage" || type == "FixedAmount" || type == "SpecialPrice" || type == "Combo")
                .WithMessage("Discount type must be 'Percentage', 'FixedAmount', 'SpecialPrice', or 'Combo'.");
            RuleFor(x => x.DiscountValue).GreaterThan(0).WithMessage("Discount value must be greater than 0.");
            RuleFor(x => x.DiscountValue).LessThanOrEqualTo(100)
                .When(x => x.DiscountType == "Percentage")
                .WithMessage("Percentage discount value must not exceed 100.");
            RuleFor(x => x.MaxDiscountAmount).GreaterThan(0)
                .When(x => x.MaxDiscountAmount.HasValue)
                .WithMessage("Max discount amount must be greater than 0.");
            RuleFor(x => x.MinimumOrderValue).GreaterThanOrEqualTo(0)
                .When(x => x.MinimumOrderValue.HasValue)
                .WithMessage("Minimum order value must be greater than or equal to 0.");
            RuleFor(x => x.MinimumOrderValue)
                .NotNull()
                .WithMessage("Minimum order value is required for fixed amount promotion when zero payment is not allowed.")
                .GreaterThan(x => x.DiscountValue)
                .WithMessage("Minimum order value must be greater than discount value for fixed amount promotion.")
                .When(x => x.DiscountType == "FixedAmount" && !x.AllowZeroPayment);
            RuleFor(x => x.MaxDiscountPercentOfOrder)
                .GreaterThan(0).LessThanOrEqualTo(100)
                .When(x => x.MaxDiscountPercentOfOrder.HasValue)
                .WithMessage("Max discount percent of order must be greater than 0 and not exceed 100.");
            RuleFor(x => x.MinimumPayableAmount)
                .GreaterThanOrEqualTo(0)
                .When(x => x.MinimumPayableAmount.HasValue)
                .WithMessage("Minimum payable amount must be greater than or equal to 0.");
            RuleFor(x => x.StartDate).NotEmpty().WithMessage("Start date is required.");
            RuleFor(x => x.EndDate).NotEmpty().WithMessage("End date is required.")
                .GreaterThan(x => x.StartDate).WithMessage("End date must be after start date.");
            RuleFor(x => x.MaxUsage).GreaterThanOrEqualTo(0).WithMessage("Max usage limit must be greater than or equal to 0.");
            RuleFor(x => x.MaxUsagePerUser).GreaterThan(0).WithMessage("Max usage per user must be greater than 0.");
        }
    }

    public class PromotionValidateDtoValidator : AbstractValidator<PromotionValidateDto>
    {
        public PromotionValidateDtoValidator()
        {
            RuleFor(x => x.PromoCode).NotEmpty().WithMessage("Promo code is required.").MaximumLength(50);
            RuleFor(x => x.UserId).GreaterThan(0).When(x => x.UserId.HasValue).WithMessage("User ID must be greater than 0.");
            RuleFor(x => x.OrderAmount).GreaterThanOrEqualTo(0).WithMessage("Order amount must be non-negative.");
        }
    }

    public class PromotionApplyDtoValidator : AbstractValidator<PromotionApplyDto>
    {
        public PromotionApplyDtoValidator()
        {
            RuleFor(x => x.PromoCode).NotEmpty().WithMessage("Promo code is required.").MaximumLength(50);
            RuleFor(x => x.BookingId).GreaterThan(0).WithMessage("Booking ID must be greater than 0.");
        }
    }
}
