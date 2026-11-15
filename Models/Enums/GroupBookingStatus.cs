namespace CinemaBooking.API.Models.Enums
{
    public enum GroupBookingStatus
    {
        Draft,
        Submitted,
        UnderReview,
        Quoted,
        AwaitingCustomerConfirmation,
        AwaitingPayment,
        Confirmed,
        InProgress,
        Completed,
        Rejected,
        Cancelled,
        Expired,
        RefundPending,
        RefundProcessing
    }
}
