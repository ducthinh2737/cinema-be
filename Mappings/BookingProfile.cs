using System.Linq;
using AutoMapper;
using CinemaBooking.API.DTOs.Bookings;
using CinemaBooking.API.Models.Bookings;

namespace CinemaBooking.API.Mappings
{
    public class BookingProfile : Profile
    {
        private static int ParseSeatNumber(string? seatCode)
        {
            if (!string.IsNullOrEmpty(seatCode) && seatCode.Length > 1 && int.TryParse(seatCode.Substring(1), out int num))
            {
                return num;
            }
            return 0;
        }

        public BookingProfile()
        {
            CreateMap<Booking, BookingDto>()
                .ForMember(dest => dest.UserEmail, opt => opt.MapFrom(src => src.User != null ? src.User.Email : string.Empty))
                .ForMember(dest => dest.MovieTitle, opt => opt.MapFrom(src => (src.Showtime != null && src.Showtime.Movie != null) ? src.Showtime.Movie.Title : string.Empty))
                .ForMember(dest => dest.StartTime, opt => opt.MapFrom(src => src.Showtime != null ? src.Showtime.StartTime : System.DateTime.MinValue))
                .ForMember(dest => dest.HallName, opt => opt.MapFrom(src => (src.Showtime != null && src.Showtime.Hall != null) ? src.Showtime.Hall.HallName : string.Empty))
                .ForMember(dest => dest.CinemaName, opt => opt.MapFrom(src => (src.Showtime != null && src.Showtime.Hall != null && src.Showtime.Hall.Cinema != null) ? src.Showtime.Hall.Cinema.CinemaName : string.Empty))
                .ForMember(dest => dest.CinemaAddress, opt => opt.MapFrom(src => (src.Showtime != null && src.Showtime.Hall != null && src.Showtime.Hall.Cinema != null) ? src.Showtime.Hall.Cinema.Address : null))
                .ForMember(dest => dest.Seats, opt => opt.MapFrom(src => src.BookingSeats != null ? src.BookingSeats.Select(bs => bs.Seat != null ? bs.Seat.SeatCode : string.Empty).ToList() : new System.Collections.Generic.List<string>()))
                .ForMember(dest => dest.BookingSeats, opt => opt.MapFrom(src => src.BookingSeats != null ? src.BookingSeats.Select(bs => new BookingSeatDto
                {
                    SeatId = bs.SeatId,
                    SeatCode = bs.Seat != null ? bs.Seat.SeatCode : string.Empty,
                    RowName = bs.Seat != null && bs.Seat.SeatCode.Length > 0 ? bs.Seat.SeatCode.Substring(0, 1) : string.Empty,
                    SeatNumber = bs.Seat != null ? ParseSeatNumber(bs.Seat.SeatCode) : 0,
                    SeatTypeName = bs.Seat != null && bs.Seat.SeatType != null ? (bs.Seat.SeatType.TypeName ?? "Standard") : "Standard",
                    Price = bs.UnitPrice
                }).ToList() : new System.Collections.Generic.List<BookingSeatDto>()))
                .ForMember(dest => dest.MoviePosterUrl, opt => opt.MapFrom(src => (src.Showtime != null && src.Showtime.Movie != null) ? src.Showtime.Movie.PosterUrl : string.Empty))
                .ForMember(dest => dest.MovieBannerUrl, opt => opt.MapFrom(src => (src.Showtime != null && src.Showtime.Movie != null) ? src.Showtime.Movie.BannerUrl : string.Empty))
                .ForMember(dest => dest.MovieDuration, opt => opt.MapFrom(src => (src.Showtime != null && src.Showtime.Movie != null) ? src.Showtime.Movie.Duration : 0))
                .ForMember(dest => dest.Combos, opt => opt.MapFrom(src => src.OrderCombos != null ? src.OrderCombos.Select(oc => new CinemaBooking.API.DTOs.Combos.OrderComboDto
                {
                    ComboId = oc.ComboId,
                    ComboName = oc.Combo != null ? oc.Combo.Name : string.Empty,
                    Quantity = oc.Quantity,
                    Price = oc.Price
                }).ToList() : new System.Collections.Generic.List<CinemaBooking.API.DTOs.Combos.OrderComboDto>()))
                .ForMember(dest => dest.PromoCode, opt => opt.MapFrom(src => src.Promotion != null ? src.Promotion.PromoCode : null));

            CreateMap<BookingDto, BookingResponseDto>();
        }
    }
}
