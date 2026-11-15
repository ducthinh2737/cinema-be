using System;
using System.Text.RegularExpressions;

namespace CinemaBooking.API.Helpers
{
    public static class DateTimeHelper
    {
        /// <summary>
        /// Parses a flexible time string commonly used in booking requests, such as:
        /// "09:30", "9:30", "09:30:00", "09:30 Sáng", "10:00 Sáng", "14:00 Chiều", "2:00 Chiều",
        /// "19:30 Tối", "7:30 Tối", "09:30 AM", "2:00 PM", "9h30", "10h00 sáng", "14h00".
        /// Falls back to defaultTime if null/empty or parsing fails.
        /// </summary>
        public static TimeSpan ParseFlexibleTime(string? timeStr, TimeSpan defaultTime)
        {
            if (TryParseFlexibleTime(timeStr, out var result))
            {
                return result;
            }
            return defaultTime;
        }

        public static bool TryParseFlexibleTime(string? timeStr, out TimeSpan timeSpan)
        {
            timeSpan = TimeSpan.Zero;
            if (string.IsNullOrWhiteSpace(timeStr))
                return false;

            string s = timeStr.Trim();

            // 1. Direct TimeSpan.TryParse (handles "09:30", "09:30:00", "9:30", "14:00")
            if (TimeSpan.TryParse(s, out timeSpan))
            {
                return true;
            }

            // 2. Direct DateTime.TryParse (handles standard dates/times like "9:30 AM", "2:00 PM")
            if (DateTime.TryParse(s, out var dt))
            {
                timeSpan = dt.TimeOfDay;
                return true;
            }

            // 3. Regex parser for Vietnamese / English time formats:
            // e.g. "09:30 Sáng", "9h30 sáng", "14:00 Chiều", "2:00 Chiều", "19:30 Tối", "7:30 Tối", "09:30 AM", "2:00 PM"
            // Handles prefixes like "khoảng 9h30 sáng", "lúc 14:00"
            var match = Regex.Match(s, @"^(?:(?:khoảng|lúc|tầm)\s+)?(\d{1,2})(?:[:hH\.](\d{1,2}))?(?:\s*(sáng|trưa|chiều|tối|đêm|am|pm|sa|ch))?", RegexOptions.IgnoreCase);
            if (match.Success && match.Groups[1].Success)
            {
                int hour = int.Parse(match.Groups[1].Value);
                int minute = match.Groups[2].Success && !string.IsNullOrWhiteSpace(match.Groups[2].Value)
                    ? int.Parse(match.Groups[2].Value)
                    : 0;
                string period = match.Groups[3].Success ? match.Groups[3].Value.ToLowerInvariant() : "";

                if (period == "pm" || period == "ch" || period == "chiều" || period == "tối")
                {
                    if (hour < 12) hour += 12;
                }
                else if (period == "am" || period == "sa" || period == "sáng" || period == "đêm")
                {
                    if (hour == 12) hour = 0;
                }

                if (hour >= 0 && hour < 24 && minute >= 0 && minute < 60)
                {
                    timeSpan = new TimeSpan(hour, minute, 0);
                    return true;
                }
            }

            // 4. Fallback search anywhere in the string for numbers: e.g. "9h30", "14:00"
            var genericMatch = Regex.Match(s, @"(\d{1,2})[:hH\.](\d{2})");
            if (genericMatch.Success)
            {
                int hour = int.Parse(genericMatch.Groups[1].Value);
                int minute = int.Parse(genericMatch.Groups[2].Value);
                bool isPm = s.IndexOf("chiều", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            s.IndexOf("tối", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            s.IndexOf("pm", StringComparison.OrdinalIgnoreCase) >= 0;
                if (isPm && hour < 12) hour += 12;

                if (hour >= 0 && hour < 24 && minute >= 0 && minute < 60)
                {
                    timeSpan = new TimeSpan(hour, minute, 0);
                    return true;
                }
            }

            return false;
        }
    }
}
