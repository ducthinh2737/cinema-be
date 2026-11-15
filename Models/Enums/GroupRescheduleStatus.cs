namespace CinemaBooking.API.Models.Enums
{
    public static class GroupRescheduleStatus
    {
        public const string None = "None";
        public const string RescheduleRequested = "RescheduleRequested";
        public const string RescheduleReviewing = "RescheduleReviewing";
        public const string ReschedulePendingPayment = "ReschedulePendingPayment";
        public const string RescheduleApproved = "RescheduleApproved";
        public const string RescheduleRejected = "RescheduleRejected";
        public const string RescheduleCancelled = "RescheduleCancelled";
    }
}
