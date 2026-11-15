using AutoMapper;
using CinemaBooking.API.Models.Promotions;
using CinemaBooking.API.DTOs.Promotions;

namespace CinemaBooking.API.Mappings
{
    public class PromotionProfile : Profile
    {
        public PromotionProfile()
        {
            CreateMap<Promotion, PromotionDto>()
                .ForMember(dest => dest.Status, opt => opt.MapFrom(src => src.GetEffectiveStatus()))
                .ForMember(dest => dest.PromotionConditions, opt => opt.MapFrom(src => src.PromotionConditions));
                
            CreateMap<PromotionCreateDto, Promotion>()
                .ForMember(dest => dest.PromotionConditions, opt => opt.MapFrom(src => src.PromotionConditions));
                
            CreateMap<PromotionUpdateDto, Promotion>()
                .ForMember(dest => dest.PromotionConditions, opt => opt.MapFrom(src => src.PromotionConditions));

            CreateMap<PromotionCondition, PromotionConditionDto>()
                .ForMember(dest => dest.CinemaName, opt => opt.MapFrom(src => src.Cinema != null ? src.Cinema.CinemaName : null));
            CreateMap<PromotionConditionCreateDto, PromotionCondition>();
        }
    }
}
